using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Auth;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Api;

/// <summary>Wochentage und Uhrzeit, zu denen ein Key gilt, in der Zeitzone des Servers.</summary>
/// <param name="Days">1 = Montag bis 7 = Sonntag.</param>
/// <param name="From">HH:mm.</param>
/// <param name="To">HH:mm; liegt sie vor <paramref name="From"/>, geht das Fenster über Mitternacht.</param>
public sealed record ApiKeyWindow(int[] Days, string From, string To)
{
    public const int Max = 20;

    public static IReadOnlyList<ApiKeyWindow> Parse(string? json)
    {
        try { return json is { Length: > 0 } ? JsonSerializer.Deserialize<ApiKeyWindow[]>(json, JsonSerializerOptions.Web) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    private static TimeOnly? Time(string? text) => TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <returns>Bereinigt oder null, wenn etwas daran nicht stimmt.</returns>
    public ApiKeyWindow? Checked()
        => Days is { Length: > 0 } && Days.All(d => d is >= 1 and <= 7) && Time(From) is { } from && Time(To) is { } to && from != to ? new([.. Days.Distinct().Order()], From, To) : null;

    public bool Contains(DateTime local)
    {
        if (Time(From) is not { } from || Time(To) is not { } to) return false;
        var now = TimeOnly.FromDateTime(local);
        int day = Weekday(local), before = Weekday(local.AddDays(-1));
        return from < to ? Days.Contains(day) && now >= from && now < to : Days.Contains(day) && now >= from || Days.Contains(before) && now < to;
    }

    private static int Weekday(DateTime day) => day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;

    private static readonly string[] Names = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];
    public string Text => $"{(Days.Length == 7 ? "täglich" : string.Join(", ", Days.Select(d => Names[d - 1])))} {From} bis {To} Uhr";
}

/// <summary>Eingaben zu einem Key, aus der Oberfläche oder über die API.</summary>
/// <param name="Expires">Letzter Tag, an dem der Key gilt; null = unbegrenzt.</param>
public sealed record ApiKeyInput(string? Name, Guid? Role, DateOnly? Expires, string? Ips, string? Language, bool Disabled = false, DateTime? PauseFrom = null, DateTime? PauseUntil = null, IReadOnlyList<ApiKeyWindow>? Windows = null);

/// <summary>Ein Key, wie Liste und API ihn zeigen. Der Key selbst fehlt.</summary>
public sealed record ApiKeyView(Guid Id, string Name, string Prefix, string State, Guid RoleId, string Role, DateTimeOffset? ExpiresUtc, IReadOnlyList<string> AllowedIps, string? Language, bool Disabled,
    DateTimeOffset? PauseFromUtc, DateTimeOffset? PauseUntilUtc, IReadOnlyList<ApiKeyWindow> Windows, DateTimeOffset CreatedUtc, string CreatedBy, DateTimeOffset? LastUsedUtc, string LastIp, long Uses, DateTimeOffset? RevokedUtc, string RevokedBy, bool DirectChanges);

/// <summary>API-Keys (ab 0.93.0): anlegen, ändern, prüfen. Ein Key trägt die Rechte seiner Rolle, und niemand gibt damit mehr weiter, als er selbst darf.</summary>
public sealed class ApiKeys(BastionDbContext db, UserAccess users, AuditLog audit, IDataProtectionProvider protection, LanguageStore languages, TimeProvider time)
{
    public const string Marker = "bst_", UserPrefix = "API:", Scheme = "ApiKey";
    public const string Active = "active", Revoked = "revoked", Expired = "expired", Off = "disabled", Paused = "paused", Outside = "outside";
    private const int PrefixLength = 12, MaxIps = 50;

    public static readonly (string Key, string Label, string Badge)[] States =
        [(Active, "Aktiv", "ok"), (Outside, "Außerhalb der Zeiten", "warn"), (Paused, "Pausiert", "warn"), (Off, "Deaktiviert", "outline"), (Expired, "Abgelaufen", "bad"), (Revoked, "Widerrufen", "bad")];

