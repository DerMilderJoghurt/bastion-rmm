using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bastion.Server.Users;

/// <summary>Eine Zeile der Erlaubt- oder Sperrliste: IP-Adresse, Netz oder Hostname.</summary>
/// <param name="Text">Einheitliche Schreibweise, so wird sie gespeichert.</param>
/// <param name="Host">Gesetzt bei einem Hostnamen, dann ist <paramref name="Net"/> leer.</param>
public sealed partial record AccessEntry(string Text, IPNetwork? Net, string? Host)
{
    [GeneratedRegex(@"^(?=.{1,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,61}[a-z0-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex HostName();

    /// <returns>null, wenn es weder Adresse noch Netz noch Hostname ist.</returns>
    public static AccessEntry? Parse(string? text)
    {
        text = (text ?? "").Trim().ToLowerInvariant();
        var slash = text.IndexOf('/');
        if (IPAddress.TryParse(slash < 0 ? text : text[..slash], out var ip) && (ip.AddressFamily == AddressFamily.InterNetworkV6 || text.Count(c => c == '.') == 3))
        {
            var mapped = ip.IsIPv4MappedToIPv6;
            ip = Plain(ip);
            var max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            var bits = max;
            if (slash >= 0)
            {
                if (!int.TryParse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out bits)) return null;
                if (mapped) bits -= 96;
                if (bits < 0 || bits > max) return null;
            }
            var net = Mask(ip, bits);
            return new(bits == max ? net.BaseAddress.ToString() : net.ToString(), net, null);
        }
        var host = text.TrimEnd('.');
        return slash < 0 && HostName().IsMatch(host) ? new(host, null, host) : null;
    }

    /// <summary>Docker liefert IPv4 teils als „::ffff:a.b.c.d“, und an lokalen IPv6-Adressen hängt der Name der Schnittstelle.</summary>
    public static IPAddress Plain(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.ScopeId != 0 ? new IPAddress(ip.GetAddressBytes()) : ip;

    /// <summary>„192.168.1.7/24“ ist das Netz 192.168.1.0/24.</summary>
    private static IPNetwork Mask(IPAddress ip, int bits)
    {
        var bytes = ip.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++) bytes[i] &= (byte)(0xFF00 >> Math.Clamp(bits - i * 8, 0, 8));
        return new(new IPAddress(bytes), bits);
    }

    /// <summary>
    /// Was als ein Anschluss zählt: bei IPv4 die Adresse, bei IPv6 das Netz /64. Darin kann jeder Rechner seine Adresse beliebig oft wechseln.
    /// </summary>
    public static AccessEntry LineOf(IPAddress ip)
    {
        ip = Plain(ip);
        var net = Mask(ip, ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 64);
        return new(net.PrefixLength == 32 && ip.AddressFamily == AddressFamily.InterNetwork ? net.BaseAddress.ToString() : net.ToString(), net, null);
    }

    private static readonly IPNetwork[] Private =
        [.. new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "100.64.0.0/10", "127.0.0.0/8", "::1/128", "fc00::/7", "fe80::/10" }.Select(n => IPNetwork.Parse(n))];

    /// <summary>Lokales Netz oder VPN: solche Adressen gehören zu keinem Land.</summary>
    public static bool IsLocal(IPAddress ip) { ip = Plain(ip); return Private.Any(n => n.Contains(ip)); }
}

/// <summary>Von wo aus man die Weboberfläche öffnen darf und wann eine Adresse gesperrt wird (Einstellungen, Zugriff, ab 0.89.0). Nach dem Vorbild von MirrorSync.</summary>
public sealed record AccessRules
{
    public const string Off = "off", Allow = "allow", Block = "block";
    public const int MaxAttempts = 1000, MaxMinutes = 525_600, MaxLines = 500;
    public static readonly int[] AttemptChoices = [3, 5, 10, 15, 20, 50];
    public static readonly int[] MinuteChoices = [5, 15, 30, 60, 240, 1440, 10080, 43200];

