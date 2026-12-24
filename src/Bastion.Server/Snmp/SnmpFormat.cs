using System.Globalization;
using System.Text;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Snmp;

/// <summary>SNMP-Werte und Typen so, wie sie in Bastion stehen.</summary>
public static class SnmpFormat
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    private const string DateHint = "2d-1d-1d,1d:1d:1d.1d,1a1d:1d";

    /// <param name="node">Name, zu dem der Wert gehört, mit Typ, Aufzählung und Einheit. null = unbekannt.</param>
    public static string Value(SnmpValueDto v, MibNode? node, MibIndex index)
    {
        var type = node?.Type;
        switch (v.Type)
        {
            case SnmpTypes.Integer or SnmpTypes.Gauge or SnmpTypes.Counter or SnmpTypes.Counter64:
                if (long.TryParse(v.Value, CultureInfo.InvariantCulture, out var n) && type?.Names?.GetValueOrDefault(n) is { } name) return $"{name} ({v.Value})";
                return WithUnits(type?.Hint is { } hint ? Number(v.Value, hint) : v.Type == SnmpTypes.Integer ? v.Value : Grouped(v.Value), node?.Units);
            case SnmpTypes.Ticks: return long.TryParse(v.Value, CultureInfo.InvariantCulture, out var ticks) ? ticks < 6000 ? $"{(ticks / 100.0).ToString("0.##", De)} Sekunden" : NetworkDeviceFormat.Duration(ticks / 100) : v.Value;
            case SnmpTypes.Oid:
                var (target, rest) = index.Find(v.Value);
                // „enterprises.32473.1“ sagt weniger als die ganze Nummer.
                return target is not null && rest.Count(c => c == '.') <= 1 ? $"{target.Name}{rest} ({v.Value})" : v.Value;
            case SnmpTypes.Text when type?.Hint is { } display && display.Contains('x') && v.Value.All(char.IsAscii): return Octets(Encoding.ASCII.GetBytes(v.Value), display) ?? v.Value;
            case SnmpTypes.Text: return WithUnits(v.Value, v.Value.Length > 0 && v.Value.All(c => char.IsAsciiDigit(c) || c is '.' or '-') ? node?.Units : null);
            case SnmpTypes.Hex:
                if (v.Value.EndsWith('…') || v.Value.Length % 2 != 0) return Spaced(v.Value);
                var raw = Convert.FromHexString(v.Value);
                if (type is { Base: "BITS", Names: { } bits }) return raw.SelectMany((b, i) => Enumerable.Range(0, 8).Where(bit => (b & 0x80 >> bit) != 0).Select(bit => (long)(i * 8 + bit))).Select(b => bits.GetValueOrDefault(b) ?? $"Bit {b}").ToList() is { Count: > 0 } set ? string.Join(", ", set) : "Keine";
                return (type?.Hint is { } format ? Octets(raw, format) : null) ?? Spaced(v.Value);
            default: return v.Value;
        }
    }

    private static string WithUnits(string text, string? units) => string.IsNullOrEmpty(units) ? text : $"{text} {units}";
    private static string Grouped(string number) => ulong.TryParse(number, CultureInfo.InvariantCulture, out var n) ? n.ToString("N0", De) : number;
    private static string Spaced(string hex) => string.Join(' ', hex.Chunk(2).Select(c => new string(c)));

    /// <summary>DISPLAY-HINT einer Zahl: „d-1“ setzt ein Komma, „x“ schreibt sie sedezimal.</summary>
    private static string Number(string value, string hint)
    {
        if (!long.TryParse(value, CultureInfo.InvariantCulture, out var n)) return value;
        if (hint.StartsWith("d-", StringComparison.Ordinal) && int.TryParse(hint[2..], CultureInfo.InvariantCulture, out var digits) && digits is > 0 and < 10) return (n / Math.Pow(10, digits)).ToString("F" + digits, De);
        return hint == "x" ? "0x" + n.ToString("X", CultureInfo.InvariantCulture) : value;
    }

    /// <summary>DISPLAY-HINT von Bytes nach RFC 2579, zum Beispiel „1x:“ für MAC-Adressen. null = der Hinweis ist unbrauchbar.</summary>
    internal static string? Octets(byte[] raw, string hint)
    {
        if (hint == DateHint && Date(raw) is { } date) return date;
        var (text, at, spec) = (new StringBuilder(), 0, 0);
        while (at < raw.Length)
        {
            // Sind die Angaben zu Ende, gilt die letzte weiter.
            var i = spec;
            var repeat = i < hint.Length && hint[i] == '*';
            if (repeat) i++;
            var digits = i;
            while (i < hint.Length && char.IsAsciiDigit(hint[i])) i++;
            if (i == digits || i >= hint.Length || !int.TryParse(hint.AsSpan(digits, i - digits), CultureInfo.InvariantCulture, out var length)) return null;
            var format = hint[i++];
            char? separator = i < hint.Length && !char.IsAsciiDigit(hint[i]) && hint[i] != '*' ? hint[i++] : null;
            char? terminator = repeat && separator is not null && i < hint.Length && !char.IsAsciiDigit(hint[i]) && hint[i] != '*' ? hint[i++] : null;
            var times = repeat ? raw[at++] : 1;
            for (var r = 0; r < times && at < raw.Length; r++)
            {
                if (length == 0) return null;
                var part = raw.AsSpan(at, Math.Min(length, raw.Length - at));
                at += part.Length;
                ulong number = 0;
                foreach (var b in part) number = number << 8 | b;
                switch (format)
                {
                    case 'x': text.Append(Convert.ToHexString(part)); break;
                    case 'd': text.Append(number); break;
                    case 'o': text.Append(Convert.ToString((long)number, 8)); break;
                    case 'a' or 't': text.Append(Encoding.UTF8.GetString(part)); break;
                    default: return null;
                }
                if (at < raw.Length && separator is { } s && !(r == times - 1 && terminator is not null)) text.Append(s);
            }
            if (at < raw.Length && terminator is { } t) text.Append(t);
            if (i < hint.Length) spec = i;
        }
        return text.ToString();
    }

    /// <summary>DateAndTime: Jahr mit zwei Bytes, dann Monat bis Zehntelsekunde, danach oft die Zeitzone.</summary>
    private static string? Date(byte[] raw)
    {
        if (raw.Length is not (8 or 11)) return null;
        try { return new DateTime(raw[0] << 8 | raw[1], raw[2], raw[3], raw[4], raw[5], Math.Min((int)raw[6], 59)).ToString("dd.MM.yyyy HH:mm:ss", De) + (raw.Length == 11 ? $" (UTC{(char)raw[8]}{raw[9]}{(raw[10] == 0 ? "" : $":{raw[10]:00}")})" : ""); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>„Zahl 1 bis 64, Schlüssel“, „ok (1), warning (2)“, „Text, nur lesen“.</summary>
    /// <param name="key">Teil des Schlüssels seiner Tabelle.</param>
    public static string Type(MibNode node, bool key = false)
    {
        switch (node.Kind)
        {
            case MibKind.Group: return "Gruppe";
            case MibKind.Table: return "Tabelle";
            case MibKind.Row: return node.Index.Count == 0 ? "Zeile" : $"Zeile, Schlüssel {string.Join(", ", node.Index.Select(i => i.Replace("IMPLIED ", "")))}";
            case MibKind.Notification: return "Meldung";
        }
        var type = node.Type;
        if (type?.Names is { Count: > 0 } names) return string.Join(", ", names.OrderBy(n => n.Key).Take(12).Select(n => $"{n.Value} ({n.Key})")) + (names.Count > 12 ? ", …" : "");
        var word = type?.Base switch
        {
            "INTEGER" => "Zahl", "Gauge32" => "Messwert", "Counter32" => "Zähler", "Counter64" => "Zähler (64 Bit)", "TimeTicks" => "Dauer", "OCTET STRING" => type.Hint?.Contains('x') == true ? "Bytes" : "Text",
            "OBJECT IDENTIFIER" => "Verweis", "IpAddress" => "IP-Adresse", "BITS" => "Bitfeld", null or "" => "Wert", _ => type.Base,
        };
        if (type?.Range is { } range && type.Base is "INTEGER" or "Gauge32" && type.Range is not null) word += " " + type.Range;
        if (node.Units is { } units) word += " in " + units;
        return word + (key ? ", Schlüssel" : node.Access switch { "read-write" or "read-create" or "write-only" => ", änderbar", "read-only" => ", nur lesen", "accessible-for-notify" => ", nur in Meldungen", "not-accessible" => ", nicht lesbar", _ => "" });
    }
}
