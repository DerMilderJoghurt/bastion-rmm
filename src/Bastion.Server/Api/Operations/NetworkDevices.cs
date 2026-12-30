using System.Text.Json.Nodes;
using Bastion.Server.Pages.Devices;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string NetDevice = "/NetDevices/Details", TagNetwork = "Netzwerkgeräte", TagOpnSense = "OPNsense", TagMikroTik = "MikroTik", TagChecks = "Checks";

    private static Operation OnNetwork(string method, string path, string id, string summary, string handler, string tag = TagNetwork) => Page(method, "/network-devices/{id}" + path, id, tag, summary, NetDevice, handler);

    /// <summary>Checks gibt es an Geräten, an Netzwerkgeräten und an einem Microsoft 365, mit denselben Knöpfen.</summary>
    /// <param name="packages">Checks können dort auch aus einem Paket kommen.</param>
    private static IEnumerable<Operation> ChecksOf(string place, string page, string prefix, string what, bool packages = true)
    {
        Operation At(string method, string path, string id, string summary, string handler) => Page(method, $"/{place}/{{id}}/checks{path}", prefix + id, TagChecks, summary, page, handler);
        return
        [
            At("GET", "", "list_checks", $"Checks eines {what}s mit Zustand und Messwert", "Checks").Needs(P.ChecksView),
            At("POST", "", "create_check", $"Check an einem {what} anlegen", "CheckSave").Needs(P.ChecksEditChange).Hide("id", "detach").Require("sensor", "name", "intervalSeconds").Hint(CheckHint),
            At("PUT", "/{check}", "update_check", $"Check an einem {what} ändern", "CheckSave").Needs(P.ChecksEditChange).Into<Guid>("check", "id").CurrentJson("Checks", EditOf).Hint("Was fehlt, bleibt. „settings“ und „limits“ ersetzen jeweils alle bisherigen, den Stand liefert „edit“ aus der Liste der Checks. " + CheckHint).About("detach", "true stellt einen Check aus einem Paket an diesem Gerät selbst ein."),
            At("POST", "/test", "test_check", $"Check an einem {what} ausprobieren, ohne ihn zu speichern", "CheckTest").Needs(P.ChecksEditChange).Hide("detach").Into<Guid>("check", "id").About("check", "Id eines vorhandenen Checks, dann zählen auch seine gespeicherten Kennwörter.").Hint(CheckHint),
            At("POST", "/run", "run_checks", $"Checks eines {what}s jetzt ausführen", "CheckRun").Needs(P.ChecksEditRun).Require("ids"),
            At("PUT", "/enabled", "toggle_checks", $"Checks eines {what}s ein- oder ausschalten", "CheckToggle").Needs(P.ChecksEditSwitch).Require("ids"),
            At("DELETE", "", "delete_checks", $"Checks eines {what}s in den Papierkorb legen", "CheckDelete").Needs(P.ChecksEditDelete).Require("ids").Risky(),
            At("GET", "/trash", "check_trash", $"Papierkorb der Checks eines {what}s", "CheckTrash").Needs(P.ChecksView),
            At("POST", "/restore", "restore_checks", "Gelöschte Checks zurückholen", "CheckRestore").Needs(P.ChecksEditDelete).Require("ids"),
            At("DELETE", "/trash", "purge_checks", "Gelöschte Checks endgültig entfernen", "CheckPurge").Needs(P.ChecksEditDelete).Require("ids").Risky(),
            At("GET", "/{check}/results", "check_results", "Messwerte und Zustände eines Checks im Verlauf", "CheckResults").Needs(P.ChecksView).Optional("hours").About("from", "Anfang des Zeitraums statt „hours“.").About("to", "Ende des Zeitraums.").About("at", "Ein einzelnes Ergebnis mit allen Einzelheiten."),
            .. packages ? new[]
            {
                At("POST", "/{check}/detach", "detach_check", $"Check aus einem Paket an diesem {what} selbst einstellen", "CheckDetach").Needs(P.ChecksEditChange),
                At("POST", "/{check}/attach", "attach_check", "Check wieder an sein Paket hängen", "CheckAttach").Needs(P.ChecksEditChange),
                At("GET", "/{check}/attach", "check_attach_preview", "Was sich ändert, wenn der Check wieder an sein Paket kommt", "CheckAttach").Needs(P.ChecksEditChange),
                At("GET", "/{check}/in-package", "get_package_check", "Check so, wie er im Paket steht", "CheckInPackage").Needs(P.ChecksEditPackages),
                At("PUT", "/{check}/in-package", "update_package_check", "Check im Paket ändern, das gilt für alle Geräte mit dem Paket", "CheckInPackage").Needs(P.ChecksEditPackages).Into<Guid>("check", "id").Hide("detach", "sensor").CurrentJson("CheckInPackage", (answer, _) => answer["edit"]).Hint(CheckHint).Risky(),
                At("POST", "/{check}/certificate", "confirm_check_certificate", "Neues Zertifikat einer Serverkarte bestätigen", "CheckCertificate").Needs(P.ChecksEditChange),
            } : [],
        ];
    }

    private static JsonNode? EditOf(JsonNode answer, JsonObject args)
        => (answer["checks"] as JsonArray)?.FirstOrDefault(c => c?["id"]?.ToString().Equals(args["check"]?.ToString(), StringComparison.OrdinalIgnoreCase) == true)?["edit"];

    private const string CheckHint = "Welche Sensoren es gibt und welche Einstellungen („settings“) und Grenzwerte („limits“) sie kennen, zeigt list_sensors.";

    private static IEnumerable<Operation> ForDeviceChecks() => [.. ChecksOf("devices", Device, "", "Gerät"), .. ChecksOf("network-devices", NetDevice, "network_", "Netzwerkgerät")];

    private static IEnumerable<Operation> ForNetworkDevices() =>
    [
        Query("/network-devices", "list_network_devices", TagNetwork, "Alle Netzwerkgeräte, auf Wunsch gefiltert", ApiQueries.NetworkDevicesAsync).Needs(P.DevicesViewNetdevices).About("online", "true = nur erreichbare, false = nur nicht erreichbare."),
        Query("/network-devices/{id}", "get_network_device", TagNetwork, "Ein Netzwerkgerät mit seinen gelesenen Werten", ApiQueries.NetworkDeviceAsync).Needs(P.DevicesViewNetdevices),
        Query("/network-devices/{id}/fields", "network_device_fields", TagNetwork, "Eigene Felder eines Netzwerkgeräts mit ihren Werten", ApiQueries.NetworkFieldsAsync).Needs(P.DevicesViewFields),
        Query("/network-devices/{id}/links", "list_network_device_links", TagNetwork, "Verknüpfungen eines Netzwerkgeräts", ApiQueries.NetworkLinksAsync).Needs(P.DevicesViewNetdevices),
        OnNetwork("POST", "/links", "create_network_device_link", "Verknüpfung an einem Netzwerkgerät anlegen", "Link").Needs(P.DevicesEditLinks).Hide("linkId").Require("title", "url"),
        OnNetwork("PUT", "/links/{linkId}", "update_network_device_link", "Verknüpfung an einem Netzwerkgerät ändern", "Link").Needs(P.DevicesEditLinks).Require("title", "url"),
        OnNetwork("DELETE", "/links/{linkId}", "delete_network_device_link", "Verknüpfung an einem Netzwerkgerät entfernen", "DeleteLink").Needs(P.DevicesEditLinks).Risky(),
        Secrets(Page("POST", "/network-devices", "create_network_device", TagNetwork, "Netzwerkgerät anlegen", "/NetDevices/Form", "Save").Needs(P.DevicesEditNetcreate).Hide("id").Require("name", "host", "customer", "monitor").Current<Pages.NetDevices.FormModel>(m => m.State)).Hint("„monitor“ ist die Id des Geräts mit Agent, das dieses Netzwerkgerät abfragt."),
        Secrets(Page("PUT", "/network-devices/{id}", "update_network_device", TagNetwork, "Netzwerkgerät ändern", "/NetDevices/Form", "Save").Needs(P.Any.DevicesEdit).Current<Pages.NetDevices.FormModel>(m => m.State)).Hint("Was fehlt, bleibt. Kennwörter bleiben ebenfalls, wenn man sie nicht mitschickt."),
        Secrets(Page("POST", "/network-devices/test", "test_network_device", TagNetwork, "Zugangsdaten eines Netzwerkgeräts ausprobieren, ohne es zu speichern", "/NetDevices/Form", "Test").Needs(P.Any.DevicesEdit)).About("id", "Id eines vorhandenen Netzwerkgeräts, dann zählen auch seine gespeicherten Kennwörter."),
        OnNetwork("DELETE", "", "remove_network_device", "Netzwerkgerät entfernen", "Remove").Needs(P.DevicesRemoveNetdevice).With("confirm", DetailsModel.ConfirmWord).Risky(),
        OnNetwork("POST", "/refresh", "refresh_network_device", "Netzwerkgerät jetzt neu lesen", "Refresh").Needs(P.DevicesViewNetrefresh),
        OnNetwork("GET", "/traffic", "network_device_traffic", "Datenverkehr eines Anschlusses im Verlauf", "Traffic").Needs(P.DevicesViewNettraffic).Optional("hours").About("index", "Nummer des Anschlusses."),
        OnNetwork("PUT", "/notes", "set_network_device_notes", "Notizen eines Netzwerkgeräts ersetzen", "Notes").Needs(P.DevicesEditNetdetails).Require("notes"),
        OnNetwork("POST", "/tags", "add_network_device_tag", "Tag an einem Netzwerkgerät hinzufügen", "AddTag").Needs(P.DevicesEditTags).Require("tag"),
        OnNetwork("DELETE", "/tags/{tag}", "remove_network_device_tag", "Tag von einem Netzwerkgerät entfernen", "RemoveTag").Needs(P.DevicesEditTags),
        OnNetwork("PUT", "/maintenance", "set_network_device_maintenance", "Wartungsmodus eines Netzwerkgeräts setzen oder beenden", "Maintenance").Needs(P.DevicesMaintenanceSwitch).About("hours", MaintenanceHours),
        OnNetwork("PUT", "/offline-monitoring", "set_network_offline_monitoring", "Meldung bei einem Ausfall ein- oder ausschalten", "OfflineMonitoring").Needs(P.DevicesEditNetoffline),
        OnNetwork("PUT", "/depends-on", "set_network_device_dependency", "Gerät, von dem dieses Netzwerkgerät abhängt, ohne Angabe keins", "DependsOn").Needs(P.DevicesEditNetoffline).About("parent", "Id des Geräts oder Netzwerkgeräts, über das dieses erreichbar ist."),
        OnNetwork("POST", "/ssh-key", "confirm_ssh_key", "Neuen SSH-Schlüssel des Geräts bestätigen", "SshKey").Needs(P.DevicesEditNettrust).Require("key"),
        OnNetwork("POST", "/certificate", "confirm_certificate", "Neues Zertifikat der REST-Schnittstelle bestätigen", "Certificate").Needs(P.DevicesEditNettrust).Require("certificate"),
        OnNetwork("GET", "/snmp", "snmp_values", "SNMP-Werte vom letzten Lesen", "Snmp").Needs(P.DevicesViewSnmp).Optional("stored"),
        OnNetwork("GET", "/snmp/tree", "snmp_tree", "SNMP-Werte als Baum, ab einer OID", "SnmpTree").Needs(P.DevicesViewSnmp).Optional("skip"),
        OnNetwork("GET", "/snmp/list", "snmp_list", "SNMP-Werte als Liste", "SnmpList").Needs(P.DevicesViewSnmp),
        OnNetwork("GET", "/snmp/raw", "snmp_raw", "SNMP-Werte als Textdatei", "SnmpRaw").Needs(P.DevicesViewSnmp).File(),
        OnNetwork("GET", "/mibs", "network_device_mibs", "Passende MIB-Dateien für dieses Gerät", "Mibs").Needs(P.DevicesViewSnmp),
        OnNetwork("POST", "/snmp/walk", "start_snmp_walk", "Alle SNMP-Werte des Geräts lesen", "SnmpStart").Needs(P.DevicesInventorySnmp).About("max", "Höchstens so viele Werte.").About("vendor", "Auch die Werte des Herstellers lesen."),
        OnNetwork("DELETE", "/snmp/walk", "stop_snmp_walk", "Lesen der SNMP-Werte abbrechen", "SnmpStop").Needs(P.DevicesInventorySnmp),
        OnNetwork("POST", "/router", "control_router", "Router über TR-064 steuern: WLAN, Portfreigaben, Neustart und mehr", "Control").Needs(P.Any.RoutersControl).Require("action").OneOf("action", "reboot", "reconnect", "wlan", "wake", "block", "update.search", "update.install", "backup", "forward.add", "forward.remove", "plug").Risky()
            .Hint("Bleibt danach die Verbindung weg, nimmt Bastion manche Änderungen zurück, bis confirm_router_change sie bestätigt."),
        OnNetwork("POST", "/router/confirm", "confirm_router_change", "Änderung am Router bestätigen oder zurücknehmen", "Confirm").Needs(P.Any.RoutersControl).Optional("cancel").About("pending", "Kennung aus der Antwort von control_router.").About("cancel", "true nimmt die Änderung zurück."),

        // ---- OPNsense ----
        Firewall("GET", "", "opnsense_state", "OPNsense: gelesene Werte einer Firewall", "State", P.DevicesViewOpnsense),
        Firewall("POST", "/read", "opnsense_read", "OPNsense: einen Bereich neu lesen", "Read", P.DevicesViewOpnsense),
        Firewall("POST", "/edit", "opnsense_edit", "OPNsense: Eintrag anlegen, ändern, ein- oder ausschalten oder löschen", "Edit", P.Any.OpnSenseManage).Risky().Hint("Mit confirm=true nimmt die Firewall die Änderung von selbst zurück, bis opnsense_decide sie behält."),
        Firewall("POST", "/form", "opnsense_form", "OPNsense: Einstellungen über ein Formular ändern", "Form", P.Any.OpnSenseManage).Risky(),
        Firewall("POST", "/decide", "opnsense_decide", "OPNsense: letzte Änderung behalten oder zurücknehmen", "Decide", P.Any.OpnSenseManage).About("keep", "true behält die Änderung, false nimmt sie zurück."),
        Firewall("POST", "/dismiss", "opnsense_dismiss", "OPNsense: Hinweis zur letzten Änderung ausblenden", "Dismiss", P.Any.OpnSenseManage),
        Firewall("POST", "/template", "opnsense_save_template", "OPNsense: Einträge als Vorlage speichern", "Template", P.OpnSenseManageTemplates),
        Firewall("GET", "/templates", "opnsense_device_templates", "OPNsense: Vorlagen, die sich auf diese Firewall übertragen lassen", "Templates", P.OpnSenseManageTemplates),
        Firewall("GET", "/vouchers", "opnsense_vouchers", "OPNsense: Gutscheine des Gäste-WLANs", "Vouchers", P.DevicesViewOpnsense),
        Firewall("POST", "/vouchers", "opnsense_create_vouchers", "OPNsense: Gutscheine für das Gäste-WLAN erstellen", "Vouchers", P.OpnSenseManageGuests),
        Firewall("DELETE", "/vouchers", "opnsense_delete_vouchers", "OPNsense: Gutscheine löschen", "VoucherDrop", P.OpnSenseManageGuests).Optional("expired").Risky().About("expired", "true löscht nur abgelaufene."),
        Firewall("DELETE", "/sessions/{session}", "opnsense_disconnect", "OPNsense: Gast oder VPN-Benutzer trennen", "Disconnect", P.OpnSenseManageGuests).Risky(),
        Firewall("GET", "/flows", "opnsense_flows", "OPNsense: Verbindungen nach Ziel und Gerät", "Flow", P.DevicesViewOpnsense).Optional("hours"),
        Firewall("PUT", "/flows", "opnsense_set_flows", "OPNsense: Auswertung der Verbindungen ein- oder ausschalten", "Flow", P.OpnSenseManageNetwork),
        Firewall("POST", "/backups/{backup}/compare", "opnsense_compare_backup", "OPNsense: Sicherung mit einer anderen oder dem heutigen Stand vergleichen", "Compare", P.ConfigBackupDownload),
        Firewall("POST", "/backups/{backup}/restore", "opnsense_restore_backup", "OPNsense: Sicherung einspielen", "Restore", P.ConfigBackupRestore).Risky(),
        OnDevice("GET", "/config-backups", "list_config_backups", TagOpnSense, "Sicherungen der Konfiguration", "ConfigBackups").Needs(P.ConfigBackupView),
        OnDevice("POST", "/config-backups", "create_config_backup", TagOpnSense, "Konfiguration jetzt sichern", "ConfigBackup").Needs(P.ConfigBackupCreate),
        OnDevice("PUT", "/config-backups/automatic", "set_config_backup_automatic", TagOpnSense, "Automatische Sicherung der Konfiguration ein- oder ausschalten", "ConfigBackupAutomatic").Needs(P.ConfigBackupAutomatic),
        OnDevice("DELETE", "/config-backups/{backup}", "delete_config_backup", TagOpnSense, "Sicherung der Konfiguration löschen", "ConfigBackupDelete").Needs(P.ConfigBackupDelete).Risky(),
        Page("GET", "/opnsense", "list_opnsense", TagOpnSense, "OPNsense: alle Firewalls, Vorlagen und Läufe", "/OpnSense/Index", "Data").Needs(P.DevicesViewOpnsense),
        Page("PUT", "/opnsense/templates", "save_opnsense_template", TagOpnSense, "OPNsense: Vorlage anlegen oder ändern", "/OpnSense/Index", "Template").Needs(P.OpnSenseManageTemplates).Hint("Ohne „id“ entsteht eine neue Vorlage. Auch mitgelieferte lassen sich ändern."),
        Page("DELETE", "/opnsense/templates/{id}", "delete_opnsense_template", TagOpnSense, "OPNsense: Vorlage löschen", "/OpnSense/Index", "TemplateDelete").Needs(P.OpnSenseManageTemplates).Risky().Hint(TemplateGone),
        Page("POST", "/opnsense/templates/{id}/reset", "reset_opnsense_template", TagOpnSense, "OPNsense: mitgelieferte Vorlage zurücksetzen oder wiederherstellen", "/OpnSense/Index", "TemplateReset").Needs(P.OpnSenseManageTemplates).Risky(),
        Page("POST", "/opnsense/runs", "start_opnsense_run", TagOpnSense, "OPNsense: Vorlage oder Updates auf mehrere Firewalls ausrollen", "/OpnSense/Index", "Run").Needs(P.OpnSenseManageApply).Risky(),
        Page("PUT", "/opnsense/runs/{id}", "control_opnsense_run", TagOpnSense, "OPNsense: Lauf anhalten, fortsetzen oder abbrechen", "/OpnSense/Index", "Switch").Needs(P.OpnSenseManageApply).Require("state").OneOf("state", "running", "paused", "stopped"),
        Page("DELETE", "/opnsense/runs/{id}", "delete_opnsense_run", TagOpnSense, "OPNsense: Lauf aus der Liste entfernen", "/OpnSense/Index", "RunDelete").Needs(P.OpnSenseManageApply).Risky(),

        // ---- MikroTik ----
        Router("GET", "", "mikrotik_state", "MikroTik: gelesene Werte eines Routers", "State", P.DevicesViewMikrotik),
        Router("POST", "/read", "mikrotik_read", "MikroTik: einen Bereich neu lesen", "Read", P.DevicesViewMikrotik),
        Router("POST", "/edit", "mikrotik_edit", "MikroTik: Eintrag anlegen, ändern oder löschen", "Edit", P.MikroTikManageNetwork).Risky(),
        Router("POST", "/form", "mikrotik_form", "MikroTik: Einstellungen über ein Formular ändern", "Form", P.Any.MikroTikManage).Risky(),
        Router("POST", "/act", "mikrotik_act", "MikroTik: Aktion ausführen, etwa Neustart oder Update", "Act", P.Any.MikroTikManage).Risky(),
        Router("POST", "/script", "mikrotik_script", "MikroTik: eigene Befehle ausführen", "Script", P.MikroTikCommandRun).Risky().Hint("Mit guard=true macht der Router alles rückgängig, wenn er danach nicht mehr erreichbar ist."),
        Router("POST", "/vouchers", "mikrotik_create_vouchers", "MikroTik: Gutscheine für den Hotspot erstellen", "Vouchers", P.MikroTikManageWifi),
        Router("POST", "/dismiss", "mikrotik_dismiss", "MikroTik: Hinweis zur letzten Änderung ausblenden", "Dismiss", P.Any.MikroTikManage),
        Router("GET", "/backups", "mikrotik_backups", "MikroTik: Sicherungen eines Routers", "Backups", P.ConfigBackupView),
        Router("POST", "/backups", "mikrotik_create_backup", "MikroTik: Router jetzt sichern", "Backup", P.ConfigBackupCreate),
        Router("PUT", "/backups/automatic", "mikrotik_set_backup_automatic", "MikroTik: automatische Sicherung ein- oder ausschalten", "BackupAuto", P.ConfigBackupAutomatic),
        Router("POST", "/backups/{backup}/compare", "mikrotik_compare_backup", "MikroTik: Sicherung mit einer anderen oder dem heutigen Stand vergleichen", "Compare", P.ConfigBackupDownload),
        Router("POST", "/backups/{backup}/restore", "mikrotik_restore_backup", "MikroTik: Sicherung einspielen", "Restore", P.ConfigBackupRestore).Risky(),
        Router("DELETE", "/backups/{backup}", "mikrotik_delete_backup", "MikroTik: Sicherung löschen", "BackupDelete", P.ConfigBackupDelete).Risky(),
        Router("GET", "/flows", "mikrotik_flows", "MikroTik: Verbindungen nach Ziel und Gerät", "Flow", P.DevicesViewMikrotik).Optional("hours"),
        Router("PUT", "/flows", "mikrotik_set_flows", "MikroTik: Auswertung der Verbindungen ein- oder ausschalten", "Flow", P.MikroTikManageNetwork),
        Page("GET", "/mikrotik", "list_mikrotik", TagMikroTik, "MikroTik: alle Router, Vorlagen und Läufe", "/MikroTik/Index", "Data").Needs(P.DevicesViewMikrotik),
        Page("PUT", "/mikrotik/templates", "save_mikrotik_template", TagMikroTik, "MikroTik: Vorlage mit Befehlen anlegen oder ändern", "/MikroTik/Index", "Template").Needs(P.MikroTikCommandTemplates).Hint("Ohne „id“ entsteht eine neue Vorlage. Auch mitgelieferte lassen sich ändern."),
        Page("DELETE", "/mikrotik/templates/{id}", "delete_mikrotik_template", TagMikroTik, "MikroTik: Vorlage löschen", "/MikroTik/Index", "TemplateDelete").Needs(P.MikroTikCommandTemplates).Risky().Hint(TemplateGone),
        Page("POST", "/mikrotik/templates/{id}/reset", "reset_mikrotik_template", TagMikroTik, "MikroTik: mitgelieferte Vorlage zurücksetzen oder wiederherstellen", "/MikroTik/Index", "TemplateReset").Needs(P.MikroTikCommandTemplates).Risky(),
        Page("POST", "/mikrotik/runs", "start_mikrotik_run", TagMikroTik, "MikroTik: Vorlage oder Updates auf mehrere Router ausrollen", "/MikroTik/Index", "Run").Needs(P.MikroTikManageUpdate).Risky(),
        Page("PUT", "/mikrotik/runs/{id}", "control_mikrotik_run", TagMikroTik, "MikroTik: Lauf anhalten, fortsetzen oder abbrechen", "/MikroTik/Index", "Switch").Needs(P.MikroTikManageUpdate).Require("state").OneOf("state", "running", "paused", "stopped"),
        Page("DELETE", "/mikrotik/runs/{id}", "delete_mikrotik_run", TagMikroTik, "MikroTik: Lauf aus der Liste entfernen", "/MikroTik/Index", "RunDelete").Needs(P.MikroTikManageUpdate).Risky(),
        Page("POST", "/mikrotik/{id}/backup", "backup_mikrotik", TagMikroTik, "MikroTik: Router aus der Übersicht sichern", "/MikroTik/Index", "Backup").Needs(P.ConfigBackupCreate),
        Page("POST", "/mikrotik/adopt", "adopt_mikrotik", TagMikroTik, "MikroTik: Router übernehmen, Benutzer für Bastion anlegen und absichern", "/MikroTik/Index", "Adopt").Needs(P.MikroTikCommandAdopt).Risky(),
    ];

    private const string TemplateGone = "Eigene Vorlagen sind danach weg. Mitgelieferte lassen sich wiederherstellen, in der Liste steht bei ihnen „gone“.";
    private static Operation Firewall(string method, string path, string id, string summary, string handler, string permission) => Page(method, "/devices/{id}/opnsense" + path, id, TagOpnSense, summary, "/Devices/OpnSense", handler).Needs(permission);
    private static Operation Router(string method, string path, string id, string summary, string handler, string permission) => Page(method, "/network-devices/{id}/mikrotik" + path, id, TagMikroTik, summary, "/NetDevices/MikroTik", handler).Needs(permission);

    private static Operation Secrets(Operation op) => op.About("kind", "Art des Geräts, zum Beispiel router, switch, ap, printer oder other.").About("monitor", "Id des Geräts mit Agent, das dieses Netzwerkgerät überwacht.").About("host", "IP-Adresse oder Name im Netzwerk.")
        .About("webScheme", "http, https oder auto.").About("sshLogin", "Anmeldung über SSH: password oder key.").About("community", "SNMP-Community.").About("vmwareUser", "Benutzer für ESXi oder vCenter.").About("vmwareCertificate", "Fingerabdruck des Zertifikats, dem Bastion bei ESXi oder vCenter vertraut. Leer = das nächste merken.").About("refreshMinutes", "Abstand in Minuten, in dem Bastion das Gerät liest.");
}
