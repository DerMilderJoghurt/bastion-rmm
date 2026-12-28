using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>
/// Eigene Computer eines Benutzers (ab 0.108.0): von Hand hinzufügen, aus der Geräteliste wählen, bei der Installation des Agents eintragen und Computer, auf denen nur
/// „Bastion Connect“ ist. Ob ein Gerät dazukommt, entscheidet immer jemand an diesem Gerät. Die einzige Ausnahme ist die Installation mit „Das ist mein Computer“.
/// </summary>
public static class OwnComputers
{
    /// <summary>Ab hier kennt der Agent die Rückfrage „Soll das ein Computer von … werden?“ und trägt sich nach der Installation selbst ein.</summary>
    public const string MinVersion = AgentFeatures.OwnComputerMinVersion;
    /// <summary>So lange steht die Rückfrage am Gerät.</summary>
    public static readonly TimeSpan AskTime = TimeSpan.FromSeconds(60);
    /// <summary>So lange nach der Installation darf sich das Gerät noch eintragen: Vielleicht meldet sich erst am nächsten Morgen jemand an.</summary>
    public static readonly TimeSpan ClaimTime = TimeSpan.FromHours(24);
    public const int MaxConnects = 50;

    public static bool CanAsk(AgentEntity a) => ConnectLauncher.CanBeOwnComputer(a) && AgentFeatures.Supports(a.AgentVersion, MinVersion);

    // ---- Eintragen ----

