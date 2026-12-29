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
    /// <summary>Minuten, die ein neues Ergebnis bestehen muss, bevor es zählt (ab 0.111.0). Nur bei Feldern, die sich schnell ändern, null = sofort.</summary>
    public int? Wait { get; set; }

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
public enum FieldKind { Text, Enum, Bool, List, Tags, Version, Rule, Number, Choice, Date, Custom, Pick, Time, Class, Build, Ip, Port, Level, Path, Registry, Used, Percent, Script }

/// <param name="Group">Überschrift in der Auswahl.</param>
/// <param name="Unit">Steht hinter der Zahl.</param>
/// <param name="Settles">Ändert sich im Betrieb schnell und hat deshalb eine Wartezeit.</param>
/// <param name="Lazy">Kennt auch „unbekannt“, siehe <see cref="MoreConditions"/>.</param>
/// <param name="Hint">Was das Feld genau meint, in einem Satz.</param>
public sealed record FilterField(string Key, string Label, FieldKind Kind, string Placeholder, string[]? Options = null, string Group = "", string? Unit = null, bool Settles = false, bool Lazy = false, string? Hint = null)
{
    /// <summary>Feste Auswahl aus Wert und Beschriftung.</summary>
    public IReadOnlyList<KeyValuePair<string, string>>? Choices { get; init; }
}

public sealed record FilterOperator(string Key, string Label, bool NeedsValue = true, bool MultiValue = false);

/// <summary>Felder und Operatoren, die der Editor anbietet und der Server auswertet.</summary>
public static class AssignmentFilter
{
    public const int MaxDepth = 8;
    public const int MaxNodes = 300;
    public const int MaxValue = 500;
    /// <summary>Höchstens so viele Geräte, Kunden oder Standorte in einer Bedingung.</summary>
    public const int MaxPicks = 500;

    private const string Device = "Gerät", Place = "Kunde und Standort", System = "System und Zustand", Parts = "Hardware", Net = "Netzwerk", Safety = "Sicherheit", Programs = "Programme und Dateien", People = "Benutzer und Domäne", Own = "Bastion";

