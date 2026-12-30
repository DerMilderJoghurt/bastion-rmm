using Bastion.Server.Blocks;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Workflows;

/// <summary>Ein Eingabefeld im Editor.</summary>
/// <param name="Type">text, area, number, choice, switch, secret oder eine Auswahl aus Bastion: tag, field, job, script, values, package, site, role, user, workflow, block, check, controller, operation, assignment, schedule.</param>
/// <param name="If">Nur zeigen, wenn ein anderes Feld einen dieser Werte hat, zum Beispiel „op=add,remove“.</param>
public sealed record WorkflowField(string Key, string Label, string Type, bool Required = false, string Hint = "", string Usual = "", IReadOnlyList<(string Value, string Label)>? Choices = null, string If = "")
{
    /// <summary>Darf Platzhalter wie {Gerät} enthalten.</summary>
    public bool Fills => Type is "text" or "area";
}

/// <param name="Group">Überschrift in der Auswahl.</param>
/// <param name="Icon">Pfad des Symbols.</param>
/// <param name="Rights">Rechte, ohne die sich der Schritt weder speichern noch ausführen lässt. Je nach Feld kommen weitere dazu, siehe WorkflowRules.</param>
/// <param name="Disturbs">Stört das Gerät oder löscht etwas, braucht deshalb beim Anlegen eine Bestätigung.</param>
/// <param name="Device">Braucht ein Gerät: agent, network, any oder leer.</param>
public sealed record WorkflowKind(string Key, string Label, string Text, string Group, string Icon, IReadOnlyList<WorkflowField> Fields, IReadOnlyList<string>? Rights = null, bool Disturbs = false, string Device = "")
{
    /// <summary>Schritt aus einer fertigen Aktion (ab 0.113.0).</summary>
    public DeviceBlock? Ready { get; init; }
}

/// <summary>Alle Auslöser und Schritte mit ihren Feldern. Der Editor im Browser, die Prüfung beim Speichern, API und MCP lesen daraus.</summary>
public static class WorkflowCatalog
{
    // ---- Auslöser ----
    public const string Schedule = "schedule", New = "new", Offline = "offline", Online = "online", Alarm = "alarm", AlarmEnd = "alarmEnd", Check = "check", Job = "job", Tag = "tag", Field = "field",
        Inventory = "inventory", Admin = "admin", Role = "role", Vuln = "vuln", UpdateFail = "updateFail", Restart = "restart", Maintenance = "maintenance", Found = "found", Unseen = "unseen", Date = "date",
        Login = "login", Hand = "hand", Hook = "hook", Button = "button", Mail = "mail";
    // ---- Schritte mit eigener Behandlung ----
    public const string Branch = "branch", Each = "each", Block = "block", Wait = "wait", Approve = "approve", End = "end", Remove = "remove", Any = "any", Notify = "notify", Web = "web", Script = "script", Start = "workflow", Note = "record", Ai = "ai";
    /// <summary>So beginnt die Art eines Schritts aus einer fertigen Aktion, zum Beispiel „do.isolate“.</summary>
    public const string Do = "do.";
    /// <summary>Diese Auslöser starten immer für sich allein, auch wenn sonst mehrere Ereignisse zusammenkommen müssen.</summary>
    public static readonly string[] Direct = [Hand, Hook, Button, Mail];

