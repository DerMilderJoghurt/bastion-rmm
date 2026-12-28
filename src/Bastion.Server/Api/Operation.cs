using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Api;

/// <summary>Womit ein Aufruf der API erledigt wird.</summary>
public abstract record ApiTarget;
/// <summary>Ein Handler einer Seite, genau wie beim Klick darauf.</summary>
/// <param name="Page">Pfad der Seite, zum Beispiel „/Devices/Details“.</param>
/// <param name="Handler">Name ohne „OnPost“, leer für den Handler ohne Namen.</param>
public sealed record PageTarget(string Page, string Handler, string Verb) : ApiTarget;
/// <summary>Ein vorhandener Weg, den auch die Weboberfläche benutzt.</summary>
public sealed record RouteTarget(string Pattern, string Verb) : ApiTarget;
/// <summary>Eine eigene Abfrage, die es nur für die API gibt.</summary>
public sealed record QueryTarget(Delegate Run) : ApiTarget;
/// <summary>Die Werte aller Formulare einer Seite, also ihre Einstellungen.</summary>
public sealed record FormsTarget(string Page) : ApiTarget;

/// <summary>Ein zusätzliches Feld, das ein Handler selbst aus dem Formular liest.</summary>
public sealed record ExtraField(string Name, Type Type, bool Required);

/// <summary>Eine Funktion der API. Daraus entstehen der Weg unter /api/v1, seine Beschreibung in Swagger und was der MCP-Server darüber weiß.</summary>
public sealed partial class Operation(string method, string path, string id, string tag, string summary, ApiTarget target)
{
    public string Method { get; } = method;
    /// <summary>Weg hinter /api/v1.</summary>
    public string Path { get; } = path;
    /// <summary>Kurzer eindeutiger Name in Kleinbuchstaben.</summary>
    public string Id { get; } = id;
    public string Tag { get; } = tag;
    /// <summary>Was sie tut, auf Deutsch. Die Übersetzung steht in Languages/*.json.</summary>
    public string Summary { get; } = summary;
    public ApiTarget Target { get; } = target;
    public bool Reads => Method == "GET";