    public static readonly IReadOnlyList<FilterField> Fields =
    [
        // ---- Gerät ----
        // Einzelne Geräte, Kunden und Standorte (ab 0.70.2): Die Regel merkt sich die Kennung, Umbenennen ändert also nichts.
        new("devicePick", "Gerät", FieldKind.Pick, "Gerät suchen", Group: Device),
        new("name", "Gerätename", FieldKind.Text, "Gerätename", Group: Device),
        new("class", "Geräteklasse", FieldKind.Class, "", ["Server", "Workstation", NetworkDeviceKinds.Class, NetworkDeviceKinds.AgentClass, "Linux", "Mac"], Group: Device),
        new("category", "Netzwerkgerät-Kategorie", FieldKind.Enum, "", Group: Device),
        new("tags", "Geräte-Tags", FieldKind.Tags, "Tag", Group: Device),
        new("manufacturer", "Hersteller", FieldKind.Text, "Hersteller", Group: Device),
        new("model", "Modell", FieldKind.Text, "Modell", Group: Device),
        new("laptop", "Ist Laptop", FieldKind.Bool, "", Group: Device),
        new("vm", "Virtuell (VM oder Container)", FieldKind.Bool, "", Group: Device),
        new("container", "Container (LXC, Docker)", FieldKind.Bool, "", Group: Device),
        new("vmKind", "Art der virtuellen Maschine", FieldKind.Enum, "", Group: Device, Lazy: true) { Choices = [.. Virtual.MachineKind.Choices] },
        new("age", "Alter des Geräts", FieldKind.Number, "z. B. 5", Group: Device, Lazy: true, Unit: "Jahre", Hint: "Gerechnet ab dem Datum des BIOS. Ein BIOS-Update macht das Gerät deshalb jünger."),
        new("warranty", "Garantie, verbleibend", FieldKind.Number, "z. B. 90", Group: Device, Lazy: true, Unit: "Tage", Hint: "Gerechnet mit dem eigenen Feld „Garantie“ vom Typ Datum. Abgelaufen ergibt eine negative Zahl."),
        new("random", "Zufällige Auswahl", FieldKind.Percent, "z. B. 10", Group: Device, Lazy: true, Unit: "% der Geräte", Hint: "Jedes Gerät hat eine feste Stelle, die sich nie ändert. Wer die Zahl erhöht, nimmt Geräte dazu, keines fällt heraus."),
        new("id", "Geräte-ID", FieldKind.Text, "Geräte-ID", Group: Device),
        // ---- Kunde und Standort ----
        new("customerPick", "Kunde", FieldKind.Pick, "Kunde suchen", Group: Place),
        new("sitePick", "Standort", FieldKind.Pick, "Standort suchen", Group: Place),
        new("customer", "Kundenname", FieldKind.Text, "Kunde", Group: Place),
        new("customerNumber", "Kundennummer", FieldKind.Text, "Kundennummer", Group: Place),
        new("customerTags", "Kunden-Tags", FieldKind.Tags, "Tag des Kunden", Group: Place),
        new("site", "Standort-Name", FieldKind.Text, "Standort", Group: Place),
        new("armed", "Kunde scharfgeschaltet", FieldKind.Bool, "", Group: Place),
        // ---- System ----
        new("os", "Betriebssystem", FieldKind.Text, "z. B. Windows Server 2022", Group: System),
        new("winVersion", "Windows-Version", FieldKind.Build, "z. B. 24H2", Group: System, Lazy: true, Hint: "Das Funktionsupdate, bei Linux und Mac die Version des Systems."),
        new("osBuild", "Build", FieldKind.Build, "z. B. 26100 oder 26100.4061", Group: System, Lazy: true),
        new("osEdition", "Edition", FieldKind.Text, "z. B. Pro oder Enterprise", Group: System, Lazy: true),
        new("osLanguage", "Sprache des Systems", FieldKind.Text, "z. B. de-DE", Group: System, Lazy: true),
        new("role", "Rolle / Feature", FieldKind.List, "z. B. AD-Domain-Services oder Hyper-V", Group: System),
        new("online", "Online", FieldKind.Bool, "", Group: System, Lazy: true, Settles: true),
        new("notSeen", "Nicht gesehen seit", FieldKind.Number, "z. B. 30", Group: System, Lazy: true, Unit: "Tagen", Settles: true),
        new("restart", "Neustart nötig", FieldKind.Bool, "", Group: System, Lazy: true, Settles: true),
        new("uptime", "Läuft ohne Neustart seit", FieldKind.Number, "z. B. 14", Group: System, Lazy: true, Unit: "Tagen", Settles: true),
        new("updates", "Fehlende Updates", FieldKind.Number, "z. B. 1", Group: System, Lazy: true, Unit: "Updates", Settles: true),
        new("backupAge", "Letzte gute Sicherung vor", FieldKind.Number, "z. B. 3", Group: System, Lazy: true, Unit: "Tagen", Settles: true, Hint: "Leer heißt: Auf dem Gerät ist keine Sicherung eingerichtet."),
        // ---- Hardware ----
        new("ram", "Arbeitsspeicher", FieldKind.Number, "z. B. 8", Group: Parts, Lazy: true, Unit: "GB"),
        new("cpu", "Prozessor", FieldKind.Text, "z. B. Core(TM) i5", Group: Parts, Lazy: true),
        new("cores", "Prozessorkerne", FieldKind.Number, "z. B. 4", Group: Parts, Lazy: true, Unit: "Kerne"),
        new("diskFree", "Freier Platz auf dem Systemlaufwerk", FieldKind.Number, "z. B. 20", Group: Parts, Lazy: true, Unit: "GB"),
        new("diskFreePercent", "Freier Platz auf dem Systemlaufwerk in Prozent", FieldKind.Number, "z. B. 10", Group: Parts, Lazy: true, Unit: "%"),
        new("diskType", "Systemlaufwerk ist", FieldKind.Enum, "", Group: Parts, Lazy: true) { Choices = [new("ssd", "SSD"), new("hdd", "Festplatte (HDD)")] },
        new("biosVersion", "BIOS-Version", FieldKind.Build, "z. B. 1.18", Group: Parts, Lazy: true),
        new("tpm", "TPM vorhanden und aktiv", FieldKind.Bool, "", Group: Parts, Lazy: true),
        new("secureBoot", "Secure Boot", FieldKind.Bool, "", Group: Parts, Lazy: true),
        new("battery", "Akku, verbleibende Kapazität", FieldKind.Number, "z. B. 70", Group: Parts, Lazy: true, Unit: "%"),
        new("printer", "Drucker", FieldKind.List, "Name des Druckers", Group: Parts, Lazy: true),
        new("monitor", "Monitor", FieldKind.List, "Name oder Hersteller", Group: Parts, Lazy: true),
        new("attached", "Angeschlossenes Gerät", FieldKind.List, "z. B. Dock, USV oder Kamera", Group: Parts, Lazy: true, Hint: "Name, Hersteller oder Art. Docks, USVs und alles andere an USB."),
        // ---- Netzwerk ----
        new("ip", "IP-Adresse", FieldKind.Ip, "z. B. 192.168.10.0/24", Group: Net, Lazy: true),
        new("publicIp", "Öffentliche IP-Adresse", FieldKind.Ip, "z. B. 203.0.113.0/24", Group: Net, Lazy: true),
        new("gateway", "Gateway", FieldKind.List, "z. B. 192.168.10.1", Group: Net, Lazy: true),
        new("dns", "DNS-Server", FieldKind.List, "z. B. 192.168.10.2", Group: Net, Lazy: true),
        new("connection", "Verbunden über", FieldKind.Enum, "", Group: Net, Lazy: true) { Choices = [new("ethernet", "Kabel"), new("wireless", "WLAN")] },
        new("vpn", "VPN verbunden", FieldKind.Bool, "", Group: Net, Lazy: true),
        new("openPort", "Offener Port", FieldKind.Port, "z. B. 3389", Group: Net, Lazy: true, Hint: "Ports, die auch von anderen Geräten erreichbar sind."),
        new("share", "Freigabe", FieldKind.List, "Name der Freigabe", Group: Net, Lazy: true),
        // ---- Sicherheit ----
        new("vulnerability", "Schwachstelle", FieldKind.Level, "", Group: Safety, Lazy: true, Settles: true) { Choices = [new("4", "kritisch"), new("3", "hoch"), new("2", "mittel"), new("1", "niedrig")] },
        new("exploited", "Schwachstelle, die schon ausgenutzt wird", FieldKind.Bool, "", Group: Safety, Lazy: true, Settles: true),
        new("antivirus", "Virenscanner", FieldKind.List, "z. B. Microsoft Defender", Group: Safety, Lazy: true, Settles: true),
        new("antivirusActive", "Virenschutz läuft", FieldKind.Bool, "", Group: Safety, Lazy: true, Settles: true),
        new("antivirusCurrent", "Virenschutz ist aktuell", FieldKind.Bool, "", Group: Safety, Lazy: true, Settles: true),
        new("bitlocker", "Systemlaufwerk verschlüsselt (BitLocker, FileVault)", FieldKind.Bool, "", Group: Safety, Lazy: true, Settles: true),
        new("firewall", "Firewall des Systems an", FieldKind.Bool, "", Group: Safety, Lazy: true, Settles: true),
        new("certificate", "Nächstes Zertifikat läuft ab in", FieldKind.Number, "z. B. 30", Group: Safety, Lazy: true, Unit: "Tagen", Hint: "Eigene Zertifikate mit privatem Schlüssel. Abgelaufen ergibt eine negative Zahl."),
        // ---- Programme und Dateien ----
        new("software", "Anwendung", FieldKind.List, "Name der Anwendung", Group: Programs),
        new("softwareVersion", "Software mit Version", FieldKind.Version, "Name der Anwendung", Group: Programs),
        new("softwareCount", "Anzahl der Programme", FieldKind.Number, "z. B. 100", Group: Programs, Lazy: true, Unit: "Programme"),
        new("lastUsed", "Programm zuletzt benutzt", FieldKind.Used, "Name der Anwendung", Group: Programs, Lazy: true, Hint: "Weiß Windows es von einem Programm nicht, trifft die Bedingung nicht zu."),
        new("service", "Dienstname", FieldKind.List, "Dienstname oder Anzeigename", Group: Programs),
        new("task", "Geplante Aufgabe", FieldKind.List, "Name der Aufgabe", Group: Programs, Lazy: true),
        new("file", "Datei oder Ordner", FieldKind.Path, "z. B. C:\\Programme\\Firma\\app.exe", Group: Programs, Lazy: true, Hint: "Der Agent sieht nur nach, ob es genau diesen Pfad gibt. Den Inhalt meldet er nicht."),
        new("registry", "Registrierung", FieldKind.Registry, "z. B. HKLM\\SOFTWARE\\Firma\\\\Version", Group: Programs, Lazy: true, Hint: "Schlüssel, dann \\\\ und der Name des Werts. Ohne \\\\ geht es nur um den Schlüssel. Der Agent meldet nur diesen einen Wert."),
        // ---- Benutzer und Domäne ----
        new("user", "Angemeldeter Benutzer", FieldKind.List, "z. B. anna", Group: People, Lazy: true, Settles: true),
        new("lastUser", "Zuletzt angemeldet", FieldKind.Text, "z. B. anna", Group: People, Lazy: true),
        new("localAdmin", "Lokaler Administrator", FieldKind.List, "Name des Kontos", Group: People, Lazy: true),
        new("userCount", "Anzahl der lokalen Konten", FieldKind.Number, "z. B. 3", Group: People, Lazy: true, Unit: "Konten"),
        new("domain", "Domäne / Arbeitsgruppe", FieldKind.Text, "Domäne", Group: People),
        new("ou", "AD-Organisationseinheit (OU)", FieldKind.Text, "z. B. OU=Clients,DC=firma,DC=local", Group: People),
        new("adGroup", "AD-Gruppe des Computers", FieldKind.List, "Name der Gruppe", Group: People, Lazy: true, Hint: "Auch Gruppen in Gruppen. Braucht einen Domänencontroller mit Agent beim selben Kunden."),
        new("entra", "Mit Entra ID verbunden", FieldKind.Bool, "", Group: People, Lazy: true),
        // ---- Bastion ----
        new("rule", "Mitglied von Zuweisung", FieldKind.Rule, "", Group: Own),
        new("ruleName", "Name der Zuweisung", FieldKind.Text, "Name einer anderen Zuweisung", Group: Own),
        new("alarm", "Offener Alarm von", FieldKind.List, "Name des Checks", Group: Own, Lazy: true, Settles: true),
        new("check", "Check auf dem Gerät", FieldKind.List, "Name des Checks", Group: Own, Lazy: true, Settles: true),
        new("maintenance", "Im Wartungsmodus", FieldKind.Bool, "", Group: Own, Lazy: true, Settles: true),
        new("jobDone", "Job erfolgreich gelaufen", FieldKind.List, "Name des Jobs", Group: Own, Lazy: true, Settles: true, Hint: "Es zählt der letzte Lauf auf dem Gerät."),
        new("jobFailed", "Job fehlgeschlagen", FieldKind.List, "Name des Jobs", Group: Own, Lazy: true, Settles: true, Hint: "Es zählt der letzte Lauf auf dem Gerät."),
        new("agentVersion", "Agent-Version", FieldKind.Build, "z. B. 0.106", Group: Own, Lazy: true),
        new("since", "In Bastion seit", FieldKind.Number, "z. B. 7", Group: Own, Lazy: true, Unit: "Tagen"),
        // Zeitfenster nach der Uhr des Servers (ab 0.70.2), Aufbau siehe TimeWindow.
        new("time", "Zeitfenster", FieldKind.Time, "", Group: Own),
        new("custom", "Eigene Felder", FieldKind.Custom, "Wert", Group: Own),
        new("script", "Eigene Bedingung per Skript", FieldKind.Script, "", Group: Own, Lazy: true, Hint: "Ein freigegebenes Skript aus der Bibliothek. Meldet es „in Ordnung“, trifft die Bedingung zu. Bastion führt es regelmäßig aus und merkt sich das Ergebnis, ein Fehler zählt als unbekannt."),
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
        [FieldKind.Build] = [Eq, Neq, new("ge", "mindestens"), new("gt", "neuer als"), new("le", "höchstens"), new("lt", "älter als")],
        [FieldKind.Ip] = [new("in", "liegt in", MultiValue: true), new("notin", "liegt nicht in", MultiValue: true)],
        [FieldKind.Port] = [new("in", "ist einer von", MultiValue: true), new("notin", "ist keiner von", MultiValue: true)],
        [FieldKind.Level] = [new("ge", "mindestens"), new("lt", "höchstens unter")],
        [FieldKind.Path] = [new("exists", "ist vorhanden", NeedsValue: false), new("notexists", "fehlt", NeedsValue: false)],
        [FieldKind.Registry] = [new("exists", "ist vorhanden", NeedsValue: false), new("notexists", "fehlt", NeedsValue: false), new("eq", "Wert ist gleich"), new("neq", "Wert ist nicht gleich"), new("contains", "Wert enthält"),
            new("ge", "Wert mindestens"), new("lt", "Wert kleiner als")],
        [FieldKind.Used] = [new("unused", "seit so vielen Tagen nicht mehr"), new("used", "in den letzten Tagen")],
        [FieldKind.Percent] = [new("eq", "gehört dazu bei"), new("neq", "gehört nicht dazu bei")],
        [FieldKind.Script] = [new("eq", "trifft zu"), new("neq", "trifft nicht zu")],
    };

