using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Bastion.Server.Customers;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Community;

/// <summary>Problem beim Teilen oder Übernehmen, schon als Satz für die Oberfläche.</summary>
public class ShareException(string message) : Exception(message);

/// <summary>Das Issue gibt es auf GitHub nicht (mehr).</summary>
public sealed class ShareGoneException(string message) : ShareException(message);

/// <summary>Eine Art, die sich teilen lässt.</summary>
/// <param name="One">Einzahl, <paramref name="Many"/> Mehrzahl.</param>
/// <param name="View">Recht zum Ansehen hier, <paramref name="Edit"/> zum Anlegen beim Übernehmen.</param>
/// <param name="Place">Seite, auf der man sie hier findet. {0} ist die Kennung.</param>
public sealed record ShareKind(string Key, string One, string Many, string View, string Edit, string Place, string Icon);

/// <summary>Ein Teil eines Eintrags, zum Beispiel ein Skript, das ein Job braucht.</summary>
public sealed record SharePart(Guid Id, string Kind, [property: AsIs] string Name, [property: AsIs] string Description, JsonObject Content);

/// <summary>Ein geteilter Eintrag. So steht er in der Community, in einer Sammlung und in einer Datei.</summary>
/// <param name="Id">Bleibt über alle Fassungen gleich.</param>
/// <param name="News">„Was ist neu“ in dieser Fassung.</param>
/// <param name="Content">Inhalt je nach Art. Verweise stehen als „@art:Name“ darin.</param>
/// <param name="Systems">Schlüssel aus <see cref="ShareKinds.Systems"/> oder der Name eines Systems, das jemand in der Community angelegt hat. Damit wird nur beschrieben und gefiltert.</param>
/// <param name="Category">Schlüssel einer Kategorie der Community oder der Name einer neuen, null = keine.</param>
/// <param name="Parts">Mitgelieferte Teile, was andere brauchen, steht vor ihnen.</param>
public sealed record ShareEntry(string Format, int Schema, Guid Id, string Kind, [property: AsIs] string Name, [property: AsIs] string Description, [property: AsIs] string Vendor, IReadOnlyList<string> Systems, [property: AsIs] IReadOnlyList<string> Tags,
    [property: AsIs] string News, string Bastion, JsonObject Content, IReadOnlyList<SharePart> Parts, int Version = 0, [property: AsIs] string? Category = null)
{
    public const string FormatName = "bastion-community";
    public const int SchemaNow = 1, MaxBytes = 3_000_000, MaxParts = 40, MaxName = 120, MaxDescription = 2000, MaxNews = 500;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Pretty = new(Json) { WriteIndented = true };

    public string Write(bool pretty = false) => JsonSerializer.Serialize(this, pretty ? Pretty : Json);

    /// <summary>Prüfsumme über alles, was zählt. Die Nummer der Fassung und „Was ist neu“ gehören nicht dazu.</summary>
    public string Hash() => HashOf((this with { Version = 0, News = "", Bastion = "" }).Write());
    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Liest einen fremden Eintrag. Unbekanntes fällt weg, Texte werden gekürzt.</summary>
    /// <exception cref="ShareException">Wenn es kein Eintrag ist.</exception>
    public static ShareEntry Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new ShareException("Der Eintrag ist zu groß.");
        ShareEntry? e;
        try { e = JsonSerializer.Deserialize<ShareEntry>(json, Json); }
        catch (Exception x) when (x is JsonException or NotSupportedException) { throw new ShareException("Das ist kein Eintrag aus Bastion oder er ist beschädigt."); }
        if (e is null || e.Format != FormatName || e.Id == Guid.Empty) throw new ShareException("Das ist kein Eintrag aus Bastion oder er ist beschädigt.");
        if (e.Schema > SchemaNow || ShareKinds.Find(e.Kind) is null || (e.Parts ?? []).Any(p => p is null || ShareKinds.Find(p.Kind) is null)) throw new ShareException("Der Eintrag kommt aus einer neueren Bastion-Version. Bitte zuerst Bastion aktualisieren.");
        if (e.Parts?.Count > MaxParts) throw new ShareException($"Ein Paket kann höchstens {MaxParts} Teile haben.");
        e = e with
        {
            Name = Line(e.Name, MaxName), Description = Block(e.Description, MaxDescription), Vendor = Line(e.Vendor, 60), News = Block(e.News, MaxNews), Bastion = Line(e.Bastion, 20), Systems = ShareKinds.CleanSystems(e.Systems), Category = CommunityCategories.CleanName(e.Category),
            Tags = CleanTags(e.Tags), Content = e.Content ?? [], Version = Math.Max(0, e.Version),
            Parts = [.. (e.Parts ?? []).Select(p => p with { Name = Line(p.Name, MaxName), Description = Block(p.Description, MaxDescription), Content = p.Content ?? [] })],
        };
        return e.Name.Length == 0 || e.Parts.Any(p => p.Name.Length == 0) ? throw new ShareException("Dem Eintrag fehlt der Name.") : e;
    }

    public static List<string> CleanTags(IEnumerable<string>? tags) => [.. (tags ?? []).Select(t => Line(t, 30)).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(8)];
    public static string Line(string? text, int max) => Validation.Clean(CleanText.Of(text ?? ""), max);
    public static string Block(string? text, int max)
    {
        var clean = new string([.. (CleanText.Of(text ?? "") ?? "").ReplaceLineEndings("\n").Where(c => c is '\n' or '\t' || !char.IsControl(c))]).Trim();
        return clean.Length > max ? clean[..max] : clean;
    }

    /// <summary>Alle Texte samt Weg dorthin, für Prüfung und Vergleich.</summary>
    public static IEnumerable<(string Path, string Text)> Texts(JsonNode? node, string path = "") => node switch
    {
        JsonObject o => o.SelectMany(p => Texts(p.Value, path.Length == 0 ? p.Key : $"{path} › {p.Key}")),
        JsonArray a => a.SelectMany((x, i) => Texts(x, $"{path} {i + 1}")),
        JsonValue v => [(path, v.TryGetValue(out string? s) ? s : v.ToJsonString())],
        _ => [],
    };

    /// <summary>Lesbare Fassung zum Ansehen und Vergleichen: je Zeile eine Angabe, lange Texte im Ganzen.</summary>
    public string Readable()
    {
        var text = new StringBuilder();
        void Add(string label, string value) { if (value.Length > 0) text.Append(Languages.Texts.Say(label)).Append(": ").Append(value).Append('\n'); }
        Add("Name", Name); Add("Beschreibung", Description); Add("Hersteller", Vendor); Add("Systeme", string.Join(", ", Systems)); Add("Tags", string.Join(", ", Tags));
        Lines(text, Content);
        foreach (var p in Parts) { text.Append("\n── ").Append(Languages.Texts.Say(ShareKinds.Find(p.Kind)!.One)).Append(" „").Append(p.Name).Append("“\n"); Lines(text, p.Content); }
        return text.ToString();
    }
    private static void Lines(StringBuilder to, JsonNode content)
    {
        foreach (var (path, value) in Texts(content))
            if (value.Contains('\n')) to.Append(path).Append(":\n").Append(value.ReplaceLineEndings("\n").TrimEnd()).Append('\n'); else if (value.Length > 0) to.Append(path).Append(": ").Append(value).Append('\n');
    }
}