    /// <summary>Trägt das Gerät ein. Je Benutzer und Gerät gibt es ein Konto, das neue ersetzt das alte.</summary>
    /// <returns>false = stand schon da.</returns>
    public static async Task<bool> LinkAsync(BastionDbContext db, AuditLog audit, Guid userId, string userName, AgentEntity pc, string account, string how = "")
    {
        if (await db.UserComputers.AnyAsync(c => c.UserId == userId && c.AgentId == pc.Id && c.Account == account)) return false;
        await db.UserComputers.Where(c => c.UserId == userId && c.AgentId == pc.Id).ExecuteDeleteAsync();
        db.UserComputers.Add(new UserComputerEntity { UserId = userId, AgentId = pc.Id, Account = account, ConfirmedUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await audit.WriteAsAsync(userId, userName, "connect.link", pc, how.Length == 0 ? account : $"{account}, {how}");
        return true;
    }

    internal static string Short(string? text, int max) => CleanText.Any(text) is { } s ? s.Trim() is var t && t.Length > max ? t[..max] : t : "";

    /// <summary>Darf sich dieser Benutzer von eigenen Computern aus verbinden und sieht er den Kunden des Geräts?</summary>
    private static async Task<bool> MayAsync(BastionDbContext db, Guid userId, Guid? customer, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == userId && !u.Disabled, ct)) return false;
        var access = new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, userId, ct));
        return access.HasAny(Permissions.Any.VpnDevice) && access.Has(Permissions.DevicesView, customer);
    }

    // ---- Installation des Agents mit „Das ist mein Computer“ ----

    /// <summary>Der Agent hat sich mit einem solchen Token registriert und jemand ist am Bildschirm angemeldet.</summary>
    public static async Task<OwnComputerClaimDto> ClaimAsync(BastionDbContext db, AuditLog audit, ILogger logger, Guid agentId, string? account, CancellationToken ct)
    {
        account = Short(account, 256);
        if (account.Length == 0) return new(OwnComputerClaims.Later);
        var now = DateTimeOffset.UtcNow;
        var since = now - ClaimTime;
        var token = await db.InstallTokens.Where(t => t.EnrolledAgentId == agentId && t.OwnerUserId != null && t.ClaimedUtc == null && t.RevokedUtc == null && t.EnrolledUtc > since)
            .OrderByDescending(t => t.EnrolledUtc).FirstOrDefaultAsync(ct);
        if (token?.OwnerUserId is not { } userId || await db.Agents.Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == agentId, ct) is not { } pc)
        {
            logger.LogInformation("Gerät {AgentId} wollte sich als eigener Computer eintragen, dafür liegt nichts mehr vor", agentId);
            return new(OwnComputerClaims.Refused, Message: "Dafür liegt nichts mehr vor.");
        }
        // Architektur und Art des Geräts stehen erst mit dem ersten Inventar fest.
        if (pc.LastInventoryUtc is null) return new(OwnComputerClaims.Later);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Username).FirstOrDefaultAsync(ct) ?? token.CreatedBy;
        var refused = !ConnectLauncher.CanBeOwnComputer(pc) ? "Server, Windows auf ARM und Geräte ohne Oberfläche können kein eigener Computer sein."
            : !await MayAsync(db, userId, pc.Site?.CustomerId, ct) ? "Der Benutzer darf dieses Gerät nicht sehen oder keine Verbindungen öffnen." : null;
        token.ClaimedUtc = now;
        await db.SaveChangesAsync(CancellationToken.None);
        if (refused is not null)
        {
            logger.LogWarning("Gerät {AgentId} wird kein eigener Computer von {User}: {Reason}", agentId, user, refused);
            await audit.WriteAsAsync(userId, user, "connect.link", pc, "Bei der Installation", error: refused);
            return new(OwnComputerClaims.Refused, Message: refused);
        }
        await LinkAsync(db, audit, userId, user, pc, account, "bei der Installation");
        logger.LogInformation("Gerät {AgentId} ({Hostname}) bei der Installation als eigener Computer von {User} eingetragen", agentId, pc.Hostname, user);
        return new(OwnComputerClaims.Linked, userId.ToString(), user);
    }

    // ---- Computer nur mit „Bastion Connect“ ----

    /// <param name="Key">32 zufällige Bytes als Hex, die sich das Programm bei der Installation ausgedacht hat.</param>
    /// <param name="Refused">Am Computer wurde abgelehnt.</param>
    public sealed record ConnectHello([property: JsonPropertyName("claim")] string? Claim, [property: JsonPropertyName("key")] string? Key, [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("system")] string? System, [property: JsonPropertyName("version")] string? Version, [property: JsonPropertyName("refused")] bool Refused = false);

    internal static byte[]? KeyHash(string? key) => key is { Length: 64 } && key.All(char.IsAsciiHexDigitLower) ? SHA256.HashData(Convert.FromHexString(key)) : null;

    /// <returns>Meldung, warum es nicht geht; null = eingetragen.</returns>
    public static async Task<string?> RegisterAsync(BastionDbContext db, AuditLog audit, ILogger logger, Guid userId, Guid? setupId, ConnectHello hello, string? ip, CancellationToken ct)
    {
        if (KeyHash(hello.Key) is not { } hash || hello.System is not ("windows" or "linux" or "macos")) return "Die Angaben sind unvollständig.";
        if (await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && !u.Disabled, ct) is not { } user
            || !new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, userId, ct)).HasAny(Permissions.Any.VpnDevice)) return "Dieser Benutzer darf keine Verbindungen öffnen.";
        var name = Short(hello.Name, UserConnectEntity.MaxName) is { Length: > 0 } n ? n : "Unbekannt";
        var (version, now) = (Short(hello.Version, UserConnectEntity.MaxVersion), DateTimeOffset.UtcNow);
        var known = await db.UserConnects.FirstOrDefaultAsync(c => c.UserId == userId && c.KeyHash == hash, ct);
        if (known is not null)
        {
            (known.Name, known.System, known.Version, known.LastUsedUtc) = (name, hello.System, version, now);
            await db.SaveChangesAsync(ct);
            return null;
        }
        if (setupId is not null && await db.UserConnects.AnyAsync(c => c.SetupId == setupId, ct)) return "Mit diesem Download hat sich schon ein anderer Computer eingetragen.";
        if (await db.UserConnects.CountAsync(c => c.UserId == userId, ct) >= MaxConnects) return $"Mehr als {MaxConnects} Computer kann ein Benutzer nicht haben.";
        db.UserConnects.Add(new UserConnectEntity { Id = Guid.CreateVersion7(), UserId = userId, Name = name, System = hello.System, Version = version, KeyHash = hash, SetupId = setupId, CreatedUtc = now, LastUsedUtc = now });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation }) { return "Mit diesem Download hat sich schon ein anderer Computer eingetragen."; }
        logger.LogInformation("Computer {Name} mit Bastion Connect {Version} bei {User} eingetragen", name, version, user.Username);
        await audit.WriteAsAsync(userId, user.Username, "connect.link", name, $"Bastion Connect {version}, ohne Agent", ip: ip);
        return null;
    }

    /// <summary>Beim Verbinden: wann der Computer zuletzt da war und welche Version er hat.</summary>
    public static async Task SeenAsync(BastionDbContext db, Guid userId, string? key, Version? version)
    {
        if (KeyHash(key) is not { } hash) return;
        var (now, text) = (DateTimeOffset.UtcNow, version?.ToString() ?? "");
        await db.UserConnects.Where(c => c.UserId == userId && c.KeyHash == hash)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedUtc, now).SetProperty(c => c.Version, c => text == "" ? c.Version : text));
    }
}
