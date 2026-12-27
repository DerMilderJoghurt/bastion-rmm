using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Api;

/// <summary>Eine erteilte Zustimmung, bis das Programm sie abholt.</summary>
/// <param name="Challenge">Prüfwert (PKCE, S256): Nur wer die Verbindung begonnen hat, kennt das passende Geheimnis.</param>
/// <param name="Ip">Adresse des Benutzers, der zugestimmt hat.</param>
public sealed class McpConsent(string client, string program, string name, string redirect, string challenge, Guid user, Guid role, string ip, DateTimeOffset until)
{
    public string Client { get; } = client;
    /// <summary>So nennt sich das Programm selbst.</summary>
    public string Program { get; } = program;
    /// <summary>So soll die Verbindung heißen.</summary>
    public string Name { get; } = name;
    public string Redirect { get; } = redirect;
    public string Challenge { get; } = challenge;
    public Guid User { get; } = user;
    public Guid Role { get; } = role;
    public string Ip { get; } = ip;
    public DateTimeOffset Until { get; } = until;
    /// <summary>Wie oft der Code schon kam. Beim zweiten Mal hat ihn jemand mitgelesen.</summary>
    internal int Uses;
    internal Guid? Connection;
}

/// <summary>Merkt sich Zustimmungen für zwei Minuten. Ein Neustart verwirft sie.</summary>
public sealed class McpConsents(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<string, McpConsent> _open = new(StringComparer.Ordinal);

    private static string Hash(string code) => Convert.ToHexString(SecretHasher.Hash(code));

    public string Add(McpConsent consent)
    {
        // Eingelöste bleiben noch eine Weile, damit ein zweiter Versuch auffällt.
        foreach (var (key, old) in _open) if (old.Until + TimeSpan.FromMinutes(10) < time.GetUtcNow()) _open.TryRemove(key, out _);
        var code = SecretHasher.NewSecret();
        _open[Hash(code)] = consent;
        return code;
    }

    /// <returns>Die Zustimmung und ob sie noch gilt. Danach gilt sie nicht mehr, auch nicht nach einem falschen Versuch.</returns>
    public (McpConsent? Consent, bool Valid) Take(string code)
        => _open.TryGetValue(Hash(code), out var consent) ? (consent, Interlocked.Increment(ref consent.Uses) == 1 && consent.Until > time.GetUtcNow()) : (null, false);
}

/// <summary>Ein verbundenes Programm, wie Liste und API es zeigen.</summary>
public sealed record McpConnectionView(Guid Id, string Name, string Program, string Target, string State, Guid UserId, string User, Guid RoleId, string Role, DateTimeOffset CreatedUtc, DateTimeOffset? LastUsedUtc, string LastIp, long Uses, DateTimeOffset? ExpiresUtc, bool DirectChanges);

/// <summary>Was ein Programm nach dem Verbinden bekommt.</summary>
public sealed record McpTokens(string Access, string Refresh, int Seconds);

