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
        static string Key(Dictionary<string, object> r) => string.Join('\n', new[] { "product", "title", "start" }.Select(k => r.GetValueOrDefault(k)?.ToString()));
        return JsonSerializer.Serialize(Read(now).Concat(Read(old)).DistinctBy(Key).Where(r => r.GetValueOrDefault("start") is long start && start >= since).OrderByDescending(r => (long)r["start"]).Take(BackupAreas.KeepRuns), JsonSerializerOptions.Web);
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
