using System.Text.RegularExpressions;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Liest eine Liste aus dem Menü von RouterOS (ab 0.83.0), über REST oder als Befehl in der Konsole. Beides liefert dieselben Namen und Werte.</summary>
/// <param name="Path">Menü mit Leerzeichen, etwa „ip firewall filter“.</param>
/// <param name="Props">Nur diese Werte. Kennwörter und Schlüssel fragt Bastion nie ab.</param>
/// <param name="Single">Das Menü hat genau einen Eintrag.</param>
public sealed record RosQuery(string Path, IReadOnlyList<string> Props, bool Single = false, int Max = 1000)
{
    public string Slashed => Path.Replace(' ', '/');
}

/// <summary>
/// Befehle, die etwas ändern oder auslösen, so wie man sie in der Konsole schreibt. Sie laufen am Router als Ganzes, auch wenn die Verbindung dabei abreißt.
/// Über REST gehen sie als Skript an denselben Interpreter, darum verhalten sich beide Wege gleich.
/// </summary>
/// <param name="MayDrop">Die Verbindung darf dabei abreißen, etwa bei einem Neustart.</param>
/// <param name="Lines">Es sind eigene Befehle, dann gehört die Zeile zum Fehler.</param>
public sealed record RosCommand(string Script, int Seconds = 30, bool MayDrop = false, bool Lines = false)
{
    /// <param name="args">„.id“ nennt den Eintrag. Ein Name mit ! davor setzt einen Wert zurück.</param>
    public static string Line(string path, string verb, IEnumerable<KeyValuePair<string, string>> args)
    {
        var list = args.ToList();
        var id = list.FirstOrDefault(a => a.Key == ".id").Value;
        return $"/{path} {verb}{(id is null ? "" : " " + id)}" + string.Concat(list.Where(a => a.Key != ".id").Select(a => a.Key[0] == '!' ? " " + a.Key : $" {a.Key}={(a.Key == "destination" ? a.Value : Ros.Quote(a.Value))}"));
    }

    public static RosCommand For(string path, string verb, params (string Key, string Value)[] args) => new(Line(path, verb, args.Select(a => KeyValuePair.Create(a.Key, a.Value))));
}

/// <summary>Übersetzt Abfragen und Befehle in die Sprache von REST und Konsole und liest die Antworten.</summary>
public static class Ros
{
    /// <summary>Kommt in Namen und Kommentaren nicht vor.</summary>
    internal const string Row = "~#~", Column = "~|~", Done = "~ok~";

