using Bastion.Server.Users;

namespace Bastion.Server.Search;

/// <summary>Ein Weg auf eine Seite der Einstellungen und das Recht dafür. Reiter mit eigenem Recht haben je einen.</summary>
public sealed record SettingsWay(string Path, string Permission);

/// <param name="Words">Frühere Namen und andere Wörter, unter denen man die Seite sucht.</param>
/// <param name="Ways">Das Menü führt auf den ersten, den der Benutzer sehen darf.</param>
public sealed record SettingsPage(string Title, string Icon, string Words, params SettingsWay[] Ways)
{
    public string? Href(EffectiveAccess access) => Ways.FirstOrDefault(w => access.HasGlobal(w.Permission))?.Path;
    public bool Covers(string path) => Ways.Any(w => path.Equals(w.Path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(w.Path + "/", StringComparison.OrdinalIgnoreCase));
}

/// <param name="Hint">Ein Satz für die Übersicht.</param>
public sealed record SettingsGroup(string Title, string Hint, string Icon, params SettingsPage[] Pages);

/// <summary>Eine Seite, die man in den Einstellungen sucht, die aber woanders steht (ab 0.98.0).</summary>
/// <param name="Permission">Leer: darf jeder.</param>
public sealed record OutsidePage(string Area, string Title, string Path, string Permission, string Words = "")
{
    public string Name => Title.Length == 0 ? Area : $"{Area} › {Title}";
    public bool May(EffectiveAccess access) => Permission.Length == 0 || access.HasAny(Permission);
}

/// <summary>
/// Gliederung der Einstellungen (ab 0.97.0): Menü, Übersicht, Pfad oben und Suche lesen alle diese Liste.
/// Eine neue Seite ist hier eine Zeile, ein Test prüft, dass keine fehlt.
/// </summary>
public static class SettingsMenu
{
    public const string Home = "/settings";
    public const string HomeIcon = "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z";
    public const string Maintenance = "/settings/maintenance", AgentVersion = "/settings/agent-version", Users = "/settings/users", Logins = Users + "/logins";

    private static SettingsPage Page(string title, string path, string icon, string words, string permission) => new(title, icon, words, new SettingsWay(path, permission));