    private const string Clock = "M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16zM12 8v4l3 2", Pc = "M4 5h16v11H4zM9 20h6M12 16v4", Bell = "M6 16V11a6 6 0 0 1 12 0v5l2 2H4zM10 20h4", TagIcon = "M4 4h8l8 8-8 8-8-8zM8 8h.01",
        HandIcon = "M8 12V6a1.500 1.500 0 0 1 3 0v5V4.500a1.500 1.500 0 0 1 3 0V11V6a1.500 1.500 0 0 1 3 0v8a6 6 0 0 1-6 6c-3 0-4-2-7-7 1-1.500 3-1 4 1", WebIcon = "M10 14a4 4 0 0 0 6 0l3-3a4 4 0 0 0-6-6l-1 1M14 10a4 4 0 0 0-6 0l-3 3a4 4 0 0 0 6 6l1-1",
        FieldIcon = "M4 7h16v10H4zM8 10v4", JobIcon = "M13 2L4 14h7l-1 8 9-12h-7z", Shield = "M12 3l8 4v5c0 5-3.500 8-8 9-4.500-1-8-4-8-9V7zM12 8v5M12 16.500h.01", Wrench = "M14.700 6.300a4 4 0 0 0-5.400 5.400L3 18l3 3 6.300-6.300a4 4 0 0 0 5.400-5.400l-2.500 2.500-2.500-.500-.500-2.500z",
        Cube = "M12 3l8 4.500v9L12 21l-8-4.500v-9zM4 7.500l8 4.500 8-4.500M12 12v9", Glass = "M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.500-3.500", User = "M12 4a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM4 21c0-4 4-6 8-6s8 2 8 6", Power = "M12 3v9M6.300 6.300a8 8 0 1 0 11.400 0",
        Cal = "M5 5h14v15H5zM5 10h14M9 3v4M15 3v4", Code = "M8 8l-4 4 4 4M16 8l4 4-4 4M13 6l-2 12", Net = "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4", Hour = "M7 3h10M7 21h10M8 3c0 5 8 6 8 9s-8 4-8 9M16 3c0 5-8 6-8 9s8 4 8 9", Msg = "M4 5h16v11H8l-4 4z",
        Fork = "M6 4v16M6 12h6a6 6 0 0 0 6-6V4M15 7l3-3 3 3", Ok = "M5 12l5 5 9-10", Move = "M4 12h15M14 7l5 5-5 5", Bin = "M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3", Mon = "M4 5h16v14H4zM8 14l3-4 2 3 3-5", Again = "M20 12a8 8 0 1 1-2.300-5.700M20 4v5h-5",
        Gear = "M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM12 2v3M12 19v3M4.900 4.900L7 7M17 17l2.100 2.100M2 12h3M19 12h3M4.900 19.100L7 17M17 7l2.100-2.100", Flow = "M4 4h6v6H4zM14 14h6v6h-6zM7 10v4a3 3 0 0 0 3 3h4", MailIcon = "M3 6h18v12H3zM3 7l9 6 9-6", Brain = "M12 3l1.800 4.700L18.500 9.500l-4.700 1.800L12 16l-1.800-4.700L5.500 9.500l4.700-1.800zM18 15l.900 2.100L21 18l-2.100.900L18 21l-.900-2.100L15 18l2.100-.900z", Page = "M5 4h14v16H5zM9 8h6M9 12h6M9 16h3", Stack = "M12 3l9 5-9 5-9-5zM3 13l9 5 9-5";

    private static WorkflowField Text(string key, string label, bool required = false, string hint = "", string usual = "", string only = "") => new(key, label, "text", required, hint, usual, null, only);
    private static WorkflowField Pick(string key, string label, string usual, params (string, string)[] choices) => new(key, label, "choice", true, "", usual, choices);
    private static WorkflowField On(string key, string label, bool usual = false, string hint = "", string only = "") => new(key, label, "switch", false, hint, usual ? "true" : "false", null, only);
    private static WorkflowField Number(string key, string label, string usual, string hint = "", string only = "") => new(key, label, "number", true, hint, usual, null, only);
    private static readonly WorkflowField Delay = new("delay", "Erst nach so vielen Minuten", "number", false, "Nur, wenn es dann immer noch so ist. 0 = sofort.", "0");

    /// <summary>Alarme gibt es auch ohne Gerät, bei Microsoft 365 (ab 0.116.0). Ohne Angabe zählen wie bisher nur die von Geräten.</summary>
    public const string Source = "of", Devices = "devices", Cloud = "m365";
    private static readonly WorkflowField From = Pick(Source, "Von", Devices, (Devices, "Geräten"), (Cloud, "Microsoft 365"), ("any", "Beiden"));