    /// <summary>off, allow (nur diese Länder) oder block (diese Länder nicht).</summary>
    public string CountryMode { get; init; } = Off;
    /// <summary>Kürzel nach ISO 3166.</summary>
    public IReadOnlyList<string> Countries { get; init; } = [];
    /// <summary>Erlaubt-Liste, eine Zeile je Eintrag, Kommentar nach #.</summary>
    public string AllowList { get; init; } = "";
    /// <summary>Alles sperren, was nicht in der Erlaubt-Liste steht. Sonst ist sie nur eine Liste von Ausnahmen.</summary>
    public bool OnlyAllowed { get; init; }

    /// <summary>Fehlgeschlagene Anmeldungen, nach denen die Adresse gesperrt wird; 0 = nie.</summary>
    public int Attempts { get; init; } = 10;
    /// <summary>Gezählt werden Fehlversuche innerhalb von so vielen Minuten.</summary>
    public int Window { get; init; } = 60;
    /// <summary>Dauer der Sperre in Minuten; 0 = dauerhaft.</summary>
    public int Minutes { get; init; } = 60;
    /// <summary>Adressen aus dem lokalen Netz nie automatisch sperren.</summary>
    public bool SkipLocal { get; init; } = true;

    /// <summary>Zeilen der Erlaubt-Liste ohne Kommentare und Leerzeilen.</summary>
    public static IEnumerable<string> Lines(string? list) => (list ?? "").Split('\n').Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0);

    /// <returns>Bereinigte Regeln oder der Grund, warum sie nicht gehen.</returns>
    public (AccessRules? Rules, string? Error) Checked()
    {
        if (CountryMode is not (Off or Allow or Block)) return (null, "Diese Länderregel gibt es nicht.");
        var countries = Countries.Select(c => c.Trim().ToUpperInvariant()).Where(c => Geo.GeoCountries.Known(c)).Distinct().Order(StringComparer.Ordinal).ToList();
        if (CountryMode != Off && countries.Count == 0) return (null, "Wähle mindestens ein Land aus oder schalte die Länderregel aus.");
        var list = Customers.Validation.Clean(AllowList, 40_000).Replace("\r", "");
        var lines = Lines(list).ToList();
        if (lines.Count > MaxLines) return (null, $"Die Erlaubt-Liste fasst höchstens {MaxLines} Einträge.");
        if (lines.FirstOrDefault(l => AccessEntry.Parse(l) is null) is { } wrong) return (null, $"„{wrong}“ in der Erlaubt-Liste ist weder IP-Adresse noch Netz noch Hostname.");
        if (OnlyAllowed && lines.Count == 0) return (null, "Die Erlaubt-Liste ist leer. So käme niemand mehr an Bastion heran.");
        if (Attempts is < 0 or > MaxAttempts || Window is < 1 or > MaxMinutes || Minutes is < 0 or > MaxMinutes) return (null, "Bitte die Zahlen bei der automatischen Sperre prüfen.");
        return (this with { Countries = countries, AllowList = list }, null);
    }

    public string Json() => JsonSerializer.Serialize(this);

    /// <summary>Für den Activity Feed.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => string.Join(", ",
        CountryMode switch { Allow => "nur aus " + string.Join(" ", Countries), Block => "nicht aus " + string.Join(" ", Countries), _ => "alle Länder" },
        (OnlyAllowed ? "nur Adressen der Erlaubt-Liste, Einträge: " : "Ausnahmen: ") + Lines(AllowList).Count(),
        Attempts == 0 ? "keine automatische Sperre" : $"Sperre nach {Attempts} Fehlversuchen in {Span(Window)}, {(Minutes == 0 ? "dauerhaft" : "für " + Span(Minutes))}{(SkipLocal ? "" : ", auch im lokalen Netz")}");

    /// <summary>„15 Minuten“, „1 Stunde“, „30 Tage“.</summary>
    public static string Span(int minutes) => minutes switch
    {
        1 => "1 Minute", 60 => "1 Stunde", 1440 => "1 Tag",
        _ when minutes % 1440 == 0 => $"{minutes / 1440} Tage", _ when minutes % 60 == 0 => $"{minutes / 60} Stunden", _ => $"{minutes} Minuten",
    };
}
