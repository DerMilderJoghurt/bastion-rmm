using System.Globalization;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Library;

/// <summary>Was aus der Ausgabe eines Laufs herauszulesen ist.</summary>
/// <param name="State">ok, warn oder bad.</param>
/// <param name="Message">Ein Satz für Listen und Alarme.</param>
/// <param name="Text">Ausgabe vor dem JSON.</param>
/// <param name="Data">Werte für die Anzeige, null = das Skript hat kein JSON ausgegeben.</param>
public sealed record ScriptOutcome(string State, string Message, string Text, JsonElement? Data)
{
    public const string Ok = "ok", Warn = "warn", Bad = "bad";
    public static int Weight(string? state) => state switch { Bad => 2, Warn => 1, _ => 0 };
    public static string Worse(string a, string b) => Weight(a) >= Weight(b) ? a : b;
}

/// <summary>
/// Liest die Ausgabe eines Skripts. Am Ende darf ein JSON-Objekt stehen: <c>{"status":"ok","summary":"…","output":{…}}</c>. Ohne „output“ zählt das ganze Objekt als Werte.
/// Widersprechen sich „status“ und Rückgabewert, gilt der schlechtere.
/// </summary>
public static class ScriptResults
{
    private const int MaxMessage = 500, MaxTries = 400;

    public static ScriptOutcome Read(ScriptDefinition d, ScriptResultDto r)
    {
        var (text, root) = Split(r.Output);
        var state = r.Problem is { Length: > 0 } || r.TimedOut ? ScriptOutcome.Bad : r.ExitCode == d.Ok ? ScriptOutcome.Ok : r.ExitCode == d.Warning ? ScriptOutcome.Warn : ScriptOutcome.Bad;
        string? summary = null;
        var data = DataOf(root);
        if (root is { } o)
        {
            if (Get(o, "status") is { ValueKind: JsonValueKind.String } s && StateOf(s.GetString()) is { } said) state = ScriptOutcome.Worse(state, said);
            if (Get(o, "summary") is { ValueKind: JsonValueKind.String } m) summary = m.GetString();
        }
        var line = OneLine(summary) is { Length: > 0 } x ? x : r.Problem is { Length: > 0 } p ? OneLine(p) : OneLine(text) is { Length: > 0 } t ? t : data is { } v && Brief(d, v) is { Length: > 0 } b ? b
            : state != ScriptOutcome.Ok && OneLine(r.Errors) is { Length: > 0 } e ? e : state == ScriptOutcome.Ok ? "In Ordnung" : $"Das Skript endete mit Rückgabewert {r.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "–"}.";
        return new(state, line, text, data);
    }

    /// <summary>
    /// Rückgaben, zu denen das Skript nichts ausgibt, kommen aus der Variable mit demselben Namen (ab Agent 0.108.0). Sie stehen danach als JSON am Ende der Ausgabe,
    /// so als hätte das Skript sie selbst geschrieben. Was es wirklich ausgibt, geht vor. Andere Variablen fallen hier weg.
    /// </summary>
    public static ScriptResultDto WithVariables(ScriptDefinition d, ScriptResultDto r)
    {
        var variables = r.Variables ?? [];
        r = r with { Variables = null };
        if (d.Outputs.Count == 0 || variables.Count == 0) return r;
        var (text, root) = Split(r.Output);
        var data = DataOf(root);
        if (data is { ValueKind: not JsonValueKind.Object }) return r;
        System.Text.Json.Nodes.JsonObject values = [];
        foreach (var o in d.Outputs.Where(o => Get(data, o.Name) is null))
            if (variables.FirstOrDefault(v => v.Name.Equals(o.Name, StringComparison.OrdinalIgnoreCase)) is { } found && NodeOf(found) is { } value) values[o.Name] = value;
        if (values.Count == 0) return r;
        if (data is { } had) foreach (var p in had.EnumerateObject().Where(p => !values.ContainsKey(p.Name))) values[p.Name] = System.Text.Json.Nodes.JsonNode.Parse(p.Value.GetRawText());
        System.Text.Json.Nodes.JsonObject all = [];
        foreach (var key in new[] { "status", "summary" }) if (Get(root, key) is { ValueKind: JsonValueKind.String } own) all[key] = own.GetString();
        all["output"] = values;
        var json = all.ToJsonString(Readable);
        if (json.Length > ScriptResultDto.MaxOutput / 2) return r;
        if (text.Length + json.Length + 1 > ScriptResultDto.MaxOutput) (text, r) = (text[..(ScriptResultDto.MaxOutput - json.Length - 1)], r with { Truncated = true });
        return r with { Output = text.Length == 0 ? json : $"{text}\n{json}" };
    }

    private static readonly JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static System.Text.Json.Nodes.JsonNode? NodeOf(ScriptVariableDto v) => v.Type switch
    {
        ScriptVariableDto.Secret or ScriptVariableDto.Object => null,
        ScriptVariableDto.Null => "",
        ScriptVariableDto.List => new System.Text.Json.Nodes.JsonArray([.. (v.Items ?? []).Select(i => (System.Text.Json.Nodes.JsonNode?)i)]),
        ScriptVariableDto.Bool => v.Value == "true",
        ScriptVariableDto.Number when decimal.TryParse(v.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => n,
        _ => v.Value,
    };

    /// <summary>Die Werte darin: „output“, sonst das ganze Objekt.</summary>
    public static JsonElement? DataOf(JsonElement? root) => root is { } o && Get(o, "output") is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } inner ? inner : root;

