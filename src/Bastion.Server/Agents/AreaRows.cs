using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Zeilen der Bereiche aus <see cref="SystemAreas"/> (ab 0.71.0): Name → Text, Zahl oder Ja/Nein.</summary>
public static class AreaRows
{
    public const int MaxRows = 5000, MaxText = 4000;

    /// <summary>Behält nur Spalten, die Bastion kennt, und kürzt überlange Texte.</summary>
    public static string Normalize(SystemArea area, string json)
    {
        var known = area.Columns.Select(c => c.Key).Append(SystemAreas.Tone).ToHashSet(StringComparer.Ordinal);
        var rows = new JsonArray();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
        foreach (var row in doc.RootElement.EnumerateArray().Take(MaxRows))
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var clean = new JsonObject();
            foreach (var p in row.EnumerateObject())
            {
                if (!known.Contains(p.Name)) continue;
                switch (p.Value.ValueKind)
                {
                    case JsonValueKind.String when CleanText.Of(p.Value.GetString())?.Trim() is { Length: > 0 } text: clean[p.Name] = text.Length > MaxText ? text[..MaxText] + " …" : text; break;
                    case JsonValueKind.Number when p.Value.TryGetDouble(out var n) && double.IsFinite(n): clean[p.Name] = n == Math.Floor(n) && Math.Abs(n) < 9e15 ? (long)n : n; break;
                    case JsonValueKind.True: clean[p.Name] = "Ja"; break;
                    case JsonValueKind.False: clean[p.Name] = "Nein"; break;
                }
            }
            if (clean.Count > 0) rows.Add(clean);
        }
        return rows.ToJsonString(JsonSerializerOptions.Web);
    }

    /// <summary>Verlauf der Sicherungen: Neue Läufe kommen dazu, alte bleiben, auch wenn das Gerät sie nicht mehr kennt.</summary>
    public static string KeepRuns(string? old, string now, DateTimeOffset at)
    {
        var since = at.AddDays(-BackupAreas.KeepDays).ToUnixTimeMilliseconds();
        // Bei Proxmox können zwei Gäste in zwei Datenspeichern gleich heißen und zur selben Zeit laufen.
        static string Key(Dictionary<string, object> r) => string.Join('\n', (Backups.BackupRuns.Strict(r.GetValueOrDefault("product") as string) ? new[] { "product", "title", "start", "target" } : ["product", "title", "start"]).Select(k => r.GetValueOrDefault(k)?.ToString()));
        // Die ausführlichen Angaben schickt der Agent nur zu den neuesten Läufen. Was von früher da ist, bleibt am Lauf.
        var before = Read(old).DistinctBy(Key).ToDictionary(Key);
        Dictionary<string, object> With(Dictionary<string, object> r)
        {
            if (before.GetValueOrDefault(Key(r)) is { } known) foreach (var column in Kept) if (known.TryGetValue(column, out var value)) r.TryAdd(column, value);
            return r;
        }
        var detailed = 0;
        Dictionary<string, object> Lean(Dictionary<string, object> r)
        {
            if ((r.ContainsKey(BackupAreas.Objects) || r.ContainsKey(BackupAreas.Log)) && ++detailed > BackupAreas.KeepDetailed) { r.Remove(BackupAreas.Objects); r.Remove(BackupAreas.Log); }
            return r;
        }
        return JsonSerializer.Serialize(Read(now).Select(With).Concat(before.Values).DistinctBy(Key).Where(r => r.GetValueOrDefault("start") is long start && start >= since).OrderByDescending(r => (long)r["start"]).Take(BackupAreas.KeepRuns).Select(Lean), JsonSerializerOptions.Web);
    }

    /// <summary>Steht in diesem Bereich überhaupt etwas?</summary>
    public static bool Any(string? json) => json is { Length: > 2 } && Read(json).Any();

    private static readonly string[] Kept = ["end", "processed", "read", "sent", "speed", "neck", "target", "version", BackupAreas.Objects, BackupAreas.Log];

    /// <summary>
    /// Für Listen: ohne die langen Angaben zu einzelnen Läufen, die holt sich das Fenster mit den Einzelheiten. Was vom heutigen Tag abhängt
    /// (Support-Ende, seit wann unbenutzt), kommt hier dazu und steht nicht im gespeicherten Stand.
    /// </summary>
    public static string Short(string kind, string json) => kind is BackupAreas.Runs or SystemAreas.RuntimeArea or SystemAreas.UsageArea ? JsonSerializer.Serialize(Read(json).Select(r => Short(kind, r)), JsonSerializerOptions.Web) : json;
    public static Dictionary<string, object> Short(string kind, Dictionary<string, object> row)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (kind == SystemAreas.RuntimeArea) Updates.RuntimeSupport.Rate(row, today);
        if (kind == SystemAreas.UsageArea) Usage(row, today);
        if (row.Remove(BackupAreas.Objects) | row.Remove(BackupAreas.Log)) row["more"] = 1L;
        return row;
    }

    /// <summary>Wie lange ein Programm nicht mehr gestartet wurde. Fehlt das Datum, hat das Gerät keinen Start festgehalten, das Programm kann trotzdem benutzt werden.</summary>
    internal static void Usage(Dictionary<string, object> row, DateOnly today)
    {
        int? Days(string key) => row.GetValueOrDefault(key) is long at ? today.DayNumber - DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime).DayNumber : null;
        var (state, tone) = Days("last") switch
        {
            null => Days("installed") is < 90 ? ("Neu installiert", null) : ("Kein Start festgehalten", "info"),
            > 365 => ("Seit über 1 Jahr nicht", "bad"), > 180 => ("Seit über 6 Monaten nicht", "warn"), > 90 => ("Seit über 3 Monaten nicht", (string?)"info"), _ => ("Wird benutzt", "ok"),
        };
        row["state"] = state;
        if (tone is not null) row["tone"] = tone;
    }

    public static IEnumerable<Dictionary<string, object>> Read(string? json)
    {
        if (string.IsNullOrEmpty(json)) yield break;
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) yield break;
        foreach (var row in doc.RootElement.EnumerateArray())
            yield return row.EnumerateObject().Where(p => p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                .ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.Number ? p.Value.TryGetInt64(out var n) ? (object)n : p.Value.GetDouble() : p.Value.GetString()!);
    }
}