    public static readonly IReadOnlyList<SettingsGroup> Groups =
    [
        new("Allgemein", "Sprache, Zeitzone, dein Logo, Community und eigene Felder.", "M4 7h9M17 7h3M4 17h3M11 17h9M15 5a2 2 0 1 0 0 4 2 2 0 0 0 0-4zM9 15a2 2 0 1 0 0 4 2 2 0 0 0 0-4z",
            Page("Sprache & Zeit", "/settings/language", "M4 6h9M8.5 4v2M11 6c-1 4-4 7-7 8M6 9c1 2 3 4 6 5M12 20l4.5-10L21 20M13.7 16.5h5.6", "Zeitzone Übersetzung Datum", Permissions.SettingsLanguageView),
            Page("Community", "/settings/community", "M9 5a3.5 3.5 0 1 0 0 7 3.5 3.5 0 0 0 0-7zM3 20c0-4 3-6 6-6s6 2 6 6M16 5.5a3 3 0 0 1 0 6M17 14c2.5.5 4 2.5 4 6", "GitHub Konto teilen Sammlung", Permissions.SettingsCommunityView),
            Page("Branding", "/settings/branding", "M12 3a9 9 0 1 0 0 18c1.2 0 1.9-.9 1.9-1.9 0-1.3-1.1-1.6-1.1-2.7 0-1 .8-1.6 1.8-1.6H17a4 4 0 0 0 4-4C21 6.4 17 3 12 3zM7.5 12h.01M9.5 8h.01M14.5 8h.01", "Logo Farbe Name Design", Permissions.SettingsBrandingView),
            new("Felder & Tags", "M4 6h16M4 12h16M4 18h10", "Eigene Felder Kategorien", new("/settings/fields", Permissions.CustomFieldsManageView), new("/settings/tags", Permissions.TagsManageView))),
        new("Sicherheit & Zugang", "Wer sich anmelden darf, von wo aus und mit welchen Rechten.", "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7zM9 12l2 2 4-4",
            // Bis 0.97.2 standen die Benutzer in der Seitenleiste. Die Anmeldungen sind dort ein Reiter.
            new("Benutzer", "M9 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM2 21a7 7 0 0 1 14 0M16 4a4 4 0 0 1 0 8M22 21a7 7 0 0 0-4-6.3", "Konten Konto anlegen Techniker Rolle vergeben", new(Users, Permissions.UsersView), new(Logins, Permissions.UsersViewLogins)),
            Page("Anmeldung", "/settings/signin", "M15 4h3a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-3M4 12h10M10 8l4 4-4 4", "Login Kontosperre Passwort Kennwortregeln 2FA Zwei-Faktor", Permissions.SettingsSigninView),
            Page("Single Sign-on", "/settings/sso", "M15 7a4 4 0 1 0-3.9 5L4 19v2h3v-2h2v-2h2l1.6-1.6A4 4 0 0 0 15 7zM16.5 6.5h.01", "SSO OpenID Entra Microsoft Google GitHub SAML LDAP Active Directory Keycloak Authentik Notfall-Konto", Permissions.SettingsSsoView),
            Page("Zugriff", "/settings/access", "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM3 12h18M12 3c2.5 2.5 3.8 5.6 3.8 9s-1.3 6.5-3.8 9c-2.5-2.5-3.8-5.6-3.8-9s1.3-6.5 3.8-9z", "Länder IP-Adressen Sperren Reverse Proxy", Permissions.SettingsAccessView),
            Page("Rollen & Rechte", "/settings/roles", "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7zM9 12l2 2 4-4", "Berechtigungen Gruppen Benutzer", Permissions.UsersViewRoles),
            Page("KI-Chat", "/settings/ai", "M12 3l1.8 4.7L18.5 9.5 13.8 11.3 12 16l-1.8-4.7L5.5 9.5l4.7-1.8zM19 15l.8 2.2L22 18l-2.2.8L19 21l-.8-2.2L16 18l2.2-.8z", "Künstliche Intelligenz Assistent Claude OpenAI ChatGPT Gemini Mistral OpenRouter Ollama LM Studio Modell Schlüssel", Permissions.SettingsAiView),
            Page("API & MCP", "/settings/api", "M8 7l-5 5 5 5M16 7l5 5-5 5M13.5 4l-3 16", "API-Key Schnittstelle Swagger KI Claude", Permissions.Any.ApiManage)),
        new("Überwachung", "Wann Bastion warnt, was es prüft und wie du davon erfährst.", "M3 12h4l3-8 4 16 3-8h4",
            Page("Ausfälle & Status", "/settings/monitoring", "M3 12h4l3-8 4 16 3-8h4", "Offline Alarm Neustart ausstehend Dienste Verfügbarkeit", Permissions.SettingsMonitoringView),
            new("Sensoren & Checks", "M12 12h.01M8.5 15.5a5 5 0 0 1 0-7M15.5 8.5a5 5 0 0 1 0 7M5.6 18.4a9 9 0 0 1 0-12.8M18.4 5.6a9 9 0 0 1 0 12.8", "Papierkorb Gerätestart Neustart Wartezeit", new("/settings/sensors", Permissions.SettingsSensorsView), new("/settings/checks", Permissions.ChecksView)),
            Page("Schwachstellen", "/settings/vulnerabilities", "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7zM12 8v4.5M12 15.5h.01", "CVE Scan Sicherheit", Permissions.SettingsVulnerabilitiesView),
            Page("Benachrichtigungen", "/settings/notifications", "M6 9a6 6 0 1 1 12 0c0 6 2 7 2 7H4s2-1 2-7zM10 20a2 2 0 0 0 4 0", "Telegram E-Mail Microsoft 365 Graph Apprise Webhook Meldungen Regeln Ruhezeiten Verlauf", Permissions.SettingsNotificationsView),
            Page("Jobs", "/settings/jobs", "M13 2L4 14h7l-1 8 9-12h-7z", "Systemstart Verzögerung nachholen Zeitplan Verlauf", Permissions.SettingsJobsView),
            Page("Workflows", "/settings/workflows", "M4 4h6v6H4zM14 14h6v6h-6zM7 10v4a3 3 0 0 0 3 3h4", "Postfach E-Mail IMAP Microsoft 365 Auslöser Telegram Freigabe", Permissions.SettingsWorkflowsView)),
        new("Netzwerk", "Netzwerkgeräte, SNMP und die Weltkarte.", "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4",
            Page("Kategorien & Ports", "/settings/network", "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4", "Gerätekategorien Netzwerkscan", Permissions.SettingsNetworkView),
            Page("SNMP-MIBs", "/settings/mibs", "M5 4h14v16H5zM9 8h6M9 12h6M9 16h3", "OID Hersteller", Permissions.SettingsMibsView),
            Page("Weltkarte", "/settings/map", "M9 4l6 2 5-2v14l-5 2-6-2-5 2V6zM9 4v14M15 6v14", "Karte Orte Adressen", Permissions.SettingsMapView)),
        new("Geräte & Agent", "Was der Agent auf den Geräten tut und welche Version er hat.", "M3 4h18v12H3zM8 20h8M12 16v4",
            new("Agent-Version", "M12 3l8 4.5v9L12 21l-8-4.5v-9zM12 12l8-4.5M12 12v9M12 12L4 7.5", "Agent-Updates Freigabe Zusatzprogramme PowerShell ffmpeg", new(AgentVersion, Permissions.AgentsReleaseView), new("/settings/agent-tools", Permissions.AgentsReleaseView)),
            Page("Agent-Oberfläche", "/settings/agent-interface", "M3 5h18v14H3zM3 9h18M7 13h4M7 16h7", "Agent-Fenster Symbol", Permissions.SettingsAgentuiView),
            Page("Inventar & Aufträge", "/settings/inventory", "M4 5h16v14H4zM8 9h.01M11 9h6M8 12h.01M11 12h6M8 15h.01M11 15h6", "Inventarisierung Öffentliche IP Vorgemerkte Aufträge Neuinstallation", Permissions.SettingsInventoryView),
            Page("Paketquellen", "/settings/package-sources", "M4 7l8-4 8 4-8 4zM4 12l8 4 8-4M4 17l8 4 8-4", "Software Winget Chocolatey", Permissions.AgentsReleaseSourcesView),
            Page("Paketkataloge", "/settings/package-catalogs", "M5 4h10l4 4v12H5zM14 4v5h5M9 13h6M9 16.5h6", "Katalog aktualisieren Abstand Intervall Winget Homebrew APT DNF Programme neu laden", Permissions.SettingsCatalogsView),
            Page("Admin-Kennwörter", "/settings/admin-passwords", "M15 7a4 4 0 1 1-3.9 4.9L4 19v2h3v-2h2v-2h2l1.1-1.1A4 4 0 0 1 15 7zM16 9h.01", "Passwörter LAPS lokaler Administrator", Permissions.SettingsPasswordsView)),
        new("Fernwartung & Chat", "Zugriff auf Bildschirme und Nachrichten an Benutzer.", "M4 5h16v11H9l-5 4zM8 9h8M8 12.5h5",
            Page("Fernwartung", "/settings/remote", "M3 4h18v12H3zM8 20h8M12 16v4M8.5 10l2.5 2.5 4.5-4.5", "Bildschirm Zustimmung", Permissions.SettingsRemoteView),
            Page("RustDesk", "/settings/rustdesk", "M3 4h18v12H3zM8 20h8M12 16v4M8 8l-2 2 2 2M16 8l2 2-2 2", "Fernwartung", Permissions.SettingsRustdeskView),
            Page("Chat", "/settings/chat", "M4 5h16v11H9l-5 4z", "Nachrichten", Permissions.SettingsChatView)),
        new("System", "Bastion selbst: Updates, Sicherungen, Speicherplatz und Erweiterungen.", "M4 5h16v5H4zM4 14h16v5H4zM8 7.5h.01M8 16.5h.01",
            Page("Wartung", Maintenance, "M20 7.5a4.5 4.5 0 0 1-6.2 4.2L7 18.5a2.1 2.1 0 0 1-3-3l6.8-6.8A4.5 4.5 0 0 1 16.5 4L14 6.5l.5 3 3 .5z", "Update Sicherung Backup Protokolle Neustart Notfallblatt", Permissions.SystemMaintainView),
            Page("Adresse des Servers", "/settings/address", "M10 14a4 4 0 0 0 6 .5l3-3a4 4 0 0 0-6-6l-1 1M14 10a4 4 0 0 0-6-.5l-3 3a4 4 0 0 0 6 6l1-1", "URL Domain zweite Adresse alternativ Umzug wechseln tauschen BASTION_PUBLIC_URL", Permissions.SettingsAddressView),
            Page("Zertifikat des Servers", "/settings/certificate", "M12 3l7 3v5c0 4.5-3 8-7 10-4-2-7-5.5-7-10V6zM9 11.5l2 2 4-4", "HTTPS TLS SSL Let's Encrypt PFX PEM ACME DNS-Challenge Wildcard hochladen verlängern", Permissions.SettingsCertificateView),
            Page("Daten & Aufbewahrung", "/settings/data", "M4 6c0-1.7 3.6-3 8-3s8 1.3 8 3-3.6 3-8 3-8-1.3-8-3zM4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3", "Speicherplatz Logs Datenbank löschen", Permissions.SettingsDataView),
            Page("Paketspeicher", "/settings/package-storage", "M12 3l8 4.500v9L12 21l-8-4.500v-9zM4 7.500l8 4.500 8-4.500M12 12v9", "Eigene Pakete Speicherort S3 SMB NFS SFTP FTPS WebDAV NAS Cloud Installationsdateien", Permissions.SettingsStorageView),
            Page("Erweiterungen", "/settings/extensions", "M9 4h6v4a2 2 0 1 0 0 4v0h5v8H4v-8h3a2 2 0 1 0 2-4z", "Addon Plugin", Permissions.AgentsReleaseExtensionsView)),
    ];