    // ---- Konsole ----
    /// <summary>
    /// Text in Anführungszeichen. RouterOS ersetzt darin $Namen und $[Befehle], beides darf aus einer Eingabe nie wirksam werden.
    /// Steuerzeichen und alles außerhalb von ASCII schreibt die Konsole als \ und zwei Hexziffern je Byte, sonst gehen Umlaute verloren.
    /// </summary>
    public static string Quote(string text)
    {
        var all = new StringBuilder("\"", text.Length + 8);
        foreach (var b in Encoding.UTF8.GetBytes(text))
            all.Append((char)b switch { '"' => "\\\"", '\\' => "\\\\", '$' => "\\$", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", '?' or < ' ' or >= (char)127 => $"\\{b:X2}", var c => c.ToString() });
        return all.Append('"').ToString();
    }

    public static string Cli(RosQuery q)
    {
        var values = string.Concat(q.Props.Select(p => $" . \"{Column}\" . [:tostr ($r->\"{p}\")]"));
        return q.Single
            ? $":local r [/{q.Path} get]; :put (\"{Row}\"{values})"
            : $":local n 0; :foreach i in=[/{q.Path} find] do={{:if ($n<{q.Max}) do={{:local r [/{q.Path} get $i]; :put (\"{Row}\" . [:tostr $i]{values})}}; :set n ($n+1)}}";
    }

    public static string Cli(RosCommand c) => $"{c.Script}; :put \"{Done}\"";

    /// <summary>Ausgabe von <see cref="Cli(RosQuery)"/>. null = das Menü gibt es hier nicht oder die Abfrage ging nicht.</summary>
    public static List<Dictionary<string, string>>? Parse(RosQuery q, SshStepResult? result)
    {
        if (result is null || result.Error is not null) return null;
        var text = result.Output.Replace("\r", "");
        if (!text.Contains(Row, StringComparison.Ordinal)) return Problem(text) is null && !q.Single ? [] : null;
        var rows = new List<Dictionary<string, string>>();
        foreach (var part in text.Split(Row).Skip(1))
        {
            var values = part.TrimEnd('\n').Split(Column);
            // Abgeschnitten: Die letzte Zeile ist unvollständig.
            if (values.Length != q.Props.Count + 1) continue;
            var row = new Dictionary<string, string>();
            if (!q.Single) row[".id"] = values[0].Trim();
            for (var i = 0; i < q.Props.Count; i++) if (values[i + 1].Length > 0) row[q.Props[i]] = Listed(q.Props[i], values[i + 1]);
            rows.Add(row);
        }
        return rows;
    }

    // Eine Liste („servers“) gibt die Konsole mit ; aus, REST und das Setzen kennen nur das Komma.
    private static string Listed(string key, string value) => value.Contains(';') && key is not ("comment" or "on-event" or "source" or "message" or "log-prefix" or "name" or "contact" or "location" or "regexp") ? value.Replace(';', ',') : value;

    /// <summary>Was die Konsole statt einer Antwort meldet, etwa „bad command name wifi“.</summary>
    public static string? Problem(string output)
    {
        var line = Last(output);
        return line is not null && new[] { "bad command name", "no such command", "expected ", "syntax error", "not enough permissions", "failure:" }.Any(e => line.Contains(e, StringComparison.OrdinalIgnoreCase)) ? line : null;
    }

    private static string? Last(string output) => output.Replace("\r", "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);

    /// <summary>Ist der Befehl bis zum Ende gelaufen? Sonst steht in der letzten Zeile, warum nicht.</summary>
    /// <returns>Ausgabe ohne die Marke am Ende und Fehlertext oder null.</returns>
    public static (string Output, string? Problem) Ended(RosCommand c, string output)
    {
        var text = output.Replace("\r", "").TrimEnd();
        if (text.EndsWith(Done, StringComparison.Ordinal)) return (text[..^Done.Length].TrimEnd(), null);
        // Verweigert der Router einen Neustart, sagt er über SSH nur „interrupted“ und läuft weiter.
        var refused = text.Contains("not enough permissions", StringComparison.Ordinal) || c.MayDrop && Last(text) == "interrupted";
        if (!refused && c.MayDrop && Problem(text) is null) return (text, null);
        if (refused) return ("", "Dem Benutzer, mit dem sich Bastion anmeldet, fehlt am Router das Recht dazu.");
        // RouterOS hängt die Stelle an: „value of netmask out of range (0..32) (/ip/address/add (netmask); line 1)“.
        var line = Last(text) ?? "Der Router hat den Befehl nicht zu Ende geführt.";
        if (c.Lines && Regex.Match(line, @"^(.*?) \((?:/.*; )?line (\d+)[^()]*\)$") is { Success: true } at0) return (text, $"Zeile {at0.Groups[2].Value}: {at0.Groups[1].Value}");
        return (text, line.LastIndexOf(" (/", StringComparison.Ordinal) is > 0 and var at ? line[..at] : line.LastIndexOf(" (line ", StringComparison.Ordinal) is > 0 and var other ? line[..other] : line);
    }

    // ---- REST ----
    public static RestCall Rest(RosQuery q) => new("GET", $"/rest/{q.Slashed}?.proplist={string.Join(',', q.Single ? q.Props : [".id", .. q.Props])}", null, 20, RestCalls.MaxBytes / 2);

    /// <summary>REST lässt einen Aufruf höchstens 60 Sekunden laufen.</summary>
    public static RestCall Rest(RosCommand c) => new("POST", "/rest/execute", JsonSerializer.Serialize(new Dictionary<string, string> { ["script"] = Cli(c), ["as-string"] = "true" }), Math.Min(c.Seconds, 58), MayDrop: c.MayDrop);

    public static (string Output, string? Problem) Ended(RosCommand c, RestResult? result)
    {
        if (Problem(result) is { } problem) return ("", c.MayDrop && result?.Status == 0 ? null : problem);
        try
        {
            using var json = JsonDocument.Parse(result!.Body.Length > 0 ? result.Body : "{}");
            var text = json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("ret", out var ret) ? ret.GetString() ?? "" : "";
            // Ältere Versionen führen das Skript aus, nennen aber nur seine Nummer.
            return text.StartsWith('*') && !text.Contains('\n') ? ("", null) : Ended(c, text);
        }
        catch (JsonException) { return ("", c.MayDrop ? null : "Die Antwort des Routers war nicht lesbar."); }
    }

    public static List<Dictionary<string, string>>? Parse(RosQuery q, RestResult? result)
    {
        if (result is null || result.Error is not null || result.Status != 200 || result.Truncated) return null;
        try
        {
            using var json = JsonDocument.Parse(result.Body);
            var rows = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray() : Enumerable.Repeat(json.RootElement, 1);
            return [.. rows.Where(r => r.ValueKind == JsonValueKind.Object).Take(q.Max).Select(r => Read(r, q.Props))];
        }
        catch (JsonException) { return null; }
    }

    private static Dictionary<string, string> Read(JsonElement row, IReadOnlyList<string> props)
    {
        var all = new Dictionary<string, string>();
        foreach (var p in row.EnumerateObject())
            if ((p.Name == ".id" || props.Contains(p.Name)) && (p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText()) is { Length: > 0 } value) all[p.Name] = CleanText.Of(value) ?? "";
        return all;
    }

    /// <summary>Was REST beim Ändern meldet, null = hat geklappt.</summary>
    public static string? Problem(RestResult? result)
    {
        if (result is null) return "Das Gerät hat nicht geantwortet.";
        if (result.Error is not null) return result.Error;
        if (result.Status is 0 or >= 200 and < 300) return null;
        try
        {
            using var json = JsonDocument.Parse(result.Body);
            return json.RootElement.TryGetProperty("detail", out var d) ? d.GetString() : json.RootElement.TryGetProperty("message", out var m) ? m.GetString() : $"Fehler {result.Status}";
        }
        catch (JsonException) { return $"Fehler {result.Status}"; }
    }

    // ---- Werte ----
    public static string? Get(this IReadOnlyDictionary<string, string> row, string key) => row.TryGetValue(key, out var v) && v.Length > 0 ? v : null;
    public static bool On(this IReadOnlyDictionary<string, string> row, string key) => row.Get(key) is "true" or "yes";
    public static double? Number(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    public static long? Long(string? text) => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>„1w2d03:04:05“, „00:01:02“ oder „1w2d3h4m5s“ in Sekunden.</summary>
    public static long? Seconds(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        long total = 0, number = 0;
        var clock = new List<long>();
        var any = false;
        var plain = text.Trim();
        foreach (var (c, i) in plain.Select((c, i) => (c, i)))
        {
            if (char.IsAsciiDigit(c)) { number = number * 10 + (c - '0'); any = true; if (number > int.MaxValue) return null; continue; }
            if (c == ':') { clock.Add(number); number = 0; continue; }
            // Bruchteile einer Sekunde zählen nicht: „4.5s“ und „4s500ms“.
            if (c == '.' || c == 'm' && i + 1 < plain.Length && plain[i + 1] == 's') { if (c == 'm') number = 0; break; }
            var unit = c switch { 'w' => 604800, 'd' => 86400, 'h' => 3600, 'm' => 60, 's' => 1, _ => 0 };
            if (unit == 0) return null;
            total += number * unit;
            number = 0;
        }
        if (clock.Count > 0) { clock.Add(number); total += clock.Aggregate(0L, (sum, part) => sum * 60 + part); }
        else total += number;
        return any ? total : null;
    }

    /// <summary>„1Gbps“, „2.5Gbps“, „10M“ in Bit pro Sekunde.</summary>
    public static long Speed(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var digits = new string([.. text.TakeWhile(c => char.IsAsciiDigit(c) || c == '.')]);
        return Number(digits) is not { } n ? 0 : (long)(n * (text.Length > digits.Length ? char.ToUpperInvariant(text[digits.Length]) switch { 'G' => 1e9, 'M' => 1e6, 'K' => 1e3, _ => 1 } : 1));
    }

    /// <summary>„7.25.3“ aus „7.25.3 (stable)“.</summary>
    public static Version? Version(string? text)
    {
        var plain = new string([.. (text ?? "").TakeWhile(c => char.IsAsciiDigit(c) || c == '.')]).TrimEnd('.');
        return System.Version.TryParse(plain, out var v) ? v : null;
    }
}