/// <summary>Verbundene KI-Programme (ab 0.95.0): Tokens ausgeben, erneuern, prüfen und trennen.</summary>
public sealed class McpConnections(BastionDbContext db, UserAccess users, AuditLog audit, IDataProtectionProvider protection, TimeProvider time)
{
    public const string Marker = "bsa_", RefreshMarker = "bsr_", ClientMarker = "bastion_", UserPrefix = "MCP:";
    public static readonly TimeSpan AccessLifetime = TimeSpan.FromHours(1);
    /// <summary>So lange darf ein Programm unbenutzt bleiben. Mit jeder Erneuerung fängt die Frist neu an.</summary>
    public const int IdleDays = 30, NameLength = 54;
    /// <summary>Kam die Antwort beim Erneuern nicht an, versucht es das Programm gleich noch einmal mit demselben Token.</summary>
    internal static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);
    private const int MaxClients = 1000, IdBytes = 16;

    public const string Active = "active", Renew = "renew", Blocked = "blocked";
    public static readonly (string Key, string Label, string Badge)[] States = [(Active, "Verbunden", "ok"), (Renew, "Neu verbinden nötig", "warn"), (Blocked, "Benutzer deaktiviert", "bad")];

    private readonly IDataProtector _protector = protection.CreateProtector("Bastion.McpTokens");

    /// <summary>Was der Verbindung im Weg steht. Ein neues Kennwort trennt alles, was mit dem alten verbunden wurde: Vielleicht war ein Fremder dabei.</summary>
    internal static string StateOf(McpConnectionEntity c, bool live)
        => c.User is not { Disabled: false } user ? Blocked : !live || user.PasswordChangedUtc > c.CreatedUtc ? Renew : Active;

    private static AuditTarget Target(McpConnectionEntity c) => new("mcp", c.Name) { Id = c.Id };

    public async Task<IReadOnlyList<McpConnectionView>> ListAsync(CancellationToken ct)
    {
        await PruneAsync(ct);
        var rows = await db.McpConnections.AsNoTracking().Include(c => c.User).Include(c => c.Role).OrderByDescending(c => c.CreatedUtc).Select(c => new { Row = c, Until = c.Tokens.Where(t => t.Refresh && t.UsedUtc == null).Max(t => (DateTimeOffset?)t.ExpiresUtc) }).ToListAsync(ct);
        var now = time.GetUtcNow();
        return [.. rows.Select(r => new McpConnectionView(r.Row.Id, r.Row.Name, r.Row.Program, r.Row.Target, StateOf(r.Row, r.Until > now), r.Row.UserId, r.Row.User?.Label ?? "", r.Row.RoleId, r.Row.Role?.Name ?? "", r.Row.CreatedUtc, r.Row.LastUsedUtc, r.Row.LastIp, r.Row.Uses + Pending.GetValueOrDefault(r.Row.Id), r.Until, r.Row.DirectChanges))];
    }

    public Task<McpConnectionEntity?> FindAsync(Guid id, CancellationToken ct) => db.McpConnections.FirstOrDefaultAsync(c => c.Id == id, ct);

    /// <summary>Trennt ein Programm. Es hat sofort keinen Zugriff mehr.</summary>
    public async Task DisconnectAsync(McpConnectionEntity connection, CancellationToken ct)
    {
        await RemoveAsync(connection.Id, ct);
        await audit.WriteAsync("mcp.disconnect", Target(connection), ct: ct);
    }

    /// <summary>Erlaubt oder verbietet einzelne Änderungen ohne Plan. Das geht nur aus der Oberfläche.</summary>
    public async Task SetDirectAsync(McpConnectionEntity connection, bool on, CancellationToken ct)
    {
        if (connection.DirectChanges == on) return;
        connection.DirectChanges = on;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("mcp.direct", Target(connection), on ? "erlaubt" : "nicht mehr erlaubt", ct);
    }

    /// <summary>Gibt der Verbindung einen anderen Namen. Programm und Adresse bleiben daneben stehen, damit er nichts verdeckt.</summary>
    /// <returns>Was dagegen spricht, oder null.</returns>
    public async Task<string?> RenameAsync(McpConnectionEntity connection, string? wanted, CancellationToken ct)
    {
        // Sonst schriebe es unter einem anderen Namen in den Activity Feed.
        if (connection.Id == users.ApiKeyId) return "Ein Programm kann sich nicht selbst umbenennen.";
        if (!(await users.GetAsync(ct)).Covers(await UserAccess.RoleAsync(db, connection.RoleId, ct))) return "Das Programm darf mehr als du. Ändern kann das nur, wer alle Rechte seiner Rolle hat.";
        var name = CleanName(wanted);
        if (name.Length == 0) return "Gib der Verbindung einen Namen, zum Beispiel „Claude am Laptop“.";
        if (name == connection.Name) return null;
        if (await TakenAsync(name, connection.Id, ct)) return "Eine Verbindung mit diesem Namen gibt es schon.";
        var before = connection.Name;
        connection.Name = name;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("mcp.rename", Target(connection), $"{before} → {name}", ct);
        return null;
    }

    internal static string CleanName(string? name) => McpRules.NameOf(name, "", NameLength);

    public Task<bool> TakenAsync(string name, Guid? except, CancellationToken ct) => db.McpConnections.AnyAsync(c => c.Id != except && c.Name.ToLower() == name.ToLower(), ct);

    private Task<int> RemoveAsync(Guid id, CancellationToken ct) => db.McpConnections.Where(c => c.Id == id).ExecuteDeleteAsync(ct);

    // ---- Programme, die sich selbst anmelden ----
    /// <returns>Das Programm und sein Geheimnis; null = zurzeit zu viele.</returns>
    public async Task<(McpClientEntity Client, string? Secret)?> RegisterAsync(string name, IReadOnlyList<string> redirects, bool wantsSecret, CancellationToken ct)
    {
        await PruneAsync(ct);
        if (await db.McpClients.CountAsync(ct) >= MaxClients)
        {
            // Jeder darf sich anmelden. Wer damit die Tabelle füllt, verdrängt nur, was seit einer Stunde niemand verbunden hat.
            var limit = time.GetUtcNow().AddHours(-1);
            if (await db.McpClients.Where(c => c.CreatedUtc < limit && !db.McpConnections.Any(x => x.ClientId == c.ClientId)).OrderBy(c => c.CreatedUtc).Take(100).ExecuteDeleteAsync(ct) == 0) return null;
        }
        var secret = wantsSecret ? SecretHasher.NewSecret() : null;
        var client = new McpClientEntity
        {
            Id = Guid.CreateVersion7(), ClientId = ClientMarker + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), Name = name, RedirectUris = string.Join('\n', redirects),
            SecretHash = secret is null ? null : SecretHasher.Hash(secret), CreatedUtc = time.GetUtcNow(),
        };
        db.McpClients.Add(client);
        await db.SaveChangesAsync(ct);
        return (client, secret);
    }

    public Task<McpClientEntity?> ClientAsync(string id, CancellationToken ct) => id.Length > 64 ? Task.FromResult<McpClientEntity?>(null) : db.McpClients.AsNoTracking().FirstOrDefaultAsync(c => c.ClientId == id, ct);

    /// <summary>Räumt ab, was niemand mehr benutzt.</summary>
    private async Task PruneAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await db.McpTokens.Where(t => t.ExpiresUtc < now).ExecuteDeleteAsync(ct);
        foreach (var old in await db.McpConnections.AsNoTracking().Where(c => !c.Tokens.Any()).ToListAsync(ct))
            if (await RemoveAsync(old.Id, ct) > 0) await audit.WriteAsAsync(null, AuditLog.SystemActor, "mcp.disconnect", Target(old), $"{IdleDays} Tage nicht benutzt", ct);
        var limit = now.AddDays(-IdleDays);
        await db.McpClients.Where(c => c.CreatedUtc < limit && !db.McpConnections.Any(x => x.ClientId == c.ClientId)).ExecuteDeleteAsync(ct);
    }

    // ---- Tokens ----
    /// <summary>Passt das Geheimnis zum Prüfwert vom Anfang?</summary>
    internal static bool Proves(string? verifier, string challenge)
        => verifier is { Length: >= 43 and <= 128 } && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))), Encoding.ASCII.GetBytes(challenge));

    /// <summary>
    /// Vorn die Id, dahinter 256 Bit Zufall, das Ganze von Data Protection versiegelt. So erkennt Bastion einen eigenen Token auch dann noch, wenn er längst gelöscht ist,
    /// und hält ein getrenntes Programm nicht für jemanden, der Schlüssel rät.
    /// </summary>
    private string Issue(McpConnectionEntity connection, bool refresh, DateTimeOffset until)
    {
        var id = Guid.CreateVersion7();
        var token = (refresh ? RefreshMarker : Marker) + WebEncoders.Base64UrlEncode(_protector.Protect([.. id.ToByteArray(), .. RandomNumberGenerator.GetBytes(32)]));
        db.McpTokens.Add(new() { Id = id, ConnectionId = connection.Id, Refresh = refresh, Hash = SecretHasher.Hash(token), ExpiresUtc = until });
        return token;
    }

    /// <returns>Id des Tokens; null = er stammt nicht von hier.</returns>
    private Guid? IdOf(string token, string marker)
    {
        if (token.Length > 1000 || !token.StartsWith(marker, StringComparison.Ordinal)) return null;
        try { return _protector.Unprotect(WebEncoders.Base64UrlDecode(token[marker.Length..])) is { Length: > IdBytes } inside ? new Guid(inside.AsSpan(0, IdBytes)) : null; }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }

    private McpTokens IssueBoth(McpConnectionEntity connection)
    {
        var now = time.GetUtcNow();
        return new(Issue(connection, false, now + AccessLifetime), Issue(connection, true, now.AddDays(IdleDays)), (int)AccessLifetime.TotalSeconds);
    }

    /// <summary>Der Name, oder mit einer Zahl dahinter, wenn es ihn schon gibt.</summary>
    public async Task<string> FreeNameAsync(string wanted, CancellationToken ct)
    {
        var name = wanted.Length <= NameLength ? wanted : wanted[..(NameLength - 1)] + "…";
        for (var n = 2; await TakenAsync(name, null, ct); n++) name = $"{(wanted.Length <= NameLength - 5 ? wanted : wanted[..(NameLength - 6)] + "…")} {n}";
        return name;
    }

    /// <summary>Löst eine Zustimmung ein.</summary>
    /// <returns>null = der Benutzer ist inzwischen deaktiviert oder die Rolle weg.</returns>
    public async Task<McpTokens?> ConnectAsync(McpConsent consent, CancellationToken ct)
    {
        if (await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == consent.User && !u.Disabled, ct) is not { } user || await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == consent.Role, ct) is not { } role) return null;
        var connection = new McpConnectionEntity
        {
            Id = Guid.CreateVersion7(), Name = await FreeNameAsync(consent.Name, ct), Program = consent.Program, ClientId = consent.Client, Target = new Uri(consent.Redirect).Host, UserId = user.Id, RoleId = role.Id, CreatedUtc = time.GetUtcNow(),
        };
        db.McpConnections.Add(connection);
        var tokens = IssueBoth(connection);
        await db.SaveChangesAsync(ct);
        consent.Connection = connection.Id;
        // Kam der Code währenddessen ein zweites Mal, gilt keiner von beiden.
        if (Volatile.Read(ref consent.Uses) > 1) { await RemoveAsync(connection.Id, ct); return null; }
        await audit.WriteAsAsync(user.Id, user.Username, "mcp.connect", Target(connection), $"Programm {connection.Program}, Rolle {role.Name}, zurück an {connection.Target}", ct, ip: consent.Ip);
        return tokens;
    }

    /// <summary>Der Code kam ein zweites Mal: Was mit ihm verbunden wurde, wird getrennt.</summary>
    public async Task SpoilAsync(McpConsent consent, CancellationToken ct)
    {
        if (consent.Connection is { } id && await db.McpConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } connection && await RemoveAsync(id, ct) > 0)
            await audit.WriteAsAsync(null, AuditLog.SystemActor, "mcp.disconnect", Target(connection), "Die Zustimmung wurde zweimal eingelöst, vielleicht hat sie jemand mitgelesen.", ct);
    }

    /// <summary>Tauscht einen Erneuerungs-Token gegen neue Tokens. Er gilt dann nicht mehr.</summary>
    /// <returns>Known = false: Der Token stammt nicht von hier.</returns>
    public async Task<(McpTokens? Tokens, bool Known)> RenewAsync(string token, string client, CancellationToken ct)
    {
        if (IdOf(token, RefreshMarker) is not { } id) return (null, false);
        var now = time.GetUtcNow();
        if (await db.McpTokens.AsNoTracking().Include(t => t.Connection!.User).FirstOrDefaultAsync(t => t.Id == id && t.Refresh, ct) is not { Connection: { } connection } row || !SecretHasher.Verify(token, row.Hash) || row.ExpiresUtc <= now || connection.ClientId != client) return (null, true);
        if (row.UsedUtc is { } used && now - used > Grace)
        {
            if (await RemoveAsync(connection.Id, ct) > 0) await audit.WriteAsAsync(null, AuditLog.SystemActor, "mcp.disconnect", Target(connection), "Ein alter Zugang wurde noch einmal benutzt, vielleicht hat ihn jemand kopiert.", ct);
            return (null, true);
        }
        if (StateOf(connection, true) != Active) return (null, true);
        await db.McpTokens.Where(t => t.Id == id && t.UsedUtc == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedUtc, now), ct);
        var tokens = IssueBoth(connection);
        // Wurde in der Zwischenzeit getrennt, scheitert das Speichern an der fehlenden Verbindung.
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return (null, true); }
        await PruneAsync(ct);
        return (tokens, true);
    }

    /// <summary>Das Programm meldet sich selbst ab (RFC 7009).</summary>
    public async Task RevokeAsync(string token, CancellationToken ct)
    {
        if ((IdOf(token, RefreshMarker) ?? IdOf(token, Marker)) is not { } id || await db.McpTokens.AsNoTracking().Include(t => t.Connection).FirstOrDefaultAsync(t => t.Id == id, ct) is not { Connection: { } connection } row || !SecretHasher.Verify(token, row.Hash)) return;
        if (await RemoveAsync(connection.Id, ct) > 0) await audit.WriteAsAsync(null, UserPrefix + connection.Name, "mcp.disconnect", Target(connection), "Vom Programm selbst getrennt", ct);
    }

    // ---- Anfragen ----
    private static readonly ConcurrentDictionary<Guid, long> Pending = new();

    /// <returns>Known = false: Der Token stammt nicht von hier.</returns>
    public async Task<(McpConnectionEntity? Connection, bool Known)> CheckAsync(string token, CancellationToken ct)
    {
        if (IdOf(token, Marker) is not { } id) return (null, false);
        return await db.McpTokens.AsNoTracking().Include(t => t.Connection!.User).FirstOrDefaultAsync(t => t.Id == id && !t.Refresh, ct) is { Connection: { } connection } row && SecretHasher.Verify(token, row.Hash) && row.ExpiresUtc > time.GetUtcNow() && StateOf(connection, true) == Active
            ? (connection, true) : (null, true);
    }

    /// <summary>Merkt sich die letzte Benutzung, höchstens einmal in der Minute.</summary>
    public async Task TouchAsync(McpConnectionEntity connection, IPAddress? ip, CancellationToken ct)
    {
        Pending.AddOrUpdate(connection.Id, 1, (_, n) => n + 1);
        var (now, address) = (time.GetUtcNow(), ip is null ? "" : AccessEntry.Plain(ip).ToString());
        if (connection.LastUsedUtc > now.AddMinutes(-1) || !Pending.TryRemove(connection.Id, out var fresh)) return;
        await db.McpConnections.Where(c => c.Id == connection.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedUtc, now).SetProperty(c => c.LastIp, address).SetProperty(c => c.Uses, c => c.Uses + fresh), ct);
    }

    /// <summary>Für alles dahinter ist die Verbindung wie ein API-Key, nur mit den Rechten des Benutzers als Obergrenze.</summary>
    public static ClaimsPrincipal Principal(McpConnectionEntity c) => new(new ClaimsIdentity(
        [new(ClaimTypes.Name, UserPrefix + c.Name), new(UserAccess.ApiKeyClaim, c.Id.ToString()), new(UserAccess.ApiRoleClaim, c.RoleId.ToString()), new(UserAccess.GrantorClaim, c.UserId.ToString()), new("bastion:display", UserPrefix + c.Name), new(McpDirect.Claim, c.DirectChanges ? "1" : "0")], ApiKeys.Scheme));

    /// <summary>Rechte für einen vorgemerkten Auftrag. Ist das Programm inzwischen getrennt, hat es keine mehr.</summary>
    public static async Task<EffectiveAccess> AccessLaterAsync(BastionDbContext db, Guid id, CancellationToken ct)
        => await db.McpConnections.AsNoTracking().Include(c => c.User).FirstOrDefaultAsync(c => c.Id == id, ct) is { } c && StateOf(c, true) == Active ? await UserAccess.RoleAsync(db, c.RoleId, c.UserId, ct) : EffectiveAccess.None;
}
