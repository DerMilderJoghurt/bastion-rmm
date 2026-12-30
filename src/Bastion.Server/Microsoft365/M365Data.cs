using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bastion.Server.Microsoft365;

/// <summary>Die Bereiche, die Bastion aus einem Microsoft 365 liest. Jeder hat seinen eigenen Stand.</summary>
public static class M365Areas
{
    public const string Users = "users", Security = "security", Licenses = "licenses", Mailboxes = "mailboxes", Storage = "storage", Devices = "devices", Apps = "apps", Health = "health", Alerts = "alerts", Audit = "audit", Domains = "domains", Rules = "rules", Guard = "guard";
    /// <summary>In dieser Reihenfolge wird gelesen: Die ersten liefern, was die nächsten brauchen.</summary>
    public static readonly IReadOnlyList<(string Key, string Title)> All =
        [(Users, "Benutzer"), (Security, "Sicherheit"), (Alerts, "Defender"), (Licenses, "Lizenzen"), (Mailboxes, "Postfächer"), (Storage, "Speicher und Teams"), (Devices, "Geräte"), (Apps, "Apps"), (Domains, "Domains"), (Audit, "Änderungsprotokoll"), (Health, "Störungen")];
    /// <summary>Ohne eigenen Reiter. Sie stehen bei den Postfächern und bei der Sicherheit und werden öfter gelesen als der Rest.</summary>
    public static readonly IReadOnlyList<(string Key, string Title)> Quiet = [(Rules, "Regeln im Posteingang"), (Guard, "Notfall-Admin")];
    public static string Title(string key) => All.Concat(Quiet).FirstOrDefault(a => a.Key == key).Title ?? key;

    /// <summary>So steht es in der Datenbank und geht es an die Seite.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static T Read<T>(string? json) where T : new()
    {
        try { return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<T>(json, Json) ?? new(); }
        catch (JsonException) { return new(); }
    }
}

/// <summary>Gemeinsam für jeden Bereich.</summary>
public abstract class M365AreaData
{
    /// <summary>Was beim Kunden fehlt, damit alles zu sehen ist, etwa eine Lizenz. Auf Deutsch, übersetzt wird beim Zeigen.</summary>
    public List<string> Notes { get; set; } = [];
    /// <summary>Was Microsoft beim Lesen verweigert hat: das Recht, das es dafür braucht, und warum (right = die Anwendung hat es noch nicht, license = dem Kunden fehlt die Lizenz, other = unbekannt).</summary>
    public Dictionary<string, string> Closed { get; set; } = [];
    public bool Lacks(string right) => Closed.GetValueOrDefault(right) == "right";
}
/// <summary>Nur das Gemeinsame eines Bereichs.</summary>
public sealed class M365Plain : M365AreaData;

// ---- 1. Benutzer ----

public sealed class M365Users : M365AreaData
{
    public List<M365User> Users { get; set; } = [];
    public List<M365Group> Groups { get; set; } = [];
    public List<M365Admin> Admins { get; set; } = [];
    /// <summary>Die letzte Anmeldung ist bekannt. Dafür braucht es Entra ID P1.</summary>
    public bool SignIns { get; set; }
}
/// <param name="Groups">Stellen in <see cref="M365Users.Groups"/>.</param>
/// <param name="Synced">Kommt aus dem eigenen Active Directory.</param>
public sealed record M365User(string Id, string Name, string Upn, string? Mail, bool Enabled, bool Guest, bool Synced, DateTimeOffset? Created, DateTimeOffset? LastSignIn, string? Department, string? Title, IReadOnlyList<string> Skus)
{
    public IReadOnlyList<string> Roles { get; set; } = [];
    public IReadOnlyList<int> Groups { get; set; } = [];
    /// <summary>Land, in dem das Konto benutzt wird, z. B. DE. Ohne das vergibt Microsoft keine Lizenz.</summary>
    public string? Location { get; init; }
    /// <summary>Woher im eigenen Active Directory: Domäne, Anmeldename und letzter Abgleich.</summary>
    public string? AdDomain { get; init; }
    public string? AdName { get; init; }
    public DateTimeOffset? AdSync { get; init; }
    /// <summary>Ein Gast, der die Einladung noch nicht angenommen hat.</summary>
    public bool Invited { get; init; }
}
/// <param name="Kind">m365, security, mail, list oder dynamic.</param>
/// <param name="Members">null = nicht gezählt.</param>
public sealed record M365Group(string Id, string Name, string Kind, string? Mail, bool Team, bool Dynamic, bool Synced, string? Visibility, DateTimeOffset? Created)
{
    public int? Members { get; set; }
    public int Guests { get; set; }
    public IReadOnlyList<string>? Owners { get; set; }
}
/// <param name="Kind">user, group oder app.</param>
public sealed record M365Admin(string Id, string Name, string? Upn, string Kind, string Role, bool Global);