    /// <summary>So nennen Skripte ihren Status gewöhnlich.</summary>
    public static string? StateOf(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "ok" or "success" or "good" or "healthy" or "info" or "information" or "passed" or "green" => ScriptOutcome.Ok,
        "warning" or "warn" or "warnung" or "degraded" or "yellow" => ScriptOutcome.Warn,
        "error" or "critical" or "fail" or "failed" or "failure" or "bad" or "fehler" or "kritisch" or "red" => ScriptOutcome.Bad,
        _ => null,
    };

    /// <summary>Trennt das JSON-Objekt am Ende vom Text davor. Es darf über mehrere Zeilen gehen und beginnt am Anfang einer Zeile.</summary>
    public static (string Text, JsonElement? Root) Split(string? output)
    {
        var text = (output ?? "").TrimEnd();
        if (!text.EndsWith('}')) return (text, null);
        var tries = 0;
        for (var at = 0; at < text.Length && tries < MaxTries;)
        {
            var end = text.IndexOf('\n', at) is var n && n < 0 ? text.Length : n;
            var start = at;
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            if (start < end && text[start] == '{')
            {
                tries++;
                try
                {
                    using var doc = JsonDocument.Parse(text.AsMemory(start), new JsonDocumentOptions { MaxDepth = 32 });
                    return (text[..at].TrimEnd(), doc.RootElement.Clone());
                }
                catch (JsonException) { }
            }
            at = end + 1;
        }
        return (text, null);
    }

    /// <summary>Wert unter einem Namen, auch mit Punkten. Groß und klein ist egal.</summary>
    public static JsonElement? Get(JsonElement? from, string path)
    {
        if (from is not { } at) return null;
        if (path.Length == 0) return at;
        if (at.ValueKind == JsonValueKind.Object && Property(at, path) is { } whole) return whole;
        foreach (var part in path.Split('.'))
        {
            if (at.ValueKind == JsonValueKind.Array && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < at.GetArrayLength()) at = at[i];
            else if (at.ValueKind == JsonValueKind.Object && Property(at, part) is { } next) at = next;
            else return null;
        }
        return at;
    }

    private static JsonElement? Property(JsonElement o, string name)
    {
        if (o.TryGetProperty(name, out var exact)) return exact;
        foreach (var p in o.EnumerateObject()) if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        return null;
    }

    /// <summary>Wert als Text, null = es ist eine Liste oder ein Objekt.</summary>
    public static string? Plain(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(), JsonValueKind.Number => e.GetRawText(), JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Null => "", _ => null,
    };

    /// <summary>Werte der Rückgaben, wie sie in eigene Felder kommen.</summary>
    /// <returns>Je Rückgabe der Wert, oder null und der Grund.</returns>
    public static List<(ScriptOutput Output, string? Value, string? Problem)> Values(ScriptDefinition d, JsonElement? data) =>
        [.. d.Outputs.Select(o =>
        {
            if (data is null) return (o, (string?)null, (string?)$"„{o.Name}“ hat keinen Wert. Das Skript setzt keine Variable mit diesem Namen und gibt am Ende auch kein JSON aus.");
            if (Get(data, o.Name) is not { } found) return (o, null, $"„{o.Name}“ hat keinen Wert. Das Skript setzt keine Variable mit diesem Namen, und in der Ausgabe steht er auch nicht.");
            // Eine Liste aus einfachen Werten wird zu einer Aufzählung.
            var raw = found.ValueKind == JsonValueKind.Array && found.EnumerateArray().All(x => Plain(x) is not null) ? string.Join(", ", found.EnumerateArray().Select(Plain)) : Plain(found) ?? (o.Type == ScriptTypes.Text ? found.GetRawText() : null);
            if (raw is null) return (o, null, $"„{o.Name}“ ist kein einzelner Wert.");
            if (raw.Trim().Length == 0) raw = o.Empty;
            if (raw.Length > ScriptRules.MaxValue && o.Type == ScriptTypes.Text) raw = raw[..ScriptRules.MaxValue];
            var (value, problem) = ScriptTypes.Clean(o.Type, o.Label, raw);
            return (o, problem is null ? value : null, problem);
        })];

    /// <summary>Zahlen für das Diagramm im Verlauf: die Rückgaben, ohne solche alle Zahlen auf der obersten Ebene.</summary>
    public static Dictionary<string, double> Numbers(ScriptDefinition d, JsonElement? data)
    {
        Dictionary<string, double> result = [];
        if (data is not { ValueKind: JsonValueKind.Object } o) return result;
        if (d.Outputs.Count > 0)
        {
            foreach (var (output, value, _) in Values(d, data).Where(v => v.Output.Type == ScriptTypes.Number))
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)) result[output.Name] = n;
            return result;
        }
        foreach (var p in o.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number && p.Name.Length <= 64).Take(20))
            if (p.Value.TryGetDouble(out var n) && double.IsFinite(n)) result[p.Name] = n;
        return result;
    }

    private static string Brief(ScriptDefinition d, JsonElement data)
    {
        if (d.Outputs.Count > 0) return OneLine(string.Join(", ", Values(d, data).Where(v => v.Value is { Length: > 0 }).Select(v => $"{v.Output.Label}: {ScriptTypes.Show(v.Output.Type, v.Value!)}")));
        return data.ValueKind != JsonValueKind.Object ? "" : OneLine(string.Join(", ", data.EnumerateObject().Select(p => (p.Name, Text: Plain(p.Value))).Where(p => p.Text is { Length: > 0 }).Take(8).Select(p => $"{p.Name}: {p.Text}")));
    }

    public static string OneLine(string? text)
    {
        var line = string.Join(" · ", (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        return line.Length > MaxMessage ? line[..(MaxMessage - 1)] + "…" : line;
    }
}
