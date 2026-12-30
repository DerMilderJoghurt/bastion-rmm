using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagAlarms = "Alarme", TagAssignments = "Zuweisungen", TagPackages = "Check-Pakete", TagTemplates = "Vorlagen";
    private const string AlarmItems = "Je Alarm „Id des Checks:Id des Geräts“. Beides nennt list_alarms als „id“ und „agent“.";
    private const string AssignmentHint = "Was fehlt, bleibt wie gespeichert. „rules“ und „actions“ ersetzen die bisherigen als Ganzes, darum vorher mit get_assignment lesen. Filter und Aktionen sehen so aus wie dort.";
    private const string PackageHint = "Was fehlt, bleibt wie gespeichert. „checks“ ersetzt alle Checks im Paket, darum vorher mit get_check_package lesen.";

    private static Operation Alarm(string path, string id, string summary, string handler) => Page("POST", "/alarms" + path, id, TagAlarms, summary, "/Alarms", handler).Needs(P.Any.ChecksEdit).Require("items").About("items", AlarmItems);

    private static IEnumerable<Operation> ForMonitoring() =>
    [
        Page("GET", "/alarms", "list_alarms", TagAlarms, "Alarme und der Zustand aller Checks", "/Alarms", "Data").Needs(P.ChecksViewAlarms).With("view", "list").Optional("p", "per")
            .Field<string>("q").Field<string>("s").Field<string>("z").Field<Guid[]>("customer").Field<Guid[]>("site").Field<Guid[]>("device").Field<string[]>("sensor").Field<string>("done").Field<string>("off")
            .About("q", "Suche in Gerät, Kunde, Standort, Name des Checks und Meldung.").About("s", "Schwere, durch Komma getrennt: bad, warn, ok, never, silent. Mit ! davor alles außer.").About("z", "Zustand: open, ack oder snoozed.")
            .About("done", "1 zeigt auch bestätigte und zurückgestellte Alarme.").About("off", "1 zeigt auch ausgeschaltete Checks.").About("sort", "severity, customer, device, sensor, message, at, every, online oder state."),
        Alarm("/acknowledge", "acknowledge_alarms", "Alarme bestätigen", "Ack").Needs(P.ChecksEditAlarms),
        Alarm("/snooze", "snooze_alarms", "Alarme bis zu einem Zeitpunkt zurückstellen", "Snooze").Needs(P.ChecksEditAlarms).Require("until"),
        Alarm("/reopen", "reopen_alarms", "Bestätigte oder zurückgestellte Alarme wieder öffnen", "Reopen").Needs(P.ChecksEditAlarms),
        Alarm("/silent", "silence_alarms", "Checks stumm schalten oder wieder melden lassen", "Silent").Needs(P.ChecksEditAlarms),
        Page("GET", "/alarms/{check}/{device}/story", "alarm_story", TagAlarms, "Was vor einem Alarm am Gerät passiert ist und welche Lösungen dazu notiert sind", "/Alarms", "Story").Needs(P.ChecksViewAlarms).Optional("kind", "hours")
            .About("check", "Id des Checks aus list_alarms, bei „kind“ job die Id des Jobs.").About("device", "Id des Geräts.").About("kind", "job für einen Job, sonst leer.").About("hours", "Stunden vor dem Alarm: 6, 24, 72 oder 168.")
            .Hint("„events“ nennt das Neueste zuerst. „solutions“ sagt, was beim gleichen Alarm schon geholfen hat, „here“ heißt am selben Gerät."),
        Page("POST", "/alarms/solutions", "save_alarm_solution", TagAlarms, "Notieren, was bei einem Alarm geholfen hat, oder eine Notiz ändern", "/Alarms", "Solve").Needs(P.ChecksEditSolutions).Require("text").Optional("items", "kind", "id")
            .About("items", AlarmItems + " Zum Ändern leer lassen.").About("kind", "job, wenn „items“ Jobs statt Checks nennt.").About("id", "Id der Lösung aus alarm_story, um sie zu ändern.").About("text", "Was geholfen hat, höchstens 2.000 Zeichen."),
        Page("DELETE", "/alarms/solutions/{id}", "delete_alarm_solution", TagAlarms, "Notierte Lösung zu einem Alarm löschen", "/Alarms", "SolutionDelete").Needs(P.ChecksEditSolutions).Risky(),
        Page("GET", "/cockpit", "get_cockpit", TagAlarms, "Zahlen aus dem Cockpit: Geräte, Ausfälle und offene Software-Updates", "/Cockpit").Needs(P.DevicesView)
            .Show<Pages.CockpitModel>(m => new { devices = new { total = m.Total, online = m.Online, down = m.Down, removed = m.Removed, neverSeen = m.NeverSeen }, software = m.SoftwareUpdates is null ? null : new { updates = m.SoftwareUpdates, programs = m.SoftwarePrograms, devices = m.SoftwareDevices }, onlineByHour = m.Heartbeats.Select(h => new { hour = h.Hour, online = h.Online }) }),

        Page("GET", "/checks", "list_all_checks", TagChecks, "Alle Checks auf allen Geräten und in Paketen", "/Settings/Checks", "List").Needs(P.ChecksView),
        Page("GET", "/checks/{id}/usage", "check_usage", TagChecks, "Geräte, auf denen ein Check aus einem Paket läuft", "/Settings/Checks", "Usage").Needs(P.ChecksView),
        Page("GET", "/checks/trash", "all_checks_trash", TagChecks, "Papierkorb aller Checks", "/Settings/Checks", "Trash").Needs(P.ChecksView),
        Query("/sensors/catalog", "list_sensors", TagChecks, "Alle Sensoren mit ihren Einstellungen und Grenzwerten", ApiQueries.SensorsAsync).Needs(P.ChecksView),

        Page("GET", "/check-packages", "list_check_packages", TagPackages, "Alle Check-Pakete", "/CheckPackages/Index").Needs(P.ChecksViewPackages).Show<Pages.CheckPackages.IndexModel>(m => m.Rows),
        Page("GET", "/check-packages/{id}", "get_check_package", TagPackages, "Ein Check-Paket mit seinen Checks und Filtern", "/CheckPackages/Edit").Needs(P.ChecksViewPackages).Show<Pages.CheckPackages.EditModel>(m => m.State),
        Page("POST", "/check-packages", "create_check_package", TagPackages, "Check-Paket anlegen, leer oder aus einer Vorlage", "/CheckPackages/Index", "Create").Needs(P.ChecksEditPackages).Require("name").About("template", "Schlüssel einer Vorlage aus list_templates."),
        Page("PUT", "/check-packages/{id}", "update_check_package", TagPackages, "Check-Paket ändern", "/CheckPackages/Edit", "Save").Needs(P.ChecksEditPackages).Current<Pages.CheckPackages.EditModel>(m => m.State).Hint(PackageHint),
        Page("POST", "/check-packages/{id}/preview", "preview_check_package", TagPackages, "Geräte, für die ein Check-Paket gelten würde", "/CheckPackages/Edit", "Preview").Needs(P.ChecksViewPackages).Current<Pages.CheckPackages.EditModel>(m => m.State),
        Page("POST", "/check-packages/{id}/duplicate", "duplicate_check_package", TagPackages, "Check-Paket duplizieren", "/CheckPackages/Index", "Duplicate").Needs(P.ChecksEditPackages),
        Page("PUT", "/check-packages/active", "toggle_check_packages", TagPackages, "Check-Pakete ein- oder ausschalten", "/CheckPackages/Index", "Active").Needs(P.ChecksEditPackageswitch).Require("ids"),
        Page("DELETE", "/check-packages", "delete_check_packages", TagPackages, "Check-Pakete löschen", "/CheckPackages/Index", "Delete").Needs(P.ChecksEditPackagedelete).Require("ids").Risky(),
        Page("POST", "/check-packages/assignment", "create_package_assignment", TagPackages, "Zuweisung anlegen, die ein Check-Paket verteilt", "/CheckPackages/Edit", "Assignment").Needs(P.AssignmentsEditChange),
        Page("POST", "/check-packages/seal", "seal_check_secrets", TagPackages, "Kennwörter in einem Check verschlüsseln, bevor er in ein Paket kommt", "/CheckPackages/Edit", "Seal").Needs(P.ChecksEditPackages).Hint(CheckHint),

        Page("GET", "/assignments", "list_assignments", TagAssignments, "Alle Zuweisungen", "/Assignments/Index").Needs(P.AssignmentsView).Hide("section").Show<Pages.Assignments.IndexModel>(m => m.Rules),
        Page("GET", "/assignments/{id}", "get_assignment", TagAssignments, "Eine Zuweisung mit Filtern und Aktionen", "/Assignments/Edit").Needs(P.AssignmentsView).Show<Pages.Assignments.EditModel>(m => m.State),
        Page("POST", "/assignments", "create_assignment", TagAssignments, "Zuweisung anlegen, leer oder aus einer Vorlage", "/Assignments/Index", "Create").Needs(P.AssignmentsEditChange).Require("name").About("template", "Schlüssel einer Vorlage aus list_templates."),
        Page("PUT", "/assignments/{id}", "update_assignment", TagAssignments, "Zuweisung ändern", "/Assignments/Edit", "Save").Needs(P.AssignmentsEditChange).Current<Pages.Assignments.EditModel>(m => m.State).Hint(AssignmentHint),
        Page("POST", "/assignments/{id}/preview", "preview_assignment", TagAssignments, "Geräte, für die eine Zuweisung gelten würde", "/Assignments/Edit", "Preview").Needs(P.AssignmentsView).Current<Pages.Assignments.EditModel>(m => m.State),
        Page("POST", "/assignments/{id}/why", "explain_assignment", TagAssignments, "Warum eine Zuweisung für ein Gerät gilt oder nicht", "/Assignments/Edit", "Why").Needs(P.AssignmentsView).Current<Pages.Assignments.EditModel>(m => m.State),
        Page("POST", "/assignments/{id}/pilot", "start_assignment_pilot", TagAssignments, "Änderung einer Zuweisung zuerst auf Testgeräten ausprobieren", "/Assignments/Edit", "Pilot").Needs(P.AssignmentsEditPilot),
        Page("DELETE", "/assignments/{id}/pilot", "end_assignment_pilot", TagAssignments, "Test einer Zuweisung beenden: übernehmen oder verwerfen", "/Assignments/Edit", "EndPilot").Needs(P.AssignmentsEditPilot).About("keep", "true übernimmt die Änderung für alle, false verwirft sie."),
        Page("GET", "/assignments/{id}/versions", "assignment_versions", TagAssignments, "Frühere Fassungen einer Zuweisung", "/Assignments/Edit", "Versions").Needs(P.AssignmentsView),
        Page("GET", "/assignments/{id}/devices", "assignment_devices", TagAssignments, "Geräte, für die eine Zuweisung gilt", "/Assignments/Index", "Devices").Needs(P.AssignmentsView),
        Page("GET", "/devices/{id}/assignments", "device_assignments", TagAssignments, "Zuweisungen, die für ein Gerät gelten", "/Assignments/Index", "Device").Needs(P.AssignmentsView),
        Page("GET", "/customers/{id}/assignments", "customer_assignments", TagAssignments, "Zuweisungen, die bei einem Kunden oder Standort gelten", "/Assignments/Index", "Customer").Needs(P.AssignmentsView),
        Page("POST", "/assignments/{id}/duplicate", "duplicate_assignment", TagAssignments, "Zuweisung duplizieren", "/Assignments/Index", "Duplicate").Needs(P.AssignmentsEditChange),
        Page("PUT", "/assignments/active", "toggle_assignments", TagAssignments, "Zuweisungen ein- oder ausschalten", "/Assignments/Index", "Active").Needs(P.AssignmentsEditSwitch).Require("ids"),
        Page("GET", "/assignments/{id}/links", "assignment_links", TagAssignments, "Wo eine Zuweisung verwendet wird und welche anderen sie selbst verwendet", "/Assignments/Edit", "Links").Needs(P.AssignmentsView),
        Page("GET", "/assignments/uses", "assignment_uses", TagAssignments, "Wo Zuweisungen verwendet werden", "/Assignments/Index", "Uses").Needs(P.AssignmentsView).Require("ids"),
        Page("DELETE", "/assignments", "delete_assignments", TagAssignments, "Zuweisungen löschen", "/Assignments/Index", "Delete").Needs(P.AssignmentsEditDelete).Require("ids").Risky().About("confirmed", "true löscht auch Zuweisungen, die noch verwendet werden. Welche das sind, zeigt assignment_uses."),
        Page("PUT", "/assignments/exempt", "exempt_from_assignment", TagAssignments, "Gerät, Standort, Kunde oder Tag von einer Zuweisung ausnehmen", "/Assignments/Index", "Exempt").Needs(P.AssignmentsEditChange),
        Page("GET", "/assignments/export", "export_assignments", TagAssignments, "Zuweisungen als JSON exportieren", "/Assignments/Index", "Export").Needs(P.AssignmentsView).File(),
        Page("POST", "/assignments/import/check", "check_assignment_import", TagAssignments, "Zuweisungen vor dem Importieren prüfen", "/Assignments/Index", "Analyze").Needs(P.AssignmentsEditImport),
        Page("POST", "/assignments/import", "import_assignments", TagAssignments, "Zuweisungen aus JSON importieren", "/Assignments/Index", "Import").Needs(P.AssignmentsEditImport),
        Page("POST", "/assignments/exceptions/preview", "preview_assignment_exceptions", TagAssignments, "Was globale Ausnahmen ändern würden", "/Assignments/Exceptions", "Preview").Needs(P.AssignmentsEditExceptions),
        Page("PUT", "/assignments/exceptions", "set_assignment_exceptions", TagAssignments, "Globale Ausnahmen ersetzen", "/Assignments/Exceptions", "Save").Needs(P.AssignmentsEditExceptions).Hint("Die Liste ersetzt alle bisherigen Ausnahmen. Den Stand zeigt list_assignment_exceptions."),
        Page("GET", "/assignments/exceptions", "list_assignment_exceptions", TagAssignments, "Globale Ausnahmen, die für alle Zuweisungen oder Check-Pakete gelten", "/Assignments/Exceptions").Needs(P.AssignmentsEditExceptions).Show<Pages.Assignments.ExceptionsModel>(m => Json(m.DataJson) is { } data ? data.GetProperty("list") : null),
        Page("DELETE", "/assignments/exceptions", "remove_assignment_exception", TagAssignments, "Eine globale Ausnahme löschen", "/Assignments/Exceptions", "Remove").Needs(P.AssignmentsEditExceptions).Risky().Hint("Ohne „confirm“ sagt die Antwort nur, was sich dadurch ändert."),

        Page("GET", "/templates", "list_templates", TagTemplates, "Vorlagen für Zuweisungen, Check-Pakete und KI-Befehle, auf Wunsch gesucht", "/Templates/Index").Show<Pages.Templates.IndexModel>(m => m.Found).About("q", "Sucht in Name, Beschreibung und Art. Jedes Wort muss vorkommen."),
        Template("POST", "", "create_template", "Leere Vorlage anlegen", "Create").Require("name"),
        Template("POST", "/from", "template_from", "Vorlage aus einer Zuweisung, einem Check-Paket oder einem KI-Befehl machen", "From").Require("name").About("id", "Id der Zuweisung, des Check-Pakets oder des KI-Befehls."),
        Template("GET", "/{key}", "get_template", "Eine Vorlage mit ihrem Inhalt", "Content"),
        Template("PUT", "/{key}", "rename_template", "Vorlage umbenennen", "Rename").Require("name"),
        Content("package", "save_package_template", "Inhalt einer Vorlage für Check-Pakete ändern", "Package", P.ChecksEditPackages).Hint(PackageHint),
        Content("assignment", "save_assignment_template", "Inhalt einer Vorlage für Zuweisungen ändern", "Assignment", P.AssignmentsEditTemplates).Hint(AssignmentHint),
        Content("command", "save_command_template", "Inhalt einer Vorlage für KI-Befehle ändern", "Command", P.CommandsManageEdit).Hint("Eine KI-Freigabe hat eine Vorlage nie. Befehle, die es schon gibt, bleiben, wie sie sind."),
        Template("POST", "/{key}/duplicate", "duplicate_template", "Vorlage duplizieren", "Duplicate"),
        Template("POST", "/{key}/reset", "reset_template", "Mitgelieferte Vorlage auf ihren ersten Stand zurücksetzen", "Reset").Risky(),
        Template("DELETE", "/{key}", "delete_template", "Vorlage löschen", "Delete").Risky(),

        Route("GET", "/time-zones", "list_time_zones", TagWindows, "Alle Zeitzonen", "/api/scoped/zones"),
        Route("GET", "/time-zones/{scope}/{id}", "get_time_zone", TagWindows, "Zeitzone für Zeitpläne eines Kunden, Standorts oder Geräts", "/api/scoped/zone/{scope}/{id:guid}"),
        Route("PUT", "/time-zones/{scope}/{id}", "set_time_zone", TagWindows, "Zeitzone für Zeitpläne eines Kunden, Standorts oder Geräts festlegen", "/api/scoped/zone/{scope}/{id:guid}"),
        Route("GET", "/availability/rules", "list_availability_rules", TagWindows, "Wo die Verfügbarkeit angezeigt wird", "/api/scoped/availability"),
        Route("PUT", "/availability/rules", "set_availability_rule", TagWindows, "Anzeige der Verfügbarkeit für Kunde, Standort oder Gerät ändern", "/api/scoped/availability"),
        Route("GET", "/cron", "check_cron", TagWindows, "Cron-Zeitplan prüfen und die nächsten Zeiten zeigen", "/api/cron").About("when", "Fünf Felder, zum Beispiel „0 22 * * 1-5“."),
    ];

    private static Operation Template(string method, string path, string id, string summary, string handler) => Page(method, "/templates/{kind}" + path, id, TagTemplates, summary, "/Templates/Index", handler).OneOf("kind", TemplateKinds);
    private static Operation Content(string kind, string id, string summary, string handler, string permission) => Page("PUT", $"/templates/{kind}/{{key}}/content", id, TagTemplates, summary, "/Templates/Index", handler).Needs(permission)
        .With("kind", kind).CurrentJson("Content", (now, _) => now["content"]).About("key", "Schlüssel der Vorlage aus list_templates.");
    private static readonly string[] TemplateKinds = Templates.TemplateStore.Kinds;
}
