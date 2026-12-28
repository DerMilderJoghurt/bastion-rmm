using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Prüft Aufträge an einen Dienst aus <see cref="ServerServices"/>. Der Server prüft vor dem Senden, der Agent noch einmal vor dem Ausführen:
/// Unbekannte Angaben fallen weg, und nichts davon gelangt in den Text eines Skripts.
/// </summary>
public static class ServiceRules
{
    public const int MaxLines = 4000, MaxId = 600;

    /// <returns>Fehler in einfachen Worten, null = in Ordnung.</returns>
    public static string? Check(ServiceOp op, IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> values, out Dictionary<string, string> clean)
    {
        clean = [];
        if (op.Table.Length > 0 && !op.Create)
        {
            if (ids.Count == 0) return "Es ist nichts ausgewählt.";
            if (ids.Count > (op.Many ? ServerServices.MaxIds : 1)) return op.Many ? $"Höchstens {ServerServices.MaxIds} Einträge auf einmal." : "Das geht nur für einen Eintrag auf einmal.";
            if (ids.Any(i => i.Length is 0 or > MaxId || i.Any(char.IsControl))) return "Ein Eintrag ist ungültig.";
        }
        foreach (var f in op.Fields)
        {
            if (!Shown(f, op.Fields, values)) continue;
            var value = CleanText.Of(values.GetValueOrDefault(f.Key)) ?? "";
            if (f.Type != "secret") value = value.Trim();
            if (f.Type == "bool") value = value is "1" or "true" or "True" ? "1" : "0";
            if (value.Length == 0)
            {
                if (f.Required) return $"„{f.Title}“ fehlt.";
                clean[f.Key] = "";
                continue;
            }
            if (Wrong(f, ref value) is { } error) return $"„{f.Title}“: {error}";
            clean[f.Key] = value;
        }
        return null;
    }

    public static bool Shown(ServiceField field, IReadOnlyList<ServiceField> all, IReadOnlyDictionary<string, string> values)
    {
        if (field.When.Length == 0) return true;
        var at = field.When.IndexOf('=');
        var (key, wanted) = (field.When[..at], field.When[(at + 1)..].Split('|'));
        var value = values.GetValueOrDefault(key) ?? all.FirstOrDefault(f => f.Key == key)?.Default ?? "";
        return wanted.Contains(value.Length == 0 && all.FirstOrDefault(f => f.Key == key)?.Type == "bool" ? "0" : value);
    }

    /// <summary>Passt eine Zeile, bei Aktionen ohne Tabelle die Angaben zum Dienst, zur Bedingung einer Aktion (<see cref="ServiceOp.When"/>)?</summary>
    public static bool Fits(string when, IReadOnlyDictionary<string, object?> row)
    {
        foreach (var part in when.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var not = part.Contains("!=", StringComparison.Ordinal);
            var at = part.IndexOf(not ? "!=" : "=", StringComparison.Ordinal);
            var value = row.GetValueOrDefault(part[..at]) switch { true => "1", false => "0", var other => Convert.ToString(other, CultureInfo.InvariantCulture) ?? "" };
            if (part[(at + (not ? 2 : 1))..].Split('|').Contains(value) == not) return false;
        }
        return true;
    }