    public static readonly IReadOnlyList<WorkflowKind> Triggers =
    [
        new(Schedule, "Zeitplan", "Alle x Minuten, Stunden oder Tage, oder zu festen Uhrzeiten", "Von selbst", Clock,
            [new("plan", "Wann", "schedule", true), Pick("for", "Läuft für", "devices", ("devices", "Jedes Gerät, auf das die Bedingungen zutreffen"), ("none", "Einmal, ohne Gerät"))]),
        new(New, "Neues Gerät", "Ein Agent ist neu und sein erstes Inventar ist da", "Geräte", Pc, []),
        new(Offline, "Gerät offline", "Auf Wunsch erst nach einer Wartezeit", "Geräte", Pc, [Delay, On("ignore", "Geplante Ausfälle auslassen", true, "Heruntergefahren oder in Wartung")]),
        new(Online, "Gerät wieder online", "Nach einem Ausfall", "Geräte", Pc, [Delay]),
        new(Unseen, "Lange nicht gesehen", "Ein Gerät war mehrere Tage nicht mehr da", "Geräte", Hour, [Number("days", "Tage", "30")]),
        new(Alarm, "Alarm geöffnet", "Von allen oder nur von bestimmten Checks", "Alarme und Checks", Bell,
            [From, Pick("level", "Schwere", "any", ("any", "Warnung oder kritisch"), ("critical", "Nur kritisch")), Text("name", "Name des Checks enthält"), Delay]),
        new(AlarmEnd, "Alarm geschlossen", "Alles ist wieder in Ordnung", "Alarme und Checks", Bell, [From, Text("name", "Name des Checks enthält")]),
        new(Check, "Check wechselt den Status", "Auch ohne Alarm, zum Beispiel zurück auf OK", "Alarme und Checks", Mon,
            [From, Pick("to", "Neuer Status", "any", ("any", "Egal"), ("0", "OK"), ("1", "Warnung"), ("2", "Kritisch")), Text("name", "Name des Checks enthält")]),
        new(Job, "Job fertig", "Erfolgreich, fehlgeschlagen oder beides", "Alarme und Checks", JobIcon,
            [new("job", "Job", "job", false, "Leer = jeder Job"), Pick("result", "Ergebnis", "failed", ("failed", "Fehlgeschlagen"), ("ok", "Erfolgreich"), ("any", "Beides"))]),
        new(Tag, "Tag geändert", "Gesetzt oder entfernt", "Änderungen", TagIcon, [new("tag", "Tag", "tag", false, "Leer = jeder Tag"), Pick("op", "Was", "add", ("add", "Kommt dazu"), ("remove", "Fällt weg"), ("any", "Beides"))]),
        new(Field, "Eigenes Feld geändert", "Auf einen Wert oder überhaupt", "Änderungen", FieldIcon, [new("field", "Eigenes Feld", "field", true), Text("value", "Neuer Wert", hint: "Leer = jede Änderung")]),
        new(Date, "Datum rückt näher", "Zum Beispiel das Ende der Garantie in einem eigenen Feld", "Änderungen", Cal, [new("field", "Eigenes Feld mit Datum", "field", true), Number("days", "Tage vorher", "14")]),
        new(Inventory, "Inventar geändert", "Programme, Hardware, Benutzer oder Adressen", "Änderungen", Mon,
            [Pick("area", "Bereich", "software", ("software", "Programme"), ("hardware", "Hardware"), ("users", "Lokale Benutzer"), ("os", "Betriebssystem"), ("ip", "IP-Adressen"), ("bitlocker", "BitLocker"), ("any", "Alles")),
             Pick("op", "Was", "add", ("add", "Kommt dazu"), ("remove", "Fällt weg"), ("change", "Ändert sich"), ("any", "Alles davon")), Text("name", "Name enthält")]),
        new(Admin, "Neuer lokaler Administrator", "Ein Benutzer kommt dazu oder bekommt die Rechte", "Änderungen", User, []),
        new(Role, "Serverrolle geändert", "Zum Beispiel wird ein Server Domänencontroller", "Änderungen", Cube, [Pick("op", "Was", "add", ("add", "Kommt dazu"), ("remove", "Fällt weg"), ("any", "Beides")), Text("name", "Rolle enthält", hint: "Zum Beispiel AD-Domain-Services oder Hyper-V")]),
        new(Login, "Benutzer meldet sich an", "Lokal oder über das Netz", "Änderungen", User, [Text("name", "Benutzer enthält")]),
        new(Vuln, "Neue Schwachstelle", "Bastion findet eine, die es am Gerät noch nicht gab", "Updates und Sicherheit", Shield,
            [Pick("level", "Ab Schwere", "4", ("4", "Kritisch"), ("3", "Hoch"), ("2", "Mittel")), On("exploited", "Nur, wenn sie schon ausgenutzt wird")]),
        new(UpdateFail, "Update fehlgeschlagen", "Windows-Update, Programm oder Paket", "Updates und Sicherheit", Shield, [Text("name", "Name enthält")]),
        new(Restart, "Neustart nötig", "Das System wartet auf einen Neustart", "Updates und Sicherheit", Again, [Delay]),
        new(Maintenance, "Wartung beginnt oder endet", "Von Hand gesetzt oder geplant", "Updates und Sicherheit", Wrench, [Pick("op", "Was", "start", ("start", "Beginnt"), ("end", "Endet"), ("any", "Beides"))]),
        new(Found, "Neues Gerät im Netz", "Ein Netzwerkscan findet ein Gerät, das vorher nicht da war", "Netzwerk", Net, [Text("name", "Hersteller, Name oder Adresse enthält")]),
        new(Hand, "Von Hand", "Knopf in der Liste, am Gerät und für mehrere Geräte", "Auf Zuruf", HandIcon, []),
        new(Hook, "Webadresse", "Ein anderes Programm ruft eine geheime Adresse auf, zum Beispiel n8n", "Auf Zuruf", WebIcon, [On("device", "Der Aufruf nennt ein Gerät", true, "In „device“ steht sein Name oder seine Id. Sonst läuft der Workflow ohne Gerät.")], [P.WorkflowsHook]),
        new(Button, "Knopf im Agent-Fenster", "Der Benutzer am Gerät startet ihn selbst", "Auf Zuruf", HandIcon,
            [Text("label", "Beschriftung", true, usual: "Drucker reparieren"), Text("hint", "Erklärung für den Benutzer")], [P.WorkflowsButton]),
        new(Mail, "E-Mail kommt an", "Im Postfach aus den Einstellungen, nur von Absendern, die du hier nennst", "Auf Zuruf", MailIcon,
            [new("from", "Absender", "area", true, "Je Zeile eine Adresse oder mit *@firma.de alle dieser Domäne. Ein Absender lässt sich fälschen, wenn dein Mailserver das nicht prüft."), Text("subject", "Betreff enthält"),
             On("device", "Im Betreff oder Text steht ein Gerät", false, "Bastion sucht nach dem Namen eines Geräts. Passt keiner oder passen mehrere, läuft nichts.")], [P.WorkflowsMail]),
    ];

