using System.Net;
using System.Globalization;

namespace Bastion.Server.Assignments;

/// <summary>
/// Was über ein Gerät zu einem der Felder in <see cref="MoreConditions"/> bekannt ist (ab 0.111.0). Fehlt der Eintrag ganz, ist es unbekannt: Dann trifft die Bedingung nie zu, auch nicht verneint.
/// Ein Eintrag ohne Angaben (<see cref="None"/>) heißt: nachgesehen, gibt es dort nicht.
/// </summary>
public sealed record Fact(IReadOnlyList<string>? Texts = null, double? Number = null, bool? Yes = null, IReadOnlyList<KeyValuePair<string, double?>>? Pairs = null)
{
    public static readonly Fact None = new();
    public static Fact Text(string? value) => string.IsNullOrWhiteSpace(value) ? None : new([value.Trim()]);
    public static Fact List(IEnumerable<string?> values) => new([.. values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)]);
    public static Fact Of(double value) => new(Number: value);
    public static Fact Of(bool value) => new(Yes: value);
}

/// <summary>Weitere Bedingungen aus Inventar, Checks und Jobs. Sie kennen drei Ergebnisse: ja, nein und unbekannt.</summary>
public static class MoreConditions
{
    public const string File = "file", Registry = "registry", Script = "script", Random = "random";
    /// <summary>So lange muss ein neuer Wert ohne Angabe bestehen, bevor er zählt.</summary>
    public const int DefaultWait = 60, MaxWait = 7 * 24 * 60;
    /// <summary>So oft läuft das Skript einer Bedingung ohne Angabe.</summary>
    public const int DefaultHours = 24, MaxHours = 24 * 30;

    public static bool Has(string? key) => AssignmentFilter.Find(key)?.Lazy == true;
    /// <summary>Ob sich das Feld im Betrieb schnell ändert und deshalb eine Wartezeit hat.</summary>
    public static bool Settles(string? key) => AssignmentFilter.Find(key)?.Settles == true;

    /// <summary>Unter diesem Schlüssel steht die Angabe in <see cref="DeviceFacts.More"/>. Datei, Registrierung und Skript hängen am Wert der Bedingung.</summary>
    public static string KeyOf(FilterNode node) => node.Field switch
    {
        // Unter Linux und Mac zählt die Groß- und Kleinschreibung.
        File or Registry => $"{node.Field}|{((node.Value ?? "").Trim() is var path && path.StartsWith('/') ? path : path.ToLowerInvariant())}",
        Script => $"{Script}|{(Guid.TryParse(node.Value, out var id) ? id : Guid.Empty)}",
        _ => node.Field ?? "",
    };

    /// <summary>Kennung einer Bedingung mit Wartezeit. Ändert sich an ihr etwas, beginnt sie von vorn.</summary>
    public static string HoldOf(FilterNode node)
        => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\u001f', node.Field, node.Cmp, node.Value, node.Version))))[..32];

