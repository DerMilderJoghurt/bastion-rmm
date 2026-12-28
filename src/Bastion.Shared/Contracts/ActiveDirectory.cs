using System.Text.Json.Serialization;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Active Directory am Domänencontroller (ab 0.103.0): Verzeichnis, Konten, Replikation, Richtlinien und Papierkorb. Alles kommt mit dem Inventar und
/// lässt sich über <see cref="AgentActions.AdRead"/> live abfragen. Kennwörter, BitLocker- und LAPS-Werte liest der Agent nie aus.
/// </summary>
public static class AdKinds
{
    /// <summary>Domäne, Domänencontroller, Betriebsmasterrollen, Kennwortregeln und Sperren (<see cref="AdBaseDto"/>).</summary>
    public const string Base = "ad.base";
    /// <summary>Ordner und Objekte (<see cref="AdObjectsDto"/>), vom Agent gepackt.</summary>
    public const string Objects = "ad.objects";
    /// <summary>Abgleich zwischen den Domänencontrollern (<see cref="AdReplicationDto"/>).</summary>
    public const string Replication = "ad.repl";
    /// <summary>Alle Gruppenrichtlinien der Domäne (<see cref="AdPoliciesDto"/>).</summary>
    public const string Policies = "ad.gpos";
    /// <summary>Inhalt des Papierkorbs (<see cref="AdDeletedDto"/>).</summary>
    public const string Deleted = "ad.deleted";
    /// <summary>Welche Gruppenrichtlinien auf einem Gerät ankommen und welche nicht (<see cref="GpoResultDto"/>). Gibt es auf jedem Windows-Gerät einer Domäne.</summary>
    public const string GpoResult = "gpo.result";
    /// <summary>Entra Connect oder Entra Cloud Sync auf diesem Server (<see cref="EntraSyncDto"/>).</summary>
    public const string Entra = "entra.state";

    public static readonly IReadOnlyList<string> Domain = [Base, Objects, Replication, Policies, Deleted];
    public static readonly IReadOnlyList<string> All = [.. Domain, GpoResult, Entra];

    /// <summary>So groß darf der gepackte Stand sein. Eine Domäne mit 30.000 Objekten braucht weit mehr Platz als die übrigen Reiter.</summary>
    public const int MaxPacked = 3_000_000;
    /// <summary>So groß darf er ausgepackt sein.</summary>
    public const int MaxPlain = 40_000_000;
    /// <summary>So groß darf ein Stand dieser Art auf dem Weg zum Server sein.</summary>
    public static int MaxChars(string kind) => kind is Objects ? MaxPacked : kind is Policies or Deleted or Entra or Replication or Base ? 2_000_000 : AgentActions.MaxSnapshotChars;
    /// <summary>Mehr Objekte liest der Agent nicht ein.</summary>
    public const int MaxObjects = 30_000;

    /// <summary>Name für Meldungen und das Log.</summary>
    public static string? Title(string kind) => kind switch
    {
        Base => "Active Directory", Objects => "Verzeichnis der Domäne", Replication => "Replikation der Domäne", Policies => "Gruppenrichtlinien der Domäne", Deleted => "Papierkorb der Domäne",
        GpoResult => "Angekommene Gruppenrichtlinien", Entra => "Entra Connect", _ => null,
    };
}

