using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.NetworkDevices;

namespace Bastion.Server.Assignments;

/// <summary>
/// Knoten im Filterbaum einer Zuweisungs-Regel (ab 0.28.0). Ein Knoten ist entweder eine Gruppe
/// (<see cref="Items"/> gesetzt, <see cref="Op"/> „and“ oder „or“) oder eine Bedingung
/// (<see cref="Field"/>, <see cref="Cmp"/>, <see cref="Value"/>).
/// </summary>
public sealed class FilterNode
{
    public string? Op { get; set; }
    public List<FilterNode>? Items { get; set; }
    public string? Field { get; set; }
    public string? Cmp { get; set; }
    public string? Value { get; set; }
    /// <summary>Nur bei „Software mit Version“: die Version, mit der verglichen wird.</summary>
    public string? Version { get; set; }
    /// <summary>Nur bei „Eigene Felder“: Id des eigenen Felds.</summary>
    public string? Key { get; set; }

    [JsonIgnore] public bool IsGroup => Items is not null;

    public static FilterNode EmptyGroup() => new() { Op = "and", Items = [] };

    public IEnumerable<FilterNode> Descendants()
    {
        yield return this;
        foreach (var child in Items ?? [])
            foreach (var n in child.Descendants()) yield return n;
    }
}

/// <summary>Art eines Filterfelds; bestimmt Operatoren und Eingabe im Editor.</summary>
public enum FieldKind { Text, Enum, Bool, List, Tags, Version, Rule, Number, Choice, Date, Custom }

public sealed record FilterField(string Key, string Label, FieldKind Kind, string Placeholder, string[]? Options = null);

public sealed record FilterOperator(string Key, string Label, bool NeedsValue = true, bool MultiValue = false);

/// <summary>Felder und Operatoren, die der Editor anbietet und der Server auswertet.</summary>
public static class AssignmentFilter
{
    public const int MaxDepth = 8;
    public const int MaxNodes = 300;
    public const int MaxValue = 500;

    public static readonly IReadOnlyList<FilterField> Fields =
    [
        new("name", "Gerätename", FieldKind.Text, "Gerätename"),
        new("class", "Geräteklasse", FieldKind.Enum, "", ["Mac", "Linux", "Workstation", "Server", NetworkDeviceKinds.Class]),
        new("category", "Netzwerkgerät-Kategorie", FieldKind.Enum, "", NetworkDeviceKinds.All.Select(k => k.Label).ToArray()),
        new("os", "Betriebssystem", FieldKind.Text, "z. B. Windows Server 2022"),
        new("manufacturer", "Hersteller", FieldKind.Text, "Hersteller"),
        new("model", "Modell", FieldKind.Text, "Modell"),
        new("laptop", "Ist Laptop", FieldKind.Bool, ""),
        new("vm", "Virtuelle Maschine", FieldKind.Bool, ""),
        new("software", "Anwendung", FieldKind.List, "Name der Anwendung"),
        new("softwareVersion", "Software mit Version", FieldKind.Version, "Name der Anwendung"),
        new("service", "Dienstname", FieldKind.List, "Dienstname oder Anzeigename"),
        new("role", "Rolle / Feature", FieldKind.List, "z. B. AD-Domain-Services oder Hyper-V"),
        new("ou", "AD-Organisationseinheit (OU)", FieldKind.Text, "z. B. OU=Clients,DC=firma,DC=local"),
        new("domain", "Domäne / Arbeitsgruppe", FieldKind.Text, "Domäne"),
        new("id", "Geräte-ID", FieldKind.Text, "Geräte-ID"),
        new("tags", "Geräte-Tags", FieldKind.Tags, "Tag"),
        new("customer", "Kundenname", FieldKind.Text, "Kunde"),
        new("customerNumber", "Kundennummer", FieldKind.Text, "Kundennummer"),
        new("customerTags", "Kunden-Tags", FieldKind.Tags, "Tag des Kunden"),
        new("site", "Standort-Name", FieldKind.Text, "Standort"),
        new("rule", "Mitglied von Regel", FieldKind.Rule, ""),
        new("ruleName", "Name der Zuweisung", FieldKind.Text, "Name einer anderen Regel"),
        new("custom", "Eigene Felder", FieldKind.Custom, "Wert"),
    ];


