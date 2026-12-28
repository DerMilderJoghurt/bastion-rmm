using Bastion.Server.Pages.Devices;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string Device = "/Devices/Details", TagDevices = "Geräte", TagControl = "Geräte steuern", TagPrograms = "Programme und Updates am Gerät", TagSystem = "System am Gerät", TagVirtual = "Virtualisierung und Container";

    private static Operation OnDevice(string method, string path, string id, string tag, string summary, string handler) => Page(method, "/devices/{id}" + path, id, tag, summary, Device, handler);

    private static IEnumerable<Operation> ForDevices() =>
    [
        Query("/devices", "list_devices", TagDevices, "Alle Geräte mit Agent, auf Wunsch gefiltert", ApiQueries.DevicesAsync).Needs(P.DevicesView)
            .About("q", "Sucht in Name, Kunde, Standort, Benutzer, IP-Adresse und Betriebssystem.").About("state", "Zustand: online, offline, warning oder fault.").OneOf("state", "online", "offline", "warning", "fault"),
        Query("/devices/{id}", "get_device", TagDevices, "Ein Gerät mit Hardware, Laufwerken, Netzwerk und Zustand", ApiQueries.DeviceAsync).Needs(P.DevicesView),
        Page("GET", "/devices/overview", "device_table", TagDevices, "Geräteliste wie in der Oberfläche, mit Netzwerkgeräten, eigenen Feldern und Checks je Gerät", "/Index", "Rows").Needs(P.DevicesView),
        OnDevice("GET", "/changes", "device_changes", TagDevices, "Activity Feed des Geräts: was jemand getan und was sich geändert hat", "Changes").Needs(P.DevicesView),
        OnDevice("GET", "/search", "search_in_device", TagDevices, "In allen gespeicherten Daten eines Geräts suchen", "Search").Needs(P.DevicesView),
        OnDevice("GET", "/traffic", "device_traffic", TagDevices, "Datenverkehr einer Netzwerkkarte im Verlauf", "Traffic").Needs(P.DevicesView).Optional("hours"),
        OnDevice("GET", "/queue", "device_queue", TagDevices, "Vorgemerkte Aktionen eines Geräts", "Queue").Needs(P.DevicesView),
        OnDevice("DELETE", "/queue/{entry}", "cancel_queued_action", TagDevices, "Eine vorgemerkte Aktion zurücknehmen", "QueueCancel").Needs(P.DevicesView),
        Route("GET", "/devices/{id}/online", "device_online", TagDevices, "Ist das Gerät gerade verbunden?", "/api/devices/{id:guid}/online").Needs(P.DevicesView),
        Query("/devices/{id}/fields", "device_fields", TagDevices, "Eigene Felder eines Geräts mit ihren Werten", ApiQueries.DeviceFieldsAsync).Needs(P.DevicesView),
        Query("/devices/{id}/links", "list_device_links", TagDevices, "Verknüpfungen eines Geräts", ApiQueries.DeviceLinksAsync).Needs(P.DevicesView),
        OnDevice("POST", "/links", "create_device_link", TagDevices, "Verknüpfung an einem Gerät anlegen", "Link").Needs(P.DevicesEdit).Hide("linkId").Require("title", "url"),
        OnDevice("PUT", "/links/{linkId}", "update_device_link", TagDevices, "Verknüpfung an einem Gerät ändern", "Link").Needs(P.DevicesEdit).Require("title", "url"),
        OnDevice("DELETE", "/links/{linkId}", "delete_device_link", TagDevices, "Verknüpfung an einem Gerät entfernen", "DeleteLink").Needs(P.DevicesEdit).Risky(),

        OnDevice("PUT", "/name", "rename_device", TagDevices, "Anzeigename eines Geräts in Bastion ändern", "Rename").Needs(P.DevicesEdit),
        OnDevice("PUT", "/site", "assign_device", TagDevices, "Gerät einem Standort zuordnen", "Assign").Needs(P.DevicesEdit).Bound("SiteId").About("siteId", "Id des Standorts, ohne Angabe keiner."),
        OnDevice("PUT", "/notes", "set_device_notes", TagDevices, "Notizen eines Geräts ersetzen", "Notes").Needs(P.DevicesEdit).Require("notes"),
        OnDevice("PUT", "/contact", "set_device_contact", TagDevices, "Zuständigen Benutzer eines Geräts festlegen, ohne Angabe entfernen", "Contact").Needs(P.DevicesEdit).About("contact", "Id des Benutzers."),
        OnDevice("PUT", "/type", "set_device_type", TagDevices, "Gerätetyp von Hand festlegen, leer = automatisch erkennen", "DeviceType").Needs(P.DevicesConfigure),
        OnDevice("PUT", "/timezone", "set_device_timezone", TagDevices, "Zeitzone für Zeitpläne an diesem Gerät", "TimeZone").Needs(P.DevicesConfigure),
        OnDevice("PUT", "/depends-on", "set_device_dependency", TagDevices, "Gerät, von dem dieses abhängt, ohne Angabe keins", "DependsOn").Needs(P.DevicesConfigure).About("parent", "Id des Geräts oder Netzwerkgeräts, über das dieses erreichbar ist."),
        OnDevice("PUT", "/offline-monitoring", "set_offline_monitoring", TagDevices, "Meldung bei einem Ausfall ein- oder ausschalten", "OfflineMonitoring").Needs(P.DevicesConfigure),
        OnDevice("PUT", "/maintenance", "set_device_maintenance", TagDevices, "Wartungsmodus eines Geräts setzen oder beenden", "Maintenance").Needs(P.DevicesMaintenance).About("hours", MaintenanceHours),
        OnDevice("POST", "/tags", "add_device_tag", TagDevices, "Tag an einem Gerät hinzufügen", "AddTag").Needs(P.DevicesEdit).Require("tag").About("tag", "Name des Tags. Mehrere durch Komma getrennt."),
        OnDevice("DELETE", "/tags/{tag}", "remove_device_tag", TagDevices, "Tag von einem Gerät entfernen", "RemoveTag").Needs(P.DevicesEdit),
        OnDevice("PUT", "/vm", "link_device_vm", TagDevices, "Gerät mit seiner VM auf einem Host verknüpfen, leer = lösen", "VmLink").Needs(P.DevicesEdit),
        OnDevice("POST", "/adopt", "adopt_device", TagDevices, "Alten Eintrag desselben Geräts übernehmen", "Adopt").Needs(P.DevicesEdit).Risky().About("previous", "Id des alten Eintrags."),
        OnDevice("POST", "/dismiss-predecessor", "dismiss_predecessor", TagDevices, "Vorschlag „alter Eintrag“ ausblenden", "DismissPredecessor").Needs(P.DevicesEdit),
        OnDevice("DELETE", "", "remove_device", TagDevices, "Gerät entfernen, auf Wunsch mit Deinstallation des Agents", "Remove").Needs(P.DevicesRemove).With("confirm", DetailsModel.ConfirmWord).Optional("uninstall").Risky()
            .Hint("Mit uninstall=true wird der Agent am Gerät deinstalliert, dafür ist das Recht „agents.uninstall“ nötig. Das Gerät bleibt stehen, bis es bestätigt, dass der Agent weg ist. Wie weit es ist oder woran es scheitert, steht am Gerät unter „removal“. Verlauf und Daten des Geräts sind danach weg."),
        OnDevice("POST", "/cancel-removal", "cancel_device_removal", TagDevices, "Vorgemerktes Entfernen abbrechen", "CancelRemoval").Needs(P.DevicesRemove).Hint("Hat die Deinstallation schon begonnen, geht das erst wieder, wenn sie gescheitert ist."),
        OnDevice("POST", "/retry-uninstall", "retry_device_uninstall", TagDevices, "Gescheiterte Deinstallation des Agents erneut versuchen", "RetryUninstall").Needs(P.AgentsUninstall).Risky(),

        // Mehrere Geräte auf einmal
        Bulk("maintenance", "maintenance", "Wartungsmodus für mehrere Geräte setzen oder beenden", P.DevicesMaintenance, "hours", "until", "note").Require("hours").About("hours", MaintenanceHours),
        Bulk("tags", "tags", "Tags an mehreren Geräten hinzufügen oder entfernen", P.DevicesEdit, "add", "remove").About("add", "Tags zum Hinzufügen.").About("remove", "Tags zum Entfernen."),
        Bulk("site", "site", "Mehrere Geräte einem Standort oder Kunden zuordnen", P.DevicesEdit, "site", "customer").About("site", "Id des Standorts oder „none“ für keinen."),
        Bulk("remove", "remove", "Mehrere Geräte entfernen", P.DevicesRemove, "uninstall").With("confirm", DetailsModel.ConfirmWord).Risky(),
        Bulk("agent-update", "agentupdate", "Agent auf mehreren Geräten aktualisieren", P.AgentsUpdate),
        Bulk("rustdesk-install", "rdinstall", "RustDesk auf mehreren Geräten installieren", P.RustDeskManage),
        Bulk("rustdesk-remove", "rdremove", "RustDesk auf mehreren Geräten entfernen", P.RustDeskManage),
        Bulk("restart", "restart", "Mehrere Geräte neu starten", P.DevicesPower, "delay", "message").Risky().Hint("Geräte, die offline sind, bleiben unberührt."),
        Bulk("inventory", "inventory", "Mehrere Geräte neu inventarisieren", P.DevicesInventory),
        Bulk("scan", "scan", "Mehrere Geräte auf Schwachstellen prüfen", P.VulnerabilitiesManage),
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
        OnDevice("POST", "/power", "power_device", TagControl, "Gerät neu starten oder herunterfahren", "Power").Needs(P.DevicesPower).Require("mode").OneOf("mode", "restart", "shutdown").Optional("delay").Risky()
            .About("delay", "Wartezeit in Sekunden, bevor es losgeht.").About("message", "Hinweis für den angemeldeten Benutzer.").Hint("Geht nur, solange das Gerät online ist. Vormerken lässt es sich nicht."),
        OnDevice("PUT", "/scheduled-restart", "schedule_restart", TagControl, "Neustart zu einem Zeitpunkt planen", "ScheduleRestart").Needs(P.DevicesPower).Require("when").About("when", "Zeitpunkt in der Zeitzone des Geräts, zum Beispiel 2026-12-31T22:00."),
        OnDevice("DELETE", "/scheduled-restart", "cancel_scheduled_restart", TagControl, "Geplanten Neustart abbrechen", "CancelRestart").Needs(P.DevicesPower),
        OnDevice("POST", "/wake", "wake_device", TagControl, "Gerät über Wake-on-LAN einschalten", "Wake").Needs(P.DevicesPower).About("via", "Id des Geräts, das im selben Netz weckt. Ohne Angabe sucht Bastion eins aus."),
        OnDevice("POST", "/inventory", "refresh_inventory", TagControl, "Gerät jetzt neu inventarisieren", "Inventory").Needs(P.DevicesInventory),
        OnDevice("GET", "/inventory", "inventory_state", TagControl, "Stand der letzten Inventarisierung", "InventoryState").Needs(P.DevicesView),
        OnDevice("POST", "/inventory/{section}", "refresh_inventory_section", TagControl, "Einen einzelnen Teil des Inventars neu lesen", "LiveSection").Needs(P.DevicesInventory).OneOf("section", [.. Bastion.Shared.Contracts.LiveSections.All]),
        OnDevice("GET", "/computer-name", "get_computer_name", TagControl, "Computername und Domäne am Gerät lesen", "ComputerName").Needs(P.DevicesComputerName),
        OnDevice("PUT", "/computer-name", "set_computer_name", TagControl, "Computername am Gerät ändern", "ComputerName").Needs(P.DevicesComputerName).Require("name").Optional("restart").Risky()
            .About("restart", "Neustart danach: 0 = nicht, 1 = sofort.").About("account", "Konto mit dem Recht, den Computer in der Domäne umzubenennen. Nur bei Geräten in einer Domäne."),
        OnDevice("POST", "/agent/update", "update_device_agent", TagControl, "Agent am Gerät aktualisieren", "AgentUpdate").Needs(P.AgentsUpdate),
        OnDevice("POST", "/agent/restart", "restart_device_agent", TagControl, "Agent am Gerät neu starten", "AgentRestart").Needs(P.AgentsUpdate),
        OnDevice("POST", "/agent/previous", "switch_to_previous_agent", TagControl, "Auf den vorigen Agent zurückgehen", "AgentOld").Needs(P.AgentsUpdate).Risky(),
        OnDevice("POST", "/agent/new", "switch_to_new_agent", TagControl, "Auf den neuen Agent umsteigen", "AgentGo").Needs(P.AgentsUpdate),
        OnDevice("PUT", "/agent/guard", "pause_agent_guard", TagControl, "Wächter des Agents anhalten oder wieder einschalten", "Guard").Needs(P.AgentsUpdate).About("hours", "So lange anhalten, in Stunden. Ohne Angabe wieder einschalten."),
        Page("GET", "/devices/{id}/agent/log", "agent_log", TagControl, "Die neuesten Zeilen aus dem Protokoll des Agents", "/Devices/Log", "New").Needs(P.AgentsLog).About("level", "Nur ab dieser Stufe."),
        Page("GET", "/devices/{id}/agent/log/older", "agent_log_older", TagControl, "Protokoll des Agents weiter zurück lesen", "/Devices/Log", "Older").Needs(P.AgentsLog).Require("cursor").About("level", "Nur ab dieser Stufe.").About("cursor", "Weiterlesen ab der Stelle aus der vorigen Antwort.").About("src", "Quelle: leer für das Protokoll auf dem Server."),
        Page("PUT", "/devices/{id}/agent/log", "set_agent_log_verbose", TagControl, "Ausführliches Protokoll des Agents ein- oder ausschalten", "/Devices/Log", "Verbose").Needs(P.AgentsLog),
        OnDevice("GET", "/speedtest", "speedtest_results", TagControl, "Ergebnisse der Speedtests eines Geräts", "SpeedTest").Needs(P.DevicesSpeedTest),
        OnDevice("POST", "/speedtest", "run_speedtest", TagControl, "Speedtest am Gerät starten", "SpeedTest").Needs(P.DevicesSpeedTest).Optional("single").About("target", "Ziel: internet oder bastion.").About("single", "Nur eine Verbindung statt mehrerer."),
        OnDevice("DELETE", "/speedtest", "stop_speedtest", TagControl, "Laufenden Speedtest abbrechen", "SpeedTestStop").Needs(P.DevicesSpeedTest),
        OnDevice("PUT", "/rustdesk", "set_device_rustdesk", TagControl, "RustDesk am Gerät einstellen", "RustDeskSettings").Needs(P.RustDeskManage).Optional("renew")
            .About("access", "Zugriff: ask, unattended oder off. Leer = wie beim Kunden.").About("choice", "Umgang mit einem vorhandenen RustDesk: takeover, existing oder leave.").About("renew", "Neues Kennwort vergeben."),
        OnDevice("POST", "/rustdesk/install", "install_rustdesk", TagControl, "RustDesk am Gerät installieren", "RustDeskInstall").Needs(P.RustDeskManage),
        OnDevice("POST", "/rustdesk/remove", "remove_rustdesk", TagControl, "RustDesk am Gerät entfernen", "RustDeskRemove").Needs(P.RustDeskManage).Risky(),

        // ---- Prozesse, Dienste, Sitzungen ----
        OnDevice("GET", "/processes", "list_processes", TagSystem, "Laufende Prozesse, live vom Gerät", "Processes").Needs(P.ProcessesView),
        OnDevice("DELETE", "/processes/{pid}", "kill_process", TagSystem, "Prozess beenden", "Kill").Needs(P.ProcessesKill).Optional("tree").Require("name").Risky().About("name", "Name des Prozesses, zur Sicherheit: Er muss zur Prozessnummer passen.").About("tree", "Auch alle Prozesse beenden, die er gestartet hat."),
        OnDevice("GET", "/sessions", "list_sessions", TagSystem, "Angemeldete Benutzer auf einem Terminalserver", "Sessions").Needs(P.TerminalView),
        OnDevice("DELETE", "/sessions/{session}", "logoff_session", TagSystem, "Benutzer abmelden", "Logoff").Needs(P.TerminalLogoff).Require("user").Risky().About("user", "Name des Benutzers, zur Sicherheit: Er muss zur Sitzung passen."),
        OnDevice("GET", "/services", "list_services", TagSystem, "Dienste eines Geräts", "Services").Needs(P.ServicesView),
        OnDevice("POST", "/services/{name}/start", "start_service", TagSystem, "Dienst starten", "Service").Needs(P.ServicesControl).With("op", "start").Hide("type"),
        OnDevice("POST", "/services/{name}/stop", "stop_service", TagSystem, "Dienst beenden", "Service").Needs(P.ServicesControl).With("op", "stop").Hide("type").Risky(),
        OnDevice("POST", "/services/{name}/restart", "restart_service", TagSystem, "Dienst neu starten", "Service").Needs(P.ServicesControl).With("op", "restart").Hide("type"),
        OnDevice("PUT", "/services/{name}", "set_service_start", TagSystem, "Starttyp eines Dienstes ändern", "Service").Needs(P.ServicesControl).With("op", "starttype").Require("type").OneOf("type", "auto", "delayed", "manual", "disabled"),
        OnDevice("GET", "/services/{name}", "get_service", TagSystem, "Dienst vor dem Löschen ansehen: Programm, Konto, Abhängigkeiten", "ServiceInfo").Needs(P.ServicesDelete),
        OnDevice("DELETE", "/services/{name}", "delete_service", TagSystem, "Dienst löschen, Bastion hebt eine Sicherung auf", "Service").Needs(P.ServicesDelete).With("op", "delete").Hide("type").Risky(),
        OnDevice("GET", "/deleted-services", "list_deleted_services", TagSystem, "Gelöschte Dienste, die sich zurückholen lassen", "DeletedServices").Needs(P.ServicesDelete),
        OnDevice("POST", "/deleted-services/{backup}/restore", "restore_service", TagSystem, "Gelöschten Dienst zurückholen", "ServiceRestore").Needs(P.ServicesDelete),

        // ---- Autostart und Aufgaben ----
        OnDevice("GET", "/autostart", "list_autostart", TagSystem, "Autostart und geplante Aufgaben", "Autostart").Needs(P.AutostartView),
        OnDevice("GET", "/autostart/{entry}/plan", "get_task_plan", TagSystem, "Zeitplan und Befehl einer Aufgabe", "TaskPlan").Needs(P.AutostartEdit),
        OnDevice("POST", "/autostart", "create_task", TagSystem, "Geplante Aufgabe anlegen", "Autostart").Needs(P.AutostartEdit).With("op", "create").Hide("entry", "on").Require("plan").Json("plan").About("plan", "Aufgabe als Objekt, aufgebaut wie die Antwort von get_task_plan."),
        OnDevice("PUT", "/autostart/{entry}", "update_task", TagSystem, "Geplante Aufgabe ändern", "Autostart").Needs(P.AutostartEdit).With("op", "edit").Hide("on").Require("plan").Json("plan").About("plan", "Aufgabe als Objekt, aufgebaut wie die Antwort von get_task_plan."),
        OnDevice("POST", "/autostart/{entry}/toggle", "toggle_autostart", TagSystem, "Eintrag im Autostart ein- oder ausschalten", "Autostart").Needs(P.AutostartManage).With("op", "toggle").Hide("plan"),
        OnDevice("POST", "/autostart/{entry}/run", "run_task", TagSystem, "Geplante Aufgabe jetzt ausführen", "Autostart").Needs(P.AutostartManage).With("op", "run").Hide("plan", "on"),
        OnDevice("DELETE", "/autostart/{entry}", "delete_autostart", TagSystem, "Eintrag aus dem Autostart löschen", "Autostart").Needs(P.AutostartEdit).With("op", "delete").Hide("plan", "on").Risky(),

        // ---- Firewall am Gerät ----
        OnDevice("GET", "/firewall", "device_firewall", TagSystem, "Firewall des Geräts mit Profilen und Regeln", "Firewall").Needs(P.FirewallView),
        OnDevice("PUT", "/firewall/profiles/{profile}", "set_firewall_profile", TagSystem, "Firewall-Profil ein- oder ausschalten", "Firewall").Needs(P.FirewallManage).With("op", "profile").Field<string>("profile", true).Field<string>("on", true).OneOf("on", "0", "1").Risky()
            .About("profile", "domain, private, public oder all.").About("on", "1 = ein, 0 = aus."),
        FirewallRule("POST", "", "create_firewall_rule", "Firewall-Regel anlegen", "add"),
        FirewallRule("PUT", "/{rule}", "update_firewall_rule", "Firewall-Regel ändern", "edit").Field<string>("rule", true),
        OnDevice("PUT", "/firewall/rules/{rule}/enabled", "toggle_firewall_rule", TagSystem, "Firewall-Regel ein- oder ausschalten", "Firewall").Needs(P.FirewallManage).With("op", "rule").Field<string>("rule", true).Field<string>("on", true).OneOf("on", "0", "1").About("on", "1 = ein, 0 = aus."),
        OnDevice("DELETE", "/firewall/rules/{rule}", "delete_firewall_rule", TagSystem, "Firewall-Regel löschen", "Firewall").Needs(P.FirewallManage).With("op", "delete").Field<string>("rule", true).Risky(),

        // ---- System: Freigaben, Drucker, Treiber und mehr ----
        OnDevice("GET", "/system/{kind}", "device_system", TagSystem, "Ein Bereich aus „System“: Netzwerk, Freigaben, Drucker, Treiber, Zertifikate, Energie und mehr", "System").Needs(P.ServicesView).Optional("refresh")
            .OneOf("kind", [.. Bastion.Shared.Contracts.AgentActions.SystemKinds]).About("refresh", "true fragt das Gerät, sonst kommt der gespeicherte Stand."),
        OnDevice("POST", "/system/{area}/{op}", "device_system_action", TagSystem, "Etwas in einem Bereich von „System“ ändern", "SystemAct").Risky().Require("data").Json("data").About("data", "Angaben zum Auftrag als Objekt. Aufgebaut wie ein Eintrag aus device_system, die Seite des Geräts sendet dasselbe.")
            .OneOf("area", [.. Bastion.Server.Queue.SystemOps.All.Select(o => o.Area).Distinct()]).Hint("Möglich sind: " + string.Join(", ", Bastion.Server.Queue.SystemOps.All.GroupBy(o => o.Area).Select(g => $"{g.Key} ({string.Join(", ", g.Select(o => o.Op))})")) + "."),
        OnDevice("GET", "/system/backup-run", "backup_run", TagSystem, "Einzelheiten eines Laufs der Datensicherung", "BackupRun").Needs(P.ServicesView),
        PageVia("POST", "GET", "/devices/{id}/folders", "device_folders", TagSystem, "Unterordner eines Ordners am Gerät, für die Auswahl eines Pfads", Device, "Folders").Needs(P.SharesManage),
        Page("GET", "/devices/{id}/events/logs", "list_event_logs", TagSystem, "Ereignisprotokolle eines Geräts", "/Devices/Events", "Logs").Needs(P.EventsView),
        Page("GET", "/devices/{id}/events", "query_events", TagSystem, "Ereignisse aus einem Protokoll, live vom Gerät", "/Devices/Events", "Query").Needs(P.EventsView).Require("log").About("log", "Name des Protokolls aus list_event_logs.").About("levels", "Stufen, durch Komma getrennt.").About("before", "Nur Ereignisse vor dieser Nummer, zum Weiterblättern."),

        // ---- Registrierung ----
        Page("GET", "/devices/{id}/registry", "list_registry", TagSystem, "Schlüssel und Werte der Windows-Registrierung", "/Devices/Registry", "List").Needs(P.RegistryView),
        Page("PUT", "/devices/{id}/registry/values", "set_registry_value", TagSystem, "Wert in der Registrierung anlegen oder ändern", "/Devices/Registry", "Set").Needs(P.RegistryEdit).Require("path", "type").Optional("fresh").Risky().About("fresh", "Nur anlegen, ein vorhandener Wert bleibt."),
        Page("DELETE", "/devices/{id}/registry", "delete_registry", TagSystem, "Schlüssel oder Wert aus der Registrierung löschen", "/Devices/Registry", "Delete").Needs(P.RegistryEdit).Require("path").Risky().About("key", "true löscht den ganzen Schlüssel, false nur den Wert."),
        Page("POST", "/devices/{id}/registry/keys", "create_registry_key", TagSystem, "Schlüssel in der Registrierung anlegen", "/Devices/Registry", "CreateKey").Needs(P.RegistryEdit).Require("path", "name"),
        Page("POST", "/devices/{id}/registry/rename", "rename_registry", TagSystem, "Schlüssel oder Wert in der Registrierung umbenennen", "/Devices/Registry", "Rename").Needs(P.RegistryEdit).Require("path", "to").Risky().About("key", "true benennt den Schlüssel um, false den Wert."),
        Page("GET", "/devices/{id}/registry/permissions", "registry_permissions", TagSystem, "Berechtigungen eines Schlüssels", "/Devices/Registry", "Permissions").Needs(P.RegistryView),
        Page("POST", "/devices/{id}/registry/search", "search_registry", TagSystem, "Suche in der Registrierung starten", "/Devices/Registry", "Search").Needs(P.RegistryView).Json("query").About("query", "Suche als Objekt, aufgebaut wie im Fenster „Suchen“."),
        Page("GET", "/devices/{id}/registry/jobs/{job}", "registry_job", TagSystem, "Stand einer Suche oder eines Exports", "/Devices/Registry", "Job").Needs(P.RegistryView).Optional("from"),
        Page("DELETE", "/devices/{id}/registry/jobs/{job}", "stop_registry_job", TagSystem, "Suche in der Registrierung abbrechen", "/Devices/Registry", "Stop").Needs(P.RegistryView),
        Page("POST", "/devices/{id}/registry/export", "export_registry", TagSystem, "Schlüssel als .reg-Datei exportieren", "/Devices/Registry", "Export").Needs(P.RegistryView),

        // ---- Benutzer und BitLocker ----
        OnDevice("GET", "/users", "list_local_users", TagSystem, "Lokale Benutzer eines Geräts", "Users").Needs(P.LocalUsersView),
        OnDevice("GET", "/user-groups", "list_local_user_groups", TagSystem, "Gruppen, in die sich ein neuer Benutzer aufnehmen lässt", "UserGroups").Needs(P.LocalUsersManage),
        LocalUser("POST", "/users", "create_local_user", "Lokalen Benutzer anlegen", "create", P.LocalUsersManage, "fullname", "password", "admin", "mustchange", "neverexpires", "picked", "groups").Require("name", "password")
            .About("picked", "true: „groups“ gilt. false: nur „admin“ zählt.").About("groups", "Gruppen aus list_local_user_groups."),
        LocalUser("PUT", "/users/{name}/password", "set_local_password", "Kennwort eines lokalen Benutzers setzen", "password", P.LocalUsersPassword, "password", "mustchange", "neverexpires").Require("password"),
        LocalUser("POST", "/users/{name}/unlock", "unlock_local_user", "Gesperrten lokalen Benutzer entsperren", "unlock", P.LocalUsersPassword),
        LocalUser("PUT", "/users/{name}/admin", "set_local_admin", "Lokalen Benutzer zum Administrator machen oder das zurücknehmen", "admin", P.LocalUsersManage, "admin").Require("admin").Risky(),
        LocalUser("POST", "/users/{name}/enable", "enable_local_user", "Lokalen Benutzer aktivieren", "enable", P.LocalUsersManage),
        LocalUser("POST", "/users/{name}/disable", "disable_local_user", "Lokalen Benutzer deaktivieren", "disable", P.LocalUsersManage).Risky(),
        LocalUser("DELETE", "/users/{name}", "delete_local_user", "Lokalen Benutzer löschen", "delete", P.LocalUsersManage).Risky(),
        OnDevice("GET", "/bitlocker", "bitlocker_drives", TagSystem, "BitLocker: Laufwerke und Voraussetzungen", "BitLocker").Needs(P.DevicesInventory),
        OnDevice("GET", "/bitlocker/status", "bitlocker_status", TagSystem, "BitLocker: Fortschritt einer Verschlüsselung", "BitLockerStatus").Needs(P.BitLockerManage),
        OnDevice("POST", "/bitlocker/{op}", "bitlocker_action", TagSystem, "Laufwerk mit BitLocker verschlüsseln, anhalten, fortsetzen oder entschlüsseln", "BitLockerAction").Needs(P.BitLockerManage).OneOf("op", "encrypt", "suspend", "resume", "decrypt").Require("drive").Optional("full", "test", "restarts", "clear").Risky()
            .About("drive", "Laufwerksbuchstabe, zum Beispiel C:.").About("full", "Ganzes Laufwerk statt nur belegter Bereiche verschlüsseln.").About("test", "Vorher mit einem Neustart prüfen, ob der Schutz funktioniert.").About("restarts", "Beim Anhalten: nach so vielen Neustarts geht es weiter."),
        OnDevice("DELETE", "/bitlocker/keys/{key}", "forget_bitlocker_key", TagSystem, "Früheren BitLocker-Schlüssel löschen, den kein Laufwerk mehr hat", "BitLockerForget").Needs(P.BitLockerManage).Risky(),

        Page("GET", "/devices/{id}/network-scan", "get_network_scan", TagSystem, "Geräte im Netz des Geräts: laufender Scan oder das letzte Ergebnis", "/Devices/Network", "State").Needs(P.VpnNetwork),
        Page("POST", "/devices/{id}/network-scan", "start_network_scan", TagSystem, "Netz des Geräts durchsuchen", "/Devices/Network", "Start").Needs(P.VpnNetwork).Optional("local", "ranges", "extra")
            .About("ranges", "Eigene IP-Bereiche, leer = das Netz des Geräts.").About("local", "Das Netz des Geräts zusätzlich durchsuchen.").About("extra", "Ports zusätzlich zu denen aus den Einstellungen."),

        // ---- Programme und Updates ----
        OnDevice("GET", "/software", "device_software", TagPrograms, "Installierte Programme", "Software").Needs(P.SoftwareView),
        OnDevice("DELETE", "/software", "uninstall_program", TagPrograms, "Programm deinstallieren", "Uninstall").Needs(P.SoftwareUninstall).Require("app").Risky().About("app", "Kennung des Programms aus device_software.").About("with", "Weg der Deinstallation, wenn es mehrere gibt."),
        OnDevice("GET", "/apps", "device_apps", TagPrograms, "Programme der Paketquellen (Winget, Homebrew, APT und weitere) mit Updates", "Apps").Needs(P.SoftwareView),
        OnDevice("GET", "/apps/search", "search_apps", TagPrograms, "Nach Programmen in einer Paketquelle suchen", "AppSearch").Needs(P.SoftwareInstall).Require("manager", "q").About("manager", "Paketquelle, zum Beispiel winget, brew, apt, flatpak oder snap."),
        OnDevice("GET", "/apps/versions", "app_versions", TagPrograms, "Versionen eines Programms in der Paketquelle", "AppVersions").Needs(P.SoftwareInstall).Require("manager", "package"),
        App("POST", "/apps", "install_app", "Programm aus einer Paketquelle installieren", "appinstall", P.SoftwareInstall, "name", "version", "runAs", "extra", "from", "classic").Require("package").About("extra", "Weitere Parameter für das Setup. Dafür ist zusätzlich das Recht „remote.shell“ nötig.").About("from", "Nur Flatpak: Quelle, aus der es kommt.").About("classic", "Nur Snap: ohne Abschottung installieren."),
        App("POST", "/apps/upgrade", "upgrade_app", "Programm aus einer Paketquelle aktualisieren", "appupgrade", P.SoftwareInstall, "name", "version", "runAs").Require("package"),
        App("DELETE", "/apps", "uninstall_app", "Programm aus einer Paketquelle deinstallieren", "appuninstall", P.SoftwareUninstall, "name", "runAs").Require("package").Risky(),
        App("POST", "/apps/scan", "scan_apps", "Paketquellen am Gerät neu abfragen", "appscan", P.SoftwareView),
        App("POST", "/apps/sources", "install_package_source", "Paketquelle am Gerät einrichten", "sourceinstall", P.SoftwareInstall).Require("package").About("package", "Kennung der Paketquelle."),
        App("POST", "/apps/install-winget", "install_winget", "Winget am Gerät einrichten", "wingetinstall", P.SoftwareInstall),
        App("POST", "/apps/install-homebrew", "install_homebrew", "Homebrew am Gerät einrichten", "brewinstall", P.SoftwareInstall),
        App("POST", "/apps/install-flathub", "install_flathub", "Flathub am Gerät einrichten", "flathubinstall", P.SoftwareInstall),
        OnDevice("GET", "/installs", "device_installs", TagPrograms, "Laufende und wartende Installationen", "Installs").Needs(P.SoftwareView).Optional("output").About("output", "Auch die Ausgabe der Installer mitliefern."),
        OnDevice("DELETE", "/installs/{job}", "remove_install", TagPrograms, "Wartende Installation herausnehmen oder fertige aus der Liste entfernen", "InstallRemove").Needs(P.SoftwareInstall),
        OnDevice("GET", "/updates", "device_updates", TagPrograms, "Updates von Betriebssystem und Programmen", "Updates").Needs(P.UpdatesView),
        Updates("/scan", "scan_updates", "Nach Updates suchen", "scan", P.UpdatesView, []),
        Updates("/install", "install_updates", "Updates installieren", "install", P.UpdatesInstall, ["ids", "count", "quit"]).About("ids", "Kennungen der Updates aus device_updates."),
        Updates("/extra", "install_extra_updates", "Updates aus einer weiteren Quelle installieren", "extra", P.UpdatesInstall, ["ids", "extra", "name", "quit"]).About("extra", "Welche Quelle, wie in device_updates angegeben."),

        // ---- Hyper-V, Docker, Proxmox ----
        OnDevice("GET", "/roles", "server_roles", TagVirtual, "Installierte Serverrollen", "Roles").Needs(P.RolesView),
        OnDevice("GET", "/vms", "list_vms", TagVirtual, "Hyper-V: virtuelle Maschinen", "Vms").Needs(P.HyperVView),
        OnDevice("GET", "/vms/{vm}", "get_vm", TagVirtual, "Hyper-V: eine virtuelle Maschine mit Prüfpunkten", "Vm").Needs(P.HyperVView),
        OnDevice("POST", "/vms/{vm}/power", "power_vm", TagVirtual, "Hyper-V: virtuelle Maschine starten, beenden oder anhalten", "Vm").Needs(P.HyperVControl).Require("op").OneOf("op", "start", "stop", "shutdown", "pause", "resume", "save").Hide("name", "checkpoint", "checkpointName").Risky(),
        OnDevice("POST", "/vms/{vm}/checkpoints", "create_checkpoint", TagVirtual, "Hyper-V: Prüfpunkt erstellen", "Vm").Needs(P.HyperVCheckpoints).With("op", "checkpoint").Hide("checkpoint", "checkpointName"),
        OnDevice("POST", "/vms/{vm}/checkpoints/{checkpoint}/restore", "restore_checkpoint", TagVirtual, "Hyper-V: auf einen Prüfpunkt zurücksetzen", "Vm").Needs(P.HyperVCheckpoints).With("op", "restore").Hide("name").Risky(),
        OnDevice("DELETE", "/vms/{vm}/checkpoints/{checkpoint}", "delete_checkpoint", TagVirtual, "Hyper-V: Prüfpunkt löschen", "Vm").Needs(P.HyperVCheckpoints).With("op", "deletecheckpoint").Hide("name").Risky(),
        OnDevice("GET", "/containers", "list_containers", TagVirtual, "Docker: Container", "Containers").Needs(P.DockerView),
        OnDevice("GET", "/containers/{container}", "get_container", TagVirtual, "Docker: ein Container mit allen Einzelheiten", "Container").Needs(P.DockerView),
        OnDevice("GET", "/containers/{container}/logs", "container_logs", TagVirtual, "Docker: Ausgabe eines Containers", "ContainerLogs").Needs(P.DockerView).Optional("tail").About("tail", "So viele Zeilen vom Ende."),
        OnDevice("POST", "/containers/{container}/{op}", "container_action", TagVirtual, "Docker: Container starten, beenden, neu starten oder anhalten", "Container").Needs(P.DockerControl).OneOf("op", "start", "stop", "restart", "pause", "unpause").Risky(),
        OnDevice("GET", "/guests", "list_guests", TagVirtual, "Proxmox: virtuelle Maschinen und Container", "Guests").Needs(P.ProxmoxView),
        OnDevice("GET", "/guests/{guest}", "get_guest", TagVirtual, "Proxmox: ein Gast mit allen Einzelheiten", "Guest").Needs(P.ProxmoxView).Require("node"),
        OnDevice("GET", "/guests/{guest}/snapshots", "list_snapshots", TagVirtual, "Proxmox: Snapshots eines Gastes", "Snapshots").Needs(P.ProxmoxView).Require("node"),
        OnDevice("POST", "/guests/{guest}/power", "power_guest", TagVirtual, "Proxmox: Gast starten, beenden oder anhalten", "Guest").Needs(P.ProxmoxControl).Require("node", "op").OneOf("op", "start", "shutdown", "stop", "reboot", "suspend", "resume").Hide("name", "description").Risky(),
        OnDevice("POST", "/guests/{guest}/snapshots", "create_snapshot", TagVirtual, "Proxmox: Snapshot erstellen", "Guest").Needs(P.ProxmoxSnapshots).With("op", "snapshot").Require("node", "name"),
        OnDevice("POST", "/guests/{guest}/snapshots/{name}/rollback", "rollback_snapshot", TagVirtual, "Proxmox: auf einen Snapshot zurücksetzen", "Guest").Needs(P.ProxmoxSnapshots).With("op", "rollback").Require("node").Hide("description").Risky(),
        OnDevice("DELETE", "/guests/{guest}/snapshots/{name}", "delete_snapshot", TagVirtual, "Proxmox: Snapshot löschen", "Guest").Needs(P.ProxmoxSnapshots).With("op", "delsnapshot").Require("node").Hide("description").Risky(),
    ];

    private static Operation FirewallRule(string method, string path, string id, string summary, string op)
        => OnDevice(method, "/firewall/rules" + path, id, TagSystem, summary, "Firewall").Needs(P.FirewallManage).With("op", op).Field<string>("name", op == "add").Field<string>("dir", true).OneOf("dir", "in", "out").Field<string>("action", true).OneOf("action", "allow", "block")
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
