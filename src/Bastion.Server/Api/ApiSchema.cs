using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace Bastion.Server.Api;

/// <summary>Beschreibt Typen aus dem Programm als JSON-Schema.</summary>
public static class ApiSchema
{
    /// <summary>So heißt der Körper, wenn er kein Objekt mit festen Feldern ist, sondern eine Liste oder Zuordnung.</summary>
    public const string WholeBody = "body";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver(), NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict };
    private static readonly ConcurrentDictionary<Type, HashSet<string>?> Known = new();

    /// <summary>Felder eines Körpers; null, wenn er keine festen hat.</summary>
    public static IReadOnlySet<string>? Names(Type type) => Known.GetOrAdd(type, t => Options.GetTypeInfo(t) is { Kind: JsonTypeInfoKind.Object } info ? info.Properties.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) : null);

    /// <summary>Schema eines Typs. Verweise auf sich selbst zeigen auf <paramref name="root"/>.</summary>
    public static JsonNode Of(Type type, string root)
    {
        JsonNode node;
        try { node = Options.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = false }); }
        // „Guid Id = default“ in einem Konstruktor kann .NET nicht beschreiben. Dann eben Stück für Stück.
        catch (JsonException) { return Parts(type, root); }
        Tidy(node, root);
        return node;
    }

    private static JsonObject Parts(Type type, string root)
    {
        if (ApiParameters.ItemOf(type) is { } item) return new() { ["type"] = "array", ["items"] = Of(item, root + "/items") };
        var fields = new JsonObject();
        foreach (var p in Options.GetTypeInfo(type).Properties) fields[p.Name] = Of(p.PropertyType, $"{root}/properties/{p.Name}");
        return new() { ["type"] = "object", ["properties"] = fields };
    }

    private static void Tidy(JsonNode? node, string root)
    {
        if (node is JsonArray list) { foreach (var item in list) Tidy(item, root); return; }
        if (node is not JsonObject o) return;
        if (o["$ref"] is JsonValue link && link.TryGetValue(out string? to) && to.StartsWith('#')) o["$ref"] = root + to[1..];
        // Ob ein Feld leer sein darf, sagt den Lesern wenig, macht aber jede Zeile doppelt so lang.
        if (o["type"] is JsonArray { Count: 2 } types && types.Select(t => t?.ToString()).Where(t => t != "null").ToList() is [{ } only]) o["type"] = only;
        o.Remove("required");
        if (o.TryGetPropertyValue("default", out var value) && value is null) o.Remove("default");
        foreach (var (_, child) in o.ToList()) Tidy(child, root);
    }

    /// <summary>Schema einer einzelnen Angabe.</summary>
    public static JsonObject Simple(ApiParameter p)
    {
        if (p.Entry is { } fields) return new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject([.. fields.Select(f => KeyValuePair.Create(f, (JsonNode?)new JsonObject { ["type"] = "string" }))]) } };
        if (p.Joined) return new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } };
        return Simple(p.Type);
    }

    private static JsonObject Simple(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (ApiParameters.ItemOf(type) is { } item) return new() { ["type"] = "array", ["items"] = Simple(item) };
        if (type == typeof(bool)) return new() { ["type"] = "boolean" };
        if (type == typeof(Guid)) return new() { ["type"] = "string", ["format"] = "uuid" };
        if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return new() { ["type"] = "string", ["format"] = "date-time" };
        if (type == typeof(DateOnly)) return new() { ["type"] = "string", ["format"] = "date" };
        if (type == typeof(double) || type == typeof(decimal) || type == typeof(float)) return new() { ["type"] = "number" };
        if (type.IsEnum) return new() { ["type"] = "string", ["enum"] = new JsonArray([.. Enum.GetNames(type).Select(n => JsonValue.Create(n))]) };
        if (type.IsPrimitive) return new() { ["type"] = "integer" };
        if (typeof(System.Collections.IDictionary).IsAssignableFrom(type)) return new() { ["type"] = "object", ["additionalProperties"] = Simple(type.GetGenericArguments() is [_, var value] ? value : typeof(string)) };
        return new() { ["type"] = "string" };
    }
}