    private readonly IDataProtector _protector = protection.CreateProtector("Bastion.ApiKeys");

    public static string StateOf(ApiKeyEntity key, DateTimeOffset now)
        => key.RevokedUtc is not null ? Revoked
            : key.ExpiresUtc is { } end && end <= now ? Expired
            : key.Disabled ? Off
            : (key.PauseFromUtc is not null || key.PauseUntilUtc is not null) && (key.PauseFromUtc ?? DateTimeOffset.MinValue) <= now && now < (key.PauseUntilUtc ?? DateTimeOffset.MaxValue) ? Paused
            : ApiKeyWindow.Parse(key.WindowsJson) is { Count: > 0 } windows && !windows.Any(w => w.Contains(now.ToLocalTime().DateTime)) ? Outside
            : Active;

    public static ApiKeyView View(ApiKeyEntity k, DateTimeOffset now) => new(k.Id, k.Name, k.Prefix, StateOf(k, now), k.RoleId, k.Role?.Name ?? "", k.ExpiresUtc, Lines(k.AllowedIps), k.Language, k.Disabled, k.PauseFromUtc, k.PauseUntilUtc,
        ApiKeyWindow.Parse(k.WindowsJson), k.CreatedUtc, k.CreatedBy, k.LastUsedUtc, k.LastIp, k.Uses + Pending.GetValueOrDefault(k.Id), k.RevokedUtc, k.RevokedBy, k.DirectChanges);

    /// <summary>Der gespeicherte Stand als Eingabe.</summary>
    public static ApiKeyInput InputOf(ApiKeyEntity k) => new(k.Name, k.RoleId, LastDay(k.ExpiresUtc), k.AllowedIps, k.Language, k.Disabled, k.PauseFromUtc?.ToLocalTime().DateTime, k.PauseUntilUtc?.ToLocalTime().DateTime, ApiKeyWindow.Parse(k.WindowsJson));

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static AuditTarget Target(ApiKeyEntity key) => new("apikey", key.Name) { Id = key.Id };

    public async Task<IReadOnlyList<ApiKeyView>> ListAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return [.. (await db.ApiKeys.AsNoTracking().Include(k => k.Role).OrderBy(k => k.RevokedUtc != null).ThenByDescending(k => k.CreatedUtc).ToListAsync(ct)).Select(k => View(k, now))];
    }

    public Task<ApiKeyEntity?> FindAsync(Guid id, CancellationToken ct) => db.ApiKeys.Include(k => k.Role).FirstOrDefaultAsync(k => k.Id == id, ct);

    /// <summary>Darf der Handelnde einen Key mit dieser Rolle anlegen, ändern oder ansehen?</summary>
    public async Task<bool> CoversAsync(Guid role, CancellationToken ct) => (await users.GetAsync(ct)).Covers(await UserAccess.RoleAsync(db, role, ct));

