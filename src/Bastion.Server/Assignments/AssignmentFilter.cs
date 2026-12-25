using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Bastion.Server.NetworkDevices;

namespace Bastion.Server.Assignments;

/// <summary>
/// Knoten im Filterbaum einer Zuweisungs-Regel (ab 0.28.0). Ein Knoten ist entweder eine Gruppe
/// (<see cref="Items"/> gesetzt, <see cref="Op"/> „and“, „or“ oder „mix“) oder eine Bedingung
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
    /// <summary>Nur in Gruppen mit „mix“ (ab 0.70.2): „and“ oder „or“ zum Eintrag davor. UND bindet stärker, „a und b oder c“ heißt „(a und b) oder c“.</summary>
    public string? Join { get; set; }

    /// <summary>Die Einträge einer Gruppe in Stücke zerlegt: Innerhalb eines Stücks gilt UND, zwischen den Stücken ODER.</summary>
    [JsonIgnore]
    public IReadOnlyList<IReadOnlyList<FilterNode>> Parts
    {
        get
        {
            List<List<FilterNode>> parts = [];
            foreach (var item in Items ?? [])
                if (parts.Count == 0 || (Op == Mix ? item.Join : Op) == "or") parts.Add([item]); else parts[^1].Add(item);
            return parts;
        }
    }
    public const string Mix = "mix";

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
public enum FieldKind { Text, Enum, Bool, List, Tags, Version, Rule, Number, Choice, Date, Custom, Pick, Time, Class }

public sealed record FilterField(string Key, string Label, FieldKind Kind, string Placeholder, string[]? Options = null);

public sealed record FilterOperator(string Key, string Label, bool NeedsValue = true, bool MultiValue = false);

/// <summary>Felder und Operatoren, die der Editor anbietet und der Server auswertet.</summary>
public static class AssignmentFilter
{
    public const int MaxDepth = 8;
    public const int MaxNodes = 300;
    public const int MaxValue = 500;
    /// <summary>Höchstens so viele Geräte, Kunden oder Standorte in einer Bedingung.</summary>
    public const int MaxPicks = 500;

    public static readonly IReadOnlyList<FilterField> Fields =
    [
        // Einzelne Geräte, Kunden und Standorte (ab 0.70.2): Die Regel merkt sich die Kennung, Umbenennen ändert also nichts.
        new("devicePick", "Gerät", FieldKind.Pick, "Gerät suchen"),
        new("customerPick", "Kunde", FieldKind.Pick, "Kunde suchen"),
        new("sitePick", "Standort", FieldKind.Pick, "Standort suchen"),
        new("name", "Gerätename", FieldKind.Text, "Gerätename"),
        new("class", "Geräteklasse", FieldKind.Class, "", ["Server", "Workstation", NetworkDeviceKinds.Class, NetworkDeviceKinds.AgentClass, "Linux", "Mac"]),
        new("category", "Netzwerkgerät-Kategorie", FieldKind.Enum, ""),
        new("os", "Betriebssystem", FieldKind.Text, "z. B. Windows Server 2022"),
        new("manufacturer", "Hersteller", FieldKind.Text, "Hersteller"),
        new("model", "Modell", FieldKind.Text, "Modell"),
        new("laptop", "Ist Laptop", FieldKind.Bool, ""),
        new("vm", "Virtuell (VM oder Container)", FieldKind.Bool, ""),
        new("container", "Container (LXC, Docker)", FieldKind.Bool, ""),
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
        new("armed", "Kunde scharfgeschaltet", FieldKind.Bool, ""),
        new("site", "Standort-Name", FieldKind.Text, "Standort"),
        new("rule", "Mitglied von Zuweisung", FieldKind.Rule, ""),
        new("ruleName", "Name der Zuweisung", FieldKind.Text, "Name einer anderen Zuweisung"),
        // Zeitfenster nach der Uhr des Servers (ab 0.70.2), Aufbau siehe TimeWindow.
        new("time", "Zeitfenster", FieldKind.Time, ""),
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
        [FieldKind.Class] = [Eq, Neq, In, NotIn],
        [FieldKind.Bool] = [new("eq", "ist")],
        [FieldKind.Tags] = [new("contains", "enthält"), new("notcontains", "enthält nicht"), In, NotIn, Empty, NotEmpty],
        [FieldKind.Version] = [new("eq", "Version ist gleich"), new("neq", "Version ist nicht gleich"), new("ge", "Version mindestens"),
            new("gt", "Version neuer als"), new("le", "Version höchstens"), new("lt", "Version älter als"), new("any", "in beliebiger Version", NeedsValue: false)],
        [FieldKind.Rule] = [new("eq", "ist Mitglied von"), new("neq", "ist nicht Mitglied von")],
        [FieldKind.Number] = [Eq, Neq, new("gt", "größer als"), new("ge", "mindestens"), new("lt", "kleiner als"), new("le", "höchstens"), Empty, NotEmpty],
        [FieldKind.Choice] = [Eq, Neq, In, NotIn, Empty, NotEmpty],
        [FieldKind.Date] = [new("eq", "am"), new("neq", "nicht am"), new("gt", "nach"), new("ge", "ab"), new("lt", "vor"), new("le", "bis"), Empty, NotEmpty],
        [FieldKind.Pick] = [new("eq", "ist"), new("neq", "ist nicht"), In, NotIn],
        [FieldKind.Time] = [new("eq", "liegt innerhalb von"), new("neq", "liegt außerhalb von")],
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
        try
        {
            var root = JsonSerializer.Deserialize<FilterNode>(json, JsonSerializerOptions.Web) ?? FilterNode.EmptyGroup();
            foreach (var n in root.Descendants().Where(n => n?.Field == "category")) n.Value = NetworkDeviceKinds.KeyOf(n.Value);
            return root;
        }
        catch (JsonException) { return FilterNode.EmptyGroup(); }
    }