    private static readonly WorkflowField Controller = new("dc", "Domänencontroller", "controller", false, "Leer = das Gerät des Laufs"), Person = Text("user", "Anmeldename", true, "Zum Beispiel {Eingabe.anmeldename}");

    public static readonly IReadOnlyList<WorkflowKind> Steps =
    [
        // ---- Am Gerät ----
        new("job", "Job starten", "Einen vorhandenen Job, auf Wunsch auf das Ende warten", "Am Gerät", JobIcon,
            [new("job", "Job", "job", true), On("wait", "Auf das Ende warten", true, "Schlägt der Job fehl, gilt auch der Schritt als fehlgeschlagen."), Number("minutes", "Höchstens so viele Minuten", "60", only: "wait=true")], [P.JobsRunStart], Device: "agent"),
        new(Script, "Skript ausführen", "Aus der Bibliothek, mit Eingaben. Das Ergebnis können spätere Schritte benutzen", "Am Gerät", Code,
            [new("script", "Skript", "script", true), new("values", "Eingaben", "values")], [P.LibraryRun], Device: "agent"),
        new("maintenance", "Wartung", "Für eine Dauer starten oder beenden", "Am Gerät", Wrench, [Pick("op", "Was", "start", ("start", "Starten"), ("end", "Beenden")), Number("hours", "Stunden", "1", only: "op=start"), Text("note", "Notiz", only: "op=start")], [P.DevicesMaintenanceSwitch], Device: "any"),
        new("message", "Nachricht an den Benutzer", "Erscheint auf dem Bildschirm des Geräts", "Am Gerät", Msg, [Text("title", "Überschrift", true), new("text", "Text", "area", true), On("later", "Zustellen, sobald das Gerät wieder da ist", true)], [P.DevicesMessageOne], Device: "agent"),
        new("power", "Neu starten, herunterfahren oder wecken", "Mit Hinweis an den Benutzer", "Am Gerät", Power,
            [Pick("op", "Was", "restart", ("restart", "Neu starten"), ("shutdown", "Herunterfahren"), ("wake", "Wecken (Wake-on-LAN)")), Number("delay", "Wartezeit in Sekunden", "60", only: "op=restart,shutdown"), Text("message", "Hinweis an den Benutzer", only: "op=restart,shutdown"),
             On("back", "Warten, bis das Gerät wieder da ist", true, "Höchstens 30 Minuten", "op=restart,wake")], Disturbs: true, Device: "agent"),
        new("service", "Dienst", "Starten, neu starten oder beenden", "Am Gerät", Gear, [Pick("op", "Was", "restart", ("restart", "Neu starten"), ("start", "Starten"), ("stop", "Beenden")), Text("name", "Name des Dienstes", true, "Zum Beispiel Spooler")], Disturbs: true, Device: "agent"),
        new("install", "Paket installieren", "Programm, eigenes Paket oder Softwarepaket", "Am Gerät", Cube, [new("package", "Paket", "package", true), Text("version", "Version", hint: "Leer = die neueste"), Text("parameters", "Weitere Parameter")], [P.SoftwareInstallNew], Device: "agent"),
        new("uninstall", "Programm deinstallieren", "Alle Programme, deren Name passt", "Am Gerät", Bin, [Text("name", "Name des Programms", true, "Ganzer Name oder mit * am Ende, zum Beispiel „Beispiel Toolbar*“")], [P.SoftwareUninstall, P.SoftwareView], Disturbs: true, Device: "agent"),
        new("updates", "Updates installieren", "Windows-Updates oder Programme mit Schwachstellen", "Am Gerät", Shield, [Pick("what", "Was", "system", ("system", "Alle ausstehenden Updates des Systems"), ("trigger", "Das Programm aus dem Auslöser"), ("critical", "Alle Programme mit kritischen Schwachstellen"))], Disturbs: true, Device: "agent"),
        new("scan", "Nachsehen lassen", "Inventar, Schwachstellen, Updates oder Checks", "Am Gerät", Glass, [Pick("what", "Was", "inventory", ("inventory", "Inventar neu lesen"), ("vuln", "Nach Schwachstellen suchen"), ("updates", "Nach Updates suchen"), ("checks", "Alle Checks jetzt ausführen"))], Device: "agent"),
        // ---- Fertige Aktionen ----
        .. BlockCatalog.All.Select(b => new WorkflowKind(Do + b.Key, b.Label, b.Text, "Fertige Aktionen", b.Icon, [new("values", "Eingaben", "values")], [b.Right], b.Disturbs, "agent") { Ready = b }),
        // ---- In Bastion ----
        new("tag", "Tag setzen oder entfernen", "Am Gerät", "In Bastion", TagIcon, [Pick("op", "Was", "add", ("add", "Setzen"), ("remove", "Entfernen")), new("tag", "Tag", "tag", true)], [P.DevicesEditTags], Device: "any"),
        new("field", "Eigenes Feld füllen", "Fester Text, Platzhalter oder Ergebnis eines Skripts", "In Bastion", FieldIcon, [new("field", "Eigenes Feld", "field", true), Text("value", "Wert", hint: "Leer = Wert entfernen"), On("empty", "Nur, wenn das Feld noch leer ist")], [P.DevicesEditFields], Device: "any"),
        new("move", "Gerät verschieben", "Zu einem anderen Kunden oder Standort", "In Bastion", Move, [new("site", "Standort", "site", true)], [P.DevicesEditSite], Device: "agent"),
        new("alarm", "Alarm bearbeiten", "Bestätigen oder zurückstellen", "In Bastion", Bell,
            [Pick("which", "Welcher", "trigger", ("trigger", "Der Alarm aus dem Auslöser"), ("all", "Alle offenen Alarme des Geräts")), Pick("op", "Was", "ack", ("ack", "Bestätigen"), ("snooze", "Zurückstellen"), ("close", "Erledigt, auch Fehler von Jobs")), Number("hours", "Stunden", "4", only: "op=snooze"), Text("note", "Notiz")], [P.ChecksEditAlarms], Device: "any"),
        new("assignment", "Zuweisung oder Check-Paket", "Das Gerät davon ausnehmen oder wieder aufnehmen", "In Bastion", Stack, [new("rule", "Zuweisung", "assignment", true, "Neu geben geht mit einem Tag: Die Zuweisung filtert nach dem Tag, der Schritt „Tag setzen“ vergibt ihn."), Pick("op", "Was", "add", ("add", "Wieder aufnehmen"), ("remove", "Ausnehmen"))], [P.AssignmentsEditChange], Device: "any"),
        new(Note, "Stand festhalten", "Hardware, Programme, Benutzer, Felder und Notizen als Protokoll, auch nach dem Entfernen lesbar", "In Bastion", Page, [Text("title", "Überschrift", usual: "Stand vom {Datum}")], [P.DevicesView], Device: "agent"),
        new(Remove, "Gerät entfernen", "Fragt bei jedem Lauf vorher nach", "In Bastion", Bin, [On("uninstall", "Agent am Gerät deinstallieren", true)], [P.DevicesRemoveDevice], Disturbs: true, Device: "agent"),
        // ---- Melden ----
        new(Notify, "Meldung schicken", "An Benutzer in Bastion oder über die eingerichteten Wege wie Telegram und E-Mail", "Melden", Bell,
            [Pick("to", "An", "team", ("team", "Alle eingerichteten Wege"), ("role", "Alle mit einer Rolle"), ("user", "Einen Benutzer"), ("owner", "Mich")), new("role", "Rolle", "role", true, If: "to=role"), new("user", "Benutzer", "user", true, If: "to=user"),
             Text("title", "Überschrift", true, usual: "{Workflow}"), new("text", "Text", "area", true, Usual: "{Gerät} bei {Kunde}: {Auslöser}"), Pick("collect", "Wann", "now", ("now", "Sofort"), ("hour", "Gesammelt, jede Stunde"), ("day", "Gesammelt, morgens um 8 Uhr"))]),
        new(Web, "Webadresse aufrufen", "Zum Beispiel n8n, mit Angaben zum Gerät", "Melden", WebIcon,
            [Text("url", "Adresse", true, "https://…"), Pick("method", "Art", "POST", ("POST", "POST"), ("GET", "GET"), ("PUT", "PUT")), new("body", "Inhalt", "area", false, "Leer = alle Angaben als JSON", If: "method=POST,PUT"), new("secret", "Kopfzeile „Authorization“", "secret", false, "Bleibt verschlüsselt und kommt nie in Export oder Community.")], [P.WorkflowsWeb]),
        // ---- KI ----
        new(Ai, "KI fragen", "Fasst zusammen, was passiert ist, und schlägt eine Lösung vor. Sie führt nie etwas aus", "Melden", Brain,
            [new("model", "Modell", "model", false, "Leer = das erste Modell in den Einstellungen"), new("ask", "Aufgabe", "area", true, "", "Fasse in höchstens fünf Sätzen zusammen, was passiert ist, nenne die wahrscheinliche Ursache und schlage eine Lösung vor."),
             new("facts", "Das bekommt sie dazu", "area", true, "Alles hier geht an den Anbieter des Modells. Merke dir das Ergebnis unter einem Namen, dann steht die Antwort in der nächsten Meldung.", "{Gerät} ({Betriebssystem}): {Auslöser}\n{Meldung}\n{Fehler}")], [P.AiChat]),
        // ---- Ablauf ----
        new(Wait, "Warten und erneut prüfen", "Danach nur weiter, wenn die Bedingungen noch zutreffen", "Ablauf", Hour, [Number("minutes", "Minuten", "10"), On("again", "Nur weiter, wenn die Bedingungen noch zutreffen", true)]),
        new(Branch, "Verzweigung", "Je nach Gerät oder Ergebnis anders weiter", "Ablauf", Fork, [Pick("by", "Entscheidet nach", "device", ("device", "Bedingungen am Gerät"), ("value", "Einem Wert")), Text("left", "Wert", true, "Zum Beispiel {Ergebnis.platz} oder {Lauf.HeuteAmGerät}", only: "by=value"),
            new("cmp", "Vergleich", "choice", true, "", "eq", Compare, "by=value"), Text("right", "Womit", only: "by=value")]),
        new(Each, "Für jedes Gerät", "Die Schritte darin laufen für jedes passende Gerät einzeln", "Ablauf", Stack, [Number("max", "Höchstens so viele Geräte", "25"), Number("wave", "Gleichzeitig höchstens", "5", "So entstehen Wellen: Erst wenn eine fertig ist, folgt die nächste."), On("stop", "Bei einem Fehler nicht weitermachen", true)]),
        new(Approve, "Auf Freigabe warten", "Jemand muss erst zustimmen", "Ablauf", Ok, [Text("text", "Frage", true, usual: "Darf {Workflow} bei {Gerät} weitermachen?"), new("role", "Wer darf zustimmen", "role", false, "Leer = alle mit dem Recht „Freigaben erteilen“"), Number("hours", "Ohne Antwort abbrechen nach Stunden", "24")]),
        new(Start, "Anderen Workflow starten", "Für dasselbe Gerät", "Ablauf", Flow, [new("workflow", "Workflow", "workflow", true), On("wait", "Auf das Ende warten")]),
        new(Block, "Baustein", "Schritte, die mehrere Workflows gemeinsam benutzen", "Ablauf", Cube, [new("block", "Baustein", "block", true)]),
        new(End, "Workflow beenden", "Alles danach entfällt", "Ablauf", Power, [Pick("as", "Als", "ok", ("ok", "Erfolgreich"), ("failed", "Fehlgeschlagen")), Text("message", "Meldung")]),
        // ---- Active Directory ----
        new("adNew", "Mitarbeiter anlegen", "Benutzer in der Domäne mit Gruppen", "Active Directory", User,
            [Controller, Text("first", "Vorname", true, usual: "{Eingabe.vorname}"), Text("last", "Nachname", true, usual: "{Eingabe.nachname}"), Text("user", "Anmeldename", true, usual: "{Eingabe.anmeldename}"), Text("folder", "Ordner in der Domäne", true, "Name oder Pfad, zum Beispiel „Mitarbeiter“"),
             Text("groups", "Gruppen", hint: "Mit Komma getrennt"), Text("password", "Startkennwort", true, "Eine Eingabe vom Typ Kennwort, zum Beispiel {Eingabe.kennwort}. Es steht nie im Verlauf.", "{Eingabe.kennwort}")], [P.AdManageUsers, P.AdManageMembers, P.AdView], Disturbs: true),
        new("adLeave", "Mitarbeiter ausscheiden", "Konto deaktivieren, Kennwort ersetzen, Gruppen entfernen", "Active Directory", User, [Controller, Person, On("groups", "Aus allen Gruppen entfernen", true), On("logoff", "An allen Geräten des Kunden abmelden", true), Text("note", "Notiz am Konto", usual: "Ausgeschieden am {Datum}")], [P.AdManageLeave, P.AdView], Disturbs: true),
        new("adGroups", "Gruppen ändern", "Benutzer aufnehmen oder entfernen", "Active Directory", User, [Controller, Person, Pick("op", "Was", "add", ("add", "Aufnehmen"), ("remove", "Entfernen")), Text("groups", "Gruppen", true, "Mit Komma getrennt")], [P.AdManageMembers, P.AdView], Disturbs: true),
        new("adPassword", "Kennwort zurücksetzen", "Auf Wunsch gleich entsperren", "Active Directory", User, [Controller, Person, Text("password", "Neues Kennwort", true, "Eine Eingabe vom Typ Kennwort, zum Beispiel {Eingabe.kennwort}. Es steht nie im Verlauf.", "{Eingabe.kennwort}"), On("change", "Bei der nächsten Anmeldung ändern", true), On("unlock", "Konto entsperren", true)], [P.AdPasswordReset, P.AdView], Disturbs: true),
        // ---- Netzwerk ----
        new("netRestart", "Netzwerkgerät neu starten", "Router, OPNsense oder MikroTik, vorher mit Sicherung", "Netzwerk", Net, [On("backup", "Vorher die Konfiguration sichern", true, "Klappt das nicht, startet das Gerät nicht neu.")], Disturbs: true, Device: "any"),
        new("netBackup", "Konfiguration sichern", "OPNsense oder MikroTik", "Netzwerk", Net, [], [P.ConfigBackupCreate], Device: "any"),
        new("netScan", "Netz durchsuchen", "Das Gerät sucht in seinem Netz nach anderen", "Netzwerk", Glass, [], [P.VpnNetworkScan], Device: "agent"),
        // ---- Alles andere ----
        new(Any, "Andere Funktion", "Jede Funktion der API, für alles, wofür es keinen eigenen Schritt gibt", "Mehr", Gear, [new("operation", "Funktion", "operation", true), new("args", "Angaben", "area", false, "Als JSON, zum Beispiel {\"id\": \"{Gerät.Id}\"}. Welche es gibt, steht in der API-Beschreibung.")]),
    ];