    /// <summary>Recht, das dafür nötig ist. Geprüft wird es dort, wo auch die Oberfläche prüft, hier steht es zum Nachlesen.</summary>
    public string? Permission { get; private set; }
    public string? Note { get; private set; }
    /// <summary>Löscht oder überschreibt etwas, das sich nicht zurückholen lässt.</summary>
    public bool Danger { get; private set; }
    /// <summary>Gibt es nicht unter /api/v1, weil dort niemand zustimmen kann (ab 0.96.0).</summary>
    public bool Mcp { get; private set; }
    /// <summary>Feste Werte, die der Aufrufer nicht angibt, etwa die Bestätigung.</summary>
    public Dictionary<string, JsonNode?> Fixed { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Hidden { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> NotRequired { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Needed { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Name in der API → Name im Handler.</summary>
    public Dictionary<string, string> Renamed { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Described { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string[]> Choices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Objects { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Listen, die der Handler nicht mit Kommas erwartet: eine Angabe je Zeile, oder Einträge mit diesen Feldern.</summary>
    public HashSet<string> ByLine { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string[]> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ExtraField> Fields { get; } = [];
    /// <summary>Angabe in der API → Feld im Körper, das genauso heißt wie ein Teil des Weges.</summary>
    public Dictionary<string, string> Inside { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Eigenschaften der Seite, die der Handler aus dem Formular liest. Leer = alle, null = er liest keine.</summary>
    public string[]? BoundNames { get; private set; }
    /// <summary>Fehlende Angaben kommen aus dem Formular der Seite. So ändert ein Aufruf nur, was er nennt.</summary>
    public bool Merges { get; private set; }
    /// <summary>Reiter der Seite, auf dem das Formular steht.</summary>
    public string? Tab { get; private set; }
    /// <summary>Fehlende Angaben kommen aus dem gelesenen Stand.</summary>
    public Func<object, JsonObject, object?>? State { get; private set; }
    /// <summary>Handler, der den Stand dazu liest.</summary>
    public string StateHandler { get; private set; } = "";
    /// <summary>Was die Antwort enthält: aus der geladenen Seite oder aus ihrem JSON.</summary>
    public Func<object, object?>? Shape { get; private set; }
    public Func<JsonNode, JsonNode?>? Trim { get; private set; }
    /// <summary>Der Handler liest die Datei aus dem Körper der Anfrage und nicht aus einem Formular.</summary>
    public bool RawBody { get; private set; }
    /// <summary>Die Antwort ist eine Datei.</summary>
    public bool Download { get; private set; }

    [GeneratedRegex(@"\{(\w+)\}")] private static partial Regex Slots();
    public IReadOnlyList<string> PathNames { get; } = [.. Slots().Matches(path).Select(m => m.Groups[1].Value)];

    public string HandlerName(string name) => Renamed.GetValueOrDefault(name, name);

    // ---- Beschreiben ----
    public Operation Needs(string permission) { Permission = permission; return this; }
    public Operation Hint(string note) { Note = note; return this; }
    public Operation OnlyMcp() { Mcp = true; return this; }
    public Operation Risky() { Danger = true; return this; }
    public Operation With(string name, object? value) { Fixed[name] = JsonValue.Create(value); return this; }
    public Operation Hide(params string[] names) { Hidden.UnionWith(names); return this; }
    public Operation Optional(params string[] names) { NotRequired.UnionWith(names); return this; }
    public Operation Require(params string[] names) { Needed.UnionWith(names); return this; }
    public Operation Rename(string api, string handler) { Renamed[api] = handler; return this; }
    public Operation About(string name, string text) { Described[name] = text; return this; }
    public Operation OneOf(string name, params string[] values) { Choices[name] = values; return this; }
    /// <summary>Der Handler liest JSON-Text, in der API steht dort ein Objekt.</summary>
    public Operation Json(string name) { Objects.Add(name); return this; }
    public Operation Lines(string name) { ByLine.Add(name); return this; }
    public Operation EachWith(string name, params string[] fields) { Entries[name] = fields; return this; }
    public Operation Field<T>(string name, bool required = false) { Fields.Add(new(name, typeof(T), required)); return this; }
    /// <summary>Liest den gespeicherten Stand, auf Wunsch live vom Gerät (ab 0.106.0). Was live kommt, ersetzt den gespeicherten Stand.</summary>
    public Operation Fresh() => Field<bool>("refresh").Optional("refresh").About("refresh", "true fragt das Gerät live und ersetzt damit den gespeicherten Stand, sonst kommt der gespeicherte Stand. Ist das Gerät offline, kommt immer der gespeicherte.");
    /// <summary>„id“ steht bei manchen Handlern im Weg und im Körper für Verschiedenes. In der API heißt das im Körper dann <paramref name="name"/>.</summary>
    public Operation Into<T>(string name, string field) { Inside[name] = field; Hidden.Add(field); return Field<T>(name, PathNames.Contains(name) || Needed.Contains(name)); }
    public Operation Bound(params string[] names) { BoundNames = names; return this; }
    public Operation Merge(string? tab = null) { (Merges, Tab) = (true, tab); return this; }
    public Operation Current<TModel>(Func<TModel, object?> state, string handler = "") where TModel : PageModel { (State, StateHandler) = ((m, _) => state((TModel)m), handler); return this; }
    /// <param name="state">Bekommt auch die Angaben des Aufrufs, um unter mehreren die richtige zu finden.</param>
    public Operation Current<TModel>(Func<TModel, JsonObject, object?> state) where TModel : PageModel { State = (m, args) => state((TModel)m, args); return this; }
    /// <param name="state">Bekommt das JSON, mit dem der Handler antwortet.</param>
    public Operation CurrentJson(string handler, Func<JsonNode, JsonObject, JsonNode?> state) { (State, StateHandler) = ((m, args) => state((JsonNode)m, args), handler); return this; }
    public Operation Show<TModel>(Func<TModel, object?> shape) where TModel : PageModel { Shape = m => shape((TModel)m); return this; }
    public Operation Cut(Func<JsonNode, JsonNode?> trim) { Trim = trim; return this; }
    public Operation Raw() { RawBody = true; return this; }
    public Operation File() { Download = true; return this; }
}