    private static readonly FilterOperator Eq = new("eq", "ist gleich"), Neq = new("neq", "ist nicht gleich"),
        In = new("in", "ist eines von", MultiValue: true), NotIn = new("notin", "ist keines von", MultiValue: true),
        Contains = new("contains", "enthält"), NotContains = new("notcontains", "enthält nicht"),
        Starts = new("starts", "beginnt mit"), Ends = new("ends", "endet auf"),
        NotStarts = new("notstarts", "beginnt nicht mit"), NotEnds = new("notends", "endet nicht auf"),
        Empty = new("empty", "ist leer", NeedsValue: false), NotEmpty = new("notempty", "ist nicht leer", NeedsValue: false);

    public static readonly IReadOnlyDictionary<FieldKind, FilterOperator[]> Operators = new Dictionary<FieldKind, FilterOperator[]>
    {
        [FieldKind.Text] = [Eq, Neq, In, NotIn, Contains, NotContains, Starts, Ends, NotStarts, NotEnds, Empty, NotEmpty],
        [FieldKind.List] = [Eq, Neq, In, NotIn, Contains, NotContains, Starts, Ends, NotStarts, NotEnds, Empty, NotEmpty],
        [FieldKind.Enum] = [Eq, Neq],
        [FieldKind.Bool] = [new("eq", "ist")],
        [FieldKind.Tags] = [new("contains", "enthält"), new("notcontains", "enthält nicht"), In, NotIn, Empty, NotEmpty],
        [FieldKind.Version] = [new("eq", "Version ist gleich"), new("neq", "Version ist nicht gleich"), new("ge", "Version mindestens"),
            new("gt", "Version neuer als"), new("le", "Version höchstens"), new("lt", "Version älter als"), new("any", "in beliebiger Version", NeedsValue: false)],
        [FieldKind.Rule] = [new("eq", "ist Mitglied von"), new("neq", "ist nicht Mitglied von")],
        [FieldKind.Number] = [Eq, Neq, new("gt", "größer als"), new("ge", "mindestens"), new("lt", "kleiner als"), new("le", "höchstens"), Empty, NotEmpty],
        [FieldKind.Choice] = [Eq, Neq, In, NotIn, Empty, NotEmpty],
        [FieldKind.Date] = [new("eq", "am"), new("neq", "nicht am"), new("gt", "nach"), new("ge", "ab"), new("lt", "vor"), new("le", "bis"), Empty, NotEmpty],
        [FieldKind.Custom] = [],
    };

    private static readonly Dictionary<string, FilterField> ByKey = Fields.ToDictionary(f => f.Key);

    public static FilterField? Find(string? key) => key is null ? null : ByKey.GetValueOrDefault(key);

    public static FilterOperator? FindOperator(FieldKind kind, string? cmp) => Operators[kind].FirstOrDefault(o => o.Key == cmp);

    /// <summary>Filterart eines eigenen Felds nach seinem Typ.</summary>
    public static FieldKind KindOfCustom(string? type) => type switch
    {
        "number" => FieldKind.Number, "bool" => FieldKind.Bool, "list" => FieldKind.Choice, "date" => FieldKind.Date, _ => FieldKind.Text,
    };

