using System.Globalization;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Agents;
using Bastion.Server.Chat;
using Bastion.Server.Remote;
using Bastion.Server.RustDesk;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;

namespace Bastion.Server.Search;

/// <summary>Ein einzelner Schalter in den Einstellungen (ab 0.70.0).</summary>
/// <param name="Control">Name des Felds auf der Seite oder eine Überschrift dort, dahin springt der Treffer.</param>
/// <param name="Words">Weitere Wörter, unter denen man danach sucht.</param>
/// <param name="Value">Aktueller Stand: true/false als AN/AUS, sonst Text. null: nichts anzeigen.</param>
public sealed record SettingEntry(string Title, string Path, string Control, string Permission, string Words = "", Func<object?>? Value = null)
{
    public string Href => Control.StartsWith('#') ? Path + Control : $"{Path}#find={Uri.EscapeDataString(Control)}";
    public string? State => Value?.Invoke() switch { true => "AN", false => "AUS", string text => text, _ => null };
    public string Tone => State switch { "AN" => "on", "AUS" => "off", _ => "" };
    /// <summary>„Gruppe › Seite“ wie im Menü. Ein paar Vorgaben stehen bei ihrem Thema außerhalb der Einstellungen.</summary>
    public string Place { get; } = SettingsMenu.Place(Path, Path.StartsWith("/security", StringComparison.Ordinal) ? "Sicherheit" : "Inventar");
    public string Sub => SettingsMenu.Find(Path) is null ? Place : $"Einstellungen › {Place}";