// ---- 2. Sicherheit ----

public sealed class M365Security : M365AreaData
{
    public List<M365Mfa>? Mfa { get; set; }
    public List<M365Risk>? Risks { get; set; }
    public List<M365RiskyUser>? RiskyUsers { get; set; }
    public List<M365Policy>? Policies { get; set; }
    /// <summary>„Sicherheitsstandards“ von Microsoft, die Mehrfaktor ohne eigene Regeln verlangen.</summary>
    public bool? Defaults { get; set; }
    public M365Score? Score { get; set; }
    /// <summary>Was Benutzer und Gäste ab Werk dürfen.</summary>
    public M365Basics? Basics { get; set; }
    /// <summary>Alte Programme dürfen mit Name und Kennwort E-Mails senden (SMTP AUTH). null = nicht bekannt.</summary>
    public bool? SmtpAuth { get; set; }
}
/// <param name="Consent">Benutzer dürfen fremden Apps selbst zustimmen.</param>
/// <param name="Invites">none, adminsAndGuestInviters, adminsGuestInvitersAndAllMembers oder everyone.</param>
/// <param name="GuestsLikeMembers">Gäste sehen im Verzeichnis so viel wie Mitglieder.</param>
public sealed record M365Basics(bool Consent, bool CreateApps, string Invites, bool GuestsLikeMembers);
public sealed record M365Mfa(string Id, string Name, string Upn, bool Admin, bool Guest, bool Registered, IReadOnlyList<string> Methods) { public bool Enabled { get; set; } = true; }
/// <param name="Level">low, medium, high oder hidden.</param>
public sealed record M365Risk(string Id, DateTimeOffset? At, string User, string Upn, string Type, string Level, string State, string? Ip, string? City, string? Country);
public sealed record M365RiskyUser(string Name, string Upn, string Level, string State, DateTimeOffset? At);
/// <param name="State">enabled, disabled oder report.</param>
/// <param name="Controls">Was verlangt wird: mfa, block, compliantDevice …</param>
public sealed record M365Policy(string Name, string State, bool Everyone, int Users, int Groups, int Excluded, bool AllApps, int Apps, IReadOnlyList<string> Controls, DateTimeOffset? Changed)
{
    /// <summary>Gilt nur für alte Programme, die keinen Mehrfaktor können.</summary>
    public bool Legacy { get; init; }
}
public sealed record M365Score(double Current, double Max, DateTimeOffset? At, IReadOnlyList<M365Tip> Tips) { public double Percent => Max > 0 ? Math.Round(Current / Max * 100, 1) : 0; }
/// <param name="Gain">So viele Punkte fehlen dabei noch.</param>
public sealed record M365Tip(string Title, string? Service, double Points, double Max, string? Url, string? Fix) { public double Gain => Math.Round(Math.Max(0, Max - Points), 2); }

// ---- 3. Lizenzen ----

public sealed class M365Licenses : M365AreaData
{
    public List<M365Sku> Skus { get; set; } = [];
    public List<M365Term> Terms { get; set; } = [];
    /// <summary>Gesperrte Konten, die noch bezahlte Lizenzen haben.</summary>
    public List<M365Idle> Idle { get; set; } = [];

    /// <summary>
    /// Was ein Abo bedeutet, für Kachel, Tabelle und Check gleich: active, grace, locked, replaced oder deleted. Ein altes Abo bleibt bei Microsoft noch Monate gesperrt stehen,
    /// auch wenn längst ein neues für dasselbe Produkt läuft. Deckt das neue alle vergebenen Lizenzen, ist das alte nur noch „ersetzt“.
    /// </summary>
    public string State(M365Term t)
    {
        if (t.Status == "Deleted") return "deleted";
        if (t.Status is not ("Warning" or "Suspended" or "LockedOut")) return "active";
        bool Same(string part) => part.Equals(t.Part, StringComparison.OrdinalIgnoreCase);
        var active = Terms.Where(x => x.Status == "Enabled" && Same(x.Part)).Sum(x => (long)x.Total);
        return active > 0 && active >= Skus.Where(s => Same(s.Part)).Sum(s => (long)s.Used) ? "replaced" : t.Status == "Warning" ? "grace" : "locked";
    }
}
/// <param name="Free">Kostet nichts oder kommt in Tausenderpaketen. Zählt bei Warnungen nicht.</param>
public sealed record M365Sku(string Id, string Part, string Name, int Bought, int Used, int Warning, int Suspended, bool Gratis) { public int Free => Math.Max(0, Bought + Warning - Used); public int Over => Math.Max(0, Used - Bought - Warning); }
/// <param name="End">Dann geht das Abo in den nächsten Stand über, wenn es niemand verlängert: aktiv, Nachfrist, gesperrt, gelöscht. Ob ein aktives sich von selbst verlängert, verrät Microsoft hier nicht.</param>
public sealed record M365Term(string Part, string Name, int Total, string Status, bool Trial, DateTimeOffset? End, DateTimeOffset? Created);
public sealed record M365Idle(string Name, string Upn, IReadOnlyList<string> Licenses) { public string? Id { get; init; } }

