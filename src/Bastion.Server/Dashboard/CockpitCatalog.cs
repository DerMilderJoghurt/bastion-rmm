using Bastion.Server.Users;

namespace Bastion.Server.Dashboard;

/// <param name="Permission">Recht, das für mindestens einen Kunden nötig ist.</param>
/// <param name="Global">Das Recht muss für alle Kunden gelten, weil sich die Zahl keinem Kunden zuordnen lässt.</param>
public sealed record CockpitTile(string Key, string Group, string Title, string Description, string Icon, string Permission = Permissions.DevicesView, bool Global = false);

/// <summary>Alle Kacheln, die sich ins Cockpit legen lassen (ab 0.55.0). Berechnet werden sie in <see cref="CockpitMetrics"/>.</summary>
public static class CockpitCatalog
{
    private const string
        Overview = "Überblick", Fleet = "Geräte & Verfügbarkeit", Updates = "Updates", Programs = "Programme & Pakete", Antivirus = "Virenschutz & Dienste",
        Resources = "Speicher & Leistung", Security = "Sicherheit", Remote = "Fernwartung & Planung", Inventory = "Inventar",
        Screen = "M3 4h18v12H3zM8 20h8M12 16v4", Check = "M5 12.5l4.5 4.5L19 7.5", Warn = "M12 3l9 16H3zM12 10v4M12 17h.01", Server = "M4 4h16v6H4zM4 14h16v6H4zM8 7h.01M8 17h.01",
        Laptop = "M4 5h16v10H4zM2 19h20", House = "M4 20V8l6-4 6 4v12M16 11h4v9M4 20h16M8 10h4M8 14h4", Pulse = "M3 12h4l3-8 4 16 3-8h4", Clock = "M12 7v5l3 3M12 21a9 9 0 1 1 0-18 9 9 0 0 1 0 18z",
        Wrench = "M14.7 6.3a4 4 0 0 0-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 0 0 5.4-5.4l-2.5 2.5-2.5-.5-.5-2.5z", Plus = "M12 5v14M5 12h14", Bin = "M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13",
        Refresh = "M20 11a8 8 0 0 0-14.3-4M4 4v4h4M4 13a8 8 0 0 0 14.3 4M20 20v-4h-4", Shield = "M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z", Power = "M12 3v9M6.3 6.3a8 8 0 1 0 11.4 0",
        Box = "M12 3l8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9", Cross = "M6 6l12 12M18 6L6 18", Disk = "M4 6h16v12H4zM8 14h.01M12 14h4", Lock = "M6 11h12v9H6zM8 11V8a4 4 0 0 1 8 0v3",
        Chip = "M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4", Calendar = "M4 6h16v14H4zM4 10h16M8 3v4M16 3v4", Key = "M15 9a4 4 0 1 0-3.5 4L10 15H8v2H6v3H3v-3l6.3-6.3",
        Bell = "M6 17V11a6 6 0 0 1 12 0v6l2 2H4zM10 21h4", List = "M8 6h12M8 12h12M8 18h12M4 6h.01M4 12h.01M4 18h.01", Net = "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4", People = "M9 11a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM3 20c0-3.5 2.5-6 6-6s6 2.5 6 6M16 4.5a3.5 3.5 0 0 1 0 6.5M18 14.5c2 .8 3 2.8 3 5.5";