/// <param name="Netbios">Kurzer Name der Domäne.</param>
/// <param name="BaseDn">Wurzel des Verzeichnisses, z. B. DC=firma,DC=example.</param>
/// <param name="Server">Voller Name dieses Domänencontrollers.</param>
/// <param name="Level">Funktionsebene der Domäne: 7 = Windows Server 2016, 10 = 2025.</param>
/// <param name="Roles">Betriebsmasterrollen (<see cref="AdRoles"/>) und der Server, der sie hat.</param>
/// <param name="Bin">Der Papierkorb ist eingeschaltet; null = nicht zu lesen.</param>
/// <param name="KeepDays">So lange lassen sich gelöschte Objekte wiederherstellen.</param>
/// <param name="StaleDays">Gleicht ein Domänencontroller so lange nicht ab, darf er nicht mehr (Tombstone Lifetime).</param>
/// <param name="Suffixes">Endungen für Anmeldenamen.</param>
/// <param name="Rules">Kennwortregeln, die der Domäne zuerst.</param>
/// <param name="Locks">Woher die falschen Kennwörter gesperrter Konten kamen, laut Ereignis 4740.</param>
/// <param name="Hints">Was nicht zu lesen war, in einfachen Worten.</param>
public sealed record AdBaseDto(
    string Domain, string Netbios, string BaseDn, string Forest, string Server, string? Site, int? Level, int? ForestLevel,
    IReadOnlyList<AdControllerDto> Controllers, IReadOnlyDictionary<string, string> Roles,
    bool? Bin, int? KeepDays, int? StaleDays, DateTimeOffset? KrbtgtChanged,
    IReadOnlyList<string> Suffixes, IReadOnlyList<AdPasswordRuleDto> Rules, IReadOnlyDictionary<string, string> Services,
    IReadOnlyList<AdLockDto> Locks, bool ReadOnly = false, IReadOnlyList<string>? Hints = null)
{
    [JsonIgnore] public bool IsPdc => string.Equals(Roles.GetValueOrDefault(AdRoles.Pdc), Server, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Die fünf Betriebsmasterrollen.</summary>
public static class AdRoles
{
    public const string Pdc = "pdc", Rid = "rid", Infrastructure = "infra", Schema = "schema", Naming = "naming";
    public static readonly IReadOnlyList<string> All = [Pdc, Rid, Infrastructure, Schema, Naming];
    public static string Title(string role) => role switch { Pdc => "PDC-Emulator", Rid => "RID-Master", Infrastructure => "Infrastrukturmaster", Schema => "Schemamaster", Naming => "Domänennamenmaster", _ => role };
    public static string Purpose(string role) => role switch
    {
        Pdc => "Kennwortwechsel, Sperren und die Uhrzeit", Rid => "Nummern für neue Konten", Infrastructure => "Verweise zwischen Domänen", Schema => "Aufbau des Verzeichnisses", Naming => "Domänen hinzufügen oder entfernen", _ => "",
    };
}

/// <param name="Name">Voller Name, z. B. dc01.firma.example.</param>
/// <param name="Reachable">Antwortet auf Anfragen an das Verzeichnis; null = nicht geprüft.</param>
public sealed record AdControllerDto(string Name, string? Site, string? Os, bool Catalog, bool ReadOnly, bool? Reachable, string? Address = null);

/// <param name="Id">Kennung einer eigenen Regel, leer = Regel der Domäne.</param>
/// <param name="MaxDays">0 = das Kennwort läuft nie ab.</param>
/// <param name="LockAfter">0 = Konten werden nie gesperrt.</param>
/// <param name="LockMinutes">0 = bis jemand das Konto entsperrt.</param>
/// <param name="Order">Rang bei mehreren passenden Regeln, die kleinste Zahl gewinnt.</param>
/// <param name="For">Kennungen der Gruppen und Benutzer, für die sie gilt.</param>
public sealed record AdPasswordRuleDto(string Id, string Name, int MinLength, bool Complex, int MaxDays, int MinDays, int History, int LockAfter, int LockMinutes, int WindowMinutes,
    int? Order = null, IReadOnlyList<string>? For = null, IReadOnlyList<string>? ForNames = null);

/// <summary>Grenzen von Windows für Kennwortregeln, gleich für Server und Agent.</summary>
public static class AdRuleCheck
{
    /// <summary>Was an der Regel nicht geht, sonst null.</summary>
    public static string? Wrong(AdPasswordRuleDto r)
    {
        var domain = r.Id.Length == 0;
        if (!domain && r.Id != "new" && !Guid.TryParse(r.Id, out _)) return "Unbekannte Kennwortregel.";
        if (!domain && (r.Name.Trim().Length is 0 or > 64 || r.Name.Any(c => char.IsControl(c) || "\"\\/+,;<>=#".Contains(c)))) return "Der Name fehlt, ist zu lang oder enthält Sonderzeichen.";
        if (r.MinLength is < 0 or > 127) return "Die Mindestlänge muss zwischen 0 und 127 liegen.";
        if (r.History is < 0 or > 24) return "Windows merkt sich höchstens 24 alte Kennwörter.";
        if (r.MaxDays is < 0 or > 999 || r.MinDays is < 0 or > 998) return "Kennwörter können höchstens 999 Tage gelten.";
        if (r.MaxDays > 0 && r.MinDays >= r.MaxDays) return "Das Mindestalter muss kleiner sein als das Höchstalter.";
        if (r.LockAfter is < 0 or > 999) return "Die Zahl der Versuche muss zwischen 0 und 999 liegen.";
        if (r.LockAfter > 0 && (r.WindowMinutes is < 1 or > 99999 || r.LockMinutes is < 0 or > 99999 || r.LockMinutes > 0 && r.LockMinutes < r.WindowMinutes)) return "Die Sperre muss mindestens so lange dauern, wie Windows die falschen Versuche zählt.";
        return !domain && r.Order is not (>= 1) ? "Der Rang muss mindestens 1 sein." : null;
    }
}

/// <param name="Sam">Anmeldename des gesperrten Kontos.</param>
/// <param name="Device">Computer, von dem die falschen Kennwörter kamen.</param>
public sealed record AdLockDto(string Sam, string? Device, DateTimeOffset At);

/// <summary>Merkmale eines Objekts, als Summe in <see cref="AdObjectDto.Flags"/>.</summary>
[Flags]
public enum AdFlags
{
    None = 0, Disabled = 1, Locked = 2, NeverExpires = 4, MustChange = 8,
    /// <summary>Hat keine AES-Schlüssel, Windows lehnt die Anmeldung über Kerberos womöglich ab.</summary>
    NoAes = 16,
    /// <summary>Zeigt Microsoft nur in der erweiterten Ansicht.</summary>
    Hidden = 32,
    /// <summary>Gehört zur Domäne selbst und lässt sich nicht löschen.</summary>
    System = 64,
    /// <summary>Hat unmittelbar oder über andere Gruppen Macht über die ganze Domäne.</summary>
    Admin = 128,
    /// <summary>Zum Computer liegt ein BitLocker-Schlüssel im Verzeichnis.</summary>
    BitLocker = 256,
    /// <summary>Verteilergruppe statt Sicherheitsgruppe.</summary>
    Distribution = 512,
    /// <summary>Der Ordner übernimmt keine Gruppenrichtlinien von oben.</summary>
    BlocksPolicies = 1024,
    /// <summary>Kein Kennwort nötig.</summary>
    NoPassword = 2048,
    /// <summary>Ein Domänencontroller.</summary>
    Controller = 4096,
    /// <summary>Hat einen Dienstprinzipalnamen, ist also ein Dienstkonto.</summary>
    Service = 8192,
}

/// <summary>Arten in <see cref="AdObjectDto.Kind"/>.</summary>
public static class AdObjectKinds
{
    public const string Domain = "domain", Unit = "ou", Container = "dir", User = "user", Group = "group", Computer = "pc", Contact = "mail", Managed = "msa", Foreign = "foreign";
    public static bool Folder(string kind) => kind is Domain or Unit or Container;
    public static string Title(string kind) => kind switch
    {
        Domain => "Domäne", Unit => "Organisationseinheit", Container => "Ordner", User => "Benutzer", Group => "Gruppe", Computer => "Computer", Contact => "Kontakt", Managed => "Verwaltetes Dienstkonto", _ => "Fremdes Objekt",
    };
}

/// <summary>Ein Objekt im Verzeichnis. Zeiten sind Sekunden seit 1970, 0 = nie oder unbekannt.</summary>
/// <param name="Id">Unveränderliche Kennung (GUID ohne Striche).</param>
/// <param name="Parent">Stelle des Ordners in <see cref="AdObjectsDto.Items"/>, -1 = Wurzel.</param>
/// <param name="Groups">Stellen der Gruppen, in denen es unmittelbar Mitglied ist, die Hauptgruppe zuerst.</param>
/// <param name="Scope">Bei Gruppen: global, local oder universal.</param>
/// <param name="Rid">Letzter Teil der SID, z. B. 512 bei den Domänen-Admins.</param>
/// <param name="Links">Verknüpfte Gruppenrichtlinien eines Ordners in der Reihenfolge, wie sie gelten.</param>
public sealed record AdObjectDto(
    [property: JsonPropertyName("i")] string Id,
    [property: JsonPropertyName("k")] string Kind,
    [property: JsonPropertyName("p")] int Parent,
    [property: JsonPropertyName("n")] string Name,
    [property: JsonPropertyName("s"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sam = null,
    [property: JsonPropertyName("d"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Display = null,
    [property: JsonPropertyName("u"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Upn = null,
    [property: JsonPropertyName("t"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: JsonPropertyName("m"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mail = null,
    [property: JsonPropertyName("f"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] AdFlags Flags = AdFlags.None,
    [property: JsonPropertyName("r"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Rid = 0,
    [property: JsonPropertyName("g"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? Groups = null,
    [property: JsonPropertyName("c"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Created = 0,
    [property: JsonPropertyName("l"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long LastLogon = 0,
    [property: JsonPropertyName("ps"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long PasswordSet = 0,
    [property: JsonPropertyName("pe"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long PasswordEnds = 0,
    [property: JsonPropertyName("x"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Ends = 0,
    [property: JsonPropertyName("lk"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long LockedAt = 0,
    [property: JsonPropertyName("sc"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Scope = null,
    [property: JsonPropertyName("o"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Os = null,
    [property: JsonPropertyName("h"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Host = null,
    [property: JsonPropertyName("de"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Department = null,
    [property: JsonPropertyName("gl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AdLinkedPolicyDto>? Links = null)
{
    public bool Is(AdFlags flag) => (Flags & flag) != 0;
}

/// <param name="Id">Kennung der Gruppenrichtlinie, GUID ohne Klammern in Kleinbuchstaben.</param>
public sealed record AdLinkedPolicyDto([property: JsonPropertyName("i")] string Id, [property: JsonPropertyName("on")] bool Enabled, [property: JsonPropertyName("e")] bool Enforced);

/// <param name="Items">Ein Ordner steht immer vor seinem Inhalt, der erste Eintrag ist die Domäne.</param>
/// <param name="Total">So viele gibt es. Sind es mehr als hier stehen, fehlt der Rest.</param>
public sealed record AdObjectsDto(string BaseDn, IReadOnlyList<AdObjectDto> Items, int Total);

/// <param name="Error">Warum sich gar nichts lesen ließ.</param>
public sealed record AdReplicationDto(IReadOnlyList<AdReplicationLinkDto> Links, string? Error = null);

/// <param name="Partition">domain, config, schema, domaindns, forestdns oder der Name.</param>
/// <param name="Result">Fehlernummer von Windows, 0 = in Ordnung.</param>
/// <param name="Failures">So oft hintereinander gescheitert.</param>
public sealed record AdReplicationLinkDto(string From, string To, string Partition, DateTimeOffset? LastSuccess, DateTimeOffset? LastAttempt, int Result, int Failures);

public sealed record AdPoliciesDto(IReadOnlyList<AdPolicyDto> Items);

/// <param name="Id">GUID ohne Klammern in Kleinbuchstaben.</param>
/// <param name="ComputerOn">Der Computerteil ist eingeschaltet.</param>
/// <param name="ComputerVersion">Stand des Computerteils im Verzeichnis, 0 = leer.</param>
/// <param name="FilesVersion">Beide Stände laut SYSVOL auf diesem Server, zusammengesetzt wie im Verzeichnis; null = Dateien fehlen.</param>
/// <param name="For">Wer die Richtlinie übernehmen darf.</param>
/// <param name="Reads">Computer dürfen sie lesen. Sonst kommt auch der Benutzerteil nicht an (seit MS16-072).</param>
/// <param name="Links">Orte, an denen sie verknüpft ist, auch Standorte.</param>
/// <param name="Behind">Domänencontroller, deren Dateien einen anderen Stand haben.</param>
public sealed record AdPolicyDto(string Id, string Name, bool ComputerOn, bool UserOn, int ComputerVersion, int UserVersion, int? FilesVersion, DateTimeOffset? Changed, DateTimeOffset? Created,
    IReadOnlyList<AdTrusteeDto> For, bool Reads, IReadOnlyList<AdPolicyPlaceDto> Links, string? Wmi = null, string? WmiQuery = null, IReadOnlyList<string>? Behind = null, string? Text = null)
{
    [JsonIgnore] public int Version => UserVersion << 16 | ComputerVersion;
}

public sealed record AdTrusteeDto(string Sid, string Name, bool Deny = false);

/// <param name="Path">DN des Ordners oder des Standorts.</param>
/// <param name="Site">Verknüpft mit einem Standort statt mit einem Ordner.</param>
/// <param name="Order">Reihenfolge am Ort, 1 gilt am stärksten.</param>
public sealed record AdPolicyPlaceDto(string Path, string Name, bool Enabled, bool Enforced, int Order, int Of, bool Site = false);

/// <param name="Total">So viele liegen im Papierkorb, hier stehen höchstens die neuesten.</param>
public sealed record AdDeletedDto(IReadOnlyList<AdDeletedItemDto> Items, int Total);

/// <param name="From">Ordner davor als DN.</param>
/// <param name="FromGone">Diesen Ordner gibt es nicht mehr.</param>
public sealed record AdDeletedItemDto(string Id, string Kind, string Name, string? Sam, DateTimeOffset? At, string? From, bool FromGone);

// ---- Einzelheiten, nur live ----

/// <summary>Eigenschaften eines Objekts samt allen Attributen.</summary>
/// <param name="Protected">Gegen versehentliches Löschen geschützt.</param>
/// <param name="Admin">Warum es als Admin-Konto gilt, z. B. „Domänen-Admins“; null = keins.</param>
public sealed record AdDetailDto(string Id, string Dn, string Kind, string? Sid, bool Protected, string? Admin, DateTimeOffset? Created, DateTimeOffset? Changed, IReadOnlyList<AdAttributeDto> Attributes, string? ManagedBy = null, string? ManagedByName = null);

/// <param name="Values">Zeiten als ISO-Text, Binäres als „12 Bytes“.</param>
/// <param name="Edit">Lässt sich in Bastion ändern.</param>
/// <param name="Secret">Der Inhalt bleibt auf dem Server.</param>
public sealed record AdAttributeDto(string Name, IReadOnlyList<string> Values, string Type, bool Edit = false, bool Secret = false, bool Many = false);

/// <summary>Inhalt einer Gruppenrichtlinie, aus dem Bericht von Windows.</summary>
public sealed record GpoContentDto(IReadOnlyList<GpoSectionDto> Computer, IReadOnlyList<GpoSectionDto> User, string? Error = null);
/// <param name="Title">Weg wie in der Gruppenrichtlinienverwaltung, mit „ › “ getrennt.</param>
public sealed record GpoSectionDto(string Title, IReadOnlyList<GpoSettingDto> Settings);
public sealed record GpoSettingDto(string Name, string Value, string? Note = null);

// ---- Ändern ----

/// <summary>Aufträge für <see cref="AgentActions.AdAction"/>. Welches Recht dazu gehört, steht in <see cref="Need"/>.</summary>
public static class AdOps
{
    public const string Unlock = "unlock", Password = "password", MustChange = "mustchange";
    public const string Enable = "enable", Disable = "disable", Create = "create", Edit = "edit", Rename = "rename", Move = "move", Join = "join", Quit = "quit", Leave = "leave", Sync = "sync";
    public const string Delete = "delete", Restore = "restore";
    public const string RuleSave = "rule", RuleDelete = "ruledelete", Roles = "roles", Bin = "bin";

    public const string NeedPassword = "password", NeedManage = "manage", NeedDelete = "delete", NeedAdmin = "admin";
    public static readonly IReadOnlyDictionary<string, string> Need = new Dictionary<string, string>
    {
        [Unlock] = NeedPassword, [Password] = NeedPassword, [MustChange] = NeedPassword,
        [Enable] = NeedManage, [Disable] = NeedManage, [Create] = NeedManage, [Edit] = NeedManage, [Rename] = NeedManage, [Move] = NeedManage, [Join] = NeedManage, [Quit] = NeedManage, [Leave] = NeedManage, [Sync] = NeedManage,
        [Delete] = NeedDelete, [Restore] = NeedDelete, [RuleSave] = NeedAdmin, [RuleDelete] = NeedAdmin, [Roles] = NeedAdmin, [Bin] = NeedAdmin,
    };
    /// <summary>So viele Objekte gehen auf einmal.</summary>
    public const int MaxIds = 500;
}

/// <summary>Was sich ändern soll. Nicht genannte Felder bleiben, wie sie sind. Das Kennwort reist getrennt und steht nie hier drin.</summary>
/// <param name="Kind">Beim Anlegen: Art aus <see cref="AdObjectKinds"/>.</param>
/// <param name="Target">Ordner beim Anlegen, Verschieben und Wiederherstellen.</param>
/// <param name="Fields">Attribute mit ihren neuen Werten, leer = löschen.</param>
/// <param name="Expires">Letzter Tag des Kontos (JJJJ-MM-TT), leer = läuft nie ab.</param>
/// <param name="Hours">Anmeldezeiten: 168 Bits in UTC als Base64, leer = immer.</param>
/// <param name="Computers">Nur an diesen Computern anmelden, durch Komma getrennt, leer = überall.</param>
/// <param name="Groups">Gruppen, in die das Objekt kommt.</param>
/// <param name="Members">Objekte, die in diese Gruppe kommen.</param>
/// <param name="Boss">Bei Benutzern und Kontakten der Vorgesetzte, sonst „Verwaltet von“; leer = niemand.</param>
/// <param name="Expect">Beim Löschen eines Ordners: so viele Objekte hat der Benutzer darin gesehen.</param>
/// <param name="Scramble">Kennwort durch ein zufälliges ersetzen, das niemand kennt.</param>
/// <param name="QuitAll">Aus allen Gruppen entfernen.</param>
public sealed record AdChangeDto(
    string? Kind = null, string? Target = null, string? Name = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? Fields = null, string? Sam = null, string? Upn = null,
    bool? Enabled = null, bool? MustChange = null, bool? NeverExpires = null, bool? Unlock = null, string? Expires = null, string? Hours = null, string? Computers = null,
    IReadOnlyList<string>? Groups = null, IReadOnlyList<string>? QuitGroups = null, IReadOnlyList<string>? Members = null, IReadOnlyList<string>? QuitMembers = null, string? Primary = null,
    string? Scope = null, bool? Distribution = null, bool? Protected = null, string? Boss = null, int? Expect = null, bool Scramble = false, bool QuitAll = false, string? Note = null,
    AdPasswordRuleDto? Rule = null, IReadOnlyList<string>? Roles = null);

/// <summary>Ergebnis je Objekt.</summary>
/// <param name="Error">null = hat geklappt.</param>
/// <param name="Note">Zusatz, z. B. die Gruppen, aus denen das Konto entfernt wurde.</param>
public sealed record AdChangedDto(string Id, string Name, string? Error = null, string? Note = null);

// ---- Gruppenrichtlinien am Gerät ----

/// <param name="Server">Domänencontroller, von dem das Gerät sie zuletzt geholt hat.</param>
/// <param name="Place">Ordner des Computers, z. B. firma.example/Computer/Büro.</param>
/// <param name="At">Zuletzt verarbeitet.</param>
/// <param name="Groups">SIDs der Gruppen, in denen der Computer beim letzten Mal war.</param>
/// <param name="Problem">Warum sich nichts oder nur ein Teil lesen ließ.</param>
public sealed record GpoResultDto(string? Domain, string? Server, string? Place, DateTimeOffset? At, IReadOnlyList<GpoStateDto> Items, IReadOnlyList<string>? Groups = null, string? Problem = null, DateTimeOffset? BootUtc = null);

/// <param name="User">Konto, für das sie gilt; null = der Computer.</param>
/// <param name="State">Siehe <see cref="GpoStates"/>.</param>
/// <param name="Reason">Siehe <see cref="GpoReasons"/>.</param>
/// <param name="Link">Wo sie verknüpft ist, z. B. firma.example/Computer.</param>
/// <param name="Filter">Name des WMI-Filters.</param>
/// <param name="Error">Meldung des Bausteins, der gescheitert ist.</param>
public sealed record GpoStateDto(string Id, string Name, string? User, string State, string? Reason = null, string? Link = null, string? Filter = null, string? Error = null, int Order = 0);

public static class GpoStates
{
    public const string Applied = "ok", Failed = "error", Denied = "denied", Skipped = "skipped", Off = "off";
    public static string Title(string state) => state switch { Applied => "Angekommen", Failed => "Mit Fehler", Denied => "Nicht angekommen", Skipped => "Passt nicht", _ => "Verknüpfung aus" };
}

public static class GpoReasons
{
    /// <summary>Gerät oder Benutzer steht nicht in den Gruppen, für die sie gilt.</summary>
    public const string Security = "security";
    public const string Wmi = "wmi", LinkOff = "link", PartOff = "part", Empty = "empty", Missing = "missing", Blocked = "blocked";
}

/// <summary>Aufträge für <see cref="AgentActions.EntraAction"/>.</summary>
public static class EntraOps
{
    public const string Delta = "delta", Full = "full", Stop = "stop", On = "on", Off = "off";
    public static readonly IReadOnlyList<string> All = [Delta, Full, Stop, On, Off];
}

// ---- Entra ----

/// <param name="Kind">connect oder cloud (Entra Cloud Sync, nur ein Agent).</param>
/// <param name="Service">running, stopped oder missing.</param>
/// <param name="Enabled">Der Abgleich läuft nach Zeitplan; null = unbekannt.</param>
/// <param name="Staging">Liest mit und überträgt nichts.</param>
/// <param name="Running">Gerade läuft ein Abgleich.</param>
/// <param name="AppSignIn">Meldet sich über eine App bei Entra an, nicht mehr über ein Konto; null = unbekannt.</param>
/// <param name="Stopped">Zu viele Löschungen, Entra Connect hat selbst angehalten.</param>
/// <param name="DatabaseMb">Größe der LocalDB. Bei 10 GB ist Schluss.</param>
/// <param name="Objects">So viele Objekte hält Entra Connect mit Entra gleich.</param>
/// <param name="Cloud">Zusätzlich läuft der Agent von Entra Cloud Sync.</param>
public sealed record EntraSyncDto(string Kind, string? Version, string Service, DateTimeOffset? Since,
    bool? Enabled = null, bool? Staging = null, bool? Running = null, int? EveryMinutes = null, DateTimeOffset? NextUtc = null, bool Suspended = false,
    string? Tenant = null, IReadOnlyList<string>? Domains = null, bool? AppSignIn = null, bool? PasswordSync = null, DateTimeOffset? PasswordUtc = null,
    string? Database = null, long? DatabaseMb = null, int? Objects = null,
    EntraStopDto? Stopped = null, IReadOnlyList<EntraRunDto>? Runs = null, IReadOnlyList<EntraErrorDto>? Errors = null, string? Problem = null, bool Cloud = false)
{
    /// <summary>Ab dieser Version gleicht Entra Connect nach dem 07.04.2027 weiter ab.</summary>
    public const string NeededVersion = "2.6.84.0";
    public static readonly DateTimeOffset NeededFrom = new(2027, 4, 7, 0, 0, 0, TimeSpan.Zero);
    public const int MaxRuns = 500, MaxErrors = 500;
}

public sealed record EntraStopDto(int? Deletes, int? Limit, DateTimeOffset? At);

/// <summary>Ein Abgleich: alle Schritte, die zusammengehören.</summary>
/// <param name="Full">Hat alles neu gelesen.</param>
/// <param name="Result">ok, errors, failed oder running.</param>
/// <param name="Text">Ergebnis, wie Entra Connect es nennt.</param>
public sealed record EntraRunDto(string Id, DateTimeOffset Start, DateTimeOffset? End, bool Full, int Added, int Changed, int Removed, string Result, int Errors, string? Text = null, IReadOnlyList<EntraStepDto>? Steps = null);
public sealed record EntraStepDto(string Name, string Connector, DateTimeOffset? Start, DateTimeOffset? End, string Result, int Added, int Changed, int Removed, int Errors);

/// <param name="Code">Name des Fehlers bei Microsoft, z. B. AttributeValueMustBeUnique.</param>
/// <param name="ObjectId">GUID des Objekts im Active Directory, wenn bekannt.</param>
/// <param name="Detail">Meldung von Entra, gekürzt.</param>
public sealed record EntraErrorDto(string Id, string Name, string? Account, string? Kind, string? ObjectId, string Code, string? Attribute, string? Value, string? Detail, DateTimeOffset? Since);