/// <summary>Alles, was sich teilen lässt. Nie dabei: eigene Installationspakete, MIB-Dateien, Rollen und Zugangsdaten.</summary>
public static class ShareKinds
{
    public const string Script = "script", Workflow = "workflow", Assignment = "assignment", Job = "job", CheckPackage = "checkpackage", Snmp = "snmp", Command = "command", OpnSense = "opnsense", MikroTik = "mikrotik",
        Programs = "programs", Patch = "patch", Fields = "fields", Language = "language", View = "view", Message = "message", Network = "network", Bundle = "bundle";

    public static readonly IReadOnlyList<ShareKind> All =
    [
        new(Script, "Skript", "Skripte", Permissions.LibraryView, Permissions.LibraryImport, "/library?script={0}", "M4 5h16v14H4zM8 9l3 3-3 3M13 15h4"),
        new(Workflow, "Workflow", "Workflows", Permissions.WorkflowsView, Permissions.WorkflowsEdit, "/workflows/{0}", "M4 4h6v6H4zM14 14h6v6h-6zM7 10v7h7"),
        new(Assignment, "Zuweisung", "Zuweisungen", Permissions.AssignmentsView, Permissions.AssignmentsEditImport, "/assignments/{0}", "M4 6h10M4 12h16M4 18h10M17 3l3 3-3 3M17 15l3 3-3 3"),
        new(Job, "Job", "Jobs", Permissions.JobsView, Permissions.JobsManageEdit, "/jobs?job={0}", "M13 2L4 14h7l-1 8 9-12h-7z"),
        new(CheckPackage, "Check-Paket", "Check-Pakete", Permissions.ChecksViewPackages, Permissions.ChecksEditPackages, "/check-packages/{0}", "M12 3l8 4.5v9L12 21l-8-4.5v-9zM8.5 12l2.5 2.5 4.5-5"),
        new(Snmp, "SNMP-Vorlage", "SNMP-Vorlagen", Permissions.LibraryView, Permissions.LibrarySnmp, "/library/snmp/{0}", "M4 4h16v6H4zM4 14h16v6H4zM8 7h.01M8 17h.01"),
        new(Command, "KI-Befehl", "KI-Befehle", Permissions.CommandsView, Permissions.CommandsManageEdit, "/ai-commands", "M12 3l1.9 5.6L19.5 10.5l-5.6 1.9L12 18l-1.9-5.6L4.5 10.5l5.6-1.9z"),
        new(OpnSense, "OPNsense-Vorlage", "OPNsense-Vorlagen", Permissions.OpnSenseManageTemplates, Permissions.OpnSenseManageTemplates, "/opnsense?tab=templates", "M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z"),
        new(MikroTik, "MikroTik-Vorlage", "MikroTik-Vorlagen", Permissions.MikroTikCommandTemplates, Permissions.MikroTikCommandTemplates, "/mikrotik?tab=templates", "M3 13h18v6H3zM7 16h.01M11 16h.01M7 13V6M17 13V6"),
        new(Programs, "Programm-Konfiguration", "Programm-Konfigurationen", Permissions.UpdatesViewCatalog, Permissions.PatchingManageConfigs, "/patch-management/packages", "M4 7l8-4 8 4v10l-8 4-8-4zM4 7l8 4 8-4M12 11v10"),
        new(Patch, "Patch-Richtlinie", "Patch-Richtlinien", Permissions.UpdatesViewRules, Permissions.PatchingManagePolicies, "/patch-management?tab=policies", "M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6zM8.5 12l2.5 2.5 4.5-5"),
        new(Fields, "Eigene Felder", "Eigene Felder", Permissions.CustomFieldsManageView, Permissions.CustomFieldsManageEdit, "/settings/fields", "M4 6h16v4H4zM4 14h10v4H4z"),
        new(Language, "Übersetzung", "Übersetzungen", Permissions.SettingsLanguageView, Permissions.SettingsLanguage, "/settings/language", "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18"),
        new(View, "Filtervorlage", "Filtervorlagen", Permissions.DevicesView, Permissions.DevicesView, "/devices", "M4 5h16l-6 7v6l-4 2v-8z"),
        new(Message, "Nachrichtentext", "Nachrichtentexte", Permissions.DevicesMessageView, Permissions.DevicesMessageOne, "/devices", "M4 5h16v11H9l-5 4zM8 9h8M8 12.5h5"),
        new(Network, "Netzwerkerkennung", "Netzwerkerkennung", Permissions.SettingsNetworkView, Permissions.SettingsNetwork, "/settings/network", "M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM16 16l5 5M8 11h6M11 8v6"),
        new(Bundle, "Paket", "Pakete", "", "", "", "M3 8h18v12H3zM3 8l3-5h12l3 5M12 3v17"),
    ];
    public static ShareKind? Find(string? key) => All.FirstOrDefault(k => k.Key == key);

    public static readonly IReadOnlyDictionary<string, string> Systems = new Dictionary<string, string>
    {
        ["windows"] = "Windows", ["linux"] = "Linux", ["macos"] = "macOS", ["opnsense"] = "OPNsense", ["mikrotik"] = "MikroTik", ["snmp"] = "SNMP-Geräte",
    };
    public const int MaxSystems = 12;
    /// <summary>Feste Systeme als Schlüssel, eigene mit ihrem Namen. Was kein gültiger Name ist, fällt weg.</summary>
    public static List<string> CleanSystems(IEnumerable<string>? systems) => [.. (systems ?? []).Select(s => CommunityCategories.CleanName(s) is { Length: <= 30 } n ? Systems.FirstOrDefault(k => k.Key.Equals(n, StringComparison.OrdinalIgnoreCase) || k.Value.Equals(n, StringComparison.OrdinalIgnoreCase)).Key ?? n : null).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxSystems)];
}