    public static readonly IReadOnlyList<CockpitTile> All =
    [
        new("total", Overview, "Geräte gesamt", "Alle Geräte, die du sehen darfst", Screen),
        new("online", Overview, "Online-Geräte", "Geräte, die jetzt mit Bastion verbunden sind", Check),
        new("alarms", Overview, "Offene Alarme", "Checks mit Warnung oder Kritisch, um die sich noch niemand gekümmert hat", Bell, Permissions.ChecksViewAlarms),
        new("servers", Overview, "Geräte offline", "Server, Netzwerkgeräte und überwachte Clients, die ohne Ankündigung weg sind. Heruntergefahrene und solche in Wartung stehen daneben. Ein Klick zeigt alle, die nicht online sind.", Server),
        new("clients", Overview, "Clients offline", "Notebooks und Desktops ohne Verbindung", Laptop),
        new("customers", Overview, "Kunden", "Kunden, die du sehen darfst", House, Permissions.CustomersView),
        new("impaired", Overview, "Agent beeinträchtigt", "Geräte, deren Agent wiederholt Fehler meldet oder beim Update hängt", Pulse),

        new("offline-1d", Fleet, "Länger als 1 Tag offline", "Geräte, die sich seit über 24 Stunden nicht gemeldet haben", Clock),
        new("offline-7d", Fleet, "Länger als 7 Tage offline", "Geräte, die sich seit über einer Woche nicht gemeldet haben", Clock),
        new("server-uptime", Fleet, "Server-Verfügbarkeit", "Durchschnitt aller Server über 30 Tage. Kontrolliertes Herunterfahren zählt nicht als Ausfall.", Server),
        new("contact-days", Fleet, "Tage mit Kontakt", "Anteil der Tage, an denen sich die Geräte mindestens einmal gemeldet haben, über 30 Tage", Calendar),
        new("longest-gap", Fleet, "Längste Lücke", "Längste Zeit ohne Verbindung bei einem Gerät in den letzten 30 Tagen, ohne kontrolliertes Herunterfahren", Clock),
        new("new", Fleet, "Neue Geräte", "In den letzten 30 Tagen angemeldet", Plus),
        new("removed", Fleet, "Entfernte Geräte", "In den letzten 30 Tagen aus Bastion entfernt oder deinstalliert, auch Netzwerkgeräte", Bin, Global: true),
        new("maintenance", Fleet, "In Wartung", "Geräte im Wartungsmodus, auch über Kunde oder Standort", Wrench),
        new("maintenance-customers", Fleet, "Kunden in Wartung", "Kunden mit mindestens einem Gerät im Wartungsmodus", House),

        new("patch-pending", Updates, "Offene Windows-Updates", "Alle Windows-Updates, die noch nicht installiert sind", Refresh),
        new("patch-critical", Updates, "Offene wichtige Updates", "Windows-Updates, die Microsoft als kritisch oder wichtig einstuft", Warn),
        new("patch-ok", Updates, "Update-Stand", "Anteil der Windows-Geräte ohne offenes kritisches oder wichtiges Update", Shield),
        new("patch-ok-servers", Updates, "Update-Stand Server", "Anteil der Windows Server ohne offenes kritisches oder wichtiges Update", Server),
        new("patch-ok-clients", Updates, "Update-Stand Workstations", "Anteil der Windows-Workstations ohne offenes kritisches oder wichtiges Update", Laptop),
        new("patch-oldest", Updates, "Ältestes offenes Update", "So lange gibt es das älteste Windows-Update schon, das noch auf einem Gerät fehlt", Clock),
        new("reboot", Updates, "Neustart ausstehend", "Geräte, die auf einen Neustart warten", Power),
        new("patch-installed", Updates, "Windows-Updates (7 Tage)", "Erfolgreich installiert, ohne Virensignaturen", Check),
        new("patch-failed", Updates, "Fehlgeschlagene Windows-Updates (7 Tage)", "Installationen, die Windows als fehlgeschlagen meldet", Cross),
        new("patch-days", Updates, "Tage bis zur Installation", "Durchschnitt zwischen Veröffentlichung und Installation bei Windows-Updates der letzten 30 Tage", Calendar),
        new("patch-all", Updates, "Installierte Updates (30 Tage)", "System-Updates aller Geräte und Programm-Updates über Bastion", Refresh),
        new("patch-devices", Updates, "Aktualisierte Geräte (30 Tage)", "Geräte, die mindestens ein Update bekommen haben", Screen),
        new("patch-closed", Updates, "Geschlossene Sicherheitslücken (30 Tage)", "Installierte Windows-Updates der Stufen kritisch und wichtig", Shield),
        new("patch-sla", Updates, "Wichtige Updates in 7 Tagen", "Anteil der kritischen und wichtigen Windows-Updates, die binnen einer Woche nach Erscheinen installiert waren", Calendar),
        new("patch-windows", Updates, "Windows-Updates (30 Tage)", "Erfolgreich installiert, ohne Virensignaturen", Screen),
        new("patch-macos", Updates, "macOS-Updates (30 Tage)", "System- und Sicherheitsupdates von Apple", Laptop),
        new("patch-dnf", Updates, "dnf-Updates (30 Tage)", "Aktualisierte Pakete auf Fedora, RHEL, AlmaLinux und Rocky", Box),

        new("winget-ok", Programs, "winget installiert (7 Tage)", "Über Bastion installiert oder aktualisiert", Box),
        new("winget-failed", Programs, "winget fehlgeschlagen (7 Tage)", "Über Bastion gestartet und fehlgeschlagen", Cross),
        new("brew-ok", Programs, "Homebrew installiert (7 Tage)", "Über Bastion installiert oder aktualisiert", Box),
        new("brew-failed", Programs, "Homebrew fehlgeschlagen (7 Tage)", "Über Bastion gestartet und fehlgeschlagen", Cross),
        new("apt-ok", Programs, "apt installiert (7 Tage)", "Pakete laut Protokoll von apt, auch ohne Bastion", Box),
        new("apt-failed", Programs, "apt fehlgeschlagen (7 Tage)", "Pakete aus Läufen, die apt mit einem Fehler beendet hat", Cross),

        new("av-active", Antivirus, "Virenschutz aktiv", "Windows-Geräte, auf denen ein Schutzprogramm läuft", Shield),
        new("av-share", Antivirus, "Abdeckung Virenschutz", "Anteil der Windows-Geräte mit laufendem Schutzprogramm", Shield),
        new("av-share-servers", Antivirus, "Abdeckung Virenschutz Server", "Anteil der Windows Server mit laufendem Schutzprogramm", Server),
        new("av-share-clients", Antivirus, "Abdeckung Virenschutz Workstations", "Anteil der Windows-Workstations mit laufendem Schutzprogramm", Laptop),
        new("av-old", Antivirus, "Virensignaturen veraltet", "Geräte, deren Signaturen älter als 48 Stunden sind oder von Windows als veraltet gemeldet werden", Clock),
        new("av-scan", Antivirus, "Vollständig gescannt (7 Tage)", "Geräte, auf denen Microsoft Defender einen vollständigen Scan beendet hat", Check),
        new("services-failed", Antivirus, "Fehlgeschlagene Dienste", "Dienste mit Autostart, die mit einem Fehler beendet sind", Warn),

        new("disk-10", Resources, "Systemlaufwerk unter 10 %", "Geräte, deren Systemlaufwerk fast voll ist", Disk),
        new("disk-20", Resources, "Systemlaufwerk unter 20 %", "Geräte, bei denen der Platz bald knapp wird", Disk),
        new("ram", Resources, "Arbeitsspeicher gesamt", "Summe aller physischen Geräte. VMs und Container zählen nicht mit.", Chip),
        new("storage", Resources, "Speicherplatz gesamt", "Feste Laufwerke aller physischen Geräte, ohne Hilfspartitionen", Disk),

        new("bitlocker", Security, "BitLocker aktiv", "Windows-Geräte mit geschütztem Systemlaufwerk", Lock),
        new("bitlocker-share", Security, "Abdeckung BitLocker", "Anteil der Windows-Geräte mit geschütztem Systemlaufwerk", Lock),
        new("login-failed", Security, "Fehlgeschlagene Anmeldungen", "Falsches Kennwort oder falscher zweiter Faktor bei Bastion, letzte 30 Tage", Key, Permissions.AuditView, true),
        new("login-failed-share", Security, "Anteil fehlgeschlagener Anmeldungen", "Gemessen an allen Anmeldungen bei Bastion, letzte 30 Tage", Key, Permissions.AuditView, true),

        new("remote-count", Remote, "Fernwartungen (7 Tage)", "Zustande gekommene Sitzungen auf dem Bildschirm", Screen),
        new("remote-hours", Remote, "Fernwartung in Stunden (7 Tage)", "Dauer aller Sitzungen zusammen", Clock),
        new("restarts", Remote, "Geplante Neustarts (7 Tage)", "Geräte, für die ein Neustart geplant ist", Power),

        new("software-users", Inventory, "Mehrfach installierte Programme", "Geräte, auf denen dasselbe Programm für mehrere Benutzer einzeln installiert ist", People, Permissions.SoftwareView),
        new("software-titles", Inventory, "Verschiedene Programme", "Unterschiedliche Programmnamen auf allen Geräten", List, Permissions.SoftwareView),
        new("no-serial", Inventory, "Ohne Seriennummer", "Geräte, die keine Seriennummer melden", List),
        new("domain-share", Inventory, "In einer Domäne", "Anteil der Windows-Geräte, die Mitglied einer Domäne sind", Net),
        new("nics", Inventory, "Netzwerkkarten", "Alle Netzwerkkarten ohne Tunnel und interne Schleifen", Net),
        new("monitors", Inventory, "Monitore", "Alle gemeldeten Monitore, auch eingebaute", Screen),
        new("sites", Inventory, "Standorte", "Standorte der Kunden, die du sehen darfst", House, Permissions.CustomersViewSites),
    ];

    private static readonly Dictionary<string, CockpitTile> ByKey = All.ToDictionary(t => t.Key);
    public static bool Exists(string key) => key is not null && ByKey.ContainsKey(key);
    public static CockpitTile? Find(string? key) => key is null ? null : ByKey.GetValueOrDefault(key);
    public static bool Allowed(CockpitTile tile, EffectiveAccess access) => tile.Global ? access.HasGlobal(tile.Permission) : access.HasAny(tile.Permission);
}