    private static string? Wrong(ServiceField f, ref string value)
    {
        if (value.Length > (f.Type is "lines" ? Math.Max(MaxLines, f.Max) : f.Type is "int" ? 12 : f.Type is "id" ? MaxId : Math.Max(f.Max, 1))) return "Das ist zu lang.";
        if (value.Any(c => char.IsControl(c) && !(f.Type == "lines" && c is '\n' or '\r'))) return "Das enthält ungültige Zeichen.";
        switch (f.Type)
        {
            case "int": return !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? "Das ist keine Zahl." : n < f.Min || n > f.Max ? $"Erlaubt ist {f.Min} bis {f.Max}." : null;
            case "choice": var picked = value; return f.Choices?.Any(c => c.Key == picked) == true ? null : "Diese Auswahl gibt es nicht.";
            case "ip": return Ip(value) ? null : "Das ist keine IPv4-Adresse, zum Beispiel 192.0.2.10.";
            case "ips":
                var all = value.Split([',', ';', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
                if (!all.All(Ip)) return "Bitte nur IPv4-Adressen, durch Komma getrennt.";
                value = string.Join(',', all.Distinct());
                return null;
            case "mac":
                var hex = new string([.. value.Where(char.IsAsciiHexDigit)]);
                if (hex.Length != 12 || value.Any(c => !char.IsAsciiHexDigit(c) && c is not (':' or '-' or '.' or ' '))) return "Das ist keine MAC-Adresse, zum Beispiel 02:00:5E:10:00:01.";
                value = string.Join('-', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2))).ToUpperInvariant();
                return null;
            case "host": return value.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ':') ? null : "Bitte einen Namen oder eine Adresse ohne Leerzeichen.";
            case "path": return value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '\\' && !value[3..].Any(c => c is '<' or '>' or '"' or '|' or '?' or '*' or ':') && !value.Split('\\').Contains("..") ? null : "Bitte den ganzen Pfad, zum Beispiel D:\\Daten.";
            case "file": return File(value) ? null : "Bitte den ganzen Pfad, zum Beispiel D:\\Sicherung oder /var/backups.";
            case "unc": return value.StartsWith(@"\\", StringComparison.Ordinal) && value.Trim('\\').Split('\\') is { Length: >= 2 } parts && parts.All(p => p.Length > 0 && p != "..") && !value.Any(c => c is '<' or '>' or '"' or '|' or '?' or '*' or ':') ? null : @"Bitte einen Netzwerkpfad, zum Beispiel \\server\daten.";
            case "account": return value.Any(c => c is '"' or '/' or '[' or ']' or ':' or ';' or '|' or '=' or '+' or '*' or '?' or '<' or '>') ? "Dieser Name ist ungültig." : null;
            case "time": return TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : "Bitte eine Uhrzeit, zum Beispiel 02:00.";
            default: return null;
        }
    }

    /// <summary>Ganzer Pfad unter Windows, im Netzwerk oder unter Linux, ohne Sprung nach oben und ohne Platzhalter.</summary>
    private static bool File(string value)
        => !value.Any(c => c is '<' or '>' or '"' or '\'' or '|' or '?' or '*' or '`' or '$' or ';') && !value.Split('\\', '/').Contains("..")
        && (value is ['/', not '/', ..] || value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '\\' && !value[3..].Contains(':') || value.StartsWith(@"\\", StringComparison.Ordinal) && value.Trim('\\').Split('\\') is { Length: >= 2 } parts && parts.All(p => p.Length > 0));

    public static bool Ip(string text) => text.Count(c => c == '.') == 3 && IPAddress.TryParse(text, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    /// <summary>Liest „ids“ und „values“ eines Auftrags. Zahlen und Ja/Nein aus der API werden zu Text.</summary>
    public static bool TryRead(string? ids, string? values, out List<string> rows, out Dictionary<string, string> fields)
    {
        (rows, fields) = ([], []);
        try
        {
            if (!string.IsNullOrWhiteSpace(ids))
            {
                using var doc = JsonDocument.Parse(ids);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
                rows = [.. doc.RootElement.EnumerateArray().Select(Text).Distinct()];
            }
            if (!string.IsNullOrWhiteSpace(values))
            {
                using var doc = JsonDocument.Parse(values);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                foreach (var p in doc.RootElement.EnumerateObject()) fields[p.Name] = Text(p.Value);
            }
            return true;
        }
        catch (JsonException) { return false; }
        static string Text(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => e.GetString() ?? "", JsonValueKind.True => "1", JsonValueKind.False => "0", JsonValueKind.Null => "",
            JsonValueKind.Array => string.Join(',', e.EnumerateArray().Select(x => x.ToString())), _ => e.GetRawText(),
        };
    }
}
