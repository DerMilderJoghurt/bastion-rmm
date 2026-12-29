using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Server.Languages;

namespace Bastion.Server.Workflows;

/// <summary>Was ein Lauf weiß: Angaben des Auslösers, Eingaben und Ergebnisse. Steht als JSON am Lauf.</summary>
public sealed class WorkflowData
{
    /// <summary>Aus dem Auslöser, zum Beispiel „Check“, „Meldung“ oder „Name“.</summary>
    [AsIs] public Dictionary<string, string> Trigger { get; set; } = [];
    [AsIs] public Dictionary<string, string> Input { get; set; } = [];
    /// <summary>Kennwörter aus dem Formular, verschlüsselt. Am Ende des Laufs leert Bastion sie.</summary>
    [AsIs] public Dictionary<string, string> Secret { get; set; } = [];
    [AsIs] public Dictionary<string, string> Results { get; set; } = [];
    [AsIs] public Dictionary<string, string> Variables { get; set; } = [];
    /// <summary>Alarme des Auslösers, je Eintrag „Check:Gerät“.</summary>
    public List<string> Alarms { get; set; } = [];
    /// <summary>Programmgruppe der Schwachstelle.</summary>
    public string? Group { get; set; }
    public string? Error { get; set; }
    /// <summary>Worauf der jetzige Schritt wartet.</summary>
    public WorkflowPending? Wait { get; set; }
    public int Tries { get; set; }
    /// <summary>Mindestens ein Schritt ist gescheitert, der Lauf ging trotzdem weiter.</summary>
    public bool Hurt { get; set; }

    public string Json() => JsonSerializer.Serialize(this, WorkflowDefinition.Options);
    public static WorkflowData Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? new() : JsonSerializer.Deserialize<WorkflowData>(json, WorkflowDefinition.Options) ?? new(); }
        catch (JsonException) { return new(); }
    }
}

/// <param name="Kind">time, job, script, runs, online, window oder approval.</param>
/// <param name="Until">Danach gibt der Schritt auf.</param>
public sealed record WorkflowPending(string Kind, IReadOnlyList<Guid>? Ids = null, DateTimeOffset? Until = null, DateTimeOffset? Since = null, Guid? Role = null, [property: AsIs] string? Text = null);

/// <summary>Setzt Platzhalter wie {Gerät} ein. Werte kommen von Geräten, Benutzern und fremden Programmen, deshalb wird je nach Ziel passend maskiert.</summary>
public static partial class WorkflowText
{
    public enum Target { Plain, Json, Url }

    [GeneratedRegex(@"\{([\p{L}][\p{L}\p{N}_.\- ]{0,80})\}")]
    private static partial Regex Pattern();

    public static string Fill(string text, Func<string, string?> value, Target target = Target.Plain)
        => Pattern().Replace(text, m => value(m.Groups[1].Value.Trim()) is { } v ? target switch
        {
            Target.Json => JsonSerializer.Serialize(v, Loose)[1..^1],
            Target.Url => Uri.EscapeDataString(v),
            _ => v,
        } : m.Value);

    private static readonly JsonSerializerOptions Loose = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IEnumerable<string> Names(string text) => Pattern().Matches(text).Select(m => m.Groups[1].Value.Trim());

    /// <summary>Vergleich in einer Verzweigung. Zahlen zählen als Zahlen, sonst Text ohne Groß- und Kleinschreibung.</summary>
    public static bool Compare(string left, string? cmp, string right)
    {
        (left, right) = (left.Trim(), right.Trim());
        var (a, b) = (Number(left), Number(right));
        var numbers = a is not null && b is not null;
        var order = numbers ? a!.Value.CompareTo(b!.Value) : string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        return cmp switch
        {
            "eq" => order == 0, "neq" => order != 0, "contains" => left.Contains(right, StringComparison.OrdinalIgnoreCase), "notcontains" => !left.Contains(right, StringComparison.OrdinalIgnoreCase),
            "gt" => numbers && order > 0, "ge" => numbers && order >= 0, "lt" => numbers && order < 0, "le" => numbers && order <= 0, "empty" => left.Length == 0, "notempty" => left.Length > 0, _ => false,
        };
    }

    private static double? Number(string text)
        => double.TryParse(text.Contains('.') ? text : text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    /// <summary>Ein Wert aus der JSON-Ausgabe eines Skripts, zum Beispiel „output.frei“.</summary>
    public static string? Inside(string json, string path)
    {
        try
        {
            var node = JsonNode.Parse(json);
            foreach (var part in path.Split('.'))
                node = node switch
                {
                    JsonObject o => o.FirstOrDefault(p => p.Key.Equals(part, StringComparison.OrdinalIgnoreCase)).Value,
                    JsonArray list when int.TryParse(part, out var i) && i >= 0 && i < list.Count => list[i],
                    _ => null,
                };
            return node switch { null => null, JsonValue v => v.ToString(), _ => node.ToJsonString() };
        }
        catch (JsonException) { return null; }
    }

    public static string Clip(string? text, int most) => text is null ? "" : text.Length <= most ? text : new StringBuilder(text, 0, most - 1, most).Append('…').ToString();
}
