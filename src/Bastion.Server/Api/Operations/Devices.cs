using Bastion.Server.Pages.Devices;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string Device = "/Devices/Details", TagDevices = "Geräte", TagControl = "Geräte steuern", TagPrograms = "Programme und Updates am Gerät", TagSystem = "System am Gerät", TagVirtual = "Virtualisierung und Container", TagBackups = "Backups";

    private static Operation OnDevice(string method, string path, string id, string tag, string summary, string handler) => Page(method, "/devices/{id}" + path, id, tag, summary, Device, handler);

    private static Operation BackupJob(string method, string path, string id, string op, string summary, string right, string hint)
        => OnDevice(method, "/backups" + path, id, TagBackups, summary, "SystemAct").Needs(right).With("area", Bastion.Shared.Contracts.BackupAreas.Jobs).With("op", op).Require("data").Json("data")
            .About("data", "Der Job aus device_backups als Objekt mit product, id, name (dort „title“) und type, dazu mode.").Hint(hint);

    private static IEnumerable<Operation> ForDevices() =>
    [
        Query("/devices", "list_devices", TagDevices, "Alle Geräte mit Agent, auf Wunsch gefiltert", ApiQueries.DevicesAsync).Needs(P.DevicesView)
            .About("q", "Sucht in Name, Kunde, Standort, Benutzer, IP-Adresse und Betriebssystem.").About("state", "Zustand: online, offline, warning oder fault.").OneOf("state", "online", "offline", "warning", "fault"),
        Query("/devices/{id}", "get_device", TagDevices, "Ein Gerät mit Hardware, Laufwerken, Netzwerk und Zustand", ApiQueries.DeviceAsync).Needs(P.DevicesView),
        Page("GET", "/devices/overview", "device_table", TagDevices, "Geräteliste wie in der Oberfläche, mit Netzwerkgeräten, eigenen Feldern und Checks je Gerät", "/Index", "Rows").Needs(P.DevicesView),
        OnDevice("GET", "/changes", "device_changes", TagDevices, "Activity Feed des Geräts: was jemand getan und was sich geändert hat", "Changes").Needs(P.DevicesView),
        OnDevice("GET", "/search", "search_in_device", TagDevices, "In allen gespeicherten Daten eines Geräts suchen", "Search").Needs(P.DevicesViewSearch),
        OnDevice("GET", "/traffic", "device_traffic", TagDevices, "Datenverkehr einer Netzwerkkarte im Verlauf", "Traffic").Needs(P.DevicesViewTraffic).Optional("hours"),
        OnDevice("GET", "/queue", "device_queue", TagDevices, "Vorgemerkte Aktionen eines Geräts", "Queue").Needs(P.DevicesView),
        OnDevice("DELETE", "/queue/{entry}", "cancel_queued_action", TagDevices, "Eine vorgemerkte Aktion zurücknehmen", "QueueCancel").Needs(P.DevicesViewUnqueue),
        Route("GET", "/devices/{id}/online", "device_online", TagDevices, "Ist das Gerät gerade verbunden?", "/api/devices/{id:guid}/online").Needs(P.DevicesView),
        Query("/devices/{id}/fields", "device_fields", TagDevices, "Eigene Felder eines Geräts mit ihren Werten", ApiQueries.DeviceFieldsAsync).Needs(P.DevicesViewFields),
        Query("/devices/{id}/server-roles", "device_server_roles", TagDevices, "Serverrollen eines Geräts mit Zustand, zum Beispiel Hyper-V, Docker oder Terminalserver", ApiQueries.ServerRolesAsync).Needs(P.DevicesView),
        Query("/devices/{id}/links", "list_device_links", TagDevices, "Verknüpfungen eines Geräts", ApiQueries.DeviceLinksAsync).Needs(P.DevicesView),
        OnDevice("POST", "/links", "create_device_link", TagDevices, "Verknüpfung an einem Gerät anlegen", "Link").Needs(P.DevicesEditLinks).Hide("linkId").Require("title", "url"),
        OnDevice("PUT", "/links/{linkId}", "update_device_link", TagDevices, "Verknüpfung an einem Gerät ändern", "Link").Needs(P.DevicesEditLinks).Require("title", "url"),
        OnDevice("DELETE", "/links/{linkId}", "delete_device_link", TagDevices, "Verknüpfung an einem Gerät entfernen", "DeleteLink").Needs(P.DevicesEditLinks).Risky(),

        OnDevice("PUT", "/name", "rename_device", TagDevices, "Anzeigename eines Geräts in Bastion ändern", "Rename").Needs(P.DevicesEditName),
        OnDevice("PUT", "/site", "assign_device", TagDevices, "Gerät einem Standort zuordnen", "Assign").Needs(P.DevicesEditSite).Bound("SiteId").About("siteId", "Id des Standorts, ohne Angabe keiner."),
        OnDevice("PUT", "/notes", "set_device_notes", TagDevices, "Notizen eines Geräts ersetzen", "Notes").Needs(P.DevicesEditNotes).Require("notes"),
        OnDevice("PUT", "/contact", "set_device_contact", TagDevices, "Zuständigen Benutzer eines Geräts festlegen, ohne Angabe entfernen", "Contact").Needs(P.DevicesEditContact).About("contact", "Id des Benutzers."),
        OnDevice("PUT", "/type", "set_device_type", TagDevices, "Gerätetyp von Hand festlegen, leer = automatisch erkennen", "DeviceType").Needs(P.DevicesConfigureType),
        OnDevice("PUT", "/timezone", "set_device_timezone", TagDevices, "Zeitzone für Zeitpläne an diesem Gerät", "TimeZone").Needs(P.DevicesConfigureTimezone),
        OnDevice("PUT", "/depends-on", "set_device_dependency", TagDevices, "Gerät, von dem dieses abhängt, ohne Angabe keins", "DependsOn").Needs(P.DevicesConfigureDependency).About("parent", "Id des Geräts oder Netzwerkgeräts, über das dieses erreichbar ist."),
        OnDevice("PUT", "/offline-monitoring", "set_offline_monitoring", TagDevices, "Meldung bei einem Ausfall ein- oder ausschalten", "OfflineMonitoring").Needs(P.DevicesConfigureOffline),
        OnDevice("PUT", "/maintenance", "set_device_maintenance", TagDevices, "Wartungsmodus eines Geräts setzen oder beenden", "Maintenance").Needs(P.DevicesMaintenanceSwitch).About("hours", MaintenanceHours),
        OnDevice("POST", "/tags", "add_device_tag", TagDevices, "Tag an einem Gerät hinzufügen", "AddTag").Needs(P.DevicesEditTags).Require("tag").About("tag", "Name des Tags. Mehrere durch Komma getrennt."),
        OnDevice("DELETE", "/tags/{tag}", "remove_device_tag", TagDevices, "Tag von einem Gerät entfernen", "RemoveTag").Needs(P.DevicesEditTags),
        OnDevice("PUT", "/vm", "link_device_vm", TagDevices, "Gerät mit seiner VM auf einem Host verknüpfen, leer = lösen", "VmLink").Needs(P.DevicesEditVm),
        OnDevice("POST", "/adopt", "adopt_device", TagDevices, "Alten Eintrag desselben Geräts übernehmen", "Adopt").Needs(P.DevicesEditAdopt).Risky().About("previous", "Id des alten Eintrags."),
        OnDevice("GET", "/replace", "device_replacement", TagDevices, "Gerät ersetzen, Vorschau: welche alten Geräte es gibt und was dieses, neue Gerät von einem alten übernehmen kann", "Replace").Needs(P.DevicesReplace).Optional("old")
            .About("old", "Id des alten Geräts. Ohne Angabe kommt die Liste der Geräte zur Auswahl.")
            .Hint("Unter „parts“ stehen die Teile mit dem, was neu dazukäme. „programs“ sind Programme vom alten Gerät, die hier fehlen, mit „problem“ geht es dort nicht. „byHand“ gibt es in keiner Paketquelle."),
        OnDevice("POST", "/replace", "replace_device", TagDevices, "Gerät ersetzen: Dieses, neue Gerät übernimmt vom alten Tags, eigene Felder, Notizen, Zuweisungen, Programme und mehr", "Replace").Needs(P.DevicesReplace).Risky().Require("old").Optional("parts", "packages", "archive")
            .About("old", "Id des alten Geräts aus device_replacement.").About("parts", "Teile, durch Komma getrennt: tags, fields, notes, contact, assignments, jobs, checks, monitor, software.")
            .About("packages", "Ids der Pakete aus „programs“, je Zeile eins. Zählt nur mit dem Teil software.").About("archive", "true legt das alte Gerät danach ins Archiv, wenn es offline ist.")
            .Hint("Erst device_replacement lesen und dem Benutzer zeigen, was mitkommt. Ein Job nur für das alte Gerät zieht um, überall sonst kommt das neue neben das alte. Verlauf, Kennwörter und BitLocker-Schlüssel bleiben beim alten Gerät."),
        Page("GET", "/devices/old", "list_old_devices", TagDevices, "Geräte, die sich lange nicht gemeldet haben, oder das Archiv", "/Devices/Old", "List").Needs(P.DevicesView).Optional("days", "archived")
            .About("days", "Ohne Kontakt seit so vielen Tagen, mindestens 7, sonst 60.").About("archived", "true = die archivierten Geräte."),
        Page("PUT", "/devices/old/archive", "archive_devices", TagDevices, "Geräte ins Archiv legen: Sie verschwinden aus Listen, Alarmen und Jobs, bleiben aber gespeichert", "/Devices/Old", "Archive").Needs(P.DevicesArchive).Require("ids").Optional("note")
            .About("ids", "Ids der Geräte, durch Komma getrennt. Was online ist, bleibt.").About("note", "Notiz, zum Beispiel der Name des Nachfolgers."),
        Page("PUT", "/devices/old/restore", "restore_devices", TagDevices, "Geräte aus dem Archiv zurückholen", "/Devices/Old", "Restore").Needs(P.DevicesArchive).Require("ids").About("ids", "Ids der Geräte, durch Komma getrennt."),
        Page("DELETE", "/devices/old", "delete_old_devices", TagDevices, "Alte oder archivierte Geräte endgültig löschen, samt Verlauf und gespeicherten Schlüsseln", "/Devices/Old", "Delete").Needs(P.DevicesRemoveDevice).With("confirm", DetailsModel.ConfirmWord).Risky()
            .Require("ids").Optional("archived", "uninstall").About("ids", "Ids der Geräte, durch Komma getrennt.").About("archived", "true = Geräte aus dem Archiv.").About("uninstall", "true: Meldet sich der Agent doch noch, deinstalliert er sich."),
        OnDevice("POST", "/dismiss-predecessor", "dismiss_predecessor", TagDevices, "Vorschlag „alter Eintrag“ ausblenden", "DismissPredecessor").Needs(P.DevicesEditAdopt),
        OnDevice("DELETE", "", "remove_device", TagDevices, "Gerät entfernen, auf Wunsch mit Deinstallation des Agents", "Remove").Needs(P.DevicesRemoveDevice).With("confirm", DetailsModel.ConfirmWord).Optional("uninstall").Risky()
            .Hint("Mit uninstall=true wird der Agent am Gerät deinstalliert, dafür ist das Recht „agents.uninstall“ nötig. Das Gerät bleibt stehen, bis es bestätigt, dass der Agent weg ist. Wie weit es ist oder woran es scheitert, steht am Gerät unter „removal“. Verlauf und Daten des Geräts sind danach weg."),
        OnDevice("POST", "/cancel-removal", "cancel_device_removal", TagDevices, "Vorgemerktes Entfernen abbrechen", "CancelRemoval").Needs(P.DevicesRemoveCancel).Hint("Hat die Deinstallation schon begonnen, geht das erst wieder, wenn sie gescheitert ist."),
        OnDevice("POST", "/retry-uninstall", "retry_device_uninstall", TagDevices, "Gescheiterte Deinstallation des Agents erneut versuchen", "RetryUninstall").Needs(P.AgentsUninstall).Risky(),

        // Mehrere Geräte auf einmal
        Bulk("maintenance", "maintenance", "Wartungsmodus für mehrere Geräte setzen oder beenden", P.DevicesMaintenanceSwitch, "hours", "until", "note").Require("hours").About("hours", MaintenanceHours),
        Bulk("tags", "tags", "Tags an mehreren Geräten hinzufügen oder entfernen", P.DevicesEditTags, "add", "remove").About("add", "Tags zum Hinzufügen.").About("remove", "Tags zum Entfernen."),
        Bulk("site", "site", "Mehrere Geräte einem Standort oder Kunden zuordnen", P.DevicesEditSite, "site", "customer").About("site", "Id des Standorts oder „none“ für keinen."),
        Bulk("remove", "remove", "Mehrere Geräte entfernen", P.Any.DevicesRemove, "uninstall").With("confirm", DetailsModel.ConfirmWord).Risky(),
        Bulk("agent-update", "agentupdate", "Agent auf mehreren Geräten aktualisieren", P.AgentsUpdateInstall),
        Bulk("rustdesk-install", "rdinstall", "RustDesk auf mehreren Geräten installieren", P.RustDeskManageInstall),
        Bulk("rustdesk-remove", "rdremove", "RustDesk auf mehreren Geräten entfernen", P.RustDeskManageInstall),
        Bulk("restart", "restart", "Mehrere Geräte neu starten", P.DevicesPowerRestart, "delay", "message").Risky().Hint("Geräte, die offline sind, bleiben unberührt."),
        Bulk("inventory", "inventory", "Mehrere Geräte neu inventarisieren", P.DevicesInventoryFull),
        Bulk("scan", "scan", "Mehrere Geräte auf Schwachstellen prüfen", P.VulnerabilitiesManageScan),
    ];

    private const string MaintenanceHours = "Dauer in Stunden. 0 = beenden, -1 = bis zum Abschalten, -2 = bis zum Zeitpunkt in „until“.";

    private static Operation Bulk(string path, string op, string summary, string permission, params string[] uses)
    {
        string[] all = ["hours", "until", "note", "add", "remove", "site", "customer", "uninstall", "delay", "message"];
        return Page("POST", "/devices/bulk/" + path, "bulk_" + path.Replace('-', '_'), TagDevices, summary, "/Index", "Bulk").Needs(permission).With("op", op).Hide([.. all.Except(uses), "confirm"]).Require("ids").Optional(all).About("ids", "Ids der Geräte.");
    }

    private static IEnumerable<Operation> ForDeviceTools() =>
    [
        // ---- Steuern ----
        OnDevice("POST", "/power", "power_device", TagControl, "Gerät neu starten oder herunterfahren", "Power").Needs(P.Any.DevicesPower).Require("mode").OneOf("mode", "restart", "shutdown").Optional("delay").Risky()
            .About("delay", "Wartezeit in Sekunden, bevor es losgeht.").About("message", "Hinweis für den angemeldeten Benutzer.").Hint("Geht nur, solange das Gerät online ist. Vormerken lässt es sich nicht."),
        OnDevice("PUT", "/scheduled-restart", "schedule_restart", TagControl, "Neustart zu einem Zeitpunkt planen", "ScheduleRestart").Needs(P.DevicesPowerSchedule).Require("when").About("when", "Zeitpunkt in der Zeitzone des Geräts, zum Beispiel 2026-12-31T22:00."),
        OnDevice("DELETE", "/scheduled-restart", "cancel_scheduled_restart", TagControl, "Geplanten Neustart abbrechen", "CancelRestart").Needs(P.DevicesPowerSchedule),
        OnDevice("POST", "/wake", "wake_device", TagControl, "Gerät über Wake-on-LAN einschalten", "Wake").Needs(P.DevicesPowerWake).About("via", "Id des Geräts, das im selben Netz weckt. Ohne Angabe sucht Bastion eins aus."),
        OnDevice("POST", "/inventory", "refresh_inventory", TagControl, "Gerät jetzt neu inventarisieren", "Inventory").Needs(P.DevicesInventoryFull),
        OnDevice("GET", "/inventory", "inventory_state", TagControl, "Stand der letzten Inventarisierung", "InventoryState").Needs(P.DevicesView),
        OnDevice("POST", "/inventory/{section}", "refresh_inventory_section", TagControl, "Einen einzelnen Teil des Inventars neu lesen", "LiveSection").Needs(P.DevicesInventoryLive).OneOf("section", [.. Bastion.Shared.Contracts.LiveSections.All]),
        OnDevice("GET", "/computer-name", "get_computer_name", TagControl, "Computername und Domäne am Gerät lesen", "ComputerName").Needs(P.DevicesComputerName),
        OnDevice("PUT", "/computer-name", "set_computer_name", TagControl, "Computername am Gerät ändern", "ComputerName").Needs(P.DevicesComputerName).Require("name").Optional("restart").Risky()
            .About("restart", "Neustart danach: 0 = nicht, 1 = sofort.").About("account", "Konto mit dem Recht, den Computer in der Domäne umzubenennen. Nur bei Geräten in einer Domäne."),
        OnDevice("POST", "/agent/update", "update_device_agent", TagControl, "Agent am Gerät aktualisieren", "AgentUpdate").Needs(P.AgentsUpdateInstall),
        OnDevice("POST", "/agent/restart", "restart_device_agent", TagControl, "Agent am Gerät neu starten", "AgentRestart").Needs(P.AgentsUpdateRestart),
        OnDevice("POST", "/agent/previous", "switch_to_previous_agent", TagControl, "Auf den vorigen Agent zurückgehen", "AgentOld").Needs(P.AgentsUpdateSwitch).Risky(),
        OnDevice("POST", "/agent/new", "switch_to_new_agent", TagControl, "Auf den neuen Agent umsteigen", "AgentGo").Needs(P.AgentsUpdateSwitch),
        OnDevice("PUT", "/agent/guard", "pause_agent_guard", TagControl, "Wächter des Agents anhalten oder wieder einschalten", "Guard").Needs(P.AgentsUpdateSwitch).About("hours", "So lange anhalten, in Stunden. Ohne Angabe wieder einschalten."),
        Page("GET", "/devices/{id}/agent/log", "agent_log", TagControl, "Die neuesten Zeilen aus dem Protokoll des Agents", "/Devices/Log", "New").Needs(P.AgentsLogView).About("level", "Nur ab dieser Stufe."),
        Page("GET", "/devices/{id}/agent/log/older", "agent_log_older", TagControl, "Protokoll des Agents weiter zurück lesen", "/Devices/Log", "Older").Needs(P.AgentsLogView).Require("cursor").About("level", "Nur ab dieser Stufe.").About("cursor", "Weiterlesen ab der Stelle aus der vorigen Antwort.").About("src", "Quelle: leer für das Protokoll auf dem Server."),
        Page("PUT", "/devices/{id}/agent/log", "set_agent_log_verbose", TagControl, "Ausführliches Protokoll des Agents ein- oder ausschalten", "/Devices/Log", "Verbose").Needs(P.AgentsLogVerbose),
        OnDevice("GET", "/speedtest", "speedtest_results", TagControl, "Ergebnisse der Speedtests eines Geräts", "SpeedTest").Needs(P.DevicesSpeedTestView),
        OnDevice("POST", "/speedtest", "run_speedtest", TagControl, "Speedtest am Gerät starten", "SpeedTest").Needs(P.DevicesSpeedTestRun).Optional("single").About("target", "Ziel: internet oder bastion.").About("single", "Nur eine Verbindung statt mehrerer."),
        OnDevice("DELETE", "/speedtest", "stop_speedtest", TagControl, "Laufenden Speedtest abbrechen", "SpeedTestStop").Needs(P.DevicesSpeedTestRun),
        OnDevice("PUT", "/rustdesk", "set_device_rustdesk", TagControl, "RustDesk am Gerät einstellen", "RustDeskSettings").Needs(P.Any.RustDeskManage).Optional("renew")
            .About("access", "Zugriff: ask, unattended oder off. Leer = wie beim Kunden.").About("choice", "Umgang mit einem vorhandenen RustDesk: takeover, existing oder leave.").About("renew", "Neues Kennwort vergeben."),
        OnDevice("POST", "/rustdesk/install", "install_rustdesk", TagControl, "RustDesk am Gerät installieren", "RustDeskInstall").Needs(P.RustDeskManageInstall),
        OnDevice("POST", "/rustdesk/remove", "remove_rustdesk", TagControl, "RustDesk am Gerät entfernen", "RustDeskRemove").Needs(P.RustDeskManageInstall).Risky(),

        // ---- Prozesse, Dienste, Sitzungen ----
        OnDevice("GET", "/processes", "list_processes", TagSystem, "Laufende Prozesse, live vom Gerät", "Processes").Needs(P.ProcessesView),
        OnDevice("DELETE", "/processes/{pid}", "kill_process", TagSystem, "Prozess beenden", "Kill").Needs(P.ProcessesKill).Optional("tree").Require("name").Risky().About("name", "Name des Prozesses, zur Sicherheit: Er muss zur Prozessnummer passen.").About("tree", "Auch alle Prozesse beenden, die er gestartet hat."),
        OnDevice("GET", "/sessions", "list_sessions", TagSystem, "Angemeldete Benutzer auf einem Terminalserver", "Sessions").Needs(P.TerminalView).Fresh(),
        OnDevice("DELETE", "/sessions/{session}", "logoff_session", TagSystem, "Benutzer abmelden", "Logoff").Needs(P.TerminalLogoff).Require("user").Risky().About("user", "Name des Benutzers, zur Sicherheit: Er muss zur Sitzung passen."),
        OnDevice("GET", "/services", "list_services", TagSystem, "Dienste eines Geräts", "Services").Needs(P.ServicesView).Fresh(),
        OnDevice("POST", "/services/{name}/start", "start_service", TagSystem, "Dienst starten", "Service").Needs(P.ServicesControlStart).With("op", "start").Hide("type"),
        OnDevice("POST", "/services/{name}/stop", "stop_service", TagSystem, "Dienst beenden", "Service").Needs(P.ServicesControlStop).With("op", "stop").Hide("type").Risky(),
        OnDevice("POST", "/services/{name}/restart", "restart_service", TagSystem, "Dienst neu starten", "Service").Needs(P.ServicesControlRestart).With("op", "restart").Hide("type"),
        OnDevice("PUT", "/services/{name}", "set_service_start", TagSystem, "Starttyp eines Dienstes ändern", "Service").Needs(P.ServicesControlStarttype).With("op", "starttype").Require("type").OneOf("type", "auto", "delayed", "manual", "disabled"),
        OnDevice("GET", "/services/{name}", "get_service", TagSystem, "Dienst vor dem Löschen ansehen: Programm, Konto, Abhängigkeiten", "ServiceInfo").Needs(P.ServicesDeleteDelete),
        OnDevice("DELETE", "/services/{name}", "delete_service", TagSystem, "Dienst löschen, Bastion hebt eine Sicherung auf", "Service").Needs(P.ServicesDeleteDelete).With("op", "delete").Hide("type").Risky(),
        OnDevice("GET", "/deleted-services", "list_deleted_services", TagSystem, "Gelöschte Dienste, die sich zurückholen lassen", "DeletedServices").Needs(P.ServicesDeleteRestore),
        OnDevice("POST", "/deleted-services/{backup}/restore", "restore_service", TagSystem, "Gelöschten Dienst zurückholen", "ServiceRestore").Needs(P.ServicesDeleteRestore),

        // ---- Autostart und Aufgaben ----
        OnDevice("GET", "/autostart", "list_autostart", TagSystem, "Autostart und geplante Aufgaben", "Autostart").Needs(P.Any.AutostartView).Fresh(),
        OnDevice("GET", "/autostart/{entry}/plan", "get_task_plan", TagSystem, "Zeitplan und Befehl einer Aufgabe", "TaskPlan").Needs(P.AutostartEditTasks),
        OnDevice("POST", "/autostart", "create_task", TagSystem, "Geplante Aufgabe anlegen", "Autostart").Needs(P.AutostartEditTasks).With("op", "create").Hide("entry", "on").Require("plan").Json("plan").About("plan", "Aufgabe als Objekt, aufgebaut wie die Antwort von get_task_plan."),
        OnDevice("PUT", "/autostart/{entry}", "update_task", TagSystem, "Geplante Aufgabe ändern", "Autostart").Needs(P.AutostartEditTasks).With("op", "edit").Hide("on").Require("plan").Json("plan").About("plan", "Aufgabe als Objekt, aufgebaut wie die Antwort von get_task_plan."),
        OnDevice("POST", "/autostart/{entry}/toggle", "toggle_autostart", TagSystem, "Eintrag im Autostart ein- oder ausschalten", "Autostart").Needs(P.Any.AutostartManage).With("op", "toggle").Hide("plan"),
        OnDevice("POST", "/autostart/{entry}/run", "run_task", TagSystem, "Geplante Aufgabe jetzt ausführen", "Autostart").Needs(P.AutostartManageRun).With("op", "run").Hide("plan", "on"),
        OnDevice("DELETE", "/autostart/{entry}", "delete_autostart", TagSystem, "Eintrag aus dem Autostart löschen", "Autostart").Needs(P.Any.AutostartEdit).With("op", "delete").Hide("plan", "on").Risky(),

        // ---- Firewall am Gerät ----
        OnDevice("GET", "/firewall", "device_firewall", TagSystem, "Firewall des Geräts mit Profilen und Regeln", "Firewall").Needs(P.FirewallView).Fresh(),
        OnDevice("PUT", "/firewall/profiles/{profile}", "set_firewall_profile", TagSystem, "Firewall-Profil ein- oder ausschalten", "Firewall").Needs(P.FirewallManageSwitch).With("op", "profile").Field<string>("profile", true).Field<string>("on", true).OneOf("on", "0", "1").Risky()
            .About("profile", "domain, private, public oder all.").About("on", "1 = ein, 0 = aus."),
        FirewallRule("POST", "", "create_firewall_rule", "Firewall-Regel anlegen", "add").Needs(P.FirewallManageRules),
        FirewallRule("PUT", "/{rule}", "update_firewall_rule", "Firewall-Regel ändern", "edit").Needs(P.FirewallManageRules).Field<string>("rule", true),
        OnDevice("PUT", "/firewall/rules/{rule}/enabled", "toggle_firewall_rule", TagSystem, "Firewall-Regel ein- oder ausschalten", "Firewall").Needs(P.FirewallManageRules).With("op", "rule").Field<string>("rule", true).Field<string>("on", true).OneOf("on", "0", "1").About("on", "1 = ein, 0 = aus."),
        OnDevice("DELETE", "/firewall/rules/{rule}", "delete_firewall_rule", TagSystem, "Firewall-Regel löschen", "Firewall").Needs(P.FirewallManageDelete).With("op", "delete").Field<string>("rule", true).Risky(),

        // ---- System: Freigaben, Drucker, Treiber und mehr ----
        OnDevice("GET", "/system/{kind}", "device_system", TagSystem, "Ein Bereich aus „System“: Netzwerk, Freigaben, Drucker, Treiber, Zertifikate, Energie und mehr", "System").Needs(P.Any.ServicesView).Fresh()
            .OneOf("kind", [.. Bastion.Shared.Contracts.AgentActions.SystemKinds]),
        OnDevice("POST", "/system/{area}/{op}", "device_system_action", TagSystem, "Etwas in einem Bereich von „System“ ändern", "SystemAct").Risky().Require("data").Json("data").About("data", "Angaben zum Auftrag als Objekt. Aufgebaut wie ein Eintrag aus device_system, die Seite des Geräts sendet dasselbe.")
            .OneOf("area", [.. Bastion.Server.Queue.SystemOps.All.Select(o => o.Area).Distinct()]).Hint("Möglich sind: " + string.Join(", ", Bastion.Server.Queue.SystemOps.All.GroupBy(o => o.Area).Select(g => $"{g.Key} ({string.Join(", ", g.Select(o => o.Op))})")) + "."),

        // ---- Backups ----
        Page("GET", "/backups", "list_device_backups", TagBackups, "Sicherungen aller Geräte: Server mit ihren Jobs und dem Zustand, dazu Server und VMs ohne Backup", "/Backups", "Data").Needs(P.ServicesViewBackuppage)
            .Hint("„state“ ist bad (fehlgeschlagen), old (letzte gute Sicherung zu alt), warn, run, ok, off oder unknown. „why“ nennt die Ursache in einfachen Worten, „note“ die Meldung des Programms. Unter „missing“ stehen Server ohne bekanntes Backup, mit „reason“ sind sie absichtlich ohne. Unter „vms“ stehen die VMs von Proxmox VE, Hyper-V und VMware: „state“ ist gone (nicht mehr gesichert), none (nie gesichert), new (Job lief noch nicht), unknown (nicht zu erkennen) oder ok."),
        Page("PUT", "/backups/exempt-vms", "exempt_vm_from_backup", TagBackups, "Festlegen, dass VMs kein Backup brauchen, oder das zurücknehmen", "/Backups", "ExemptVms").Needs(P.BackupExempt).Require("keys").Optional("reason")
            .About("keys", "„key“ der VMs aus list_device_backups, durch Komma getrennt.").About("reason", "Warum sie kein Backup brauchen. Ohne Grund stehen sie wieder in der Liste."),
        Page("PUT", "/backups/exempt", "exempt_from_backup", TagBackups, "Festlegen, dass Server kein Backup brauchen, oder das zurücknehmen", "/Backups", "Exempt").Needs(P.BackupExempt).Require("ids").Optional("reason")
            .About("ids", "Ids der Geräte.").About("reason", "Warum sie kein Backup brauchen. Ohne Grund stehen sie wieder in der Liste der Server ohne Backup."),
        OnDevice("GET", "/backups", "device_backups", TagBackups, "Backup-Jobs und letzte Läufe eines Geräts", "Backups").Needs(P.ServicesViewBackups).Optional("refresh").About("refresh", "true fragt das Gerät, sonst kommt der gespeicherte Stand."),
        OnDevice("GET", "/system/backup-run", "backup_run", TagBackups, "Einzelheiten eines Laufs der Datensicherung", "BackupRun").Needs(P.ServicesViewBackups).Optional("job")
            .About("job", "Kennung (id) des Laufs aus device_backups. Nötig, wenn zwei Jobs gleich heißen.").About("product", "Programm aus device_backups.").About("title", "Name des Jobs.").About("start", "Beginn des Laufs in Millisekunden seit 1970, wie in device_backups."),
        BackupJob("POST", "/start", "start_backup", "start", "Backup-Job jetzt starten", P.BackupStart, "„mode“ ist normal, full oder standalone, je nachdem, was unter „modes“ steht. „only“ nennt bei Proxmox VE einzelne Gäste, durch Komma getrennt.").Risky(),
        BackupJob("POST", "/stop", "stop_backup", "stop", "Laufenden Backup-Job abbrechen", P.BackupStop, "„mode“ ist soft (nach der aktuellen Maschine) oder now (sofort), je nachdem, was unter „stops“ steht.").Risky(),
        BackupJob("POST", "/prune-preview", "preview_backup_prune", "preview", "Vorschau: Welche alten Sicherungen das Aufräumen löschen würde", P.BackupPrune, "Löscht noch nichts."),
        BackupJob("POST", "/prune", "prune_backups", "prune", "Alte Sicherungen nach den Regeln des Jobs löschen", P.BackupPrune, "Vorher mit preview_backup_prune nachsehen, was gelöscht wird. Das lässt sich nicht rückgängig machen.").Risky(),
        PageVia("POST", "GET", "/devices/{id}/folders", "device_folders", TagSystem, "Unterordner eines Ordners am Gerät, für die Auswahl eines Pfads", Device, "Folders").Needs(P.SharesManageEdit),
        Page("GET", "/devices/{id}/events/logs", "list_event_logs", TagSystem, "Ereignisprotokolle eines Geräts", "/Devices/Events", "Logs").Needs(P.EventsView),
        Page("GET", "/devices/{id}/events", "query_events", TagSystem, "Ereignisse aus einem Protokoll, live vom Gerät", "/Devices/Events", "Query").Needs(P.EventsView).Require("log").About("log", "Name des Protokolls aus list_event_logs.").About("levels", "Stufen, durch Komma getrennt.").About("before", "Nur Ereignisse vor dieser Nummer, zum Weiterblättern."),

        // ---- Registrierung ----
        Page("GET", "/devices/{id}/registry", "list_registry", TagSystem, "Schlüssel und Werte der Windows-Registrierung", "/Devices/Registry", "List").Needs(P.RegistryView),
        Page("PUT", "/devices/{id}/registry/values", "set_registry_value", TagSystem, "Wert in der Registrierung anlegen oder ändern", "/Devices/Registry", "Set").Needs(P.RegistryEditChange).Require("path", "type").Optional("fresh").Risky().About("fresh", "Nur anlegen, ein vorhandener Wert bleibt."),
        Page("DELETE", "/devices/{id}/registry", "delete_registry", TagSystem, "Schlüssel oder Wert aus der Registrierung löschen", "/Devices/Registry", "Delete").Needs(P.RegistryEditDelete).Require("path").Risky().About("key", "true löscht den ganzen Schlüssel, false nur den Wert."),
        Page("POST", "/devices/{id}/registry/keys", "create_registry_key", TagSystem, "Schlüssel in der Registrierung anlegen", "/Devices/Registry", "CreateKey").Needs(P.RegistryEditCreate).Require("path", "name"),
        Page("POST", "/devices/{id}/registry/rename", "rename_registry", TagSystem, "Schlüssel oder Wert in der Registrierung umbenennen", "/Devices/Registry", "Rename").Needs(P.RegistryEditChange).Require("path", "to").Risky().About("key", "true benennt den Schlüssel um, false den Wert."),
        Page("GET", "/devices/{id}/registry/permissions", "registry_permissions", TagSystem, "Berechtigungen eines Schlüssels", "/Devices/Registry", "Permissions").Needs(P.RegistryView),
        Page("POST", "/devices/{id}/registry/search", "search_registry", TagSystem, "Suche in der Registrierung starten", "/Devices/Registry", "Search").Needs(P.RegistryView).Json("query").About("query", "Suche als Objekt, aufgebaut wie im Fenster „Suchen“."),
        Page("GET", "/devices/{id}/registry/jobs/{job}", "registry_job", TagSystem, "Stand einer Suche oder eines Exports", "/Devices/Registry", "Job").Needs(P.RegistryView).Optional("from"),
        Page("DELETE", "/devices/{id}/registry/jobs/{job}", "stop_registry_job", TagSystem, "Suche in der Registrierung abbrechen", "/Devices/Registry", "Stop").Needs(P.RegistryView),
        Page("POST", "/devices/{id}/registry/export", "export_registry", TagSystem, "Schlüssel als .reg-Datei exportieren", "/Devices/Registry", "Export").Needs(P.RegistryViewExport),

        // ---- Benutzer und BitLocker ----
        OnDevice("GET", "/users", "list_local_users", TagSystem, "Lokale Benutzer eines Geräts", "Users").Needs(P.LocalUsersView).Fresh(),
        OnDevice("GET", "/user-groups", "list_local_user_groups", TagSystem, "Gruppen, in die sich ein neuer Benutzer aufnehmen lässt", "UserGroups").Needs(P.LocalUsersManageCreate),
        LocalUser("POST", "/users", "create_local_user", "Lokalen Benutzer anlegen", "create", P.LocalUsersManageCreate, "fullname", "password", "admin", "mustchange", "neverexpires", "picked", "groups").Require("name", "password")
            .About("picked", "true: „groups“ gilt. false: nur „admin“ zählt.").About("groups", "Gruppen aus list_local_user_groups."),
        LocalUser("PUT", "/users/{name}/password", "set_local_password", "Kennwort eines lokalen Benutzers setzen", "password", P.LocalUsersPasswordReset, "password", "mustchange", "neverexpires").Require("password"),
        LocalUser("POST", "/users/{name}/unlock", "unlock_local_user", "Gesperrten lokalen Benutzer entsperren", "unlock", P.LocalUsersPasswordUnlock),
        LocalUser("PUT", "/users/{name}/admin", "set_local_admin", "Lokalen Benutzer zum Administrator machen oder das zurücknehmen", "admin", P.LocalUsersManageAdmin, "admin").Require("admin").Risky(),
        LocalUser("POST", "/users/{name}/enable", "enable_local_user", "Lokalen Benutzer aktivieren", "enable", P.LocalUsersManageSwitch),
        LocalUser("POST", "/users/{name}/disable", "disable_local_user", "Lokalen Benutzer deaktivieren", "disable", P.LocalUsersManageSwitch).Risky(),
        LocalUser("DELETE", "/users/{name}", "delete_local_user", "Lokalen Benutzer löschen", "delete", P.LocalUsersManageDelete).Risky(),
        OnDevice("GET", "/bitlocker", "bitlocker_drives", TagSystem, "BitLocker: Laufwerke und Voraussetzungen", "BitLocker").Needs(P.BitLockerViewList),
        OnDevice("GET", "/bitlocker/entra", "bitlocker_entra", TagSystem, "BitLocker: welche Schlüssel Microsoft 365 zu einem Gerät hat, ohne die Schlüssel selbst", "BitLockerEntra").Needs(P.BitLockerViewKeys),
        OnDevice("GET", "/m365", "device_m365", TagDevices, "Die Konten in Microsoft 365, die zu einem Gerät gehören", "M365").Needs(P.M365View),
        OnDevice("GET", "/bitlocker/status", "bitlocker_status", TagSystem, "BitLocker: Fortschritt einer Verschlüsselung", "BitLockerStatus").Needs(P.Any.BitLockerManage),
        OnDevice("POST", "/bitlocker/{op}", "bitlocker_action", TagSystem, "Laufwerk mit BitLocker verschlüsseln, anhalten, fortsetzen oder entschlüsseln", "BitLockerAction").Needs(P.Any.BitLockerManage).OneOf("op", "encrypt", "suspend", "resume", "decrypt").Require("drive").Optional("full", "test", "restarts", "clear").Risky()
            .About("drive", "Laufwerksbuchstabe, zum Beispiel C:.").About("full", "Ganzes Laufwerk statt nur belegter Bereiche verschlüsseln.").About("test", "Vorher mit einem Neustart prüfen, ob der Schutz funktioniert.").About("restarts", "Beim Anhalten: nach so vielen Neustarts geht es weiter."),
        OnDevice("DELETE", "/bitlocker/keys/{key}", "forget_bitlocker_key", TagSystem, "Früheren BitLocker-Schlüssel löschen, den kein Laufwerk mehr hat", "BitLockerForget").Needs(P.BitLockerManageForget).Risky(),

        Page("GET", "/devices/{id}/network-scan", "get_network_scan", TagSystem, "Geräte im Netz des Geräts: laufender Scan oder das letzte Ergebnis", "/Devices/Network", "State").Needs(P.Any.VpnNetwork),
        Page("POST", "/devices/{id}/network-scan", "start_network_scan", TagSystem, "Netz des Geräts durchsuchen", "/Devices/Network", "Start").Needs(P.VpnNetworkScan).Optional("local", "ranges", "extra")
            .About("ranges", "Eigene IP-Bereiche, leer = das Netz des Geräts.").About("local", "Das Netz des Geräts zusätzlich durchsuchen.").About("extra", "Ports zusätzlich zu denen aus den Einstellungen."),

        // ---- Programme und Updates ----
        OnDevice("GET", "/software", "device_software", TagPrograms, "Installierte Programme", "Software").Needs(P.SoftwareView).Fresh(),
        OnDevice("DELETE", "/software", "uninstall_program", TagPrograms, "Programm deinstallieren", "Uninstall").Needs(P.SoftwareUninstall).Require("app").Risky().About("app", "Kennung des Programms aus device_software.").About("with", "Weg der Deinstallation, wenn es mehrere gibt."),
        OnDevice("GET", "/apps", "device_apps", TagPrograms, "Programme der Paketquellen (Winget, Homebrew, APT und weitere) mit Updates", "Apps").Needs(P.SoftwareView),
        OnDevice("GET", "/apps/search", "search_apps", TagPrograms, "Nach Programmen in einer Paketquelle suchen", "AppSearch").Needs(P.SoftwareInstallNew).Require("manager", "q").About("manager", "Paketquelle, zum Beispiel winget, brew, apt, flatpak oder snap."),
        OnDevice("GET", "/apps/versions", "app_versions", TagPrograms, "Versionen eines Programms in der Paketquelle", "AppVersions").Needs(P.SoftwareInstallNew).Require("manager", "package"),
        App("POST", "/apps", "install_app", "Programm aus einer Paketquelle installieren", "appinstall", P.SoftwareInstallNew, "name", "version", "runAs", "extra", "from", "classic").Require("package").About("extra", "Weitere Parameter für das Setup. Dafür ist zusätzlich das Recht „remote.shell“ nötig.").About("from", "Nur Flatpak: Quelle, aus der es kommt.").About("classic", "Nur Snap: ohne Abschottung installieren."),
        App("POST", "/apps/upgrade", "upgrade_app", "Programm aus einer Paketquelle aktualisieren", "appupgrade", P.SoftwareInstallUpgrade, "name", "version", "runAs").Require("package"),
        App("DELETE", "/apps", "uninstall_app", "Programm aus einer Paketquelle oder eigenes Paket deinstallieren", "appuninstall", P.SoftwareUninstall, "name", "runAs").Require("package").Risky(),
        App("POST", "/apps/scan", "scan_apps", "Paketquellen am Gerät neu abfragen", "appscan", P.SoftwareViewScan),
        App("POST", "/apps/sources", "install_package_source", "Paketquelle am Gerät einrichten", "sourceinstall", P.SoftwareInstallManager).Require("package").About("package", "Kennung der Paketquelle."),
        App("POST", "/apps/install-winget", "install_winget", "Winget am Gerät einrichten", "wingetinstall", P.SoftwareInstallManager),
        App("POST", "/apps/install-homebrew", "install_homebrew", "Homebrew am Gerät einrichten", "brewinstall", P.SoftwareInstallManager),
        App("POST", "/apps/install-flathub", "install_flathub", "Flathub am Gerät einrichten", "flathubinstall", P.SoftwareInstallManager),
        OnDevice("GET", "/installs", "device_installs", TagPrograms, "Laufende und wartende Installationen", "Installs").Needs(P.SoftwareView).Optional("output").About("output", "Auch die Ausgabe der Installer mitliefern."),
        OnDevice("DELETE", "/installs/{job}", "remove_install", TagPrograms, "Wartende Installation herausnehmen oder fertige aus der Liste entfernen", "InstallRemove").Needs(P.SoftwareInstallNew),
        OnDevice("GET", "/updates", "device_updates", TagPrograms, "Updates von Betriebssystem und Programmen", "Updates").Needs(P.UpdatesView).Fresh(),
        Updates("/scan", "scan_updates", "Nach Updates suchen", "scan", P.UpdatesViewScan, []),
        Updates("/install", "install_updates", "Updates installieren", "install", P.UpdatesInstallNow, ["ids", "count", "quit"]).About("ids", "Kennungen der Updates aus device_updates."),
        Updates("/extra", "install_extra_updates", "Updates aus einer weiteren Quelle installieren", "extra", P.UpdatesInstallNow, ["ids", "extra", "name", "quit"]).About("extra", "Welche Quelle, wie in device_updates angegeben."),

        // ---- Hyper-V, Docker, Proxmox ----
        OnDevice("GET", "/roles", "server_roles", TagVirtual, "Installierte Serverrollen", "Roles").Needs(P.RolesView).Fresh(),
        OnDevice("GET", "/vms", "list_vms", TagVirtual, "Hyper-V: virtuelle Maschinen", "Vms").Needs(P.HyperVView).Fresh(),
        OnDevice("GET", "/vms/{vm}", "get_vm", TagVirtual, "Hyper-V: eine virtuelle Maschine mit Prüfpunkten", "Vm").Needs(P.HyperVView),
        OnDevice("POST", "/vms/{vm}/power", "power_vm", TagVirtual, "Hyper-V: virtuelle Maschine starten, beenden oder anhalten", "Vm").Needs(P.Any.HyperVControl).Require("op").OneOf("op", "start", "stop", "shutdown", "pause", "resume", "save").Hide("name", "checkpoint", "checkpointName").Risky(),
        OnDevice("POST", "/vms/{vm}/checkpoints", "create_checkpoint", TagVirtual, "Hyper-V: Prüfpunkt erstellen", "Vm").Needs(P.HyperVCheckpointsCreate).With("op", "checkpoint").Hide("checkpoint", "checkpointName"),
        OnDevice("POST", "/vms/{vm}/checkpoints/{checkpoint}/restore", "restore_checkpoint", TagVirtual, "Hyper-V: auf einen Prüfpunkt zurücksetzen", "Vm").Needs(P.HyperVCheckpointsRestore).With("op", "restore").Hide("name").Risky(),
        OnDevice("DELETE", "/vms/{vm}/checkpoints/{checkpoint}", "delete_checkpoint", TagVirtual, "Hyper-V: Prüfpunkt löschen", "Vm").Needs(P.HyperVCheckpointsDelete).With("op", "deletecheckpoint").Hide("name").Risky(),
        OnDevice("GET", "/containers", "list_containers", TagVirtual, "Docker: Container", "Containers").Needs(P.DockerView).Fresh(),
        OnDevice("GET", "/containers/{container}", "get_container", TagVirtual, "Docker: ein Container mit allen Einzelheiten", "Container").Needs(P.DockerView),
        OnDevice("GET", "/containers/{container}/logs", "container_logs", TagVirtual, "Docker: Ausgabe eines Containers", "ContainerLogs").Needs(P.DockerViewLogs).Optional("tail").About("tail", "So viele Zeilen vom Ende."),
        OnDevice("POST", "/containers/{container}/{op}", "container_action", TagVirtual, "Docker: Container starten, beenden, neu starten oder anhalten", "Container").Needs(P.Any.DockerControl).OneOf("op", "start", "stop", "restart", "pause", "unpause").Risky(),
        OnDevice("GET", "/guests", "list_guests", TagVirtual, "Proxmox: virtuelle Maschinen und Container", "Guests").Needs(P.ProxmoxView).Fresh(),
        OnDevice("GET", "/guests/{guest}", "get_guest", TagVirtual, "Proxmox: ein Gast mit allen Einzelheiten", "Guest").Needs(P.ProxmoxView).Require("node"),
        OnDevice("GET", "/guests/{guest}/snapshots", "list_snapshots", TagVirtual, "Proxmox: Snapshots eines Gastes", "Snapshots").Needs(P.ProxmoxView).Require("node"),
        OnDevice("POST", "/guests/{guest}/power", "power_guest", TagVirtual, "Proxmox: Gast starten, beenden oder anhalten", "Guest").Needs(P.Any.ProxmoxControl).Require("node", "op").OneOf("op", "start", "shutdown", "stop", "reboot", "suspend", "resume").Hide("name", "description").Risky(),
        OnDevice("POST", "/guests/{guest}/snapshots", "create_snapshot", TagVirtual, "Proxmox: Snapshot erstellen", "Guest").Needs(P.ProxmoxSnapshotsCreate).With("op", "snapshot").Require("node", "name"),
        OnDevice("POST", "/guests/{guest}/snapshots/{name}/rollback", "rollback_snapshot", TagVirtual, "Proxmox: auf einen Snapshot zurücksetzen", "Guest").Needs(P.ProxmoxSnapshotsRestore).With("op", "rollback").Require("node").Hide("description").Risky(),
        OnDevice("DELETE", "/guests/{guest}/snapshots/{name}", "delete_snapshot", TagVirtual, "Proxmox: Snapshot löschen", "Guest").Needs(P.ProxmoxSnapshotsDelete).With("op", "delsnapshot").Require("node").Hide("description").Risky(),
    ];

    private static Operation FirewallRule(string method, string path, string id, string summary, string op)
        => OnDevice(method, "/firewall/rules" + path, id, TagSystem, summary, "Firewall").Needs(P.Any.FirewallManage).With("op", op).Field<string>("name", op == "add").Field<string>("dir", true).OneOf("dir", "in", "out").Field<string>("action", true).OneOf("action", "allow", "block")
            .Field<string>("scopes").Field<string>("protocol").Field<string>("port").Field<string>("program").Field<string>("remote")
            .About("dir", "Richtung: in = eingehend, out = ausgehend.").About("scopes", "Profile, durch Komma getrennt: domain, private, public.").About("remote", "Gegenstelle, leer = alle.").About("program", "Voller Pfad des Programms, leer = alle.");

    private static Operation LocalUser(string method, string path, string id, string summary, string op, string permission, params string[] uses)
    {
        string[] all = ["fullname", "password", "admin", "mustchange", "neverexpires", "picked", "groups"];
        return OnDevice(method, path, id, TagSystem, summary, "User").Needs(permission).With("op", op).Hide([.. all.Except(uses)]).Optional(all);
    }

    private static Operation App(string method, string path, string id, string summary, string op, string permission, params string[] uses)
    {
        string[] all = ["name", "version", "runAs", "job", "extra", "from", "classic"];
        var operation = OnDevice(method, path, id, TagPrograms, summary, "Apps").Needs(permission).With("op", op).Hide([.. all.Except(uses)]).Optional(all);
        return op is "appscan" or "wingetinstall" or "brewinstall" or "flathubinstall" ? operation.Hide("package")
            : operation.About("package", "Kennung des Programms in der Paketquelle.").About("runAs", "system oder user. Mit user läuft das Setup als angemeldeter Benutzer.").About("name", "Anzeigename für den Activity Feed.");
    }

    private static Operation Updates(string path, string id, string summary, string op, string permission, string[] uses)
    {
        string[] all = ["ids", "count", "extra", "name", "quit"];
        return OnDevice("POST", "/updates" + path, id, TagPrograms, summary, "Updates").Needs(permission).With("op", op).Hide([.. all.Except(uses)]).Optional(all).About("quit", "Offene Programme: ask fragt den Benutzer, force beendet sie.").About("count", "Wie viele Updates das sind, für den Activity Feed.");
    }
}