    private static readonly JsonSerializerOptions Compact = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string Serialize(FilterNode node) => JsonSerializer.Serialize(node, Compact);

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
                var items = (n.Items ?? []).Select(c => Clean(c, depth + 1)).ToList();
                var joins = (n.Items ?? []).Skip(1).Select(c => (n.Op == FilterNode.Mix ? c.Join : n.Op) == "or").ToList();
                var mixed = joins.Distinct().Count() > 1;
                for (var i = 1; mixed && i < items.Count; i++) items[i].Join = joins[i - 1] ? "or" : "and";
                return new FilterNode { Op = mixed ? FilterNode.Mix : (joins.Count > 0 ? joins[0] : n.Op == "or") ? "or" : "and", Items = items };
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
            if (kind == FieldKind.Pick) value = string.Join(", ", SplitValues(value).Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(v => v != Guid.Empty).Distinct().Take(op.MultiValue ? MaxPicks : 1));
            else if (kind == FieldKind.Time) value = (TimeWindow.Parse(value) ?? throw new ArgumentException("Bitte im Zeitfenster mindestens einen Tag und zwei gültige Uhrzeiten angeben.")).ToString();
            else if (value.Length > MaxValue) value = value[..MaxValue];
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

    /// <summary>Editor-Katalog für den Browser, in der Sprache des Benutzers.</summary>
    public static JsonNode? Catalog() => Texts.Node(JsonSerializer.SerializeToNode(new
    {
        fields = Fields.Select(f => new { key = f.Key, label = f.Label, kind = f.Kind.ToString().ToLowerInvariant(), placeholder = f.Placeholder, options = f.Options,
            // Kategorien lassen sich umbenennen, die Regel merkt sich deshalb die Kennung.
            choices = f.Key == "category" ? NetworkDeviceKinds.All.Select(k => new { value = k.Key, label = k.Label }) : null }),
        operators = Operators.ToDictionary(kv => kv.Key.ToString().ToLowerInvariant(),
            kv => kv.Value.Select(o => new { key = o.Key, label = o.Label, needsValue = o.NeedsValue, multi = o.MultiValue })),
    }, AssignmentState.Options));

    public static readonly IReadOnlyDictionary<string, (string Label, string Description)> Types = new Dictionary<string, (string, string)>
    {
        ["patch"] = ("Patch", "Windows-Updates, Updates von Drittanbieter-Software und das Verteilen von Softwarepaketen."),
        ["monitoring"] = ("Monitoring", "Legt fest, auf welchen Geräten Checks und Check-Pakete laufen."),
        ["antivirus"] = ("Antivirus", "Legt fest, welche Antivirus-Richtlinie für die Geräte gilt."),
        ["job"] = ("Job", "Geplante Aufgaben wie Neustart, Skript oder Inventar, einmalig oder wiederkehrend."),
        ["maintenance"] = ("Wartungsmodus", "Legt fest, für welche Geräte geplante Wartungsfenster gelten (keine Alarme in der Zeit)."),
        ["agent"] = ("Agent-Updates", "Legt fest, wann welche Geräte eine neue Agent-Version bekommen (Einstellungen → Agent-Version)."),
        ["sensors"] = ("Sensor-Updates", "Legt fest, wann welche Geräte eine neue Version eines Sensors bekommen (Einstellungen → Sensoren & Checks)."),
        ["tools"] = ("Zusatzprogramme", "Legt fest, wann welche Windows-Geräte eine neue Version von PowerShell 7 und ffmpeg bekommen (Einstellungen → Agent-Version → Zusatzprogramme)."),
        ["packages"] = ("Paketquellen", "Legt fest, auf welchen Geräten eine Paketquelle gilt (Einstellungen → Paketquellen)."),
        ["interface"] = ("Agent-Oberfläche", "Legt fest, auf welchen Geräten das Symbol und das Agent-Fenster zu sehen sind (Einstellungen → Agent-Oberfläche)."),
        ["passwords"] = ("Admin-Kennwörter", "Legt fest, auf welchen Geräten Bastion ein Admin-Konto verwaltet und wie oft sein Kennwort wechselt (Einstellungen → Admin-Kennwörter)."),
        ["remote"] = ("Fernwartung", "Legt fest, auf welchen Geräten der Benutzer die Fernwartung erlauben muss und die Meldung dazu sieht (Einstellungen → Fernwartung)."),
        ["all"] = ("Alle", "Eine Geräteauswahl für mehrere Bereiche gleichzeitig, z. B. für ein Check-Paket und eine Patch-Richtlinie."),
    };
}