// ---- 4. Postfächer ----

public sealed class M365Mailboxes : M365AreaData
{
    public List<M365Mailbox> Boxes { get; set; } = [];
    public List<M365Forward> Forwards { get; set; } = [];
    /// <summary>Microsoft zeigt in den Berichten statt der Namen nur Platzhalter.</summary>
    public bool Hidden { get; set; }
}
/// <param name="Kind">user, shared, room, equipment oder leer.</param>
/// <param name="Quota">Ab hier geht nichts mehr hinaus. 0 = nicht bekannt.</param>
public sealed record M365Mailbox(string Name, string Upn, string Kind, long Used, long Quota, long Items, bool Archive, DateOnly? Active, DateOnly? Created)
{
    public double? Percent => Quota > 0 ? Math.Round(Used * 100.0 / Quota, 1) : null;
    /// <summary>Gehört zu Microsoft 365 Backup.</summary>
    public bool Safe { get; set; }
}
/// <param name="From">mailbox = am Postfach eingestellt, rule = Regel im Posteingang.</param>
/// <param name="External">Das Ziel liegt außerhalb der eigenen Domains.</param>
public sealed record M365Forward(string Name, string Upn, string To, string From, bool External, bool Keeps, bool Enabled);

public sealed class M365Rules : M365AreaData { public List<M365Rule> Rules { get; set; } = []; }
/// <summary>Eine Regel im Posteingang, die E-Mails löscht, versteckt oder nach außen leitet. Harmlose Regeln merkt sich Bastion nicht.</summary>
/// <param name="Weight">2 = sieht nach einem übernommenen Konto aus, 1 = kann gewollt sein, 0 = nur eine Weiterleitung nach außen. Die meldet schon ein eigener Check.</param>
/// <param name="Does">delete, purge, hide, read, out.</param>
/// <param name="Why">everything, words, name, away, folder. Was daran auffällt.</param>
/// <param name="To">Ziele außerhalb.</param>
public sealed record M365Rule(string Id, string User, string Name, string Upn, string Title, bool Enabled, int Weight, IReadOnlyList<string> Does, IReadOnlyList<string> Why, IReadOnlyList<string> To) { public string? Folder { get; init; } }

// ---- Notfall-Admin ----

public sealed class M365Guard : M365AreaData { public List<M365SignIn> SignIns { get; set; } = []; }
public sealed record M365SignIn(string Id, string User, string Name, string Upn, DateTimeOffset? At, bool Ok, string? Error, string? App, string? Ip, string? City, string? Country);

// ---- 5. OneDrive, SharePoint, Teams ----

public sealed class M365Storage : M365AreaData
{
    public List<M365Drive> Drives { get; set; } = [];
    public List<M365Site> Sites { get; set; } = [];
    public List<M365Team> Teams { get; set; } = [];
    /// <summary>disabled, existing, guests oder anyone. null = nicht bekannt.</summary>
    public string? Sharing { get; set; }
    public bool Hidden { get; set; }
}
public sealed record M365Drive(string Name, string Upn, long Used, long Quota, long Files, DateOnly? Active) { public double? Percent => Quota > 0 ? Math.Round(Used * 100.0 / Quota, 1) : null; }
/// <param name="External">Freigabe nach außen laut Bericht, falls Microsoft sie nennt.</param>
/// <param name="Links">Links für jeden, falls Microsoft sie nennt.</param>
public sealed record M365Site(string Name, string? Url, string? Owner, long Used, long Quota, long Files, DateOnly? Active, string? Template, string? External, int? Links) { public double? Percent => Quota > 0 ? Math.Round(Used * 100.0 / Quota, 1) : null; }
public sealed record M365Team(string Name, string? Mail, string? Visibility, IReadOnlyList<string>? Owners, int? Members, int Guests, DateTimeOffset? Created);

// ---- 6. Geräte ----

