using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Was ein neues Kennwort enthalten muss (ab 0.89.0). Gilt nicht rückwirkend.</summary>
public sealed record PasswordDemand
{
    public const int Least = 8, Most = 128, MostOfOne = 32;
    public int MinLength { get; init; } = PasswordPolicy.MinLength;
    public int Upper { get; init; }
    public int Lower { get; init; }
    public int Digits { get; init; }
    public int Special { get; init; }

    [System.Text.Json.Serialization.JsonIgnore] public string? Error => MinLength is < Least or > Most ? $"Die Mindestlänge liegt zwischen {Least} und {Most} Zeichen."
        : new[] { Upper, Lower, Digits, Special }.Any(n => n is < 0 or > MostOfOne) ? $"Je Zeichenart gehen höchstens {MostOfOne}."
        : Upper + Lower + Digits + Special > MinLength ? "Zusammen sind das mehr Zeichen als die Mindestlänge. Erhöhe die Mindestlänge oder verlange weniger." : null;

    private IEnumerable<string> Parts()
    {
        if (Upper > 0) yield return Upper == 1 ? "1 Großbuchstabe" : $"{Upper} Großbuchstaben";
        if (Lower > 0) yield return Lower == 1 ? "1 Kleinbuchstabe" : $"{Lower} Kleinbuchstaben";
        if (Digits > 0) yield return Digits == 1 ? "1 Zahl" : $"{Digits} Zahlen";
        if (Special > 0) yield return Special == 1 ? "1 Sonderzeichen" : $"{Special} Sonderzeichen";
    }

    /// <summary>„Mindestens 12 Zeichen, darin 1 Großbuchstabe, 2 Zahlen“</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Text => $"Mindestens {MinLength} Zeichen" + (Parts().ToList() is { Count: > 0 } parts ? $", darin mindestens {string.Join(", ", parts)}" : "");

    public string? Check(string password)
    {
        if (password.Length < MinLength) return $"Das Passwort muss mindestens {MinLength} Zeichen lang sein.";
        bool Enough(int wanted, Func<char, bool> kind) => password.Count(kind) >= wanted;
        return Enough(Upper, char.IsUpper) && Enough(Lower, char.IsLower) && Enough(Digits, char.IsDigit) && Enough(Special, c => !char.IsLetterOrDigit(c)) ? null
            : $"Das Passwort erfüllt die Vorgaben nicht: {Text}.";
    }
}

/// <summary>Wann ein Konto nach falschen Kennwörtern gesperrt wird und was ein neues Kennwort können muss (Einstellungen, Anmeldung, ab 0.89.0).</summary>
public sealed partial class LoginRules
{
    private const string Key = "signin.rules";
    public const int MaxAttempts = 100;
    public static readonly int[] AttemptChoices = [3, 5, 10, 20];
    public static readonly int[] MinuteChoices = [5, 15, 30, 60, 240, 1440];

    /// <param name="Attempts">Falsche Kennwörter oder Codes, nach denen das Konto gesperrt wird; 0 = nie.</param>
    /// <param name="Minutes">Dauer der Sperre; 0 = bis ein Administrator sie aufhebt.</param>
    /// <param name="Alerts">Worüber Bastion eine Nachricht schickt: <see cref="AlertsOff"/>, <see cref="AlertsLocks"/> oder <see cref="AlertsAll"/>.</param>
    /// <param name="AlertMinutes">Zu Fehlversuchen höchstens eine Nachricht in so vielen Minuten.</param>
    /// <param name="Embed">Seiten, die Bastion in einem Rahmen zeigen dürfen, mit Leerzeichen getrennt.</param>
    /// <param name="Address">Öffentliche Adresse, an deren Namen neue Passkeys hängen; leer = die gerade benutzte.</param>
    public sealed record Values(int Attempts = 5, int Minutes = 15, PasswordDemand? Password = null, string Alerts = AlertsAll, int AlertMinutes = 15, string Embed = "", string Address = "")
    {
        [System.Text.Json.Serialization.JsonIgnore] public PasswordDemand Demand => Password ?? new();
        [System.Text.Json.Serialization.JsonIgnore] public string LockText => Attempts == 0 ? "Konten werden nicht gesperrt" : $"nach {Attempts} Fehlversuchen {(Minutes == 0 ? "bis zur Freigabe" : "für " + AccessRules.Span(Minutes))}";
        [System.Text.Json.Serialization.JsonIgnore] public bool Valid => Attempts is >= 0 and <= MaxAttempts && Minutes is >= 0 and <= AccessRules.MaxMinutes && Alerts is AlertsOff or AlertsLocks or AlertsAll && AlertMinutes is >= 1 and <= 1440;
        [System.Text.Json.Serialization.JsonIgnore] public string AlertText => Alerts switch { AlertsOff => "keine Meldungen", AlertsLocks => "Meldung nur bei einer Sperre", _ => $"Meldung bei Fehlversuchen (höchstens alle {AccessRules.Span(AlertMinutes)}) und bei jeder Sperre" };
    }