    /// <summary>Vergleiche einer Verzweigung nach einem Wert.</summary>
    public static IReadOnlyList<(string Value, string Label)> Compare => [("eq", "ist gleich"), ("neq", "ist nicht gleich"), ("contains", "enthält"), ("notcontains", "enthält nicht"), ("gt", "ist größer als"), ("ge", "ist mindestens"), ("lt", "ist kleiner als"), ("le", "ist höchstens"), ("empty", "ist leer"), ("notempty", "ist nicht leer")];

    private static readonly Dictionary<string, WorkflowKind> ByTrigger = Triggers.ToDictionary(t => t.Key), ByStep = Steps.ToDictionary(t => t.Key);
    /// <summary>Alles davon für API und KI, die daraus einen Entwurf bauen.</summary>
    public static object Describe() => new
    {
        triggers = Triggers.Select(Part), steps = Steps.Select(Part), placeholders = Placeholders.Select(p => new { key = p.Key, text = Texts.Say(p.Text) }),
    };

    private static object Part(WorkflowKind k) => new
    {
        kind = k.Key, label = Texts.Say(k.Label), text = Texts.Say(k.Text), disturbs = k.Disturbs, rights = k.Rights, inputs = k.Ready is { } b ? BlockCatalog.Asking(b) : null,
        fields = k.Fields.Select(f => new { key = f.Key, label = Texts.Say(f.Label), type = f.Type, required = f.Required, hint = f.Hint.Length > 0 ? Texts.Say(f.Hint) : null, usual = f.Usual, onlyIf = f.If.Length > 0 ? f.If : null, choices = f.Choices?.Select(c => new { value = c.Value, label = Texts.Say(c.Label) }) }),
    };