    /// <summary>Fest je Gerät, aus seiner Kennung gerechnet: 0 bis unter 100.</summary>
    public static double Share(Guid device) => (BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(device.ToByteArray())) % 10000) / 100d;

    /// <returns>null = unbekannt.</returns>
    public static bool? Eval(FilterNode node, FieldKind kind, Fact? fact)
    {
        if (fact is null) return null;
        var (cmp, value) = (node.Cmp ?? "eq", (node.Value ?? "").Trim());
        switch (kind)
        {
            case FieldKind.Text or FieldKind.Enum:
                return fact.Texts is not { Count: > 0 } text ? cmp == "empty" : AssignmentEvaluator.Text(text[0], cmp, value);
            case FieldKind.List:
                return fact.Texts is not { } items ? cmp == "empty" : AssignmentEvaluator.List(items, cmp, value);
            case FieldKind.Bool:
                return fact.Yes is { } yes && yes == !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
            case FieldKind.Number:
                if (cmp is "empty" or "notempty") return fact.Number is null == (cmp == "empty");
                return fact.Number is { } number && CustomFields.CustomFieldRules.TryNumber(value, out var wanted) && Compare(((decimal)Math.Round(number, 2)).CompareTo(wanted), cmp);
            case FieldKind.Build:
                return value.Length > 0 && fact.Texts is { Count: > 0 } build && Compare(Builds(build[0], value), cmp);
            case FieldKind.Level:
                return fact.Number is { } level && short.TryParse(value, out var least) && (cmp == "lt" ? level < least : level >= least);
            case FieldKind.Percent:
                return fact.Number is { } share && CustomFields.CustomFieldRules.TryNumber(value, out var part) && (decimal)share < part == (cmp != "neq");
            case FieldKind.Ip:
                return fact.Texts is { Count: > 0 } addresses && addresses.Any(a => AssignmentFilter.SplitValues(value).Any(r => Inside(a, r))) == (cmp == "in");
            case FieldKind.Port:
                return fact.Texts is { } ports && ports.Any(p => AssignmentFilter.SplitValues(value).Contains(p)) == (cmp == "in");
            case FieldKind.Path:
                return fact.Yes is { } there && there == (cmp == "exists");
            case FieldKind.Registry:
                if (cmp is "exists" or "notexists") return fact.Yes is { } found && found == (cmp == "exists");
                return fact.Texts is { Count: > 0 } actual && (cmp is "ge" or "lt" ? Compare(AssignmentEvaluator.CompareVersions(actual[0], node.Version ?? ""), cmp) : AssignmentEvaluator.Text(actual[0], cmp, node.Version ?? ""));
            case FieldKind.Used:
                if (value.Length == 0 || fact.Pairs is not { } pairs || !int.TryParse(node.Version, out var days)) return false;
                var hits = pairs.Where(p => p.Key.Contains(value, StringComparison.OrdinalIgnoreCase)).ToList();
                // Wann ein Programm zuletzt lief, weiß Windows nicht von jedem.
                if (hits.Count > 0 && hits.All(h => h.Value is null)) return null;
                return cmp == "used" ? hits.Any(h => h.Value < days) : hits.Count > 0 && hits.Where(h => h.Value is not null).All(h => h.Value >= days);
            case FieldKind.Script:
                return fact.Yes is { } ok && ok == (cmp != "neq");
            default:
                return false;
        }
    }

    private static bool Compare(int c, string cmp) => cmp switch { "eq" => c == 0, "neq" => c != 0, "gt" => c > 0, "ge" => c >= 0, "lt" => c < 0, "le" => c <= 0, _ => false };

    /// <summary>„26100“ ist gleich „26100.4061“: Verglichen wird nur so genau, wie jemand es eingetragen hat.</summary>
    private static int Builds(string actual, string wanted)
    {
        var parts = wanted.Split('.').Length;
        return AssignmentEvaluator.CompareVersions(string.Join('.', actual.Split('.').Take(parts)), wanted);
    }

    /// <summary>Eine Adresse, ein Netz (192.168.10.0/24), ein Bereich (192.168.10.20-192.168.10.90) oder ein Anfang (192.168.10.*).</summary>
    public static bool Inside(string address, string range)
    {
        if (!IPAddress.TryParse(address.Split('/')[0], out var ip)) return false;
        range = range.Trim();
        if (range.EndsWith('*')) return address.StartsWith(range[..^1], StringComparison.OrdinalIgnoreCase);
        if (range.Contains('/'))
        {
            var at = range.IndexOf('/');
            if (!IPAddress.TryParse(range[..at], out var net) || !int.TryParse(range[(at + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var bits) || net.AddressFamily != ip.AddressFamily) return false;
            var (a, b) = (net.GetAddressBytes(), ip.GetAddressBytes());
            if (bits > a.Length * 8) return false;
            for (var i = 0; i < bits; i++) if (((a[i / 8] ^ b[i / 8]) >> (7 - i % 8) & 1) != 0) return false;
            return true;
        }
        var ends = range.Split('-', StringSplitOptions.TrimEntries);
        if (ends.Length == 2 && IPAddress.TryParse(ends[0], out var from))
        {
            // „192.168.10.20-90“ meint nur den letzten Teil.
            if (!ends[1].Contains('.') && !ends[1].Contains(':') && ends[0].LastIndexOf('.') is > 0 and var dot) ends[1] = $"{ends[0][..(dot + 1)]}{ends[1]}";
            return IPAddress.TryParse(ends[1], out var to) && from.AddressFamily == ip.AddressFamily && to.AddressFamily == ip.AddressFamily && Order(from, ip) <= 0 && Order(ip, to) <= 0;
        }
        return IPAddress.TryParse(range, out var one) && one.Equals(ip);
    }
    private static int Order(IPAddress a, IPAddress b) => a.GetAddressBytes().AsSpan().SequenceCompareTo(b.GetAddressBytes());

    /// <summary>Ob sich mit einem Bereich etwas anfangen lässt.</summary>
    public static bool ValidRange(string range)
    {
        range = range.Trim();
        if (range.EndsWith('*')) return range.Length > 1 && range[..^1].All(c => char.IsAsciiHexDigit(c) || c is '.' or ':');
        var first = range.Split('/', '-')[0].Trim();
        return IPAddress.TryParse(first, out _) && Inside(first, range);
    }

    /// <summary>Prüft eine Bedingung vor dem Speichern und bringt sie in Form.</summary>
    /// <exception cref="ArgumentException">Meldung für die Oberfläche.</exception>
    public static void Check(FilterNode node, FilterField field, bool holds)
    {
        var value = node.Value ?? "";
        switch (field.Kind)
        {
            case FieldKind.Ip when AssignmentFilter.SplitValues(value).FirstOrDefault(v => !ValidRange(v)) is { } wrong:
                throw new ArgumentException($"„{wrong}“ ist keine Adresse und kein Netz. Erlaubt sind zum Beispiel 192.168.10.5, 192.168.10.0/24 oder 192.168.10.20-192.168.10.90.");
            case FieldKind.Port when AssignmentFilter.SplitValues(value).FirstOrDefault(v => !ushort.TryParse(v, out var port) || port == 0) is { } wrong:
                throw new ArgumentException($"„{wrong}“ ist kein Port. Erlaubt sind Zahlen von 1 bis 65535.");
            case FieldKind.Path when value.Length > 0 && !IsPath(value):
                throw new ArgumentException($"„{value}“ ist kein vollständiger Pfad. Trag ihn vom Laufwerk oder vom Anfang an ein, ohne * und ?.");
            case FieldKind.Registry when value.Length > 0 && !IsKey(value):
                throw new ArgumentException($"„{value}“ ist kein Pfad in der Registrierung. Er beginnt mit HKLM oder HKEY_LOCAL_MACHINE, der Name eines Werts steht nach einem doppelten \\\\.");
            case FieldKind.Used when !int.TryParse(node.Version, out var days) || days is < 1 or > 3650:
                throw new ArgumentException($"Bei „{field.Label}“ fehlt die Zahl der Tage.");
            case FieldKind.Percent when CustomFields.CustomFieldRules.TryNumber(value, out var part) && part is < 0 or > 100:
                throw new ArgumentException("Die zufällige Auswahl geht von 0 bis 100 Prozent.");
        }
        if (field.Kind == FieldKind.Script) node.Version = Math.Clamp(int.TryParse(node.Version, out var hours) ? hours : DefaultHours, 1, MaxHours).ToString(CultureInfo.InvariantCulture);
        node.Wait = holds && field.Settles ? Math.Clamp(node.Wait ?? DefaultWait, 0, MaxWait) : null;
    }

    private static bool IsPath(string path) => path.IndexOfAny(['*', '?', '<', '>', '|', '"']) < 0 && !path.Split('/', '\\').Contains("..")
        && (path.StartsWith('/') || path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' || path.StartsWith('%') && path.IndexOf('%', 1) > 1);
    private static bool IsKey(string path) => path.Split('\\')[0].ToUpperInvariant() is "HKLM" or "HKEY_LOCAL_MACHINE" or "HKCR" or "HKEY_CLASSES_ROOT" or "HKU" or "HKEY_USERS";
}