    public static FilterNode Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return FilterNode.EmptyGroup();
        try { return JsonSerializer.Deserialize<FilterNode>(json, JsonSerializerOptions.Web) ?? FilterNode.EmptyGroup(); }
        catch (JsonException) { return FilterNode.EmptyGroup(); }
    }

    public static string Serialize(FilterNode node)
        => JsonSerializer.Serialize(node, new JsonSerializerOptions(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });

    /// <summary>
    /// Prüft und bereinigt einen Filterbaum aus dem Browser. Wirft <see cref="ArgumentException"/> mit einer
    /// Meldung für die Oberfläche, wenn er unbrauchbar ist. Die Wurzel ist immer eine Gruppe.
    /// </summary>
    public static FilterNode Sanitize(FilterNode? root, IReadOnlyDictionary<Guid, string>? customTypes = null)
    {
        var count = 0;
        FilterNode Clean(FilterNode n, int depth)
        {
            if (++count > MaxNodes) throw new ArgumentException($"Der Filter hat zu viele Einträge (höchstens {MaxNodes}).");
            if (n.IsGroup || depth == 0)
            {
                if (depth >= MaxDepth) throw new ArgumentException($"Gruppen lassen sich höchstens {MaxDepth} Ebenen tief verschachteln.");
                return new FilterNode
                {
                    Op = n.Op == "or" ? "or" : "and",
                    Items = (n.Items ?? []).Select(c => Clean(c, depth + 1)).ToList(),
                };
            }
            var field = Find(n.Field) ?? throw new ArgumentException($"Unbekanntes Filterfeld „{n.Field}“.");
            var kind = field.Kind;
            string? key = null;
            if (kind == FieldKind.Custom)
            {
                // Noch kein (oder ein gelöschtes) Feld gewählt: Bedingung bleibt stehen und trifft nichts.
                if (Guid.TryParse(n.Key, out var fid) && customTypes is not null && customTypes.TryGetValue(fid, out var type))
                {
                    kind = KindOfCustom(type);
                    key = fid.ToString();
                }
                else kind = FieldKind.Text;
            }
            var op = FindOperator(kind, n.Cmp) ?? throw new ArgumentException($"Der Vergleich „{n.Cmp}“ passt nicht zu „{field.Label}“.");
            var value = (n.Value ?? "").Trim();
            if (value.Length > MaxValue) value = value[..MaxValue];
            var version = (n.Version ?? "").Trim();
            if (version.Length > 64) version = version[..64];
            return new FilterNode
            {
                Field = field.Key,
                Cmp = op.Key,
                Value = op.NeedsValue || field.Kind == FieldKind.Version ? value : null,
                Version = field.Kind == FieldKind.Version && op.NeedsValue ? version : null,
                Key = key,
            };
        }
        return Clean(root ?? FilterNode.EmptyGroup(), 0);
    }

    /// <summary>Werte für „ist eines von“: getrennt durch Komma, Semikolon oder Zeilenumbruch.</summary>
    public static string[] SplitValues(string? value)
        => (value ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Editor-Katalog für den Browser.</summary>
    public static object Catalog() => new
    {
        fields = Fields.Select(f => new { key = f.Key, label = f.Label, kind = f.Kind.ToString().ToLowerInvariant(), placeholder = f.Placeholder, options = f.Options }),
        operators = Operators.ToDictionary(kv => kv.Key.ToString().ToLowerInvariant(),
            kv => kv.Value.Select(o => new { key = o.Key, label = o.Label, needsValue = o.NeedsValue, multi = o.MultiValue })),
    };

    public static readonly IReadOnlyDictionary<string, (string Label, string Description)> Types = new Dictionary<string, (string, string)>
    {
        ["patch"] = ("Patch", "Windows-Updates, Updates von Drittanbieter-Software und das Verteilen von Softwarepaketen."),
        ["monitoring"] = ("Monitoring", "Legt fest, auf welchen Geräten Checks und Check-Pakete laufen."),
        ["antivirus"] = ("Antivirus", "Legt fest, welche Antivirus-Richtlinie für die Geräte gilt."),
        ["job"] = ("Job", "Geplante Aufgaben wie Neustart, Skript oder Inventar, einmalig oder wiederkehrend."),
        ["maintenance"] = ("Wartungsmodus", "Legt fest, für welche Geräte geplante Wartungsfenster gelten (keine Alarme in der Zeit)."),
        ["agent"] = ("Agent-Updates", "Legt fest, wann welche Geräte eine neue Agent-Version bekommen (Einstellungen → Agent-Version)."),
        ["packages"] = ("Paketquellen", "Legt fest, auf welchen Geräten eine Paketquelle gilt (Einstellungen → Paketquellen)."),
        ["interface"] = ("Agent-Oberfläche", "Legt fest, auf welchen Geräten das Symbol und das Agent-Fenster zu sehen sind (Einstellungen → Agent-Oberfläche)."),
        ["passwords"] = ("Admin-Kennwörter", "Legt fest, auf welchen Geräten Bastion ein Admin-Konto verwaltet und wie oft sein Kennwort wechselt (Einstellungen → Admin-Kennwörter)."),
        ["remote"] = ("Fernwartung", "Legt fest, auf welchen Geräten der Benutzer die Fernwartung erlauben muss und die Meldung dazu sieht (Einstellungen → Fernwartung)."),
        ["all"] = ("Alle", "Eine Geräteauswahl für mehrere Bereiche gleichzeitig, z. B. für ein Check-Paket und eine Patch-Richtlinie."),
    };
}
