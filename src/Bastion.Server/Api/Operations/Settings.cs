using System.Text.Json.Nodes;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Remote;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string MailTexts = "Bausteine: {Kunde}, {Standort}, {Gerät}, {Check}, {Meldung}, {Einzelheiten}, {Status}, {Seit}, {Dauer}, {Link}. Leer = Standardtext.";
    private const string WindowPartsHint = "Teile im Bereich „Übersicht“ (sections: home): lights, notes, links, report, photo, restart, quiet.";
    private const string TagSettings = "Einstellungen", TagAccess = "Zugriff und Anmeldung", TagBranding = "Aussehen und Sprache", TagMibs = "MIB-Dateien", TagRustDesk = "RustDesk";
    private static readonly string[] PlaceKinds = ["customer", "site", "device"];
    private const string OwnText = "true = eigene Einstellung, false = wieder wie die Ebene darüber.";

    private const string NotifyWays = "mail, graph, telegram, apprise oder webhook";
    private const string NotifyOrder = "Regeln gelten von oben nach unten. „Nichts senden“ hält alles darunter still, „Senden“ nicht.";
    private const string NotifyFields = "Leere Listen heißen alle. customers: Ids, classes: server, workstation, network, m365, systems: windows, mac, linux-server, linux-client, events und sensors: Schlüssel aus list_notification_rule_choices, scripts: Ids der Skripte, nur mit script in sensors, customerTags, deviceTags, level: 1 = ab Warnung, 2 = nur kritisch, send: false = nichts senden, channel: "
        + NotifyWays + ", to: Empfänger mit Komma (leer = wie im Kanal), contact: true = Hauptkontakt des Kunden, fallback: Ersatzkanal (leer = wie eingestellt, none = keiner), fallbackTo, recovery: reply, new oder none, remind: Stunden (0 = nie), wait: Minuten, quiet: true = Ruhezeiten gelten, subject, text.";
    private static Operation Notify(string method, string path, string id, string summary, string handler, string permission) => Page(method, "/settings/notifications/" + path, id, TagSettings, summary, "/Settings/Notifications", handler).Needs(permission);
    /// <summary>Eine Einstellung ändern: Was der Aufruf nicht nennt, bleibt wie auf der Seite.</summary>
    private static Operation Set(string path, string id, string tag, string summary, string page, string handler = "") => Page("PUT", "/settings/" + path, id, tag, summary, "/Settings/" + page, handler).Needs(P.Any.SettingsManage).Merge();
    private static Operation Do(string path, string id, string tag, string summary, string page, string handler) => Page("POST", "/settings/" + path, id, tag, summary, "/Settings/" + page, handler).Needs(P.Any.SettingsManage);
    private static Operation Read(string path, string id, string tag, string summary, string page) => Forms("/settings/" + path, id, tag, summary, "/Settings/" + page).Needs(P.Any.SettingsManage).Hint("Jeder Block heißt wie das Ende des Wegs, über den man ihn ändert, „general“ steht für den Weg selbst.");
    /// <summary>Eigene Einstellungen eines Kunden, Standorts oder Geräts.</summary>
    private static Operation Scoped(string path, string id, string summary, string page) => Page("PUT", $"/settings/{path}/{{scope}}/{{id}}", id, TagSettings, summary, "/Settings/" + page, "Scope").Needs(P.Any.SettingsManage).Hide("back").OneOf("scope", PlaceKinds).About("own", OwnText).About("id", "Id des Kunden, Standorts oder Geräts.");

    private static IEnumerable<Operation> ForSettings() =>
    [
        Read("monitoring", "get_monitoring_settings", TagSettings, "Einstellungen zur Überwachung", "Monitoring").Needs(P.SettingsMonitoringView),
        Read("workflows", "get_workflow_settings", TagSettings, "Postfach für den Auslöser „E-Mail kommt an“ und Freigaben über Telegram. Kennwörter stehen nie darin", "Workflows").Needs(P.SettingsWorkflowsView),
        Set("workflows", "set_workflow_settings", TagSettings, "Postfach und Freigaben über Telegram ein- oder ausschalten und ändern", "Workflows").Needs(P.SettingsWorkflows).About("way", "imap oder graph (Microsoft 365).").About("security", "tls oder starttls.").About("password", "Leer = das gespeicherte bleibt.").About("proven", "true = nur E-Mails, deren Absender der Mailserver mit DMARC bestätigt hat.").About("box", "Adresse des Postfachs bei Microsoft 365."),
        Do("workflows/test", "test_workflow_mailbox", TagSettings, "Am Postfach für Workflows anmelden, ohne etwas zu lesen", "Workflows", "Test").Needs(P.SettingsWorkflows),
        Read("address", "get_server_address", TagSettings, "Haupt- und zweite Adresse von Bastion und welche Geräte die Hauptadresse noch nicht benutzen", "Address").Needs(P.SettingsAddressView),
        Set("address", "set_server_address", TagSettings, "Haupt- und zweite Adresse von Bastion ändern, die Agents ziehen von selbst um", "Address").Needs(P.SettingsAddress).About("main", "Adresse mit https://, ohne Pfad. Leer = die aus der Umgebungsvariablen BASTION_PUBLIC_URL.").About("second", "Leer = keine. Ändert sich nur die Hauptadresse und gab es keine zweite, bleibt die alte als zweite stehen.").About("anyway", "true = auch speichern, wenn Bastion die Adresse selbst nicht erreicht oder Geräte noch eine benutzen, die wegfällt."),
        Do("address/swap", "swap_server_addresses", TagSettings, "Haupt- und zweite Adresse tauschen, die Agents ziehen von selbst um", "Address", "Swap").Needs(P.SettingsAddress).About("anyway", "true = auch tauschen, wenn Bastion eine Adresse selbst nicht erreicht."),
        Do("address/check", "check_server_addresses", TagSettings, "Prüfen, ob unter beiden Adressen dieses Bastion antwortet", "Address", "Check").Needs(P.SettingsAddress),
        Page("GET", "/settings/certificate", "get_server_certificate", TagSettings, "Zertifikat, mit dem sich Bastion ausweist: Herkunft, Namen, Ablauf, das vorgemerkte und welche Geräte dabei die Verbindung verlieren würden", "/Settings/Certificate").Needs(P.SettingsCertificateView),
        Do("certificate/obtain", "obtain_server_certificate", TagSettings, "Zertifikat bei Let's Encrypt holen. Das läuft im Hintergrund, danach ist es vorgemerkt", "Certificate", "Obtain").Needs(P.SettingsCertificate).About("test", "true = nur ein Probelauf gegen die Testumgebung."),
        Page("GET", "/settings/certificate/progress", "get_server_certificate_progress", TagSettings, "Wie weit Bastion mit dem Zertifikat von Let's Encrypt ist", "/Settings/Certificate", "Progress").Needs(P.SettingsCertificateView),
        Do("certificate/use", "use_server_certificate", TagSettings, "Auf das vorgemerkte Zertifikat umstellen, ohne Neustart", "Certificate", "Use").Needs(P.SettingsCertificate).About("anyway", "true = auch dann, wenn Geräte die Verbindung verlieren oder es nicht zur Adresse passt."),
        Do("certificate/back", "restore_server_certificate", TagSettings, "Zurück zum vorherigen Zertifikat", "Certificate", "Back").Needs(P.SettingsCertificate),
        Do("certificate/standard", "offer_standard_certificate", TagSettings, "Das Zertifikat aus dem Ordner oder das selbstsignierte vormerken", "Certificate", "Standard").Needs(P.SettingsCertificate),
        Do("certificate/drop", "drop_waiting_certificate", TagSettings, "Vorgemerktes Zertifikat verwerfen", "Certificate", "Drop").Needs(P.SettingsCertificate),
        Read("ai", "get_ai_chat_settings", TagSettings, "Einstellungen zum KI-Chat", "Ai").Needs(P.SettingsAiView),
        Set("ai", "set_ai_chat", TagSettings, "KI-Chat ein- oder ausschalten und begrenzen", "Ai").Needs(P.SettingsAi).About("enabled", "true = Benutzer mit dem Recht „Mit der KI chatten“ sehen den KI-Chat.").About("daily", "Fragen je Benutzer in 24 Stunden, 0 = ohne Grenze.").About("days", "So viele Tage bleiben Unterhaltungen liegen, dann kommen sie in den Papierkorb.").About("trashDays", "So viele Tage bleiben gelöschte Unterhaltungen im Papierkorb.").About("web", "true = die KI darf im Internet suchen, nur mit Claude und OpenAI.").About("monthlyUser", "Grenze je Benutzer und Monat in ganzen Euro, 0 = ohne Grenze.").About("monthlyAll", "Grenze für alle Benutzer zusammen im Monat in ganzen Euro, 0 = ohne Grenze.").Hint("„Änderungen ohne Rückfrage“ lässt sich nur in der Oberfläche schalten."),
        Page("GET", "/settings/ai/usage", "get_ai_usage", TagSettings, "Verbrauch des KI-Chats je Benutzer und Modell in einem Monat", "/Settings/Ai").Needs(P.SettingsAiView).Show<Pages.Settings.AiModel>(m => new { month = m.Month, usage = m.Usage }).About("month", "Monat als JJJJ-MM, sonst der laufende."),
        Set("monitoring/offline", "set_offline_limits", TagSettings, "Ab wann ein Gerät als offline gilt", "Monitoring").Needs(P.SettingsMonitoring).About("warn", "Minuten bis zur Warnung.").About("fault", "Minuten bis zur Störung."),
        Set("monitoring/dependencies", "set_dependencies", TagSettings, "Abhängigkeiten zwischen Geräten ein- oder ausschalten", "Monitoring", "Dependencies").Needs(P.SettingsMonitoring),
        Set("monitoring/public-ip", "set_public_ip", TagSettings, "Abfrage der öffentlichen IP ein- oder ausschalten", "Inventory", "PublicIp").Needs(P.SettingsInventory),
        Set("monitoring/availability", "set_availability_window", TagSettings, "Zeitraum der Verfügbarkeit ändern", "Monitoring", "AvailabilityWindow").Needs(P.SettingsMonitoring).Merge("availability"),
        Set("monitoring/inventory", "set_inventory_plan", TagSettings, "Zeitplan der Inventarisierung ändern", "Inventory", "Inventory").Needs(P.SettingsInventory),
        Set("monitoring/reboot", "set_reboot_reasons", TagSettings, "Gründe, aus denen Bastion einen Neustart empfiehlt", "Monitoring", "Reboot").Needs(P.SettingsMonitoring),
        Set("monitoring/check-start", "set_check_start_delay", TagSettings, "Wie lange Checks nach dem Start oder Neustart eines Geräts warten", "Sensors", "StartDelay").Needs(P.SettingsSensors).About("minutes", "Minuten ab dem Start des Geräts, 0 = sofort. Von Hand ausgeführte Checks warten nicht."),
        Set("monitoring/services", "set_service_exceptions", TagSettings, "Dienste, deren Stillstand nicht als Fehler zählt", "Monitoring", "Services").Needs(P.SettingsMonitoring).Merge("services").About("entries", "Je Zeile ein Dienst, * als Platzhalter."),
        Do("monitoring/services/test", "test_service_exceptions", TagSettings, "Dienste, auf die eine Liste von Ausnahmen zutrifft", "Monitoring", "ServiceHits").Needs(P.SettingsMonitoring).About("entries", "Je Zeile ein Dienst, * als Platzhalter."),
        Page("GET", "/settings/monitoring/services/devices", "service_devices", TagSettings, "Geräte mit einem bestimmten Dienst", "/Settings/Monitoring", "ServiceDevices").Needs(P.SettingsMonitoringView).Require("name"),

        Read("general", "get_general_settings", TagSettings, "Zeitzone, vorgemerkte Aufträge und neu installierte Geräte", "Language").Needs(P.SettingsLanguageView),
        Set("general", "set_server_time_zone", TagSettings, "Zeitzone des Servers ändern", "Language", "Zone").Needs(P.SettingsLanguage),
        Set("general/return", "set_device_return", TagSettings, "Neu installierte Geräte wiedererkennen: ein- oder ausschalten", "Inventory", "Return").Needs(P.SettingsInventory),
        Set("general/queue", "set_queue_settings", TagSettings, "Wie lange Aufträge auf ein ausgeschaltetes Gerät warten", "Inventory", "Queue").Needs(P.SettingsInventory),
        Read("map", "get_map_settings", TagSettings, "Einstellungen der Weltkarte", "Map").Needs(P.SettingsMapView),
        Set("map", "set_map_settings", TagSettings, "Einstellungen der Weltkarte ändern", "Map").Needs(P.SettingsMap),
        Do("map/refresh", "refresh_map_data", TagSettings, "Daten für Orte und Adressen neu laden", "Map", "Refresh").Needs(P.SettingsMapRefresh),
        Read("data", "get_data_settings", TagSettings, "Aufbewahrung, Protokolle und Schwachstellen-Datenbank", "DataSettings").Needs(P.SettingsDataView),
        Page("GET", "/settings/data/preview", "preview_retention", TagSettings, "Wie viele Einträge eine kürzere Aufbewahrung löschen würde", "/Settings/DataSettings", "Preview").Needs(P.SettingsDataView).Require("days").Hint("„days“ nennt je Bereich die neue Zahl der Tage, zum Beispiel ?days[audit]=90."),
        Set("data/retention", "set_retention", TagSettings, "Aufbewahrung je Bereich in Tagen", "DataSettings", "Retention").Needs(P.SettingsData).Risky(),
        Set("data/agent-logs", "set_agent_logs", TagSettings, "Protokolle der Agents auf dem Server", "DataSettings", "AgentLogs").Needs(P.SettingsData),
        Set("data/server-logs", "set_server_logs", TagSettings, "Protokolle des Servers", "DataSettings", "ServerLogs").Needs(P.SettingsData),
        Set("data/vulnerabilities", "set_vulnerability_settings", TagSettings, "Schwachstellen-Scan und Abruf der CVE-Daten", "Vulnerabilities", "Vulnerabilities").Needs(P.SettingsVulnerabilities),
        Do("data/refresh", "refresh_vulnerability_data", TagSettings, "CVE-Daten jetzt neu laden", "Vulnerabilities", "Refresh").Needs(P.SettingsVulnerabilitiesRefresh),
        Page("GET", "/settings/data/feeds", "vulnerability_feed_status", TagSettings, "Stand der CVE-Daten", "/Settings/Vulnerabilities", "FeedStatus").Needs(P.SettingsVulnerabilitiesView),

        Read("remote", "get_remote_settings", TagSettings, "Einstellungen der Fernwartung für alle Kunden", "Remote").Needs(P.SettingsRemoteView),
        RemoteFields<bool>(Set("remote", "set_remote_settings", TagSettings, "Einstellungen der Fernwartung für alle Kunden ändern", "Remote").Needs(P.SettingsRemote)).Field<bool>("nobody").Field<bool>("notice").Hint(FunctionHint),
        Set("remote/tools", "set_remote_tool_days", TagSettings, "Wie lange Werkzeuge der Fernwartung auf dem Gerät bleiben", "Remote", "Tools").Needs(P.SettingsRemote),
        Owned("remote", "own_remote_settings", "Kunden, Standorte und Geräte mit eigenen Einstellungen der Fernwartung", "Remote").Needs(P.SettingsRemoteView).Show<RemoteModel>(m => m.Rows.Where(r => r.Own is not null).Select(r => new { scope = r.Scope, id = r.Id, name = r.Name, settings = RemoteValues(r.Own!) })),
        RemoteFields<string>(Scoped("remote", "set_remote_settings_for", "Einstellungen der Fernwartung für Kunde, Standort oder Gerät", "Remote").Needs(P.SettingsRemote)).Field<bool>("nobody").Field<bool>("notice").Field<bool>("inheritAccess").OneOf("scope", "customer", "site", "device", "network", "assignment")
            .Current<RemoteModel>((m, args) => RemoteValues(m.Rows.FirstOrDefault(r => Is(args, r.Scope, r.Id))?.Own ?? new() { Access = m.Global.Access, ServerAccess = m.Global.ServerAccess, Seconds = m.Global.Seconds, Timeout = m.Global.Timeout, Nobody = m.Global.Nobody, Notice = m.Global.Notice }))
            .Hint(FunctionHint + " Hier heißt 1 = an, 0 = aus und leer = wie die Ebene darüber. Mit „inheritAccess“ gilt auch der Zugriff von dort."),
        Read("admin-passwords", "get_admin_password_settings", TagSettings, "Einstellungen der Admin-Kennwörter für alle Kunden", "AdminPasswords").Needs(P.SettingsPasswordsView),
        Set("admin-passwords", "set_admin_password_settings", TagSettings, "Einstellungen der Admin-Kennwörter für alle Kunden ändern", "AdminPasswords").Needs(P.SettingsPasswords),
        Owned("admin-passwords", "own_admin_password_settings", "Kunden, Standorte und Geräte mit eigenen Einstellungen der Admin-Kennwörter", "AdminPasswords").Needs(P.SettingsPasswordsView).Show<AdminPasswordsModel>(m => m.Rows.Where(r => r.Own).Select(r => new { scope = r.Scope, id = r.Id, name = r.Name, settings = r.Rule })),
        Scoped("admin-passwords", "set_admin_password_settings_for", "Einstellungen der Admin-Kennwörter für Kunde, Standort oder Gerät", "AdminPasswords").Needs(P.SettingsPasswords).Current<AdminPasswordsModel>((m, args) => m.Rows.FirstOrDefault(r => Is(args, r.Scope, r.Id))?.Rule ?? m.Global),
        Read("agent-window", "get_agent_window_settings", TagSettings, "Einstellungen des Agent-Fensters für alle Kunden", "AgentInterface").Needs(P.SettingsAgentuiView),
        Set("agent-window", "set_agent_window_settings", TagSettings, "Einstellungen des Agent-Fensters für alle Kunden ändern", "AgentInterface").Needs(P.SettingsAgentui).About("home", WindowPartsHint),
        Owned("agent-window", "own_agent_window_settings", "Kunden, Standorte und Geräte mit eigenen Einstellungen des Agent-Fensters", "AgentInterface").Needs(P.SettingsAgentuiView).Show<AgentInterfaceModel>(m => m.Rows.Where(r => r.Own).Select(r => new { scope = r.Scope, id = r.Id, name = r.Name, settings = r.Rule })),
        Scoped("agent-window", "set_agent_window_settings_for", "Einstellungen des Agent-Fensters für Kunde, Standort oder Gerät", "AgentInterface").Needs(P.SettingsAgentui).About("home", WindowPartsHint).Current<AgentInterfaceModel>((m, args) => m.Rows.FirstOrDefault(r => Is(args, r.Scope, r.Id))?.Rule ?? m.Global),
        Page("GET", "/settings/agent-window/posts", "list_agent_window_posts", TagSettings, "Hinweise und Links im Agent-Fenster", "/Settings/AgentInterface").Needs(P.SettingsAgentuiView).Show<AgentInterfaceModel>(m => m.Notes.Concat(m.Links).Select(r => new { id = r.Post.Id, kind = r.Post.Kind, customerId = r.Post.CustomerId, customer = r.Customer, title = r.Post.Title, text = r.Post.Text, level = r.Post.Level, from = r.Post.From, until = r.Post.Until, state = r.State, by = r.Post.By, changed = r.Post.At })),
        Page("POST", "/settings/agent-window/posts", "save_agent_window_post", TagSettings, "Hinweis oder Link im Agent-Fenster anlegen oder ändern", "/Settings/AgentInterface", "Post").Needs(P.SettingsAgentui)
            .About("id", "Leer = neuer Eintrag.").About("kind", "note = Hinweis, link = Link.").About("customer", "Id des Kunden, leer = für alle.").About("title", "Überschrift oder Beschriftung.").About("text", "Text des Hinweises oder Adresse (https, http, mailto, tel).").About("level", "Nur bei Hinweisen: info oder warn.").About("from", "Nur bei Hinweisen: sichtbar ab, Ortszeit des Servers, leer = sofort.").About("until", "Nur bei Hinweisen: sichtbar bis, leer = bis er gelöscht wird."),
        Page("DELETE", "/settings/agent-window/posts/{id}", "delete_agent_window_post", TagSettings, "Hinweis oder Link im Agent-Fenster löschen", "/Settings/AgentInterface", "PostDelete").Needs(P.SettingsAgentui).Risky(),
        Read("chat", "get_chat_settings", TagSettings, "Einstellungen des Chats für alle Kunden", "Chat").Needs(P.SettingsChatView),
        Set("chat", "set_chat_settings", TagSettings, "Einstellungen des Chats für alle Kunden ändern", "Chat").Needs(P.SettingsChat),
        Owned("chat", "own_chat_settings", "Kunden mit eigenen Einstellungen des Chats", "Chat").Needs(P.SettingsChatView).Show<ChatModel>(m => m.Rows.Select(r => new { scope = "customer", id = r.Id, name = r.Name, settings = r.Rule })),
        Page("PUT", "/settings/chat/customer/{id}", "set_chat_settings_for", TagSettings, "Einstellungen des Chats für einen Kunden", "/Settings/Chat", "Scope").Needs(P.SettingsChat).Current<ChatModel>((m, args) => m.Rows.FirstOrDefault(r => Is(args, "customer", r.Id))?.Rule ?? m.Global).About("own", OwnText).About("id", "Id des Kunden."),
        Page("GET", "/settings/chat/preview", "preview_chat_retention", TagSettings, "Wie viele Nachrichten eine kürzere Aufbewahrung löschen würde", "/Settings/Chat", "Preview").Needs(P.SettingsChatView),

        Read("notifications", "get_notification_settings", TagSettings, "Benachrichtigungen: Kanäle (E-Mail, Microsoft 365, Telegram, Apprise, Webhook), Ersatzkanal, Ruhezeiten und Sammeln", "Notifications").Needs(P.SettingsNotificationsView),
        Set("notifications", "set_notification_settings", TagSettings, "Kanäle für Benachrichtigungen ändern", "Notifications").Needs(P.SettingsNotifications).Optional("webhookTokenDrop").About("webhookTokenDrop", "true entfernt das gespeicherte Token.")
            .About("mailTo", "Empfänger ab Werk, mehrere mit Komma. Jede Regel kann eigene haben.").About("graphTo", "Empfänger ab Werk, mehrere mit Komma. Jede Regel kann eigene haben.").About("graphUntil", "Tag, an dem der geheime Clientschlüssel abläuft.")
            .About("graphName", "Absendername, leer = nur die Adresse. Exchange Online zeigt meist trotzdem den Namen des Postfachs.").About("textSubject", MailTexts).About("textBody", MailTexts).About("endSubject", "Betreff der Entwarnung. " + MailTexts).About("endBody", "Text der Entwarnung. " + MailTexts).About("fallback", "Ersatzkanal: " + NotifyWays + ". Leer = keiner.").Hint("Tokens und Kennwörter bleiben, wenn man sie nicht mitschickt."),
        Do("notifications/test", "test_notifications", TagSettings, "Testnachricht über alle eingeschalteten Wege schicken", "Notifications", "Test").Needs(P.SettingsNotificationsTest).Optional("way").About("way", "Nur dieser Weg: " + NotifyWays + ". Leer = alle eingeschalteten."),
        Set("notifications/timing", "set_notification_timing", TagSettings, "Zusammenfassen, Ruhezeiten, Standort, Wartung und Erinnerung bei Benachrichtigungen ändern", "Notifications", "Timing").Needs(P.SettingsNotifications)
            .About("collectFrom", "Ab so vielen Meldungen kommt eine gemeinsame Nachricht.").About("quiet", "In Ruhezeiten kommt nur Kritisches sofort, der Rest gesammelt am Ende.").About("quietDays", "Ganze Tage: 0 = Sonntag bis 6 = Samstag.").About("siteFrom", "Ab so vielen Geräten kommt eine Nachricht für den Standort statt für jedes Gerät."),
        Notify("GET", "rules", "list_notification_rules", "Regeln für Benachrichtigungen in ihrer Reihenfolge, mit allem, was darin steht", "List", P.SettingsNotificationsView),
        Notify("GET", "rules/choices", "list_notification_rule_choices", "Was in einer Regel zur Wahl steht: Meldungen, Checks, Skripte, Kunden, Tags, Kanäle und Platzhalter", "Choices", P.SettingsNotificationsView),
        Notify("POST", "rules", "create_notification_rule", "Regel für Benachrichtigungen anlegen, sie kommt ans Ende", "Save", P.SettingsNotificationsRules).Hide("id").Json("rule").Require("name", "rule").Optional("enabled").About("rule", NotifyFields).Risky().Hint(NotifyOrder),
        Notify("PUT", "rules/{id}", "update_notification_rule", "Regel für Benachrichtigungen ändern", "Save", P.SettingsNotificationsRules).Json("rule").Require("name", "rule").Optional("enabled")
            .CurrentJson("List", (now, args) => (now["rules"] as JsonArray)?.FirstOrDefault(r => string.Equals(args["id"]?.ToString(), r?["id"]?.ToString(), StringComparison.OrdinalIgnoreCase))).About("rule", NotifyFields).Risky().Hint("Vorher mit list_notification_rules lesen, „rule“ gilt im Ganzen. " + NotifyOrder),
        Notify("PUT", "rules/enabled", "toggle_notification_rules", "Regeln für Benachrichtigungen ein- oder ausschalten", "Switch", P.SettingsNotificationsRules).Require("ids", "on").Risky(),
        Notify("PUT", "rules/{id}/order", "move_notification_rule", "Regel für Benachrichtigungen an einen anderen Platz schieben", "Move", P.SettingsNotificationsRules).Require("to").About("to", "1 = ganz oben.").Risky().Hint(NotifyOrder),
        Notify("DELETE", "rules", "delete_notification_rules", "Regeln für Benachrichtigungen löschen, was davon noch wartet, geht nicht mehr hinaus", "Delete", P.SettingsNotificationsRulesDelete).Require("ids").Risky(),
        Notify("POST", "rules/test", "test_notification_rule", "Probe so schicken, wie es diese Regel tun würde. Gespeichert wird nichts", "TestRule", P.SettingsNotificationsTest).Json("rule").Require("rule").About("rule", NotifyFields).Risky(),
        Notify("GET", "log", "list_notifications", "Verschickte, wartende und gescheiterte Benachrichtigungen", "Log", P.SettingsNotificationsLog).Optional("days", "open").About("days", "So viele Tage zurück, höchstens 90. Ohne Angabe 7.").About("open", "true zeigt nur, was wartet oder gescheitert ist."),
        Notify("GET", "log/{id}", "get_notification_text", "Wortlaut einer Benachrichtigung", "Text", P.SettingsNotificationsLog),
        Notify("POST", "log/retry", "retry_notifications", "Wartende oder gescheiterte Benachrichtigungen jetzt senden", "Retry", P.SettingsNotificationsRetry).Require("ids").About("ids", "Aus list_notifications, mehrere mit Komma.").Risky(),
        Notify("POST", "log/drop", "drop_notifications", "Wartende oder gescheiterte Benachrichtigungen verwerfen", "Drop", P.SettingsNotificationsRetry).Require("ids").About("ids", "Aus list_notifications, mehrere mit Komma.").Risky(),

        Page("GET", "/settings/network-kinds", "list_network_kinds", TagSettings, "Arten von Netzwerkgeräten", "/Settings/Network").Needs(P.SettingsNetworkView).Hide("tab").Show<Pages.Settings.NetworkModel>(m => new { kinds = m.Data, ports = m.Ports }),
        Page("PUT", "/settings/network-kinds", "save_network_kind", TagSettings, "Art von Netzwerkgeräten anlegen oder ändern", "/Settings/Network", "Save").Needs(P.SettingsNetwork).Bound("none").Hint("Ohne „key“ entsteht eine neue.").Require("label"),
        Page("PUT", "/settings/network-kinds/{key}/active", "toggle_network_kind", TagSettings, "Art von Netzwerkgeräten ein- oder ausblenden", "/Settings/Network", "Toggle").Needs(P.SettingsNetwork).Bound("none"),
        Page("PUT", "/settings/network-kinds/order", "order_network_kinds", TagSettings, "Reihenfolge der Arten von Netzwerkgeräten", "/Settings/Network", "Order").Needs(P.SettingsNetwork).Bound("none").Require("keys"),
        Page("GET", "/settings/network-kinds/{key}/usage", "network_kind_usage", TagSettings, "Wie viele Netzwerkgeräte eine Art haben", "/Settings/Network", "Usage").Needs(P.SettingsNetworkView).Hide("tab"),
        Page("DELETE", "/settings/network-kinds/{key}", "delete_network_kind", TagSettings, "Eigene Art von Netzwerkgeräten löschen", "/Settings/Network", "Delete").Needs(P.SettingsNetwork).Bound("none").Risky().About("replace", "Art, die ihre Geräte danach bekommen."),
        Page("PUT", "/settings/network-ports", "set_scan_ports", TagSettings, "Ports, nach denen der Netzwerkscan sucht", "/Settings/Network", "Ports").Needs(P.SettingsNetwork).Bound("none").Optional("standard").About("standard", "true = wieder die mitgelieferten."),

        Page("GET", "/settings/mibs", "list_mibs", TagMibs, "Alle MIB-Dateien", "/Settings/Mibs").Needs(P.SettingsMibsView).Show<Pages.Settings.MibsModel>(m => m.Rows),
        Page("GET", "/settings/mibs/{module}", "mib_symbols", TagMibs, "Namen und OIDs aus einer MIB-Datei", "/Settings/Mibs", "Symbols").Needs(P.SettingsMibsView),
        Do("mibs", "upload_mibs", TagMibs, "MIB-Dateien hochladen", "Mibs", "Upload").Needs(P.SettingsMibs).Optional("replace"),
        Do("mibs/{module}/read", "reread_mib", TagMibs, "MIB-Datei neu einlesen", "Mibs", "Read").Needs(P.SettingsMibs),
        Page("PUT", "/settings/mibs/category", "set_mib_category", TagMibs, "MIB-Dateien einem Hersteller oder einer eigenen Kategorie zuordnen", "/Settings/Mibs", "Category").Needs(P.SettingsMibs).Require("modules").About("category", "Name des Herstellers oder eine eigene Kategorie, leer = wieder von selbst."),
        Page("DELETE", "/settings/mibs/{module}", "delete_mib", TagMibs, "MIB-Datei löschen", "/Settings/Mibs", "Delete").Needs(P.SettingsMibs).Risky(),

        Read("access", "get_access_settings", TagAccess, "Länder, erlaubte Adressen, automatische Sperre und Reverse Proxy", "Access").Needs(P.SettingsAccessView),
        Page("GET", "/settings/access/blocks", "list_blocked_addresses", TagAccess, "Gesperrte Adressen", "/Settings/Access").Needs(P.SettingsAccessView).Hide("block").Show<Pages.Settings.AccessModel>(m => m.Guard.Blocks.Select(b => new { id = b.Id, address = b.Entry.Text, note = b.Note, by = b.By, automatic = b.Auto, created = b.CreatedUtc, until = b.UntilUtc, hits = b.Hits, lastHit = b.LastHitUtc })),
        Set("access", "set_access_rules", TagAccess, "Erlaubte Länder und Adressen ändern", "Access").Needs(P.SettingsAccess).Risky().Hint("Wer sich damit selbst aussperren würde, bekommt eine Ablehnung."),
        Set("access/automatic", "set_automatic_blocking", TagAccess, "Automatische Sperre nach falschen Anmeldungen", "Access", "Auto").Needs(P.SettingsAccess),
        Set("access/proxy", "set_reverse_proxies", TagAccess, "Vertrauenswürdige Reverse Proxys", "Access", "Proxy").Needs(P.SettingsAccess).With("add", false).Risky(),
        Set("access/geo", "set_country_updates", TagAccess, "Zeitplan der Länder-Datenbank", "Access", "Geo").Needs(P.SettingsAccess),
        Do("access/geo/refresh", "refresh_country_data", TagAccess, "Länder-Datenbank jetzt neu laden", "Access", "Refresh").Needs(P.SettingsAccess),
        Do("access/blocks", "block_address", TagAccess, "Adresse oder Netz sperren", "Access", "Block").Needs(P.SettingsAccessBlock).Require("address").About("minutes", "Dauer in Minuten, 0 = bis man sie wieder freigibt.").Risky(),
        Page("DELETE", "/settings/access/blocks/{id}", "unblock_address", TagAccess, "Sperre einer Adresse aufheben", "/Settings/Access", "Unblock").Needs(P.SettingsAccessBlock),
        Read("signin", "get_signin_settings", TagAccess, "Kontosperre, Kennwortregeln, zweiter Faktor und automatisches Abmelden", "SignIn").Needs(P.SettingsSigninView),
        Set("signin/sign-out", "set_automatic_sign_out", TagAccess, "Automatisches Abmelden ändern", "SignIn").Needs(P.SettingsSignin),
        Set("signin/two-factor", "set_two_factor_mode", TagAccess, "Für wen der zweite Faktor Pflicht ist", "SignIn", "TwoFactor").Needs(P.SettingsSignin),
        Set("signin/lock", "set_account_lock", TagAccess, "Kontosperre nach falschen Kennwörtern", "SignIn", "Lock").Needs(P.SettingsSignin),
        Set("signin/password", "set_password_rules", TagAccess, "Regeln für Kennwörter", "SignIn", "Password").Needs(P.SettingsSignin),
        Set("signin/alerts", "set_signin_alerts", TagAccess, "Bei welchen Anmeldungen Bastion Bescheid gibt", "SignIn", "Alerts").Needs(P.SettingsSignin),
        Set("signin/embed", "set_embedding", TagAccess, "Seiten, die Bastion einbetten dürfen", "SignIn", "Embed").Needs(P.SettingsSignin),
        Set("signin/reset", "set_forgot_password", TagAccess, "„Passwort vergessen“ auf der Anmeldeseite ein- oder ausschalten", "SignIn", "Reset").Needs(P.SettingsSignin),
        Set("signin/address", "set_passkey_address", TagAccess, "Adresse, für die Passkeys gelten", "SignIn", "Address").Needs(P.SettingsSignin),

        Read("rustdesk", "get_rustdesk_settings", TagRustDesk, "Einstellungen von RustDesk", "RustDesk").Needs(P.SettingsRustdeskView),
        Page("GET", "/settings/rustdesk/devices", "rustdesk_devices", TagRustDesk, "Geräte mit ihrem Stand von RustDesk", "/Settings/RustDesk").Needs(P.SettingsRustdeskView).Show<Pages.Settings.RustDeskModel>(m => new { version = m.CurrentVersion, customers = m.Customers, devices = m.Devices }),
        Set("rustdesk", "set_rustdesk_settings", TagRustDesk, "Einstellungen von RustDesk ändern", "RustDesk").Needs(P.SettingsRustdesk),
        Set("rustdesk/updates", "set_rustdesk_updates", TagRustDesk, "Automatische Updates von RustDesk", "RustDesk", "Updates").Needs(P.SettingsRustdesk),
        Do("rustdesk/search", "search_rustdesk_update", TagRustDesk, "Nach einer neuen Version von RustDesk suchen", "RustDesk", "Search").Needs(P.SettingsRustdesk),
        Do("rustdesk/distribute", "distribute_rustdesk", TagRustDesk, "Neue Version von RustDesk verteilen", "RustDesk", "Distribute").Needs(P.SettingsRustdesk),
        Page("PUT", "/settings/rustdesk/customers/{id}", "set_rustdesk_for_customer", TagRustDesk, "Eigene Einstellungen von RustDesk für einen Kunden", "/Settings/RustDesk", "Customer").Needs(P.SettingsRustdesk).About("own", OwnText).Optional("enabled"),
        Page("PUT", "/settings/rustdesk/devices", "set_rustdesk_access", TagRustDesk, "Zugriff über RustDesk für einzelne Geräte wählen", "/Settings/RustDesk", "Choice").Needs(P.SettingsRustdesk).Require("choice", "ids"),

        Read("language", "get_language_settings", TagBranding, "Sprache und Datumsformat", "Language").Needs(P.SettingsLanguageView),
        Set("language", "set_language", TagBranding, "Sprache und Datumsformat ändern", "Language").Needs(P.SettingsLanguage),
        Page("GET", "/settings/language/{code}", "download_language", TagBranding, "Sprachdatei herunterladen", "/Settings/Language", "File").Needs(P.SettingsLanguageView).File(),
        Do("language", "upload_language", TagBranding, "Eigene Sprachdatei hochladen", "Language", "Upload").Needs(P.SettingsLanguage),
        Page("DELETE", "/settings/language/{code}", "delete_language", TagBranding, "Eigene Sprachdatei löschen", "/Settings/Language", "Delete").Needs(P.SettingsLanguage).Risky(),
        Read("branding", "get_branding", TagBranding, "Name, Farben und Bilder von Bastion", "Branding").Needs(P.SettingsBrandingView),
        Set("branding", "set_branding", TagBranding, "Name, Akzentfarbe, Hintergrund und Kontakt der Weboberfläche ändern", "Branding", "Web").Needs(P.SettingsBranding).About("color", "Akzentfarbe als #RRGGBB, leer = die von Bastion.")
            .About("backDark", "Hintergrundfarbe im dunklen Design als #RRGGBB, leer = die von Bastion. Zu helle Farben dunkelt Bastion ab.").About("backLight", "Hintergrundfarbe im hellen Design als #RRGGBB, leer = die von Bastion. Zu dunkle Farben hellt Bastion auf.").About("company", "Firma für die Seite „Über …“, wie auch Anschrift, E-Mail, Telefon und Webseite.").About("address", "Anschrift, eine Angabe je Zeile.").About("website", "Mit https:// oder http://.").About("drop", "Bilder, die wieder die mitgelieferten sein sollen."),
        Set("branding/agent", "set_agent_branding", TagBranding, "Name im Agent-Fenster ändern", "Branding", "Agent").Needs(P.SettingsBranding).Merge("agent").About("drop", "Bilder, die wieder die mitgelieferten sein sollen."),
        Set("branding/login", "set_login_branding", TagBranding, "Hintergrund der Anmeldeseite ändern", "Branding", "Login").Needs(P.SettingsBranding).Merge("login").About("drop", "Bilder, die wieder die mitgelieferten sein sollen."),
        Do("branding/reset", "reset_branding", TagBranding, "Alles auf das mitgelieferte Aussehen zurücksetzen", "Branding", "Reset").Needs(P.SettingsBranding).Risky(),
    ];

    private static Operation Owned(string path, string id, string summary, string page) => Page("GET", $"/settings/{path}/own", id, TagSettings, summary, "/Settings/" + page).Needs(P.Any.SettingsManage);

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