    /// <summary>Jedes Wort muss vorkommen, egal in welcher Reihenfolge. In einer anderen Sprache zählt auch der übersetzte Titel.</summary>
    public bool Matches(string text) => Matches($"{Title} {Place} {Words} {Texts.Say(Title)}", text);
    public static bool Matches(string all, string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words && words.All(w => SearchWords.Finds(all, w));
}

/// <summary>Alle Einstellungen, die die Suche kennt. Ein Test prüft, dass es die Ziele auf den Seiten gibt.</summary>
public sealed class SettingsIndex(Agents.ServerAddresses addresses, Workflows.WorkflowInboxStore inbox, OfflineSettings offline, InventorySettings inventory, InventorySync sync, PublicIpSettings publicIp, RebootRules reboots, LogRetention retention, AgentLogs agentLogs, VulnFeeds feeds, VulnScans scans, ScanPlans plans,
    Community.CommunitySettings community, InterfaceSettings interfaces, PasswordRules passwords, ChatRules chat, LocalGroups.GroupRules groups, RemoteRules remote, RustDeskService rustDesk, RustDeskVersions rustDeskVersions, AgentRollout rollout, Sensors.SensorUpdates sensorUpdates, ToolUpdates toolUpdates, SignOutSettings signOut, TwoFactorSettings twoFactor, LoginRules login, AccessGuard guard, ProxySettings proxies, Notifications.Notifier notifier, Branding.BrandSettings brand, Queue.QueueSettings queue, Geo.GeoData geo, Background.ToolSettings tools, AutomaticReturn returns, Api.McpRules mcp, Checks.StartDelay startDelay, Defender.DefenderRules defender, OwnPackages.OwnSettings own, Packages.CatalogPlan catalogs, SignIn.SignInWays ways, Ai.AiStore ai)
{
    private static string Minutes(TimeSpan time) => $"{(int)time.TotalMinutes} Minuten";
    private static string Access(string value) => value switch { RemoteRule.Unattended => "Ohne Abfrage", RemoteRule.Ask => "Mit Abfrage", _ => "Aus" };
    private static string Every(int days) => days == 0 ? "Nie" : days == 1 ? "Täglich" : string.Create(CultureInfo.InvariantCulture, $"Alle {days} Tage");

    public IReadOnlyList<SettingEntry> All { get; } = Build(addresses, inbox, offline, inventory, sync, publicIp, reboots, retention, agentLogs, feeds, scans, plans, community, interfaces, passwords, chat, groups, remote, rustDesk, rustDeskVersions, rollout, sensorUpdates, toolUpdates, signOut, twoFactor, login, guard, proxies, notifier, brand, queue, geo, tools, returns, mcp, startDelay, defender, own, catalogs, ways, ai);

    private static List<SettingEntry> Build(Agents.ServerAddresses addresses, Workflows.WorkflowInboxStore inbox, OfflineSettings offline, InventorySettings inventory, InventorySync sync, PublicIpSettings publicIp, RebootRules reboots, LogRetention retention, AgentLogs agentLogs, VulnFeeds feeds, VulnScans scans, ScanPlans plans,
        Community.CommunitySettings community, InterfaceSettings interfaces, PasswordRules passwords, ChatRules chat, LocalGroups.GroupRules groups, RemoteRules remote, RustDeskService rustDesk, RustDeskVersions rustDeskVersions, AgentRollout rollout, Sensors.SensorUpdates sensorUpdates, ToolUpdates toolUpdates, SignOutSettings signOut, TwoFactorSettings twoFactor, LoginRules login, AccessGuard guard, ProxySettings proxies, Notifications.Notifier notifier, Branding.BrandSettings brand, Queue.QueueSettings queue, Geo.GeoData geo, Background.ToolSettings tools, AutomaticReturn returns, Api.McpRules mcp, Checks.StartDelay startDelay, Defender.DefenderRules defender, OwnPackages.OwnSettings own, Packages.CatalogPlan catalogs, SignIn.SignInWays ways, Ai.AiStore ai)
    {
        var list = new List<SettingEntry>();
        void Page(string path, string permission, params (string Title, string Control, string Words, Func<object?>? Value)[] entries)
            => list.AddRange(entries.Select(e => new SettingEntry(e.Title, path, e.Control, permission, e.Words, e.Value)));

        Page("/settings/branding", Permissions.SettingsBrandingView,
            ("Name der Weboberfläche", "name", "Firma Titel Browser-Tab White Label eigene Marke", () => brand.Name),
            ("Akzentfarbe", "color", "Farbe Design Firmenfarbe White Label", () => brand.Texts.Color is { Length: > 0 } color ? color.ToUpperInvariant() : "Bastion"),
            ("Hintergrund im dunklen Design", "backDark", "Hintergrundfarbe Farbe Design White Label dunkel Dark Mode", () => brand.Texts.BackDark is { Length: > 0 } color ? color.ToUpperInvariant() : "Bastion"),
            ("Hintergrund im hellen Design", "backLight", "Hintergrundfarbe Farbe Design White Label hell Light Mode", () => brand.Texts.BackLight is { Length: > 0 } color ? color.ToUpperInvariant() : "Bastion"),
            ("Eigenes Logo", "Logo", "Firmenlogo Symbol Favicon Bild hochladen White Label", null));
        Page("/settings/branding?tab=agent", Permissions.SettingsBrandingView,
            ("Titel des Agent-Fensters", "agentTitle", "Fenstertitel Name Tooltip Verknüpfung", () => brand.Texts.AgentTitle is { Length: > 0 } title ? title : Branding.BrandSettings.DefaultAgentTitle),
            ("Symbol neben der Uhr", "Symbol neben der Uhr", "Tray Taskleiste Icon Agent eigenes Logo", null));
        Page("/settings/branding?tab=login", Permissions.SettingsBrandingView,
            ("Bild der Anmeldeseite", "Vorschau", "Hintergrundbild Login", null),
            ("Deckkraft des Anmeldefensters", "opacity", "Login durchsichtig Transparenz", () => $"{brand.Texts.Opacity} %"));
        Page("/settings/language", Permissions.SettingsLanguageView,
            ("Zeitzone", "timezone", "Uhrzeit Datum", () => ServerTimeZone.Current.Replace('_', ' ')),
            ("Sprache der Weboberfläche", "language", "Language English Englisch Deutsch Übersetzung", null),
            ("Datum und Uhrzeit", "dates", "Format Schreibweise Datumsformat Zeitformat", null),
            ("Sprachdateien", "Sprachdateien", "JSON hochladen herunterladen Übersetzung fehlende Texte", null),
            ("Abweichende Zeitzone für Zeitpläne", "Abweichende Zeitzone für Zeitpläne", "Kunde Standort Gerät Uhrzeit", null));
        Page(SettingsMenu.Users, Permissions.UsersView,
            ("Benutzer anlegen und bearbeiten", "Benutzer", "Konten Konto Techniker Rolle vergeben Kennwort Passwort zurücksetzen", null));
        Page(SettingsMenu.Logins, Permissions.UsersViewLogins,
            ("Anmeldungen und Fehlversuche", "Anmeldungen", "Login Protokoll IP-Adresse bestätigen", null));
        Page("/settings/signin", Permissions.SettingsSigninView,
            ("Abmelden, wenn der Browser geschlossen wird", "close", "Automatisch abmelden Sitzung Tab", () => signOut.Current.Close),
            ("Abmelden, wenn der PC gesperrt wird", "lockPc", "Automatisch abmelden Sitzung Bildschirmsperre", () => signOut.Current.Lock),
            ("Abmelden ohne Eingabe nach", "minutes", "Automatisch abmelden Sitzung Zeit Inaktivität unbegrenzt", () => signOut.Current.TimeText),
            ("2FA ist Pflicht für", "mode", "Zwei-Faktor Authenticator Passkey erzwingen Sicherheit neue Benutzer alle", () => twoFactor.Mode switch { "all" => "Alle", "new" => "Neue Benutzer", _ => "Niemanden" }),
            ("Konto sperren nach Fehlversuchen", "attempts", "Kontosperre Lockout falsches Kennwort Passwort Anzahl", () => login.Current.Attempts == 0 ? "Nie" : $"{login.Current.Attempts} Fehlversuche"),
            ("Dauer der Kontosperre", "lockMinutes", "Lockout Freigabe entsperren", () => login.Current.Minutes == 0 ? "Bis zur Freigabe" : AccessRules.Span(login.Current.Minutes)),
            ("Mindestlänge der Kennwörter", "minLength", "Kennwortregeln Passwort Richtlinie Großbuchstaben Zahlen Sonderzeichen", () => $"{login.Current.Demand.MinLength} Zeichen"),
            ("Fehlgeschlagene Anmeldungen melden", "alerts", "Nachricht Telegram E-Mail Webhook Alarm Sperre", () => login.Current.Alerts switch { LoginRules.AlertsOff => "Nichts", LoginRules.AlertsLocks => "Nur Sperren", _ => "Fehlversuche und Sperren" }),
            ("Passwort vergessen", "reset", "Kennwort zurücksetzen Link E-Mail", () => ways.Current.Reset),
            ("Öffentliche Adresse für Passkeys", "address", "WebAuthn Domain RP-ID", () => login.Current.Address.Length > 0 ? login.Current.Address : "Automatisch"),
            ("In andere Seiten einbetten", "embed", "iframe Rahmen Dashboard Clickjacking", () => login.Current.Embed.Length > 0));
        Page("/settings/sso", Permissions.SettingsSsoView,
            ("Anbieter für Single Sign-on", "Anmeldung mit Kennwort", "Single Sign-on SSO OpenID Entra Microsoft Google GitHub SAML LDAP Active Directory", null),
            ("Nur noch Single Sign-on", "closed", "Anmeldung mit Kennwort sperren Passwort Passkey Notfall-Konto", () => ways.Current.Closed));
        Page("/settings/address", Permissions.SettingsAddressView,
            ("Hauptadresse", "main", "URL Domain Server Umzug BASTION_PUBLIC_URL", () => addresses.Main),
            ("Zweite Adresse", "second", "URL Domain alternativ Ausweichadresse Umzug tauschen", () => addresses.Second));
        Page("/settings/certificate", Permissions.SettingsCertificateView,
            ("Eigenes Zertifikat hochladen", "file", "HTTPS TLS SSL PFX PEM Schlüssel", null),
            ("Zertifikat von Let's Encrypt", "way", "HTTPS TLS SSL ACME DNS-Challenge Wildcard Cloudflare Hetzner IONOS netcup", null));
        Page("/settings/workflows", Permissions.SettingsWorkflowsView,
            ("E-Mails starten Workflows", "mail", "Postfach IMAP Microsoft 365 Auslöser Mail", () => inbox.Current.Mail),
            ("Freigaben über Telegram", "telegram", "Workflow zustimmen Bot Handy", () => inbox.Current.Telegram));
        Page("/settings/ai", Permissions.SettingsAiView,
            ("KI-Chat", "enabled", "Künstliche Intelligenz Assistent Claude OpenAI ChatGPT Gemini Ollama einschalten", () => ai.Current.Enabled),
            ("Internetsuche der KI", "web", "KI-Chat Web googeln Fehlercodes", () => ai.Current.Web),
            ("Fragen je Benutzer und Tag", "daily", "KI-Chat Grenze Kosten Limit", () => ai.Current.Daily == 0 ? "Ohne Grenze" : $"{ai.Current.Daily}"),
            ("Unterhaltungen mit der KI aufbewahren", "days", "KI-Chat löschen Tage", () => $"{ai.Current.Days} Tage"),
            ("Papierkorb für Unterhaltungen mit der KI", "trashDays", "KI-Chat gelöscht wiederherstellen Tage", () => $"{ai.Current.TrashDays} Tage"),
            ("Grenze je Benutzer im Monat", "monthlyUser", "KI-Chat Kosten Euro Verbrauch Limit", () => ai.Current.MonthlyUser == 0 ? "Ohne Grenze" : $"{ai.Current.MonthlyUser:0} €"),
            ("Grenze für alle zusammen im Monat", "monthlyAll", "KI-Chat Kosten Euro Verbrauch Limit", () => ai.Current.MonthlyAll == 0 ? "Ohne Grenze" : $"{ai.Current.MonthlyAll:0} €"),
            ("Änderungen ohne Rückfrage", "on", "KI-Chat Freigabe Plan bestätigen direkt sofort", () => ai.Current.Direct));
        Page("/settings/access", Permissions.SettingsAccessView,
            ("Aus welchen Ländern man Zugriff hat", "countryMode", "Länderregel Land GeoIP Länder sperren erlauben Geoblocking", () => guard.Rules.CountryMode switch { AccessRules.Allow => "Nur bestimmte", AccessRules.Block => "Außer bestimmten", _ => "Alle" }),
            ("Erlaubt-Liste für Adressen", "allowList", "IP Whitelist Allowlist Ausnahme DynDNS Hostname", () => $"{AccessRules.Lines(guard.Rules.AllowList).Count()} Einträge"),
            ("Nur Adressen aus der Erlaubt-Liste zulassen", "onlyAllowed", "IP Whitelist Allowlist", () => guard.Rules.OnlyAllowed),
            ("Adresse automatisch sperren nach", "attempts", "IP Fehlversuche Brute Force fail2ban Sperre", () => guard.Rules.Attempts == 0 ? "Nie" : $"{guard.Rules.Attempts} Fehlversuche"),
            ("Sperrliste für Adressen", "Sperrliste", "IP Blacklist Blocklist sperren aufheben", () => $"{guard.Blocks.Count} gesperrt"),
            ("Reverse Proxy vertrauen", "proxyList", "Caddy nginx Traefik X-Forwarded-For vertraute Proxys Adresse", () => proxies.Any),
            ("Länder-Datenbank automatisch laden", "auto", "GeoIP DB-IP Zeitplan aktualisieren Uhrzeit", () => geo.Timing.Auto));
        Page("/settings/api", Permissions.Any.ApiManage,
            ("API-Keys", "API-Keys", "Schlüssel Token REST Schnittstelle Zugang n8n Home Assistant Skript Automatisierung", null),
            ("Swagger", "REST-API", "REST Schnittstelle OpenAPI Dokumentation openapi.json", null),
            ("KI-Assistenten verbinden", "MCP-Server", "MCP Claude ChatGPT Cursor KI AI Assistent Connector Model Context Protocol", null),
            ("KI-Programme über die Anmeldung verbinden", "Verbundene Programme", "OAuth Claude ChatGPT Gemini Zugriff trennen umbenennen Name erlauben Connector ohne Plan ändern", () => mcp.Current.On));
        Page("/settings/notifications?tab=kanaele", Permissions.SettingsNotificationsView,
            ("Über Telegram benachrichtigen", "telegram", "Bot Token Chat Nachricht", () => notifier.Settings.Telegram),
            ("Per E-Mail benachrichtigen", "mail", "SMTP Mailserver Nachricht", () => notifier.Settings.Mail),
            ("Per Webhook benachrichtigen", "webhook", "Slack Discord Mattermost n8n Teams JSON", () => notifier.Settings.Webhook),
            ("Über Microsoft 365 benachrichtigen", "graph", "Graph OAuth Entra ID Azure Exchange Outlook Mail.Send", () => notifier.Settings.Graph),
            ("Über Apprise benachrichtigen", "apprise", "Discord ntfy Pushover Gotify Signal Matrix Teams", () => notifier.Settings.Apprise),
            ("Ersatzkanal", "fallback", "Ausfall Kanal zweiter Weg", () => notifier.Settings.Fallback.Length > 0));
        Page("/settings/notifications?tab=ruhe", Permissions.SettingsNotificationsView,
            ("Benachrichtigungen zusammenfassen", "collect", "Sammeln Flut viele Alarme bündeln", null),
            ("Ruhezeiten", "quiet", "Nacht Wochenende Feierabend still nur Kritisches Sammelnachricht", null),
            ("Standort nicht erreichbar", "site", "Ausfall Internet alle Geräte offline eine Nachricht", null),
            ("Erinnerung an offene Alarme", "remind", "kritisch erneut wiederholen", null));
        Page("/settings/monitoring?tab=services", Permissions.SettingsMonitoringView,
            ("Dienste vom Dienste-Check ausnehmen", "entries", "Ausgenommene Dienste ignorieren Windows-Dienst", null));
        Page("/settings/monitoring?tab=availability", Permissions.SettingsMonitoringView,
            ("Verfügbarkeit von Workstations und Notebooks anzeigen", "showAvailability", "Arbeitszeit Betriebsrat Datenschutz Verlauf ausblenden", null),
            ("Zeitraum der Verfügbarkeit", "hours", "Zeitstrahl Zeitleiste Stunden Tage Verlauf Prozent", null));
        Page("/settings/map", Permissions.SettingsMapView,
            ("Ort über die Adresse bestimmen", "address", "karte postleitzahl plz standort", () => geo.Rules.Address), ("Ort über die öffentliche IP bestimmen", "ip", "karte geoip ungefähr", () => geo.Rules.Ip),
            ("Notebooks unterwegs", "roaming", "karte ort laptop mobil", () => geo.Rules.Roaming), ("Straßen von OpenStreetMap", "streets", "karte straßenkarte osm", () => geo.Rules.Streets), ("Internetanbieter zur öffentlichen IP zeigen", "provider", "isp provider asn telekom netz", () => geo.Rules.Provider), ("Ortsdatenbank", "Ortsdatenbank", "karte dbip geonames postleitzahlen aktualisieren", null));
        Page("/settings/community", Permissions.SettingsCommunityView,
            ("GitHub-Konto dieses Bastion", "GitHub-Konto dieses Bastion", "teilen verbinden anmelden", null), ("Benutzer dürfen ihr eigenes GitHub-Konto verbinden", "own", "teilen", () => community.OwnAccounts), ("Liste von GitHub holen", "minutes", "abgleich aktualisieren abstand", null), ("Eigene Sammlungen", "Eigene Sammlungen", "Repository privat Lese-Token", null));
        Page("/settings/network", Permissions.SettingsNetworkView,
            ("Gerätekategorien", "Gerätekategorien", "Netzwerkgeräte Gerätetyp Symbol Farbe Icon", null));
        Page("/settings/network?tab=ports", Permissions.SettingsNetworkView,
            ("Ports für den Netzwerkscan", "ports", "Netzwerk scannen", null));
        Page("/settings/monitoring", Permissions.SettingsMonitoringView,
            ("Gerät offline: Warnung nach", "warn", "Alarm Frist", () => Minutes(offline.Current.WarnAfter)),
            ("Gerät offline: Störung nach", "fault", "Alarm Frist", () => Minutes(offline.Current.FaultAfter)),
            ("Neustart ausstehend: was zählt", "reasons", "Reboot", () => $"{RebootRules.All.Count - reboots.Ignored.Count} von {RebootRules.All.Count}"));
        Page("/settings/inventory", Permissions.SettingsInventoryView,
            ("Inventar melden", "minutes", "Inventarisierung Intervall", () => InventorySettings.Text(inventory.Minutes)),
            ("Voller Inventar-Abgleich", "full", "Inventarisierung Delta Änderungen vollständig Uhrzeit nachholen", () => sync.Plan.Text),
            ("Öffentliche IP im Internet abfragen", "on", "Adresse", () => publicIp.Enabled),
            ("Vorgemerkte Aufträge verfallen nach", "days", "Offline Warteschlange nachholen später ausführen", () => Queue.QueueSettings.DaysText(queue.Days)),
            ("Alten Eintrag nach Neuinstallation automatisch übernehmen", "Agent neu installiert", "Agent deinstalliert neu installiert wiedererkennen Gerät früherer Eintrag doppelt", () => returns.Enabled));
        Page("/settings/vulnerabilities", Permissions.SettingsVulnerabilitiesView,
            ("Schwachstellen-Daten laden", "on", "CVE Sicherheit", () => feeds.Enabled),
            ("Nach neuen CVEs suchen", "hours", "Schwachstellen Sicherheit Intervall", () => VulnFeeds.HoursText(feeds.Hours)),
            ("Geräte auf Schwachstellen scannen", "every", "Schwachstellenscan Sicherheit CVE täglich Häufigkeit Intervall Zeitplan Zeitfenster feste Uhrzeit nachholen nachts", () => plans.Global.Text),
            ("Programme ohne Installation und Setup-Dateien suchen", "files", "Schwachstellenscan Schwachstellen portable Ordner", () => scans.Files),
            ("Gleichzeitige Scans", "parallel", "Schwachstellenscan Schwachstellen Anzahl", () => scans.Parallel.ToString(CultureInfo.InvariantCulture)));
        Page("/settings/data", Permissions.SettingsDataView,
            [.. LogRetention.Areas.Select(a => ($"{a.Label} aufbewahren", $"days[{a.Key}]", "Aufbewahrung Frist löschen Verlauf", (Func<object?>?)(() => LogRetention.Text(retention.Days(a.Key))))),
            ("Speicherplatz", "Speicherplatz", "Datenbank Volume Größe", null),
            ("Agent-Logs auf dem Server speichern", "logs", "Protokoll Agent offline", () => agentLogs.On),
            ("Agent-Logs: höchstens je Gerät", "size", "Protokoll Größe Speicherplatz", () => $"{agentLogs.MegaBytes} MB")]);
        Page("/settings/package-storage", Permissions.SettingsStorageView,
            ("Speicherorte für eigene Pakete", "Speicherorte", "Paketspeicher S3 SMB NFS SFTP FTPS WebDAV NAS Cloud lokal umziehen", null),
            ("Größte Datei eigener Pakete", "maxFile", "Paketspeicher Upload Grenze Installationsdatei", () => $"{own.Limits.MaxFile} GB"),
            ("Platz für Pakete im lokalen Speicher", "localMax", "Paketspeicher Grenze Speicherplatz", () => own.Limits.LocalMax == 0 ? "Unbegrenzt" : $"{own.Limits.LocalMax} GB"),
            ("Freier Platz, der immer bleibt", "keepFree", "Paketspeicher Speicherplatz Reserve", () => $"{own.Limits.KeepFree} GB"),
            ("Alte Versionen eigener Pakete löschen", "keepDays", "Paketspeicher Aufbewahrung aufräumen", () => own.Limits.KeepDays == 0 ? "Nie" : LogRetention.Text(own.Limits.KeepDays)),
            ("Letzte Versionen eigener Pakete behalten", "keepVersions", "Paketspeicher Aufbewahrung aufräumen Anzahl", () => own.Limits.KeepVersions == 1 ? "Nur die neueste" : $"Die letzten {own.Limits.KeepVersions}"),
            ("Gleichzeitige Downloads eigener Pakete", "downloads", "Paketspeicher Geräte laden Bandbreite Leitung", () => own.Limits.Downloads == 0 ? "Unbegrenzt" : own.Limits.Downloads.ToString(CultureInfo.InvariantCulture)),
            ("Zwischenspeicher für eigene Pakete", "cache", "Paketspeicher Cache Server", () => own.Limits.Cache == 0 ? "Aus" : $"{own.Limits.Cache} GB"));
        Page("/security", Permissions.SettingsVulnerabilitiesView,
            ("Ordner beim Schwachstellen-Scan ignorieren", "#vorgaben", "Schwachstellenscan ausnehmen Ausnahme Pfad überspringen", null));
        Page("/security/defender", Permissions.ServicesViewDefender,
            [.. Shared.Contracts.DefenderSettings.All.Where(s => s.Group != "asr").Select(s => ($"Windows Defender: {s.Title}", "#konfiguration", $"Virenscanner Virenschutz Antivirus Microsoft {s.Name}", (Func<object?>?)(() => defender.Global.Values.TryGetValue(s.Key, out var v) ? s.Say(v) : "Nicht vorgegeben")))]);
        Page("/settings/agent-interface", Permissions.SettingsAgentuiView,
            ("Agent-Fenster anzeigen", "enabled", "Symbol Taskleiste Benutzer", () => interfaces.Global.Enabled),
            ("Agent-Fenster auch auf Servern", "servers", "", () => interfaces.Global.Servers),
            ("Agent-Fenster auf Terminalservern", "terminals", "RDS", () => interfaces.Global.Terminals),
            ("Agent-Symbol immer in der Taskleiste zeigen", "pinned", "Systray Infobereich Pfeil Uhr", () => interfaces.Global.Pinned),
            ("Verknüpfung zum Agent-Fenster auf dem Desktop", "desktop", "Agent-Oberfläche Symbol öffentlicher Desktop", () => interfaces.Global.Desktop),
            ("Verknüpfung zum Agent-Fenster im Startmenü", "startMenu", "Agent-Oberfläche Symbol Windows", () => interfaces.Global.StartMenu),
            ("Benutzer dürfen System-Updates installieren", "userUpdates", "Windows Updates", () => interfaces.Global.UserUpdates),
            ("Sichtbare Bereiche im Agent-Fenster", "sections", "Reihenfolge", () => $"{interfaces.Global.Sections.Count} von {Shared.Contracts.InterfaceSections.All.Count}"));
        Page("/settings/admin-passwords", Permissions.SettingsPasswordsView,
            ("Admin-Kennwörter verwalten", "enabled", "Passwort Passwörter LAPS lokaler Administrator", () => passwords.Global.Enabled),
            ("Konto für Admin-Kennwörter", "mode", "Passwort bastion-admin Administrator", () => passwords.Global.AccountText),
            ("Admin-Kennwörter regelmäßig wechseln", "days", "Passwort rotieren", () => Every(passwords.Global.Days)),
            ("Admin-Kennwort nach dem Ansehen wechseln", "hours", "Passwort rotieren", () => PasswordRule.HoursText(passwords.Global.Hours)),
            ("Grund beim Ansehen eines Admin-Kennworts", "askReason", "Passwort Begründung", () => passwords.Global.AskReason),
            ("Admin-Konto bei der Windows-Anmeldung ausblenden", "hide", "Anmeldebildschirm verstecken bastion-admin", () => passwords.Global.Hide),
            ("Admin-Konto nur bei Bedarf aktiv", "onDemand", "deaktivieren freigeben bastion-admin", () => passwords.Global.OnDemand),
            ("Admin-Konto ohne Verbindung freigeben", "offlineMinutes", "Notfall offline", () => passwords.Global.OfflineMinutes == 0 ? "Nie" : $"Nach {PasswordRule.MinutesText(passwords.Global.OfflineMinutes)}"),
            ("Länge der Admin-Kennwörter", "length", "Passwort Zeichen", () => $"{passwords.Global.Length} Zeichen"));
        Page("/infrastructure/groups", Permissions.LocalGroupsManageView,
            ("Wer lokaler Administrator oder Benutzer sein darf", "#regeln", "Administratoren Benutzer Gruppe Mitglieder Admin-Rechte entziehen", () => groups.Global.ModeText));
        Page("/settings/chat", Permissions.SettingsChatView,
            ("Chat verwenden", "enabled", "Nachrichten Benutzer schreiben", () => chat.Global.Enabled),
            ("Benutzer dürfen selbst schreiben", "selfWrite", "Chat Nachrichten", () => chat.Global.SelfWrite),
            ("Chat auf Terminalservern", "terminals", "RDS", () => chat.Global.Terminals),
            ("Name des Technikers im Chat zeigen", "showName", "", () => chat.Global.ShowName),
            ("Name deiner Firma im Chat", "provider", "Support Absender", () => chat.Global.Provider is { Length: > 0 } name ? name : "Support"),
            ("Automatische Antwort im Chat", "reply", "Text Abwesenheit", () => chat.Global.Reply.Length > 0),
            ("Automatische Antwort im Chat wieder nach", "replyMinutes", "Abwesenheit offene Unterhaltung Minuten", () => ChatRule.ReplyText(chat.Global.ReplyMinutes)),
            ("Rückmeldung an den Benutzer bei „Erledigt“ im Chat", "doneNotice", "Chat abgeschlossen fertig Nachricht", () => chat.Global.DoneNotice),
            ("Benutzer dürfen im Chat Dateien schicken", "userFiles", "Bilder Anhang Anhänge", () => chat.Global.UserFiles),
            ("Größte Datei im Chat", "fileMb", "Bilder Anhang Megabyte", () => $"{chat.Global.FileMb} MB"));
        Page("/settings/sensors", Permissions.SettingsSensorsView,
            ("Sensor-Updates automatisch installieren", "automatic", "Freigabe verteilen Autoupdate Sensoren", () => sensorUpdates.Settings.Order.Automatic),
            ("Reihenfolge der Sensor-Updates", "Reihenfolge", "Testgeräte Wartezeit Stufen Zuweisung", null),
            ("Paketquelle für Sensor-Updates", "Paketquelle", "GitHub Repository suchen Intervall", null),
            ("Sensoren für die Überwachung", "Verfügbare Sensoren", "Sensor Katalog Versionen Checks Monitoring Ping hochladen freigeben Testgeräte GitHub", null),
            ("Eigene Standardwerte je Sensor", "Verfügbare Sensoren", "Vorgabe Default Grenzwerte Takt Intervall Check neue Checks", null));
        Page("/settings/sensors?tab=ausfuehrung", Permissions.SettingsSensorsView,
            ("Checks nach dem Gerätestart ausführen", "minutes", "Wartezeit Neustart Hochfahren Booten Verzögerung Dienste warten Minuten später Karenzzeit reboot restart boot startup delay", () => Checks.StartDelay.Text(startDelay.Minutes)));
        Page("/settings/checks", Permissions.ChecksView,
            ("Alle Checks mit Verwendung", "Alle Checks", "Monitoring Überwachung Übersicht Geräte Pakete wo verwendet", null),
            ("Papierkorb für gelöschte Checks", "#papierkorb", "wiederherstellen zurückholen gelöscht endgültig löschen Check", null));
        Page("/settings/mibs", Permissions.SettingsMibsView, ("MIB-Dateien für Netzwerkgeräte", "Hochgeladene MIBs", "SNMP OID Namen Werte Hersteller hochladen Symbole", null),
            ("MIBs der Hersteller herunterladen", "MIBs der Hersteller", "SNMP Link Download Synology QNAP Cisco", null));
        Page("/settings/remote", Permissions.SettingsRemoteView,
            ("Fernwartung: Zugriff auf Workstations und Macs", "access", "Frage Zustimmung unbeaufsichtigt", () => Access(remote.Global.Access)),
            ("Fernwartung: Zugriff auf Server", "serverAccess", "Frage Zustimmung unbeaufsichtigt", () => Access(remote.Global.ServerAccess)),
            ("Wartezeit auf die Zustimmung", "seconds", "Frage Fernwartung", () => $"{remote.Global.Seconds} Sekunden"),
            ("Ohne Abfrage verbinden, wenn niemand angemeldet ist", "nobody", "Fernwartung", () => remote.Global.Nobody),
            ("Meldung am Gerät, solange jemand verbunden ist", "notice", "Fernwartung Hinweis", () => remote.Global.Notice),
            ("Desktop entschlacken bei der Fernwartung erlauben", "declutter", "Hintergrundbild Animationen", () => remote.Global.Declutter == true),
            ("Server nach der Fernwartung sperren", "lockServer", "Sperrbildschirm Sitzung", () => remote.Global.LockServer == true),
            ("Dem Benutzer die Dauer der Fernwartung zeigen", "showDuration", "Minuten Meldung", () => remote.Global.ShowDuration == true),
            ("Tools im Hintergrundmodus aktualisieren", "toolDays", "Sysinternals NirSoft Werkzeuge Updates neue Fassung Abstand", () => Background.ToolSettings.Text(tools.Days)));
        // Je Funktion ein Treffer, er springt zur ersten Spalte.
        Page("/settings/remote", Permissions.SettingsRemoteView, [.. RemoteFunctions.All.Select(f => ($"{f.Label} erlauben", "fn." + RemoteFunctions.Of(f.Groups[0], f.Key), $"Erlaubte Funktionen sperren Regel {f.Hint}",
            (Func<object?>)(() => RemoteFunctions.Groups.Where(g => f.Groups.Contains(g.Key)).All(g => remote.Global.Allow?.ContainsKey(RemoteFunctions.Of(g.Key, f.Key)) != true))))]);
        Page("/settings/rustdesk", Permissions.SettingsRustdeskView,
            ("RustDesk benutzen", "enabled", "Fernwartung", () => rustDesk.Global.Enabled),
            ("Server für RustDesk", "server", "Adresse Schlüssel eigener", () => rustDesk.Global.Official ? "Offizieller Server" : "Eigener Server"),
            ("Zugriff wie bei der Fernwartung", "sameAsRemote", "RustDesk Kennwort Zustimmung", () => rustDesk.SameAsRemote),
            ("RustDesk: Zugriff auf Workstations und Macs", "access", "Kennwort Zustimmung", () => Access(rustDesk.Global.Access)),
            ("RustDesk: Zugriff auf Server", "serverAccess", "Kennwort Zustimmung", () => Access(rustDesk.Global.ServerAccess)),
            ("RustDesk automatisch aktualisieren", "auto", "Updates", () => rustDeskVersions.State.Auto));
        Page("/settings/agent-version", Permissions.AgentsReleaseView,
            ("Agent-Updates automatisch installieren", "automatic", "Freigabe verteilen", () => rollout.Settings.Automatic),
            ("Reihenfolge der Agent-Updates", "Reihenfolge", "Testgeräte Wartezeit Stufen", null),
            ("Paketquelle für Agent-Updates", "Paketquelle", "GitHub Repository", null));
        Page("/settings/agent-tools", Permissions.AgentsReleaseView,
            ("PowerShell 7 und ffmpeg automatisch aktualisieren", "automatic", "Freigabe verteilen Update pwsh Zusatzprogramme", () => toolUpdates.Settings.Order.Automatic),
            ("PowerShell 7 und ffmpeg aus dem Internet laden", "internet", "Webservice Download Microsoft Quelle Bandbreite", () => toolUpdates.Settings.Internet),
            ("Reihenfolge für PowerShell 7 und ffmpeg", "Reihenfolge", "Testgeräte Wartezeit Stufen Zuweisung", null),
            ("Nach neuen Versionen von PowerShell 7 und ffmpeg suchen", "Paketquelle", "GitHub Intervall Abstand", null));
        Page("/settings/extensions", Permissions.AgentsReleaseExtensionsView, ("Erweiterungen von GitHub holen", "Von GitHub holen", "Addon Repository hochladen", null));
        Page("/settings/maintenance", Permissions.SystemMaintainView,
            ("Bastion sichern", "Sicherungen von Bastion", "Backup Datensicherung erstellen herunterladen einspielen wiederherstellen Umzug", null),
            ("Notfallblatt für einen Totalausfall", "Notfallblatt", "PDF Ausfall Disaster Recovery wiederherstellen Anleitung drucken Notfall", null),
            ("Bastion aktualisieren", "Updates", "Update neue Version suchen installieren Docker Container Image PostgreSQL", null),
            ("Bastion neu starten", "Wartung", "Neustart Container Server", null),
            ("Protokolle von Bastion und PostgreSQL", "Protokolle", "Log Logs Container Docker Datenbank Fehler live", null));
        Page("/settings/package-catalogs", Permissions.SettingsCatalogsView,
            ("Paketkataloge neu holen", "Abruf", "Paketkatalog Abstand Intervall Stunden aktualisieren WinGet Homebrew APT DNF Mac Linux", () => Packages.CatalogPlan.Sources.Select(catalogs.Hours).Distinct().ToList() is [var hours] ? Packages.CatalogPlan.Text(hours) : "Je Quelle verschieden"));
        Page("/settings/package-sources", Permissions.AgentsReleaseSourcesView, ("Reihenfolge der Paketquellen", "Reihenfolge", "Software installieren Winget", null));
        Page("/settings/tags", Permissions.TagsManageView, ("Alle Tags mit Farbe und Verwendung", "Alle Tags", "Schild Schlagwort Etikett umbenennen löschen vergeben Farbe", null));
        Page("/settings/fields", Permissions.CustomFieldsManageView, ("Eigene Felder und Kategorien", "Felder", "Feld anlegen Vererben Nur bei Pflichtfeld Auswahlliste Skript CSV importieren", null));
        return list;
    }
}
