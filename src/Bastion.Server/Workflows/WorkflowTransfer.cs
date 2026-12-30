using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Bastion.Server.Sharing;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Workflows als Datei, mit Namen statt Kennungen. Kennwörter und Schlüssel stehen nie darin.</summary>
public static class WorkflowTransfer
{
    public const string Format = "bastion-workflows";
    public const int MaxBytes = 5_000_000, MaxItems = 200;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public sealed record Item(Guid Key, string Kind, string Name, string Description, List<string>? Tags, int Minutes, WorkflowDefinition Definition);
    public sealed record File(string Format, int Version, List<Item>? Workflows);

    private static readonly HashSet<string> References = ["job", "script", "field", "site", "role", "user", "workflow", "block", "assignment", "controller"];
    private static string KindOf(string type) => type switch { "assignment" => "rule", "controller" => "agent", _ => type };

    /// <param name="share">Für die Community: Kunden, Geräte, Personen, Webadressen und Werte von Variablen fallen weg.</param>
    /// <returns>Die Beschreibung und was herausgenommen wurde.</returns>
    public static (Item Item, List<string> Removed) Out(WorkflowEntity w, PortableNames names, bool share)
    {
        var d = WorkflowDefinition.Parse(w.DefinitionJson);
        List<string> gone = [];
        void Fields(WorkflowKind? kind, Dictionary<string, string> with)
        {
            foreach (var f in kind?.Fields ?? [])
            {
                if (with.GetValueOrDefault(f.Key) is not { Length: > 0 } value) continue;
                if (f.Type == "secret") { gone.Add($"{kind!.Label}: {f.Label}"); with.Remove(f.Key); }
                else if (f.Type == "values") with[f.Key] = Values(value, share, gone, kind!.Ready);
                else if (References.Contains(f.Type))
                {
                    if (share && f.Type is "site" or "user" or "role" or "controller") { gone.Add($"{kind!.Label}: {f.Label}"); with.Remove(f.Key); }
                    else with[f.Key] = names.Of(KindOf(f.Type), value) ?? "";
                }
                else if (share && kind!.Key == WorkflowCatalog.Web && f.Key == "url") { gone.Add("Webadresse"); with[f.Key] = "https://beispiel.example/" + PortableNames.Blank; }
                else if (share && kind!.Key == WorkflowCatalog.Any && f.Key == "args") { gone.Add($"{kind.Label}: {f.Label}"); with.Remove(f.Key); }
                else if (share && f.Type == "package" && (value.StartsWith("own:", StringComparison.Ordinal) || Packages.SoftwareSets.Is(value))) { gone.Add($"{kind!.Label}: {f.Label}"); with.Remove(f.Key); }
            }
        }
        foreach (var t in d.Triggers) Fields(WorkflowCatalog.TriggerOf(t.Kind), t.With);
        gone.AddRange(names.Out(d.If, share).Select(_ => "Werte in Bedingungen"));
        foreach (var s in d.Steps) { Fields(WorkflowCatalog.StepOf(s.Kind), s.With); gone.AddRange(names.Out(s.If, share).Select(_ => "Werte in Bedingungen")); s.Confirmed = false; }
        foreach (var v in d.Variables)
        {
            if (v.Customers.Count > 0) gone.Add($"Variable „{v.Name}“ je Kunde");
            v.Customers = [];
            if (share && v.Value.Length > 0) { gone.Add($"Wert der Variable „{v.Name}“"); v.Value = ""; }
        }
        return (new(w.Key, w.Kind, w.Name, w.Description, w.Tags.Count > 0 ? w.Tags : null, w.Minutes, d), [.. gone.Distinct()]);
    }

    /// <summary>Kennwörter und beim Teilen auch feste Werte in den Eingaben eines Skripts.</summary>
    internal static string Values(string json, bool share, List<string> gone, Blocks.DeviceBlock? block = null)
    {
        var values = Library.ScriptIndex.Parse(json);
        foreach (var (key, v) in values.ToList())
        {
            // Schalter und Auswahl einer fertigen Aktion verraten nichts, Freitext und Dateien schon.
            if (block?.Script.Definition!.Inputs.FirstOrDefault(i => i.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) is { Type: Library.ScriptTypes.Bool or Library.ScriptTypes.Choice or Library.ScriptTypes.Number }) continue;
            if (block is not null && key.Equals("dateien", StringComparison.OrdinalIgnoreCase)) { gone.Add($"{block.Label}: {key}"); values.Remove(key); continue; }
            if (Library.ScriptVault.Sealed(v.Value) || v.Mode == Library.ScriptValue.Field || share && v.Value.Length > 0 && !v.Value.StartsWith('{')) { gone.Add($"Skript, Eingabe „{key}“"); values.Remove(key); }
        }
        return values.Count == 0 ? "{}" : Library.ScriptIndex.Write(values);
    }

    public static string Write(IEnumerable<Item> items) => JsonSerializer.Serialize(new File(Format, 1, [.. items]), Options);

    public static (File? File, string? Problem) Parse(string json)
    {
        try
        {
            if (JsonSerializer.Deserialize<File>(json, Options) is not { Format: Format, Workflows: { Count: > 0 } list } file) return (null, "Das ist keine Datei mit Workflows aus Bastion.");
            if (file.Version > 1) return (null, "Die Datei kommt aus einer neueren Bastion-Version. Bitte zuerst Bastion aktualisieren.");
            return list.Count > MaxItems ? (null, $"Höchstens {MaxItems} Workflows auf einmal.") : list.Exists(i => i is null || string.IsNullOrWhiteSpace(i.Name) || i.Definition is null) ? (null, "Die Datei ist beschädigt.") : (file, null);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return (null, "Die Datei lässt sich nicht lesen."); }
    }

    /// <summary>Macht aus Namen wieder Kennungen.</summary>
    /// <param name="inside">Kennungen der Workflows und Bausteine aus derselben Datei, nach Namen.</param>
    /// <returns>Was es hier nicht gibt.</returns>
    public static List<string> In(WorkflowDefinition d, PortableNames names, IReadOnlyDictionary<string, Guid> inside)
    {
        List<string> missing = [];
        void Fields(WorkflowKind? kind, Dictionary<string, string> with)
        {
            foreach (var f in kind?.Fields ?? [])
            {
                if (!References.Contains(f.Type) || with.GetValueOrDefault(f.Key) is not { Length: > 0 } name) continue;
                var id = f.Type is "workflow" or "block" && inside.TryGetValue(name, out var own) ? own.ToString() : names.Find(KindOf(f.Type), name);
                if (id is null) { missing.Add($"{kind!.Label}: „{name}“"); with.Remove(f.Key); } else with[f.Key] = id;
            }
        }
        foreach (var t in d.Triggers) Fields(WorkflowCatalog.TriggerOf(t.Kind), t.With);
        missing.AddRange(names.In(d.If));
        foreach (var s in d.Steps) { Fields(WorkflowCatalog.StepOf(s.Kind), s.With); missing.AddRange(names.In(s.If)); }
        return [.. missing.Distinct()];
    }
}
