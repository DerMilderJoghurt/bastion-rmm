using System.Text.Json.Nodes;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Remote;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagSettings = "Einstellungen", TagAccess = "Zugriff und Anmeldung", TagBranding = "Aussehen und Sprache", TagMibs = "MIB-Dateien", TagRustDesk = "RustDesk";
    private static readonly string[] PlaceKinds = ["customer", "site", "device"];
    private const string OwnText = "true = eigene Einstellung, false = wieder wie die Ebene darüber.";

    /// <summary>Eine Einstellung ändern: Was der Aufruf nicht nennt, bleibt wie auf der Seite.</summary>
    private static Operation Set(string path, string id, string tag, string summary, string page, string handler = "") => Page("PUT", "/settings/" + path, id, tag, summary, "/Settings/" + page, handler).Needs(P.SettingsManage).Merge();
    private static Operation Do(string path, string id, string tag, string summary, string page, string handler) => Page("POST", "/settings/" + path, id, tag, summary, "/Settings/" + page, handler).Needs(P.SettingsManage);
    private static Operation Read(string path, string id, string tag, string summary, string page) => Forms("/settings/" + path, id, tag, summary, "/Settings/" + page).Needs(P.SettingsManage).Hint("Jeder Block heißt wie das Ende des Wegs, über den man ihn ändert, „general“ steht für den Weg selbst.");
    /// <summary>Eigene Einstellungen eines Kunden, Standorts oder Geräts.</summary>
    private static Operation Scoped(string path, string id, string summary, string page) => Page("PUT", $"/settings/{path}/{{scope}}/{{id}}", id, TagSettings, summary, "/Settings/" + page, "Scope").Needs(P.SettingsManage).Hide("back").OneOf("scope", PlaceKinds).About("own", OwnText).About("id", "Id des Kunden, Standorts oder Geräts.");

    private static IEnumerable<Operation> ForSettings() =>
    [
        Read("monitoring", "get_monitoring_settings", TagSettings, "Einstellungen zur Überwachung", "Monitoring"),
        Set("monitoring/offline", "set_offline_limits", TagSettings, "Ab wann ein Gerät als offline gilt", "Monitoring").About("warn", "Minuten bis zur Warnung.").About("fault", "Minuten bis zur Störung."),
        Set("monitoring/dependencies", "set_dependencies", TagSettings, "Abhängigkeiten zwischen Geräten ein- oder ausschalten", "Monitoring", "Dependencies"),
        Set("monitoring/public-ip", "set_public_ip", TagSettings, "Abfrage der öffentlichen IP ein- oder ausschalten", "Inventory", "PublicIp"),
        Set("monitoring/availability", "set_availability_window", TagSettings, "Zeitraum der Verfügbarkeit ändern", "Monitoring", "AvailabilityWindow").Merge("availability"),
        Set("monitoring/inventory", "set_inventory_plan", TagSettings, "Zeitplan der Inventarisierung ändern", "Inventory", "Inventory"),
        Set("monitoring/reboot", "set_reboot_reasons", TagSettings, "Gründe, aus denen Bastion einen Neustart empfiehlt", "Monitoring", "Reboot"),
        Set("monitoring/check-start", "set_check_start_delay", TagSettings, "Wie lange Checks nach dem Start oder Neustart eines Geräts warten", "Sensors", "StartDelay").About("minutes", "Minuten ab dem Start des Geräts, 0 = sofort. Von Hand ausgeführte Checks warten nicht."),
        Set("monitoring/services", "set_service_exceptions", TagSettings, "Dienste, deren Stillstand nicht als Fehler zählt", "Monitoring", "Services").Merge("services").About("entries", "Je Zeile ein Dienst, * als Platzhalter."),
        Do("monitoring/services/test", "test_service_exceptions", TagSettings, "Dienste, auf die eine Liste von Ausnahmen zutrifft", "Monitoring", "ServiceHits").About("entries", "Je Zeile ein Dienst, * als Platzhalter."),
        Page("GET", "/settings/monitoring/services/devices", "service_devices", TagSettings, "Geräte mit einem bestimmten Dienst", "/Settings/Monitoring", "ServiceDevices").Needs(P.SettingsManage).Require("name"),

        Read("general", "get_general_settings", TagSettings, "Zeitzone, vorgemerkte Aufträge und neu installierte Geräte", "Language"),
        Set("general", "set_server_time_zone", TagSettings, "Zeitzone des Servers ändern", "Language", "Zone"),
        Set("general/return", "set_device_return", TagSettings, "Neu installierte Geräte wiedererkennen: ein- oder ausschalten", "Inventory", "Return"),
        Set("general/queue", "set_queue_settings", TagSettings, "Wie lange Aufträge auf ein ausgeschaltetes Gerät warten", "Inventory", "Queue"),
        Read("map", "get_map_settings", TagSettings, "Einstellungen der Weltkarte", "Map"),
        Set("map", "set_map_settings", TagSettings, "Einstellungen der Weltkarte ändern", "Map"),
        Do("map/refresh", "refresh_map_data", TagSettings, "Daten für Orte und Adressen neu laden", "Map", "Refresh"),
        Read("data", "get_data_settings", TagSettings, "Aufbewahrung, Protokolle und Schwachstellen-Datenbank", "DataSettings"),
        Page("GET", "/settings/data/preview", "preview_retention", TagSettings, "Wie viele Einträge eine kürzere Aufbewahrung löschen würde", "/Settings/DataSettings", "Preview").Needs(P.SettingsManage).Require("days").Hint("„days“ nennt je Bereich die neue Zahl der Tage, zum Beispiel ?days[audit]=90."),
        Set("data/retention", "set_retention", TagSettings, "Aufbewahrung je Bereich in Tagen", "DataSettings", "Retention").Risky(),
        Set("data/agent-logs", "set_agent_logs", TagSettings, "Protokolle der Agents auf dem Server", "DataSettings", "AgentLogs"),
        Set("data/server-logs", "set_server_logs", TagSettings, "Protokolle des Servers", "DataSettings", "ServerLogs"),
        Set("data/vulnerabilities", "set_vulnerability_settings", TagSettings, "Schwachstellen-Scan und Abruf der CVE-Daten", "Vulnerabilities", "Vulnerabilities"),
        Do("data/refresh", "refresh_vulnerability_data", TagSettings, "CVE-Daten jetzt neu laden", "Vulnerabilities", "Refresh"),
        Page("GET", "/settings/data/feeds", "vulnerability_feed_status", TagSettings, "Stand der CVE-Daten", "/Settings/Vulnerabilities", "FeedStatus").Needs(P.SettingsManage),

        Read("remote", "get_remote_settings", TagSettings, "Einstellungen der Fernwartung für alle Kunden", "Remote"),
        RemoteFields<bool>(Set("remote", "set_remote_settings", TagSettings, "Einstellungen der Fernwartung für alle Kunden ändern", "Remote")).Field<bool>("nobody").Field<bool>("notice").Hint(FunctionHint),
        Set("remote/tools", "set_remote_tool_days", TagSettings, "Wie lange Werkzeuge der Fernwartung auf dem Gerät bleiben", "Remote", "Tools"),
        Owned("remote", "own_remote_settings", "Kunden, Standorte und Geräte mit eigenen Einstellungen der Fernwartung", "Remote").Show<RemoteModel>(m => m.Rows.Where(r => r.Own is not null).Select(r => new { scope = r.Scope, id = r.Id, name = r.Name, settings = RemoteValues(r.Own!) })),
        RemoteFields<string>(Scoped("remote", "set_remote_settings_for", "Einstellungen der Fernwartung für Kunde, Standort oder Gerät", "Remote")).Field<bool>("nobody").Field<bool>("notice").Field<bool>("inheritAccess").OneOf("scope", "customer", "site", "device", "network", "assignment")
            .Current<RemoteModel>((m, args) => RemoteValues(m.Rows.FirstOrDefault(r => Is(args, r.Scope, r.Id))?.Own ?? new() { Access = m.Global.Access, ServerAccess = m.Global.ServerAccess, Seconds = m.Global.Seconds, Timeout = m.Global.Timeout, Nobody = m.Global.Nobody, Notice = m.Global.Notice }))
            .Hint(FunctionHint + " Hier heißt 1 = an, 0 = aus und leer = wie die Ebene darüber. Mit „inheritAccess“ gilt auch der Zugriff von dort."),
        Read("admin-passwords", "get_admin_password_settings", TagSettings, "Einstellungen der Admin-Kennwörter für alle Kunden", "AdminPasswords"),
        Set("admin-passwords", "set_admin_password_settings", TagSettings, "Einstellungen der Admin-Kennwörter für alle Kunden ändern", "AdminPasswords"),
        Owned("admin-passwords", "own_admin_password_settings", "Kunden, Standorte und Geräte mit eigenen Einstellungen der Admin-Kennwörter", "AdminPasswords").Show<AdminPasswordsModel>(m => m.Rows.Where(r => r.Own).Select(r => new { scope = r.Scope, id = r.Id, name = r.Name, settings = r.Rule })),
        Scoped("admin-passwords", "set_admin_password_settings_for", "Einstellungen der Admin-Kennwörter für Kunde, Standort oder Gerät", "AdminPasswords").Current<AdminPasswordsModel>((m, args) => m.Rows.FirstOrDefault(r => Is(args, r.Scope, r.Id))?.Rule ?? m.Global),
        Read("agent-window", "get_agent_window_settings", TagSettings, "Einstellungen des Agent-Fensters für alle Kunden", "AgentInterface"),
        Set("agent-window", "set_agent_window_settings", TagSettings, "Einstellungen des Agent-Fensters für alle Kunden ändern", "AgentInterface"),
        Owned("agent-window", "own_agent_window_settings", "Kunden, Standorte und Geräte mit eigenen Einstellungen des Agent-Fensters", "AgentInterface").Show<AgentInterfaceModel>(m => m.Rows.Where(r => r.Own).Select(r => new { scope = r.Scope, id = r.Id, name = r.Name, settings = r.Rule })),
        Scoped("agent-window", "set_agent_window_settings_for", "Einstellungen des Agent-Fensters für Kunde, Standort oder Gerät", "AgentInterface").Current<AgentInterfaceModel>((m, args) => m.Rows.FirstOrDefault(r => Is(args, r.Scope, r.Id))?.Rule ?? m.Global),
        Read("chat", "get_chat_settings", TagSettings, "Einstellungen des Chats für alle Kunden", "Chat"),
        Set("chat", "set_chat_settings", TagSettings, "Einstellungen des Chats für alle Kunden ändern", "Chat"),
        Owned("chat", "own_chat_settings", "Kunden mit eigenen Einstellungen des Chats", "Chat").Show<ChatModel>(m => m.Rows.Select(r => new { scope = "customer", id = r.Id, name = r.Name, settings = r.Rule })),
        Page("PUT", "/settings/chat/customer/{id}", "set_chat_settings_for", TagSettings, "Einstellungen des Chats für einen Kunden", "/Settings/Chat", "Scope").Needs(P.SettingsManage).Current<ChatModel>((m, args) => m.Rows.FirstOrDefault(r => Is(args, "customer", r.Id))?.Rule ?? m.Global).About("own", OwnText).About("id", "Id des Kunden."),
        Page("GET", "/settings/chat/preview", "preview_chat_retention", TagSettings, "Wie viele Nachrichten eine kürzere Aufbewahrung löschen würde", "/Settings/Chat", "Preview").Needs(P.SettingsManage),

        Read("notifications", "get_notification_settings", TagSettings, "Benachrichtigungen über Telegram, E-Mail und Webhook", "Notifications"),
        Set("notifications", "set_notification_settings", TagSettings, "Benachrichtigungen ändern", "Notifications").Optional("webhookTokenDrop").About("webhookTokenDrop", "true entfernt das gespeicherte Token.").Hint("Tokens und Kennwörter bleiben, wenn man sie nicht mitschickt."),
        Do("notifications/test", "test_notifications", TagSettings, "Testnachricht über alle eingeschalteten Wege schicken", "Notifications", "Test").Optional("way").About("way", "Nur dieser Weg: telegram, mail oder webhook. Leer = alle eingeschalteten."),

        Page("GET", "/settings/network-kinds", "list_network_kinds", TagSettings, "Arten von Netzwerkgeräten", "/Settings/Network").Needs(P.SettingsManage).Hide("tab").Show<Pages.Settings.NetworkModel>(m => new { kinds = m.Data, ports = m.Ports }),
        Page("PUT", "/settings/network-kinds", "save_network_kind", TagSettings, "Art von Netzwerkgeräten anlegen oder ändern", "/Settings/Network", "Save").Needs(P.SettingsManage).Bound("none").Hint("Ohne „key“ entsteht eine neue.").Require("label"),
        Page("PUT", "/settings/network-kinds/{key}/active", "toggle_network_kind", TagSettings, "Art von Netzwerkgeräten ein- oder ausblenden", "/Settings/Network", "Toggle").Needs(P.SettingsManage).Bound("none"),
        Page("PUT", "/settings/network-kinds/order", "order_network_kinds", TagSettings, "Reihenfolge der Arten von Netzwerkgeräten", "/Settings/Network", "Order").Needs(P.SettingsManage).Bound("none").Require("keys"),
        Page("GET", "/settings/network-kinds/{key}/usage", "network_kind_usage", TagSettings, "Wie viele Netzwerkgeräte eine Art haben", "/Settings/Network", "Usage").Needs(P.SettingsManage).Hide("tab"),
        Page("DELETE", "/settings/network-kinds/{key}", "delete_network_kind", TagSettings, "Eigene Art von Netzwerkgeräten löschen", "/Settings/Network", "Delete").Needs(P.SettingsManage).Bound("none").Risky().About("replace", "Art, die ihre Geräte danach bekommen."),
        Page("PUT", "/settings/network-ports", "set_scan_ports", TagSettings, "Ports, nach denen der Netzwerkscan sucht", "/Settings/Network", "Ports").Needs(P.SettingsManage).Bound("none").Optional("standard").About("standard", "true = wieder die mitgelieferten."),

        Page("GET", "/settings/mibs", "list_mibs", TagMibs, "Alle MIB-Dateien", "/Settings/Mibs").Needs(P.SettingsManage).Show<Pages.Settings.MibsModel>(m => m.Rows),
        Page("GET", "/settings/mibs/{module}", "mib_symbols", TagMibs, "Namen und OIDs aus einer MIB-Datei", "/Settings/Mibs", "Symbols").Needs(P.SettingsManage),
        Do("mibs", "upload_mibs", TagMibs, "MIB-Dateien hochladen", "Mibs", "Upload").Optional("replace"),
        Do("mibs/{module}/read", "reread_mib", TagMibs, "MIB-Datei neu einlesen", "Mibs", "Read"),
        Page("PUT", "/settings/mibs/category", "set_mib_category", TagMibs, "MIB-Dateien einem Hersteller oder einer eigenen Kategorie zuordnen", "/Settings/Mibs", "Category").Needs(P.SettingsManage).Require("modules").About("category", "Name des Herstellers oder eine eigene Kategorie, leer = wieder von selbst."),
        Page("DELETE", "/settings/mibs/{module}", "delete_mib", TagMibs, "MIB-Datei löschen", "/Settings/Mibs", "Delete").Needs(P.SettingsManage).Risky(),

        Read("access", "get_access_settings", TagAccess, "Länder, erlaubte Adressen, automatische Sperre und Reverse Proxy", "Access"),
        Page("GET", "/settings/access/blocks", "list_blocked_addresses", TagAccess, "Gesperrte Adressen", "/Settings/Access").Needs(P.SettingsManage).Hide("block").Show<Pages.Settings.AccessModel>(m => m.Guard.Blocks.Select(b => new { id = b.Id, address = b.Entry.Text, note = b.Note, by = b.By, automatic = b.Auto, created = b.CreatedUtc, until = b.UntilUtc, hits = b.Hits, lastHit = b.LastHitUtc })),
        Set("access", "set_access_rules", TagAccess, "Erlaubte Länder und Adressen ändern", "Access").Risky().Hint("Wer sich damit selbst aussperren würde, bekommt eine Ablehnung."),
        Set("access/automatic", "set_automatic_blocking", TagAccess, "Automatische Sperre nach falschen Anmeldungen", "Access", "Auto"),
        Set("access/proxy", "set_reverse_proxies", TagAccess, "Vertrauenswürdige Reverse Proxys", "Access", "Proxy").With("add", false).Risky(),
        Set("access/geo", "set_country_updates", TagAccess, "Zeitplan der Länder-Datenbank", "Access", "Geo"),
        Do("access/geo/refresh", "refresh_country_data", TagAccess, "Länder-Datenbank jetzt neu laden", "Access", "Refresh"),
        Do("access/blocks", "block_address", TagAccess, "Adresse oder Netz sperren", "Access", "Block").Require("address").About("minutes", "Dauer in Minuten, 0 = bis man sie wieder freigibt.").Risky(),
        Page("DELETE", "/settings/access/blocks/{id}", "unblock_address", TagAccess, "Sperre einer Adresse aufheben", "/Settings/Access", "Unblock").Needs(P.SettingsManage),
        Read("signin", "get_signin_settings", TagAccess, "Kontosperre, Kennwortregeln, zweiter Faktor und automatisches Abmelden", "SignIn"),
        Set("signin/sign-out", "set_automatic_sign_out", TagAccess, "Automatisches Abmelden ändern", "SignIn"),
        Set("signin/two-factor", "set_two_factor_mode", TagAccess, "Für wen der zweite Faktor Pflicht ist", "SignIn", "TwoFactor"),
        Set("signin/lock", "set_account_lock", TagAccess, "Kontosperre nach falschen Kennwörtern", "SignIn", "Lock"),
        Set("signin/password", "set_password_rules", TagAccess, "Regeln für Kennwörter", "SignIn", "Password"),
        Set("signin/alerts", "set_signin_alerts", TagAccess, "Bei welchen Anmeldungen Bastion Bescheid gibt", "SignIn", "Alerts"),
        Set("signin/embed", "set_embedding", TagAccess, "Seiten, die Bastion einbetten dürfen", "SignIn", "Embed"),
        Set("signin/address", "set_passkey_address", TagAccess, "Adresse, für die Passkeys gelten", "SignIn", "Address"),

        Read("rustdesk", "get_rustdesk_settings", TagRustDesk, "Einstellungen von RustDesk", "RustDesk"),
        Page("GET", "/settings/rustdesk/devices", "rustdesk_devices", TagRustDesk, "Geräte mit ihrem Stand von RustDesk", "/Settings/RustDesk").Needs(P.SettingsManage).Show<Pages.Settings.RustDeskModel>(m => new { version = m.CurrentVersion, customers = m.Customers, devices = m.Devices }),
        Set("rustdesk", "set_rustdesk_settings", TagRustDesk, "Einstellungen von RustDesk ändern", "RustDesk"),
        Set("rustdesk/updates", "set_rustdesk_updates", TagRustDesk, "Automatische Updates von RustDesk", "RustDesk", "Updates"),
        Do("rustdesk/search", "search_rustdesk_update", TagRustDesk, "Nach einer neuen Version von RustDesk suchen", "RustDesk", "Search"),
        Do("rustdesk/distribute", "distribute_rustdesk", TagRustDesk, "Neue Version von RustDesk verteilen", "RustDesk", "Distribute"),
        Page("PUT", "/settings/rustdesk/customers/{id}", "set_rustdesk_for_customer", TagRustDesk, "Eigene Einstellungen von RustDesk für einen Kunden", "/Settings/RustDesk", "Customer").Needs(P.SettingsManage).About("own", OwnText).Optional("enabled"),
        Page("PUT", "/settings/rustdesk/devices", "set_rustdesk_access", TagRustDesk, "Zugriff über RustDesk für einzelne Geräte wählen", "/Settings/RustDesk", "Choice").Needs(P.SettingsManage).Require("choice", "ids"),

        Read("language", "get_language_settings", TagBranding, "Sprache und Datumsformat", "Language"),
        Set("language", "set_language", TagBranding, "Sprache und Datumsformat ändern", "Language"),
        Page("GET", "/settings/language/{code}", "download_language", TagBranding, "Sprachdatei herunterladen", "/Settings/Language", "File").Needs(P.SettingsManage).File(),
        Do("language", "upload_language", TagBranding, "Eigene Sprachdatei hochladen", "Language", "Upload"),
        Page("DELETE", "/settings/language/{code}", "delete_language", TagBranding, "Eigene Sprachdatei löschen", "/Settings/Language", "Delete").Needs(P.SettingsManage).Risky(),
        Read("branding", "get_branding", TagBranding, "Name, Farben und Bilder von Bastion", "Branding"),
        Set("branding", "set_branding", TagBranding, "Name, Akzentfarbe, Hintergrund und Kontakt der Weboberfläche ändern", "Branding", "Web").About("color", "Akzentfarbe als #RRGGBB, leer = die von Bastion.")
            .About("backDark", "Hintergrundfarbe im dunklen Design als #RRGGBB, leer = die von Bastion. Zu helle Farben dunkelt Bastion ab.").About("backLight", "Hintergrundfarbe im hellen Design als #RRGGBB, leer = die von Bastion. Zu dunkle Farben hellt Bastion auf.").About("company", "Firma für die Seite „Über …“, wie auch Anschrift, E-Mail, Telefon und Webseite.").About("address", "Anschrift, eine Angabe je Zeile.").About("website", "Mit https:// oder http://.").About("drop", "Bilder, die wieder die mitgelieferten sein sollen."),
        Set("branding/agent", "set_agent_branding", TagBranding, "Name im Agent-Fenster ändern", "Branding", "Agent").Merge("agent").About("drop", "Bilder, die wieder die mitgelieferten sein sollen."),
        Set("branding/login", "set_login_branding", TagBranding, "Hintergrund der Anmeldeseite ändern", "Branding", "Login").Merge("login").About("drop", "Bilder, die wieder die mitgelieferten sein sollen."),
        Do("branding/reset", "reset_branding", TagBranding, "Alles auf das mitgelieferte Aussehen zurücksetzen", "Branding", "Reset").Risky(),
    ];

    private static Operation Owned(string path, string id, string summary, string page) => Page("GET", $"/settings/{path}/own", id, TagSettings, summary, "/Settings/" + page).Needs(P.SettingsManage);

    private static bool Is(JsonObject args, string scope, Guid id) => Guid.TryParse(args["id"]?.ToString(), out var wanted) && wanted == id && (args["scope"] is null || args["scope"]!.ToString() == scope);

    // ---- Fernwartung ----
    private const string FunctionHint = "Die Angaben mit „fn.“ erlauben eine Funktion je Art des Geräts: w = Arbeitsplatz, s = Server, a = Netzwerkgerät mit Agent, n = Netzwerkgerät ohne Agent. „seconds“ ist die Wartezeit auf die Zustimmung.";

    /// <summary>Die Felder aus _RemoteRule.cshtml, die der Handler selbst aus dem Formular liest.</summary>
    /// <typeparam name="T">bool beim globalen Standard, sonst Text, denn leer heißt dort „erbt“.</typeparam>
    private static Operation RemoteFields<T>(Operation op)
    {
        op.With("functions", "2").Field<string>("access").Field<string>("serverAccess").Field<int>("seconds").Field<string>("timeout");
        op.OneOf("access", RemoteRule.Ask, RemoteRule.Unattended).OneOf("serverAccess", RemoteRule.Ask, RemoteRule.Unattended).OneOf("timeout", RemoteRule.Deny, RemoteRule.Connect);
        foreach (var name in RemoteFunctions.Keys.Select(k => "fn." + k).Concat(["declutter", "lockServer", "showDuration"])) op.Field<T>(name);
        return op;
    }

    private static Dictionary<string, object?> RemoteValues(RemoteRule rule)
    {
        static string Own(bool? on) => on switch { true => "1", false => "0", _ => "" };
        var values = new Dictionary<string, object?>
        {
            ["access"] = rule.Access, ["serverAccess"] = rule.ServerAccess, ["seconds"] = rule.Seconds, ["timeout"] = rule.Timeout, ["nobody"] = rule.Nobody, ["notice"] = rule.Notice, ["inheritAccess"] = rule.InheritAccess,
            ["declutter"] = Own(rule.Declutter), ["lockServer"] = Own(rule.LockServer), ["showDuration"] = Own(rule.ShowDuration),
        };
        foreach (var key in RemoteFunctions.Keys) values["fn." + key] = Own(rule.Allow is { } allow && allow.TryGetValue(key, out var on) ? on : null);
        return values;
    }
}
