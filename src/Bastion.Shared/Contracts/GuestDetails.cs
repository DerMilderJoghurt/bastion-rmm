using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bastion.Shared.Contracts;

/// <summary>Einzelheiten vieler VMs oder Container als ein JSON-Objekt, Schlüssel ist die Kennung des Gasts. Agent und Server führen Änderungen gleich zusammen.</summary>
public static class GuestDetails
{
    /// <summary>Übernimmt die geänderten Einträge und wirft weg, was es nicht mehr gibt.</summary>
    public static string Merge(string? known, IReadOnlyDictionary<string, string>? changed, IReadOnlyCollection<string> present)
    {
        var all = Read(known);
        foreach (var gone in all.Select(e => e.Key).Except(present).ToList()) all.Remove(gone);
        foreach (var (id, json) in changed ?? new Dictionary<string, string>())
            if (present.Contains(id) && Parse(json) is { } node) all[id] = node;
        return all.ToJsonString(JsonSerializerOptions.Web);
    }

    /// <summary>Ersetzt nur diesen Eintrag. Hyper-V schreibt seine Kennungen mal groß, mal klein, es bleibt bei der vorhandenen Schreibweise.</summary>
    public static string Put(string? known, string id, string? json)
    {
        var all = Read(known);
        if (Parse(json) is { } node) all[all.FirstOrDefault(e => string.Equals(e.Key, id, StringComparison.OrdinalIgnoreCase)).Key ?? id] = node;
        return all.ToJsonString(JsonSerializerOptions.Web);
    }

    private static JsonObject Read(string? json) => Parse(json) as JsonObject ?? [];

    private static JsonNode? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonNode.Parse(json); }
        catch (JsonException) { return null; }
    }
}