    /// <summary>Was die Suche in den Einstellungen zusätzlich findet (ab 0.98.0): Vorgaben und Verwaltung, die bei ihrem Thema stehen.</summary>
    public static readonly IReadOnlyList<OutsidePage> Outside =
    [
        new("Patchmanagement", "Richtlinien", "/patch-management?tab=policies", Permissions.UpdatesViewRules, "Patch Windows Updates WSUS Zeitplan installieren Neustart Windows-Updates automatisch pausieren"),
        new("Patchmanagement", "Kategorie", "/patch-management?tab=categories", Permissions.UpdatesViewRules, "Patch Windows Updates Schweregrad Treiber Firmware Funktionsupdates optional"),
        new("Patchmanagement", "Updates sperren", "/patch-management?tab=blocks", Permissions.UpdatesViewRules, "Patch Windows Updates Sperr-Regel KB blockieren ausschließen verzögern"),
        new("Patchmanagement", "Update-Steuerung", "/patch-management?tab=control", Permissions.UpdatesViewRules, "Patch Windows Updates WSUS wer installiert automatische Updates"),
        new("Patchmanagement", "WinGet", "/patch-management/packages?source=winget", Permissions.UpdatesViewCatalog, "Programme Pakete Software verteilen installieren Katalog Kiosk Konfiguration Ausnahmen"),
        new("Patchmanagement", "Homebrew", "/patch-management/packages?source=brew", Permissions.UpdatesViewCatalog, "Programme Pakete Software Mac macOS Katalog Kiosk Konfiguration Ausnahmen"),
        new("Patchmanagement", "APT", "/patch-management/packages?source=apt", Permissions.UpdatesViewCatalog, "Programme Pakete Linux Debian Ubuntu Katalog Konfiguration Ausnahmen"),
        new("Patchmanagement", "DNF", "/patch-management/packages?source=dnf", Permissions.UpdatesViewCatalog, "Programme Pakete Linux Fedora RHEL Rocky Alma Katalog Konfiguration Ausnahmen"),
        new("Patchmanagement", "Eigene Pakete", "/patch-management/packages?source=own", Permissions.UpdatesViewOwn, "Programme Pakete Software Installationsdatei MSI EXE hochladen verteilen Lizenz Parameter Konfiguration Kiosk"),
        new("Backups", "", "/backups", Permissions.ServicesViewBackuppage, "Sicherungen Datensicherung Veeam Proxmox Backup Server Acronis Cove Jobs fehlgeschlagen"),
        new("Backups", "Server ohne Backup", "/backups?view=none", Permissions.ServicesViewBackuppage, "Sicherung fehlt braucht keins ungesichert"),
        new("Zuweisungen", "", "/assignments", Permissions.AssignmentsView, "Regeln wenn dann automatisch"),
        new("Zuweisungen", "Vorlagen", "/templates", Permissions.AssignmentsEditTemplatelist, "Eigene Vorlage Check-Pakete KI-Befehle"),
        new("Zuweisungen", "Globale Ausnahmen", "/assignments/exceptions", Permissions.AssignmentsEditExceptions, "ausnehmen ausgenommen ignorieren Check-Pakete"),
        new("Check-Pakete", "", "/check-packages", Permissions.ChecksViewPackages, "Checks Monitoring Überwachung bündeln Grenzwerte"),
        new("KI-Befehle", "", "/ai-commands", Permissions.CommandsView, "Skripte Befehl PowerShell bash"),
        new("Community", "", "/community", Permissions.CommunityView, "Teilen Vorlagen Skripte GitHub herunterladen"), new("Community", "Wünsche und Fehler", "/community?tab=wishes", Permissions.CommunityView, "Feedback Bug Idee melden Vorschlag"),
        new("Workflows", "", "/workflows", Permissions.WorkflowsView, "Automatisierung Auslöser Bedingung Schritte Ablauf"), new("Workflows", "Läufe", "/workflows?tab=runs", Permissions.WorkflowsView, "Verlauf Freigabe wartet"), new("Workflows", "Bausteine", "/workflows?tab=blocks", Permissions.WorkflowsView, ""),
        new("Bibliothek", "", "/library", Permissions.LibraryView, "Skripte PowerShell Bash"), new("Bibliothek", "Quellen", "/library?tab=sources", Permissions.LibraryView, "GitHub Repository Gist"), new("Bibliothek", "SNMP-Vorlagen", "/library?tab=snmp", Permissions.LibraryView, "OID"),
        new("Vorgaben", "", "/baselines", Permissions.BaselinesView, "Sollzustand Richtlinie durchsetzen Windows-Einstellungen Drucker Netzlaufwerke WLAN Browser Zertifikate BitLocker Defender Firewall Dienste unerwünschte Programme"), new("Vorgaben", "Bericht", "/baselines?tab=report", Permissions.BaselinesView, "Sollzustand Abweichung je Kunde Compliance"),
        new("Jobs", "", "/jobs", Permissions.JobsView, "Aufgaben Zeitplan automatisch Dienste CMD Wake-on-LAN Nachricht"),
        new("Jobs", "Einzelne Geräte", "/jobs?tab=single", Permissions.JobsView, "ein Gerät Aufgaben Zeitplan nur dieses Gerät"),
        new("Jobs", "Ausführungen", "/jobs?tab=runs", Permissions.JobsView, "Verlauf Läufe Log Ergebnis fehlgeschlagen"),
        new("Jobs", "Neustarts", "/jobs?tab=restarts", Permissions.JobsView, "Neustart planen Betriebszeit ausstehend herunterfahren"),
        new("Wartungen", "", "/maintenance-windows", Permissions.DevicesViewMaintenance, "Wartungsfenster Wartungsmodus Zeitfenster geplant Alarme stumm"),
        new("Installations-Tokens", "", "/install-tokens", Permissions.TokensView, "Agent installieren Token Download"),
        new("Über Bastion RMM", "", "/about", "", "Version Lizenz Quellcode Kontakt Impressum About Info"),
        new("Über Bastion RMM", "Fehler-Protokoll", "/about?tab=errors", Permissions.ErrorsView, "Fehler Server Absturz Fehlercode Statuscode 500 Exception"),
        new("Über Bastion RMM", "Komponenten", "/about?tab=components", "", "Bibliotheken Pakete Lizenzen Drittanbieter Open Source"),
        new("Mein Konto", "Profil", "/account", "", "Name E-Mail eigenes Profil"),
        new("Mein Konto", "Anmeldung & 2FA", "/account?tab=signin", "", "Kennwort ändern Passwort Passkey Authenticator Zwei-Faktor Wiederherstellungscodes automatisch abmelden"),
        new("Mein Konto", "Anzeige", "/account?tab=display", "", "Sprache Datum Einträge pro Seite Höhe der Tabellen Alle Reiter anzeigen Zeile Meldungen"),
        new("Mein Konto", "Fenster & Fernwartung", "/account?tab=windows", "", "Overlay Tab Fenster öffnen Shell Datei-Explorer Bildschirm"),
        new("Mein Konto", "Suche", "/account?tab=search", "", "Bereiche der Suche Strg+K"),
    ];

    /// <summary>Nur was der Benutzer öffnen darf. Gruppen ohne Seite fallen weg.</summary>
    public static IReadOnlyList<SettingsGroup> For(EffectiveAccess access)
        => [.. Groups.Select(g => g with { Pages = [.. g.Pages.Where(p => p.Href(access) is not null)] }).Where(g => g.Pages.Length > 0)];

    public static bool Any(EffectiveAccess access) => Groups.Any(g => g.Pages.Any(p => p.Href(access) is not null));

    /// <param name="path">Weg einer Seite, auf Wunsch mit Reiter und Sprungmarke.</param>
    public static (SettingsGroup Group, SettingsPage Page)? Find(string path)
    {
        var bare = path.Split('?', '#')[0].TrimEnd('/');
        foreach (var group in Groups) foreach (var page in group.Pages) if (page.Covers(bare)) return (group, page);
        return null;
    }

    /// <summary>„Gruppe › Seite“ wie im Menü.</summary>
    public static string Place(string path, string other) => Find(path) is var (group, page) ? $"{group.Title} › {page.Title}" : other;
}
