using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>Gespeicherter Stand eines Dienstes aus <see cref="ServerServices"/> (ab 0.105.0): prüfen, zusammenführen und wieder lesen.</summary>
public static class ServiceStore
{
    private const int MaxFacts = 300, MaxText = 4000, MaxError = 600, MaxAnswer = 200_000;

    /// <summary>Behält nur, was die Beschreibung kennt, und kürzt überlange Texte.</summary>
    /// <exception cref="JsonException">Die Antwort ist kein Stand.</exception>
    public static string Normalize(ServerService service, string json) => Write(Clean(service, Parse(json)));

    public static string Write(ServiceStateDto state) => JsonSerializer.Serialize(state, JsonSerializerOptions.Web);

    /// <summary>Der gespeicherte Stand, null = keiner da oder unlesbar.</summary>
    public static ServiceStateDto? Read(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return Parse(json); } catch (JsonException) { return null; }
    }

    /// <summary>Eine Tabelle, die das Gerät diesmal nicht lesen konnte, behält ihre letzten Zeilen. Der Grund steht weiter daneben.</summary>
    public static string Keep(string? old, string now)
    {
        if (Read(now) is not { } state || Read(old) is not { } before) return now;
        var changed = Counted(before, state);
        foreach (var name in state.Errors?.Keys.ToArray() ?? [])
        {
            if (!state.Tables.ContainsKey(name) && before.Tables.TryGetValue(name, out var rows)) { state.Tables[name] = rows; changed = true; }
            else if (!state.Facts.ContainsKey(name) && before.Facts.TryGetValue(name, out var fact)) { state.Facts[name] = fact; changed = true; }
        }
        return changed ? Write(state) : now;
    }

    /// <summary>Den Rückstau der DFS-Replikation kennt nur, wer beide Server fragt. Bis zur nächsten Zählung bleibt die letzte stehen, mit ihrem Zeitpunkt.</summary>
    private static bool Counted(ServiceStateDto before, ServiceStateDto now)
    {
        if (now.Tables.GetValueOrDefault("dfsr") is not { } rows || before.Tables.GetValueOrDefault("dfsr") is not { } old) return false;
        var changed = false;
        foreach (var row in rows.Where(r => !r.ContainsKey("backlog")))
            if (old.FirstOrDefault(o => Equals(o.GetValueOrDefault("id"), row.GetValueOrDefault("id"))) is { } last && last.TryGetValue("backlog", out var count)) { row["backlog"] = count; if (last.TryGetValue("counted", out var at)) row["counted"] = at; changed = true; }
        return changed;
    }

    /// <summary>Die Antwort auf eine Aktion, mit geprüftem Stand.</summary>
    public static ServiceReplyDto? Reply(ServerService service, ServiceOp op, string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement is not { ValueKind: JsonValueKind.Object } root) return null;
            var state = root.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.Object ? Clean(service, Parse(s)) : null;
            var facts = root.TryGetProperty("facts", out var f) && f.ValueKind == JsonValueKind.Object ? Facts(Read(f, MaxAnswer)) : null;
            var rows = root.TryGetProperty("rows", out var r) && r.ValueKind == JsonValueKind.Array ? Rows(op.Columns, "", r.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(Values)) : null;
            return new(state, facts, rows, Texts(root, "failed", ServerServices.MaxIds));
        }
        catch (JsonException) { return null; }
    }

    // ---- Lesen ----
    private static ServiceStateDto Parse(string json) { using var doc = JsonDocument.Parse(json); return Parse(doc.RootElement); }

    private static ServiceStateDto Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        var tables = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        if (root.TryGetProperty("tables", out var all) && all.ValueKind == JsonValueKind.Object)
            foreach (var t in all.EnumerateObject())
                if (t.Value.ValueKind == JsonValueKind.Array) tables[t.Name] = [.. t.Value.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).Take(ServerServices.MaxRows).Select(Values)];
        var cut = new Dictionary<string, int>(StringComparer.Ordinal);
        if (root.TryGetProperty("cut", out var more) && more.ValueKind == JsonValueKind.Object)
            foreach (var c in more.EnumerateObject()) if (c.Value.ValueKind == JsonValueKind.Number && c.Value.TryGetInt32(out var n)) cut[c.Name] = n;
        var facts = root.TryGetProperty("facts", out var f) && f.ValueKind == JsonValueKind.Object ? Values(f) : [];
        return new(facts, tables, cut.Count > 0 ? cut : null, Texts(root, "errors", 100));
    }

    private static Dictionary<string, object?> Values(JsonElement row) => Read(row, MaxText);
    /// <param name="max">Antworten auf Abfragen dürfen länger sein, zum Beispiel ein Zertifikat.</param>
    private static Dictionary<string, object?> Read(JsonElement row, int max)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var p in row.EnumerateObject())
        {
            object? value = p.Value.ValueKind switch
            {
                JsonValueKind.String => CleanText.Of(p.Value.GetString())?.Trim() is { Length: > 0 } text ? text.Length > max ? text[..max] + " …" : text : null,
                JsonValueKind.Number => p.Value.TryGetInt64(out var whole) ? whole : p.Value.TryGetDouble(out var part) && double.IsFinite(part) ? part == Math.Floor(part) && Math.Abs(part) < 9e15 ? (long)part : part : null,
                JsonValueKind.True => true, JsonValueKind.False => false, _ => null,
            };
            if (value is not null) values[p.Name] = value;
        }
        return values;
    }

    private static Dictionary<string, string>? Texts(JsonElement root, string name, int max)
        => root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Object
            ? list.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && p.Name.Length <= ServiceRules.MaxId).Take(max).GroupBy(p => CleanText.Of(p.Name) ?? "").ToDictionary(g => g.Key, g => CleanText.Of(g.First().Value.GetString()) is { } text ? text.Length > MaxError ? text[..MaxError] + " …" : text : "") is { Count: > 0 } known ? known : null
            : null;

    // ---- Aufräumen ----
    private static ServiceStateDto Clean(ServerService service, ServiceStateDto state)
    {
        var tables = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        foreach (var (name, rows) in state.Tables)
            if (service.Table(name) is { } table) tables[name] = Rows(table.Columns, service.Instances, rows);
        return new(Facts(state.Facts), tables, state.Cut?.Where(c => tables.TryGetValue(c.Key, out var rows) && c.Value > rows.Count).ToDictionary() is { Count: > 0 } cut ? cut : null, state.Errors);
    }

    private static Dictionary<string, object?> Facts(Dictionary<string, object?> facts) => facts.Where(f => f.Key.Length is > 0 and <= 60).Take(MaxFacts).ToDictionary();

    /// <summary>Ja/Nein wird in sichtbaren Spalten zu Text, in verborgenen zu 1 und 0, weil Bedingungen damit rechnen.</summary>
    private static List<Dictionary<string, object?>> Rows(IReadOnlyList<AreaColumn> columns, string instances, IEnumerable<Dictionary<string, object?>> rows)
    {
        var known = columns.ToDictionary(c => c.Key, c => c.Type == "hidden", StringComparer.Ordinal);
        foreach (var extra in new[] { "id", "tone", "locked" }) known.TryAdd(extra, true);
        if (instances.Length > 0) known.TryAdd("instance", true);
        var clean = new List<Dictionary<string, object?>>();
        foreach (var row in rows)
        {
            var kept = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (name, value) in row)
                if (known.TryGetValue(name, out var hidden)) kept[name] = value is bool yes ? hidden ? yes ? 1L : 0L : yes ? "Ja" : "Nein" : value;
            // Ohne Kennung ließe sich mit der Zeile nichts anfangen.
            if (kept.TryGetValue("id", out var id) && id is long number) kept["id"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (kept.GetValueOrDefault("id") is string { Length: > ServiceRules.MaxId }) kept.Remove("id");
            if (kept.Count > 0) clean.Add(kept);
            if (clean.Count >= ServerServices.MaxRows) break;
        }
        return clean;
    }

    /// <summary>Für die Seite und die API.</summary>
    public static JsonNode ToNode(object value) => JsonSerializer.SerializeToNode(value, JsonSerializerOptions.Web)!;
}