    private static readonly Dictionary<string, FilterField> ByKey = Fields.ToDictionary(f => f.Key);

    /// <summary>Bedingungen, bei denen <see cref="FilterNode.Value"/> sagt, worum es geht, und <see cref="FilterNode.Version"/> der Wert dazu ist.</summary>
    public static bool Named(FieldKind kind) => kind is FieldKind.Version or FieldKind.Path or FieldKind.Registry or FieldKind.Used or FieldKind.Script;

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
    /// <param name="holds">Bedingungen, die sich schnell ändern, bekommen eine Wartezeit. Workflows prüfen im Augenblick des Auslösers und brauchen keine.</param>
    public static FilterNode Sanitize(FilterNode? root, IReadOnlyDictionary<Guid, string>? customTypes = null, bool holds = true)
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
            if (kind == FieldKind.Script) value = Guid.TryParse(value, out var script) ? script.ToString() : "";
            var clean = new FilterNode
            {
                Field = field.Key,
                Cmp = op.Key,
                Value = op.NeedsValue || Named(field.Kind) ? value : null,
                Version = Named(field.Kind) && op.NeedsValue ? version : null,
                Key = key,
                Wait = n.Wait,
            };
            MoreConditions.Check(clean, field, holds);
            return clean;
        }
        return Clean(root ?? FilterNode.EmptyGroup(), 0);
    }

    /// <summary>Werte für „ist eines von“: getrennt durch Komma, Semikolon oder Zeilenumbruch.</summary>
    public static string[] SplitValues(string? value)
        => (value ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Editor-Katalog für den Browser, in der Sprache des Benutzers.</summary>
    public static JsonNode? Catalog() => Texts.Node(JsonSerializer.SerializeToNode(new
    {
        fields = Fields.Select(f => new { key = f.Key, label = f.Label, kind = f.Kind.ToString().ToLowerInvariant(), placeholder = f.Placeholder, options = f.Options, group = f.Group, unit = f.Unit, settles = f.Settles, hint = f.Hint, suggest = ConditionLists.Suggests(f.Key),
            // Kategorien lassen sich umbenennen, die Regel merkt sich deshalb die Kennung.
            choices = f.Key == "category" ? NetworkDeviceKinds.All.Select(k => new { value = k.Key, label = k.Label }) : f.Choices?.Select(c => new { value = c.Key, label = c.Value }) }),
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