    public const string AlertsOff = "off", AlertsLocks = "locks", AlertsAll = "all";
    public static readonly int[] AlertChoices = [5, 15, 30, 60, 240, 1440];

    // ---- Einbetten ----
    [GeneratedRegex(@"^https?://(?:\*\.)?[a-z0-9](?:[a-z0-9.-]{0,251}[a-z0-9])?(?::\d{1,5})?$", RegexOptions.CultureInvariant)] private static partial Regex Origin();

    /// <returns>Einheitliche Liste oder der Grund, warum sie nicht geht.</returns>
    public static (string? Text, string? Error) CheckEmbed(string? list)
    {
        var parts = (list ?? "").Split([' ', ',', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(p => p.TrimEnd('/').ToLowerInvariant()).Distinct().ToList();
        if (parts.Find(p => !Origin().IsMatch(p)) is { } wrong) return (null, $"„{wrong}“ ist keine Adresse wie https://ha.example.de:8123.");
        return parts.Count > 20 ? (null, "Es gehen höchstens 20 Adressen.") : (string.Join(' ', parts), null);
    }

    /// <summary>Schutz vor Clickjacking: Fremde Seiten dürfen Bastion nicht unsichtbar einbetten. Seiten im Tunnel haben ihre eigenen Regeln.</summary>
    public void Frame(HttpContext http)
    {
        if (http.Request.Path.StartsWithSegments("/tunnel")) return;
        var others = _current.Embed;
        http.Response.Headers.ContentSecurityPolicy = others.Length == 0 ? "frame-ancestors 'self'" : "frame-ancestors 'self' " + others;
        // Ältere Browser kennen nur das, und eine Liste lässt sich damit nicht ausdrücken.
        if (others.Length == 0) http.Response.Headers.XFrameOptions = "SAMEORIGIN";
    }

    // ---- Passkeys ----
    /// <returns>Einheitliche Adresse („“ = keine) oder der Grund, warum sie nicht geht.</returns>
    public static (string? Text, string? Error) CheckAddress(string? address)
    {
        address = (address ?? "").Trim();
        if (address.Length == 0) return ("", null);
        if (!Uri.TryCreate(address.Contains("://", StringComparison.Ordinal) ? address : "https://" + address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.') || uri.UserInfo.Length > 0)
            return (null, "Passkeys brauchen eine Adresse mit https:// und einem Domainnamen, zum Beispiel https://rmm.example.de.");
        return ($"https://{uri.IdnHost.ToLowerInvariant()}{(uri.IsDefaultPort ? "" : ":" + uri.Port)}", null);
    }

    /// <summary>
    /// Domain, an die ein Passkey gebunden wird. Der Browser erlaubt nur die Domain der Seite selbst oder eine darüber. Wer Bastion unter einem ganz anderen Namen
    /// öffnet, bekommt deshalb weiter die von dort.
    /// </summary>
    public string PasskeyDomain(string host)
        => _current.Address.Length > 0 && new Uri(_current.Address).Host is var wanted && (host.Equals(wanted, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + wanted, StringComparison.OrdinalIgnoreCase)) ? wanted : host;

    private volatile Values _current = new();
    public Values Current { get => _current; internal set { _current = value; PasswordPolicy.Current = value.Demand; } }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { Current = json is null ? new() : JsonSerializer.Deserialize<Values>(json) is { Valid: true, Demand.Error: null } saved ? saved : new(); }
        catch (JsonException) { Current = new(); }
    }

    public async Task SaveAsync(BastionDbContext db, Values values, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(values);
        await db.SaveChangesAsync(ct);
        Current = values;
    }
}
