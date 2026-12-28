using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Languages;
using Bastion.Server.Users;

namespace Bastion.Server.Api;

/// <summary>Beschreibung der API nach OpenAPI 3.1, für Swagger und andere Werkzeuge.</summary>
public static class OpenApi
{
    private const string Schemas = "#/components/schemas/";

    public static async Task<JsonObject> BuildAsync(ApiParameters parameters, string version)
    {
        var components = new JsonObject
        {
            ["Result"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["ok"] = new JsonObject { ["type"] = "boolean" }, ["message"] = Text("Was Bastion getan hat."), ["id"] = Text("Id des neuen Eintrags, wenn einer angelegt wurde.") } },
            ["Error"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["ok"] = new JsonObject { ["type"] = "boolean", ["const"] = false }, ["error"] = Text("Warum es nicht ging.") } },
        };
        var paths = new JsonObject();
        var wrong = new List<string>();
        foreach (var op in Operations.Rest)
        {
            try
            {
                var target = await parameters.ResolveAsync(op);
                if (paths[op.Path] is not JsonObject path) paths[op.Path] = path = [];
                path.Add(op.Method.ToLowerInvariant(), Describe(target, components));
            }
            // Alle Fehler auf einmal, sonst zeigt sich einer nach dem anderen.
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { wrong.Add($"{op.Id}: {e.Message}"); }
        }
        if (wrong.Count > 0) throw new InvalidOperationException(string.Join('\n', wrong));
        return new()
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject { ["title"] = "Bastion API", ["version"] = version, ["description"] = Say(Intro), ["license"] = new JsonObject { ["name"] = "AGPL-3.0", ["identifier"] = "AGPL-3.0-only" } },
            ["servers"] = new JsonArray(new JsonObject { ["url"] = ApiEndpoints.Base }),
            ["security"] = new JsonArray(new JsonObject { ["bearer"] = new JsonArray() }, new JsonObject { ["header"] = new JsonArray() }),
            ["tags"] = new JsonArray([.. Operations.Rest.Select(o => o.Tag).Distinct().Select(t => new JsonObject { ["name"] = Say(t) })]),
            ["paths"] = paths,
            ["components"] = new JsonObject
            {
                ["schemas"] = components,
                ["securitySchemes"] = new JsonObject
                {
                    ["bearer"] = new JsonObject { ["type"] = "http", ["scheme"] = "bearer", ["description"] = Say("API-Key aus den Einstellungen") },
                    ["header"] = new JsonObject { ["type"] = "apiKey", ["in"] = "header", ["name"] = ApiEndpoints.KeyHeader },
                },
            },
        };
    }

    internal const string Intro = "Fast alles, was die Weboberfläche von Bastion kann, auch für Skripte und andere Programme. Anmelden mit einem API-Key im Header „Authorization: Bearer …“ oder „X-API-Key“. Der Key darf, was seine Rolle darf. Gespeicherte Kennwörter, BitLocker-Schlüssel und Tokens gibt die API nie heraus. Beim Ändern bleibt stehen, was man nicht mitschickt, außer es steht anders dabei. Mit ?lang=en kommen die Antworten auf Englisch.";

    private static string Say(string text) => Texts.Say(text);
    private static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = Say(description) };
    private static JsonObject Ref(string name) => new() { ["$ref"] = Schemas + name };

    private static JsonObject Describe(ResolvedOperation target, JsonObject components)
    {
        var op = target.Operation;
        var notes = new List<string>();
        if (op.Note is { } note) notes.Add(Say(note));
        if (op.Permission is { } permission) notes.Add($"{Say("Recht")}: {Say(Permissions.LabelOf(permission))}");
        var about = new JsonObject { ["operationId"] = op.Id, ["tags"] = new JsonArray(Say(op.Tag)), ["summary"] = Say(op.Summary) };
        if (notes.Count > 0) about["description"] = string.Join("\n\n", notes);
        // „any:“ ist nur intern. In der API steht der frühere Name für alle Rechte, die daraus geworden sind.
        if (op.Permission is { } key) about["x-permission"] = key.StartsWith(Permissions.Any.Prefix, StringComparison.Ordinal) ? key[Permissions.Any.Prefix.Length..] : key;
        if (op.Danger) about["x-danger"] = true;

        var simple = target.Parameters.Where(p => p.Kind == ParameterKind.Simple).ToList();
        // Wo ein Teil im Weg steht und der Rest im Körper, bleibt der Körper frei von Doppeltem.
        var outside = simple.Where(p => p.InPath || op.Method is "GET" or "DELETE" || target.Body is not null || op.RawBody).ToList();
        var inside = simple.Except(outside).ToList();
        if (outside.Count > 0)
            about["parameters"] = new JsonArray([.. outside.Select(p =>
            {
                var one = new JsonObject { ["name"] = p.Name, ["in"] = p.InPath ? "path" : "query", ["required"] = p.Required };
                if (AboutOf(op, p) is { } text) one["description"] = text;
                one["schema"] = SchemaOf(op, p);
                if (!p.InPath && one["schema"]!["type"]?.ToString() == "object") (one["style"], one["explode"]) = ("deepObject", true);
                return one;
            })]);

        if (op.RawBody) about["requestBody"] = new JsonObject { ["required"] = true, ["content"] = new JsonObject { ["application/octet-stream"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } } } };
        else if (target.Body is { } body)
        {
            var name = NameOf(body.Type);
            if (!components.ContainsKey(name)) { components[name] = null; components[name] = ApiSchema.Of(body.Type, Schemas + name); }
            about["requestBody"] = new JsonObject { ["required"] = true, ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = Shaped(op, body.Type, name, components) } } };
        }
        else if (inside.Count > 0 || target.File is not null)
        {
            var properties = new JsonObject();
            foreach (var p in inside)
            {
                var schema = SchemaOf(op, p);
                if (AboutOf(op, p) is { } text) schema["description"] = text;
                properties[p.Name] = schema;
            }
            if (target.File is { } file) properties[file.Name] = new JsonObject { ["type"] = "string", ["format"] = "binary" };
            var whole = new JsonObject { ["type"] = "object", ["properties"] = properties };
            if (inside.Where(p => p.Required).Select(p => p.Name).Concat(target.File is { Required: true } f ? [f.Name] : []).ToList() is { Count: > 0 } required) whole["required"] = new JsonArray([.. required.Select(r => JsonValue.Create(r))]);
            about["requestBody"] = new JsonObject { ["required"] = whole.ContainsKey("required"), ["content"] = new JsonObject { [target.File is null ? "application/json" : "multipart/form-data"] = new JsonObject { ["schema"] = whole } } };
        }

        JsonObject Failure(string text) => new() { ["description"] = Say(text), ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = Ref("Error") } } };
        var good = op.Download ? new JsonObject { ["application/octet-stream"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } } }
            : new JsonObject { ["application/json"] = new JsonObject { ["schema"] = op.Reads ? new JsonObject() : Ref("Result") } };
        about["responses"] = new JsonObject
        {
            ["200"] = new JsonObject { ["description"] = Say("In Ordnung"), ["content"] = good },
            ["400"] = Failure("Angaben fehlen oder passen nicht"),
            ["401"] = Failure("API-Key fehlt oder gilt nicht"),
            ["403"] = Failure("Dafür fehlt das Recht"),
            ["404"] = Failure("Nicht gefunden"),
        };
        return about;
    }

    /// <summary>Der gemeinsame Körper, oder ein eigener, wenn diese Funktion Felder verlangt, verbirgt oder anders erklärt.</summary>
    private static JsonObject Shaped(Operation op, Type type, string name, JsonObject components)
    {
        if (ApiSchema.Names(type) is not { } names || !names.Any(n => op.Hidden.Contains(n) || op.Needed.Contains(n) || op.Choices.ContainsKey(n) || op.Described.ContainsKey(n) || ApiWords.About.ContainsKey(n))) return Ref(name);
        var own = (JsonObject)components[name]!.DeepClone();
        if (own["properties"] is not JsonObject properties) return Ref(name);
        Refine(op, properties);
        if (names.Where(op.Needed.Contains).ToList() is { Count: > 0 } needed) own["required"] = new JsonArray([.. needed.Select(n => JsonValue.Create(n))]);
        return own;
    }

    /// <summary>Felder eines Körpers so, wie diese Funktion sie kennt.</summary>
    private static void Refine(Operation op, JsonObject properties)
    {
        foreach (var (field, schema) in properties.ToList())
        {
            if (op.Hidden.Contains(field)) { properties.Remove(field); continue; }
            if (schema is not JsonObject one || one.ContainsKey("$ref")) continue;
            if (op.Choices.TryGetValue(field, out var values)) one["enum"] = new JsonArray([.. values.Select(v => JsonValue.Create(v))]);
            if ((op.Described.GetValueOrDefault(field) ?? ApiWords.About.GetValueOrDefault(field)) is { } text) one["description"] = Say(text);
        }
    }

    /// <summary>Alle Angaben einer Funktion als ein Objekt, egal ob sie im Weg, in der Adresse oder im Körper stehen. So nimmt sie der MCP-Server entgegen.</summary>
    public static JsonObject Arguments(ResolvedOperation target)
    {
        var op = target.Operation;
        var (properties, required) = (new JsonObject(), new List<string>());
        foreach (var p in target.Parameters.Where(p => p.Kind == ParameterKind.Simple))
        {
            var schema = SchemaOf(op, p);
            if (AboutOf(op, p) is { } text) schema["description"] = text;
            properties[p.Name] = schema;
            if (p.Required) required.Add(p.Name);
        }
        if (target.Body is { } body && ApiSchema.Names(body.Type) is { } names)
        {
            // Verweise auf sich selbst zeigen auf „#/properties/…“, und genau dort stehen die Felder auch hier.
            if (ApiSchema.Of(body.Type, "#") is JsonObject whole && whole["properties"] is JsonObject fields)
            {
                Refine(op, fields);
                foreach (var (name, schema) in fields.ToList()) if (!properties.ContainsKey(name)) { fields.Remove(name); properties[name] = schema; }
            }
            required.AddRange(names.Where(n => op.Needed.Contains(n) && !required.Contains(n, StringComparer.OrdinalIgnoreCase)));
        }
        else if (target.Body is { } open)
        {
            properties[ApiSchema.WholeBody] = ApiSchema.Of(open.Type, "#/properties/" + ApiSchema.WholeBody);
            required.Add(ApiSchema.WholeBody);
        }
        var all = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0) all["required"] = new JsonArray([.. required.Select(r => JsonValue.Create(r))]);
        all["additionalProperties"] = false;
        return all;
    }

    private static JsonObject SchemaOf(Operation op, ApiParameter p)
    {
        var schema = op.Objects.Contains(p.Name) ? new JsonObject { ["type"] = "object" } : ApiSchema.Simple(p);
        if (op.Choices.TryGetValue(p.Name, out var values)) schema["enum"] = new JsonArray([.. values.Select(v => JsonValue.Create(v))]);
        if (p.Default is not null && p.Default is string or bool or int) schema["default"] = JsonSerializer.SerializeToNode(p.Default, p.Default.GetType());
        return schema;
    }

    private static string? AboutOf(Operation op, ApiParameter p) => (op.Described.GetValueOrDefault(p.Name) ?? ApiWords.About.GetValueOrDefault(p.Name)) is { } text ? Say(text) : null;

    private static string NameOf(Type type)
    {
        if (ApiParameters.ItemOf(type) is { } item) return NameOf(item) + "List";
        if (type.IsGenericType) return type.Name.Split('`')[0] + string.Concat(type.GetGenericArguments().Select(NameOf));
        // Viele Seiten nennen ihre Eingabe gleich, die Seite davor macht den Namen eindeutig.
        return (type.DeclaringType is { } outer ? NameOf(outer).Replace("Model", "", StringComparison.Ordinal) : "") + (type.DeclaringType is null && type.Namespace?.StartsWith("Bastion.Server.Pages", StringComparison.Ordinal) == true ? type.Namespace.Split('.')[^1] : "") + type.Name;
    }
}