    public static WorkflowKind? TriggerOf(string? kind) => ByTrigger.GetValueOrDefault(kind ?? "");
    /// <summary>Skript, das ein Schritt ausführt: aus der Bibliothek oder das einer fertigen Aktion.</summary>
    public static string? ScriptOf(WorkflowStep s) => s.Kind == Script ? s.With.GetValueOrDefault("script") : StepOf(s.Kind)?.Ready?.Id.ToString();
    public static WorkflowKind? StepOf(string? kind) => ByStep.GetValueOrDefault(kind ?? "");

    /// <summary>Platzhalter für Texte, zum Anklicken im Editor. Dazu kommen eigene Felder, Variablen, Eingaben und Ergebnisse.</summary>
    public static readonly IReadOnlyList<(string Key, string Text)> Placeholders =
    [
        ("Gerät", "Name des Geräts"), ("Kunde", "Kunde"), ("Standort", "Standort"), ("Auslöser", "Was passiert ist"), ("Betriebssystem", "Betriebssystem"), ("Benutzer", "Zuletzt angemeldeter Benutzer"), ("IP", "Interne IP-Adresse"), ("Check", "Name des Checks"),
        ("Meldung", "Meldung des Checks oder Jobs"), ("Name", "Programm, Benutzer, Tag oder Feld aus dem Auslöser"), ("Vorher", "Bisheriger Wert"), ("Nachher", "Neuer Wert"), ("Workflow", "Name des Workflows"), ("Datum", "Heute"), ("Uhrzeit", "Jetzt"), ("Fehler", "Letzter Fehler in diesem Lauf"),
        ("Mail.Betreff", "Betreff der E-Mail"), ("Mail.Text", "Text der E-Mail"), ("Mail.Von", "Absender der E-Mail"), ("Lauf.HeuteAmGerät", "Der wievielte Lauf heute an diesem Gerät"), ("Gerät.Id", "Kennung des Geräts"), ("Kunde.Id", "Kennung des Kunden"), ("Standort.Id", "Kennung des Standorts"),
    ];
}