public sealed class M365Devices : M365AreaData
{
    public List<M365Device> Devices { get; set; } = [];
    public bool Intune { get; set; }
}
/// <param name="Join">entra, hybrid, registered oder leer.</param>
/// <param name="Compliance">compliant, noncompliant, grace, conflict, error, unknown. Nur mit Intune.</param>
public sealed record M365Device(string Id, string Name, string Os, string? Version, string Join, bool Enabled, bool Managed, DateTimeOffset? Seen, string? Compliance, string? Serial, string? User, string? Maker, string? Model, bool? Encrypted, bool? Private, DateTimeOffset? Added)
{
    /// <summary>Auf so einem Gerät könnte der Agent laufen.</summary>
    public bool Pc => Os is "Windows" or "macOS" or "Linux";
    /// <summary>Kennung in Intune. Nur damit lässt es sich aus der Ferne bedienen.</summary>
    public string? Intune { get; init; }
    /// <summary>Anmeldename des Benutzers, dem es in Intune gehört.</summary>
    public string? Upn { get; init; }
}

// ---- 7. Apps ----

public sealed class M365Apps : M365AreaData { public List<M365App> Apps { get; set; } = []; }
/// <param name="Own">In diesem Verzeichnis selbst angelegt.</param>
/// <param name="Access">Darf ohne angemeldeten Benutzer.</param>
/// <param name="Delegated">Darf im Namen angemeldeter Benutzer.</param>
/// <param name="Everyone">Ein Administrator hat für alle Benutzer zugestimmt.</param>
public sealed record M365App(string Id, string Name, bool Own, bool Enabled, string? Publisher, bool Verified, DateTimeOffset? Created, IReadOnlyList<M365Key> Keys, IReadOnlyList<string> Access, IReadOnlyList<string> Delegated, bool Everyone)
{
    /// <summary>Kann viel anrichten: alles ändern, fremde Postfächer oder Dateien lesen.</summary>
    public bool Strong { get; set; }
}
/// <param name="Secret">Kennwort, sonst ein Zertifikat.</param>
public sealed record M365Key(string? Name, DateTimeOffset? End, bool Secret);

// ---- 8. Störungen ----

public sealed class M365Health : M365AreaData
{
    public List<M365Service> Services { get; set; } = [];
    public List<M365Issue> Issues { get; set; } = [];
    public List<M365Message> Messages { get; set; } = [];
}
public sealed record M365Service(string Name, string Status) { public bool Ok => Status is "serviceOperational" or "serviceRestored" or "falsePositive" or "postIncidentReviewPublished" or "resolved" or "resolvedExternal"; }
/// <param name="Incident">Störung, sonst nur ein Hinweis.</param>
public sealed record M365Issue(string Id, string Title, string Service, string? Feature, bool Incident, string Status, DateTimeOffset? Start, DateTimeOffset? Changed, string? Impact);
/// <param name="Category">planForChange, preventOrFixIssue oder stayInformed.</param>
public sealed record M365Message(string Id, string Title, string Category, IReadOnlyList<string> Services, bool Major, DateTimeOffset? Act, DateTimeOffset? Start, DateTimeOffset? Changed);

// ---- 9. Meldungen von Defender ----

public sealed class M365Alerts : M365AreaData { public List<M365Alert> Alerts { get; set; } = []; }
/// <param name="Level">informational, low, medium oder high.</param>
/// <param name="Status">new, inProgress oder resolved.</param>
/// <param name="Who">Benutzer und Geräte, um die es geht.</param>
public sealed record M365Alert(string Id, string Title, string? Text, string Level, string Status, string? Category, string Service, DateTimeOffset? At, DateTimeOffset? Changed, string? Assigned, string? Fix, string? Url, IReadOnlyList<string> Who)
{
    public bool Open => Status != "resolved";
    [JsonIgnore] public int Rank => Level switch { "high" => 3, "medium" => 2, "low" => 1, _ => 0 };
}

// ---- 10. Änderungsprotokoll ----

public sealed class M365Audit : M365AreaData { public List<M365Change> Changes { get; set; } = []; }
/// <param name="Activity">Was geschah, in den Worten von Microsoft.</param>
/// <param name="App">Eine Anwendung war es, kein Mensch.</param>
public sealed record M365Change(string Id, DateTimeOffset? At, string Activity, string Category, string Service, bool Ok, string? Reason, string By, string? Upn, bool App, string? Ip, IReadOnlyList<M365ChangeTarget> Targets);
public sealed record M365ChangeTarget(string Name, string Kind, IReadOnlyList<M365ChangeValue> Values);
public sealed record M365ChangeValue(string Name, string? Before, string? After);

// ---- 11. Domains ----

public sealed class M365Domains : M365AreaData { public List<M365Domain> Domains { get; set; } = []; }
/// <param name="Mail">Postfächer benutzen sie. Nur dann zählen SPF, DKIM und DMARC.</param>
public sealed record M365Domain(string Name, bool Verified, bool Default, bool Initial, bool Federated, bool Mail, M365Dns? Spf, M365Dns? Dkim, M365Dns? Dmarc);
/// <param name="State">ok, warn, bad oder unknown.</param>
/// <param name="Text">Was damit ist, auf Deutsch.</param>
public sealed record M365Dns(string State, string Text, string? Record = null);