    /// <summary>Rollen, die der Handelnde vergeben darf.</summary>
    public async Task<IReadOnlyList<RoleEntity>> RolesAsync(CancellationToken ct)
    {
        var list = new List<RoleEntity>();
        foreach (var role in await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name).ToListAsync(ct))
            if (await CoversAsync(role.Id, ct)) list.Add(role);
        return list;
    }

    // ---- Anlegen und ändern ----
    /// <param name="direct">Änderungen über den MCP-Server ohne Plan. Das kommt nur aus der Oberfläche: Ein Programm soll es sich nicht selbst erlauben.</param>
    public async Task<(ApiKeyEntity? Key, string? Secret, string? Error)> CreateAsync(ApiKeyInput input, CancellationToken ct, bool direct = false)
    {
        var key = new ApiKeyEntity { DirectChanges = direct, Id = Guid.CreateVersion7(), CreatedUtc = time.GetUtcNow(), CreatedBy = users.UserName };
        if (await ApplyAsync(key, input, ct) is { } error) return (null, null, error);
        string secret;
        do
        {
            key.Prefix = Marker + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
            secret = $"{key.Prefix}_{SecretHasher.NewSecret()}";
        }
        while (await db.ApiKeys.AnyAsync(k => k.Prefix == key.Prefix, ct));
        (key.Hash, key.Sealed) = (SecretHasher.Hash(secret), _protector.Protect(secret));
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("apikey.create", Target(key), Describe(key), ct);
        return (key, secret, null);
    }

    public async Task<string?> UpdateAsync(ApiKeyEntity key, ApiKeyInput input, CancellationToken ct, bool? direct = null)
    {
        if (key.RevokedUtc is not null) return "Der Key ist widerrufen und lässt sich nicht mehr ändern.";
        if (!await CoversAsync(key.RoleId, ct)) return "Der Key darf mehr als du. Ändern kann ihn nur, wer alle Rechte seiner Rolle hat.";
        if (key.Id == users.ApiKeyId) return "Ein Key kann sich nicht selbst ändern.";
        var before = Describe(key);
        if (await ApplyAsync(key, input, ct) is { } error) { await db.Entry(key).ReloadAsync(ct); return error; }
        key.DirectChanges = direct ?? key.DirectChanges;
        await db.SaveChangesAsync(ct);
        var after = Describe(key);
        await audit.WriteAsync("apikey.update", Target(key), after == before ? "" : after, ct);
        return null;
    }

    private async Task<string?> ApplyAsync(ApiKeyEntity key, ApiKeyInput input, CancellationToken ct)
    {
        var name = Validation.Clean(input.Name, 54);
        if (name.Length == 0) return "Gib dem Key einen Namen, zum Beispiel „Monitoring“.";
        // Der Name steht im Activity Feed, deshalb gehört er nur einem Key zurzeit.
        if (await db.ApiKeys.AnyAsync(k => k.Id != key.Id && k.RevokedUtc == null && k.Name.ToLower() == name.ToLower(), ct)) return "Einen Key mit diesem Namen gibt es schon.";
        if (input.Role is not { } role || await db.Roles.FirstOrDefaultAsync(r => r.Id == role, ct) is not { } found) return "Wähle eine Rolle aus.";
        if (!await CoversAsync(role, ct)) return "Diese Rolle darf mehr als du, deshalb kannst du sie keinem Key geben.";
        DateTimeOffset? expires = input.Expires is { } day ? Utc(day.AddDays(1).ToDateTime(TimeOnly.MinValue)) : null;
        // Ein abgelaufener Key lässt sich weiter bearbeiten, solange niemand ein neues Datum in der Vergangenheit einträgt.
        if (expires is { } end && end <= time.GetUtcNow() && key.ExpiresUtc != end) return "Das Ablaufdatum liegt in der Vergangenheit.";
        var ips = (input.Ips ?? "").Split([',', ';', '\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        if (ips.Count > MaxIps) return $"Höchstens {MaxIps} erlaubte Adressen.";
        if (ips.Find(i => AccessEntry.Parse(i) is not { Net: not null }) is { } wrong) return $"„{wrong}“ ist weder eine IP-Adresse noch ein Netz wie 192.0.2.0/24.";
        if (input.Language is { Length: > 0 } code && languages.Find(code) is null) return "Diese Sprache gibt es nicht.";
        DateTimeOffset? from = input.PauseFrom is { } a ? Utc(a) : null, until = input.PauseUntil is { } b ? Utc(b) : null;
        if (from >= until) return "Das Ende der Pause muss nach ihrem Anfang liegen.";
        var windows = (input.Windows ?? []).Select(w => w.Checked()).ToList();
        if (windows.Count > ApiKeyWindow.Max) return $"Höchstens {ApiKeyWindow.Max} Zeitfenster.";
        if (windows.Contains(null)) return "Zu jedem Zeitfenster gehören mindestens ein Wochentag und zwei verschiedene Uhrzeiten.";
        (key.Name, key.RoleId, key.Role, key.ExpiresUtc, key.Disabled) = (name, role, found, expires, input.Disabled);
        (key.AllowedIps, key.Language) = (string.Join('\n', ips.Select(i => AccessEntry.Parse(i)!.Text)), string.IsNullOrEmpty(input.Language) ? null : input.Language);
        (key.PauseFromUtc, key.PauseUntilUtc, key.WindowsJson) = (from, until, windows.Count == 0 ? null : JsonSerializer.Serialize(windows, JsonSerializerOptions.Web));
        return null;
    }

    private static DateTimeOffset Utc(DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // Die Stunde, die beim Umstellen auf Sommerzeit ausfällt, zählt als die danach.
        if (TimeZoneInfo.Local.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>Letzter Tag, an dem der Key gilt, wie ihn das Formular zeigt.</summary>
    public static DateOnly? LastDay(DateTimeOffset? expires) => expires is { } end ? DateOnly.FromDateTime(end.ToLocalTime().DateTime.AddMinutes(-1)) : null;

    private static string Describe(ApiKeyEntity k)
    {
        var parts = new List<string> { $"Rolle {k.Role?.Name}", LastDay(k.ExpiresUtc) is { } day ? $"gültig bis {day:dd.MM.yyyy}" : "unbegrenzt gültig" };
        if (k.AllowedIps.Length > 0) parts.Add("nur von " + string.Join(", ", Lines(k.AllowedIps)));
        if (k.DirectChanges) parts.Add("über MCP auch ohne Plan");
        if (k.Disabled) parts.Add("deaktiviert");
        if (k.PauseFromUtc is not null || k.PauseUntilUtc is not null)
            parts.Add("pausiert" + (k.PauseFromUtc is { } f ? $" ab {f.ToLocalTime():dd.MM.yyyy HH:mm}" : "") + (k.PauseUntilUtc is { } u ? $" bis {u.ToLocalTime():dd.MM.yyyy HH:mm}" : ""));
        if (ApiKeyWindow.Parse(k.WindowsJson) is { Count: > 0 } windows) parts.Add("gilt nur " + string.Join("; ", windows.Select(w => w.Text)));
        return string.Join(", ", parts);
    }

    public async Task<string?> RevokeAsync(ApiKeyEntity key, CancellationToken ct)
    {
        if (key.RevokedUtc is not null) return "Der Key ist schon widerrufen.";
        if (key.Id == users.ApiKeyId) return "Ein Key kann sich nicht selbst widerrufen.";
        (key.RevokedUtc, key.RevokedBy, key.Sealed) = (time.GetUtcNow(), users.UserName, null);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("apikey.revoke", Target(key), ct: ct);
        return null;
    }

    /// <summary>Nimmt den Key ganz aus der Liste. Im Activity Feed bleibt, was er getan hat.</summary>
    public async Task<string?> DeleteAsync(ApiKeyEntity key, CancellationToken ct)
    {
        if (key.Id == users.ApiKeyId) return "Ein Key kann sich nicht selbst entfernen.";
        db.ApiKeys.Remove(key);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("apikey.delete", Target(key), key.RevokedUtc is null ? "war noch gültig" : "", ct);
        return null;
    }

    /// <summary>Der Key im Klartext. Der Aufrufer hat Kennwort und zweiten Faktor geprüft.</summary>
    public async Task<string?> RevealAsync(ApiKeyEntity key, CancellationToken ct)
    {
        if (key.Sealed is null) return null;
        string secret;
        try { secret = _protector.Unprotect(key.Sealed); }
        catch (CryptographicException) { return null; }
        await audit.WriteAsync("apikey.reveal", Target(key), ct: ct);
        return secret;
    }

    // ---- Anmelden ----
    /// <summary>So oft in der Minute darf ein Key anfragen.</summary>
    public const int PerMinute = 300;
    private static readonly ConcurrentDictionary<Guid, (long Minute, int Count)> Calls = new();
    private static readonly ConcurrentDictionary<Guid, long> Pending = new();

    public sealed record SignIn(ApiKeyEntity? Key, int Status, string? Error)
    {
        public static SignIn Refused(string error, int status = StatusCodes.Status401Unauthorized) => new(null, status, error);
    }

    /// <summary>Prüft einen Key bis auf die Zahl seiner Aufrufe.</summary>
    /// <returns>Mit <see cref="SignIn.Key"/> und Fehler, wenn der Key echt ist, aber gerade nicht gilt.</returns>
    public async Task<SignIn> CheckAsync(string? secret, IPAddress? ip, CancellationToken ct)
    {
        const string wrong = "Der API-Key ist ungültig.";
        if (secret is not { Length: > PrefixLength + 1 and < 200 } || !secret.StartsWith(Marker, StringComparison.Ordinal)) return SignIn.Refused(wrong);
        var prefix = secret[..PrefixLength];
        if (await db.ApiKeys.AsNoTracking().Include(k => k.Role).FirstOrDefaultAsync(k => k.Prefix == prefix, ct) is not { } key || !SecretHasher.Verify(secret, key.Hash)) return SignIn.Refused(wrong);
        var now = time.GetUtcNow();
        var problem = StateOf(key, now) switch
        {
            Revoked => "Der API-Key ist widerrufen.",
            Expired => "Der API-Key ist abgelaufen.",
            Off => "Der API-Key ist deaktiviert.",
            Paused => "Der API-Key ist gerade pausiert.",
            Outside => "Der API-Key gilt zu dieser Zeit nicht.",
            _ => null,
        };
        if (problem is null && !IsFrom(key.AllowedIps, ip)) problem = "Der API-Key gilt nicht für deine IP-Adresse.";
        return problem is null ? new(key, StatusCodes.Status200OK, null) : new(key, StatusCodes.Status401Unauthorized, problem);
    }

    public static bool IsFrom(string allowed, IPAddress? ip) => Lines(allowed) is not { Length: > 0 } lines || ip is not null && lines.Any(l => AccessEntry.Parse(l)?.Net?.Contains(AccessEntry.Plain(ip)) == true);

    /// <summary>Zählt den Aufruf. false = zu viele in dieser Minute.</summary>
    public bool Count(Guid key)
    {
        var minute = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        return Calls.AddOrUpdate(key, (minute, 1), (_, c) => c.Minute == minute ? (minute, c.Count + 1) : (minute, 1)).Count <= PerMinute;
    }

    /// <summary>Merkt sich die letzte Benutzung. Schreibt höchstens einmal in der Minute, sonst kostete jeder Aufruf einen Schreibzugriff.</summary>
    public async Task TouchAsync(ApiKeyEntity key, IPAddress? ip, CancellationToken ct)
    {
        Pending.AddOrUpdate(key.Id, 1, (_, n) => n + 1);
        var (now, address) = (time.GetUtcNow(), ip is null ? "" : AccessEntry.Plain(ip).ToString());
        if (key.LastUsedUtc > now.AddMinutes(-1) && key.LastIp == address || !Pending.TryRemove(key.Id, out var fresh)) return;
        await db.ApiKeys.Where(k => k.Id == key.Id).ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedUtc, now).SetProperty(k => k.LastIp, address).SetProperty(k => k.Uses, k => k.Uses + fresh), ct);
    }

    public static ClaimsPrincipal Principal(ApiKeyEntity key) => new(new ClaimsIdentity(
        [new(ClaimTypes.Name, UserPrefix + key.Name), new(UserAccess.ApiKeyClaim, key.Id.ToString()), new(UserAccess.ApiRoleClaim, key.RoleId.ToString()), new("bastion:display", UserPrefix + key.Name), new(McpDirect.Claim, key.DirectChanges ? "1" : "0")], Scheme));

    /// <summary>Rechte eines Keys oder eines verbundenen KI-Programms für einen vorgemerkten Auftrag. Ist der Key inzwischen widerrufen, abgelaufen oder deaktiviert, hat er keine mehr.</summary>
    public static async Task<EffectiveAccess> AccessLaterAsync(BastionDbContext db, Guid id, CancellationToken ct)
        => await db.ApiKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Id == id, ct) is { } key && StateOf(key, DateTimeOffset.UtcNow) is not (Revoked or Expired or Off)
            ? await UserAccess.RoleAsync(db, key.RoleId, ct) : await McpConnections.AccessLaterAsync(db, id, ct);
}
