namespace Bastion.Shared.Contracts;

/// <summary>Eine Spalte in einem Bereich des Inventars (ab 0.79.0).</summary>
/// <param name="Type">
/// Leer = Text, mono = Kennung oder Pfad, num, bytes, date (Millisekunden seit 1970), day (dasselbe ohne Uhrzeit), badge (Farbe aus „tone“),
/// lines = mehrere Zeilen, hidden = nur für Aktionen, wird nie angezeigt.
/// </param>
/// <param name="Detail">Steht nur in den Einzelheiten, nicht in der Tabelle.</param>
public sealed record AreaColumn(string Key, string Title, string Type = "", bool Detail = false);

/// <summary>
/// Ein Bereich, dessen Zeilen das Gerät als einfache Liste aus Name und Wert meldet (ab 0.79.0). Der Reiter „System“ am Gerät, das Inventar,
/// die Einzelheiten, die Suche und der Export bauen sich aus dieser Beschreibung, ein neuer Bereich braucht also keine eigene Seite.
/// </summary>
/// <param name="Kind">Art des gespeicherten Stands, höchstens 32 Zeichen.</param>
/// <param name="Key">Kurzname für Adressen.</param>
/// <param name="Group">Überschrift, unter der er in den Menüs steht.</param>
/// <param name="None">Text, wenn es nichts gibt.</param>
/// <param name="Hours">So lange gilt ein Stand mindestens, bevor das Inventar wieder nachsieht. „Live abfragen“ liest immer neu.</param>
public sealed record SystemArea(string Kind, string Key, string Title, string Group, string Text, string Icon, string None, IReadOnlyList<AreaColumn> Columns, int Hours = 0);

public static class SystemAreas
{
    public const string Programs = "Programme", Device = "Gerät", Security = "Sicherheit", People = "Benutzer", Network = "Netzwerk", Firewall = "Firewall", Server = "Server", HomeAssistant = "Home Assistant";
    /// <summary>Reihenfolge der Gruppen in den Menüs.</summary>
    public static readonly IReadOnlyList<string> Groups = [Programs, Device, Security, People, Network, Firewall, HomeAssistant, Server];

    /// <summary>Stand und Support-Ende rechnet der Server aus, damit neue Termine keinen neuen Agent brauchen (ab 0.78.0).</summary>
    public const string RuntimeArea = "sys.runtimes";
    /// <summary>Seit wann ein Programm nicht mehr benutzt wurde, rechnet der Server aus dem Datum.</summary>
    public const string UsageArea = "sys.usage";

    /// <summary>OPNsense und pfSense (ab 0.81.0). Die Bereiche davor heißen „opn.“, weil sie zuerst für die OPNsense entstanden sind.</summary>
    public const string FirewallHistory = "opn.backup", FirewallPrefix = "opn.";

    /// <summary>Home Assistant OS (ab 0.83.0), dort läuft der Agent als App.</summary>
    public const string HomeAssistantPrefix = "ha.", HomeAssistantSystem = "ha.system", HomeAssistantApps = "ha.apps", HomeAssistantBackups = "ha.backups";
    /// <summary>Gibt es nur auf bestimmten Systemen. Überall sonst fehlt der Bereich zu Recht.</summary>
    public static bool IsSpecial(string kind) => kind.StartsWith(FirewallPrefix, StringComparison.Ordinal) || kind.StartsWith(HomeAssistantPrefix, StringComparison.Ordinal);

    /// <summary>Farbe der Spalte „badge“ in der Zeile: ok, warn, bad oder info.</summary>
    public const string Tone = "tone";

    public static readonly IReadOnlyList<SystemArea> All =
    [
        new("sys.extensions", "extensions", "Browser-Erweiterungen", Programs, "Erweiterungen in Chrome, Edge und Firefox je Benutzer.",
            "M9 4a2 2 0 0 1 4 0v2h5v5h-2a2 2 0 0 0 0 4h2v5H5V6h4z", "Keine Erweiterungen gefunden.",
            [new("title", "Erweiterung"), new("browser", "Browser"), new("version", "Version", "mono"), new("account", "Benutzer"), new("state", "Stand", "badge"), new("origin", "Herkunft"), new("profile", "Profil", "", true), new("ident", "Kennung", "mono", true), new("rights", "Berechtigungen", "lines", true), new("about", "Beschreibung", "", true)], 6),
        new("sys.remotetools", "remotetools", "Andere Fernwartung", Programs, "Fernwartungsprogramme neben Bastion, auch ohne Installation gestartete.",
            "M3 5h18v11H3zM8 20h8M12 16v4M9 10.5h6", "Kein anderes Fernwartungsprogramm gefunden.",
            [new("title", "Programm"), new("state", "Stand", "badge"), new("version", "Version", "mono"), new("ident", "Kennung", "mono"), new("found", "Gefunden als", "lines", true)]),
        new("sys.storeapps", "storeapps", "Store-Apps", Programs, "Apps aus dem Microsoft Store, die nicht in der normalen Programmliste stehen.",
            "M4 8h16l-1 12H5zM8 8V6a4 4 0 0 1 8 0v2", "Keine Store-Apps gefunden.",
            [new("title", "App"), new("maker", "Hersteller"), new("version", "Version", "mono"), new("source", "Quelle"), new("accounts", "Benutzer", "lines"), new("ident", "Paket", "mono", true)], 12),
        new("sys.office", "office", "Office-Lizenz", Programs, "Womit Office aktiviert ist und mit welchem Konto.",
            "M6 3h9l4 4v14H6zM14 3v5h5M9 13h6M9 17h6", "Kein Office gefunden.",
            [new("title", "Produkt"), new("state", "Stand", "badge"), new("mail", "Konto"), new("kind", "Art"), new("account", "Benutzer"), new("key", "Letzte Zeichen des Schlüssels", "mono", true), new("until", "Gültig bis", "day", true)], 6),
        new("sys.defaults", "defaults", "Standardprogramme", Programs, "Womit Webseiten, E-Mail-Links und PDF-Dateien aufgehen, je Benutzer.",
            "M12 3l2.6 5.6 6 .7-4.5 4.1 1.2 6L12 16.4 6.7 19.4l1.2-6L3.4 9.3l6-.7z", "Keine Angaben.",
            [new("title", "Öffnet"), new("program", "Programm"), new("account", "Benutzer"), new("ident", "Kennung", "mono", true), new("sid", "", "hidden")], 6),
        new("sys.containers", "containers", "Container", Programs, "Docker-Container mit Image, Alter, Ports und ob sie nach einem Neustart von selbst starten.",
            "M3 11h4v4H3zM8 11h4v4H8zM13 11h4v4h-4zM8 6h4v4H8zM3 16h18c0 3-3 5-7 5s-10-1-11-5z", "Keine Container.",
            [new("title", "Container"), new("state", "Stand", "badge"), new("image", "Image", "mono"), new("created", "Angelegt", "date"), new("imageDate", "Image vom", "day"), new("ports", "Ports", "lines"), new("autostart", "Nach Neustart"), new("ident", "Kennung", "mono", true)]),
        new(RuntimeArea, "runtimes", "Laufzeitumgebungen", Programs, ".NET, Java, Visual C++, PowerShell und Python mit Version und Support-Ende.",
            "M4 5h16v14H4zM4 9h16M8 13l2 2-2 2M12.5 17H16", "Keine Laufzeitumgebungen gefunden.",
            [new("title", "Laufzeitumgebung"), new("kind", "Art"), new("version", "Version", "mono"), new("arch", "Bit"), new("state", "Support", "badge"), new("end", "Support-Ende", "day"), new("note", "Hinweis"), new("maker", "Hersteller"), new("path", "Ordner", "mono", true),
             new("product", "", "hidden"), new("cycle", "", "hidden"), new("system", "", "hidden")], 6),
        new(UsageArea, "usage", "Programmnutzung", Programs, "Wann ein installiertes Programm zuletzt gestartet wurde. Bastion speichert nur das Programm und das letzte Datum, nicht wer es benutzt hat.",
            "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l-3 2", "Keine Angaben.",
            [new("title", "Programm"), new("state", "Nutzung", "badge"), new("last", "Zuletzt gestartet", "day"), new("version", "Version", "mono"), new("maker", "Hersteller"), new("installed", "Installiert", "day"), new("size", "Größe", "bytes")], 12),
        new("sys.attached", "attached", "Angeschlossene Geräte", Device, "USB-Geräte, Webcams, Docks, Bildschirme und Bluetooth, dazu alles mit Treiberfehler.",
            "M10 3h4v6h-4zM8 9h8v6a4 4 0 0 1-8 0zM12 19v2", "Nichts angeschlossen.",
            [new("title", "Gerät"), new("kind", "Art"), new("state", "Stand", "badge"), new("maker", "Hersteller"), new("driver", "Treiber", "", true), new("ident", "Kennung", "mono", true)]),
        new("sys.memory", "memory", "RAM-Steckplätze", Device, "Belegte und freie Steckplätze und wie viel Speicher das Mainboard höchstens annimmt.",
            "M4 7h16v8H4zM7 15v3M11 15v3M15 15v3M8 10v2M12 10v2M16 10v2", "Das Gerät meldet keine Steckplätze.",
            [new("title", "Steckplatz"), new("state", "Stand", "badge"), new("size", "Größe", "bytes"), new("max", "Höchstens", "bytes"), new("kind", "Art"), new("speed", "Takt"), new("maker", "Hersteller"), new("part", "Teilenummer", "mono")], 24),
        new("sys.mobile", "mobile", "Mobilfunk", Device, "Eingebaute LTE- und 5G-Modems mit IMEI und SIM.",
            "M7 3h10v18H7zM11 18h2", "Kein Mobilfunkmodem gefunden.",
            [new("title", "Modem"), new("imei", "IMEI", "mono"), new("sim", "SIM-Nummer (ICCID)", "mono"), new("phone", "Rufnummer"), new("provider", "Anbieter"), new("state", "Stand", "badge"), new("firmware", "Firmware", "mono", true)], 12),
        new(PowerRules.Area, "power", "Energie", Device, "Energiesparplan, Zeiten für Bildschirm und Energiesparmodus, Tasten und Energiemenü.",
            "M13 3L5 14h6l-1 7 8-11h-6z", "Keine Angaben.",
            [new("title", "Energiesparplan"), new("screen", "Bildschirm aus nach"), new("sleep", "Energie sparen nach"), new("hibernate", "Ruhezustand nach"), new("button", "Netzschalter"), new("lid", "Zuklappen"), new("fast_text", "Schnellstart"), new("state", "Vorgabe", "badge"),
             new("sleepbutton", "Energiespartaste", "", true), new("hibernation_text", "Ruhezustand möglich", "", true), new("menu", "Im Energiemenü", "", true), new("locked_text", "Durch Gruppenrichtlinie festgelegt", "lines", true), new("note", "Hinweis", "", true),
             new("plan", "", "hidden"), new("plans", "", "hidden"), new("locked", "", "hidden"), new("battery", "", "hidden"), new("reset", "", "hidden"),
             .. PowerRules.Settings.SelectMany(s => s.Split ? new[] { s.Key + "_ac", s.Key + "_dc" } : [s.Key]).Select(k => new AreaColumn(k, "", "hidden"))], 1),
        new("sys.battery", "battery", "Akku", Device, "Wie viel Kapazität der Akku noch hat und wie oft er geladen wurde.",
            "M3 8h15v9H3zM18 11h3v3h-3M6 11v3M9 11v3M12 11v3", "Kein Akku eingebaut.",
            [new("title", "Akku"), new("state", "Zustand", "badge"), new("health", "Restkapazität in %", "num"), new("cycles", "Ladezyklen", "num"), new("full", "Volle Ladung (mWh)", "num"), new("design", "Neu (mWh)", "num"), new("maker", "Hersteller"),
             new("kind", "Art", "", true), new("serial", "Seriennummer", "mono", true)], 12),
        new("sys.win11", "win11", "Windows-11-Eignung", Device, "Ob das Gerät die Voraussetzungen von Microsoft erfüllt und woran es sonst liegt.",
            "M3 4h8v7H3zM13 4h8v7h-8zM3 13h8v7H3zM13 16l2.5 2.5L21 13", "Keine Angaben.",
            [new("title", "Installiert"), new("state", "Windows 11", "badge"), new("reason", "Grund", "lines"), new("cpu", "Prozessor"), new("memory", "Arbeitsspeicher", "bytes"), new("disk", "Systemlaufwerk", "bytes"), new("tpm", "TPM"), new("boot", "Startart")], 24),
        new("sys.time", "time", "Zeitabgleich", Device, "Woher das Gerät seine Uhrzeit bekommt und wie weit sie abweicht.",
            "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2", "Keine Angaben.",
            [new("title", "Zeitserver"), new("state", "Abweichung", "badge"), new("kind", "Art"), new("last", "Letzter Abgleich", "date"), new("note", "Hinweis")], 6),
        new(BackupAreas.Jobs, "backup", "Datensicherung", Security, "Sicherungen mit Veeam, Proxmox, Synology, Cove, NAKIVO, Acronis und Windows: letzter Lauf, Fortschritt und nächster Termin.",
            "M12 3c4.4 0 8 1.3 8 3s-3.6 3-8 3-8-1.3-8-3 3.6-3 8-3zM4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3", "Keine Sicherung eingerichtet.",
            [new("title", "Sicherungsauftrag"), new("product", "Programm"), new("state", "Stand", "badge"), new("last", "Letzter Lauf", "date"), new("duration", "Dauer"), new("size", "Größe", "bytes"), new("next", "Nächster Lauf", "date"), new("target", "Ziel"),
             new("kind", "Art", "", true), new("mode", "Letzte Art", "", true), new("plan", "Zeitplan", "", true), new("note", "Hinweis", "", true),
             new("result", "", "hidden"), new("id", "", "hidden"), new("type", "", "hidden"), new("modes", "", "hidden"), new("running", "", "hidden"), new("percent", "", "hidden"), new("begun", "", "hidden"),
             // Ab 0.102.0: Version und Zusatz des Programms, wie sich der Auftrag abbrechen lässt, warum er sich nicht starten lässt, fehlgeschlagene Maschinen (Kennung und Name je Zeile), Gäste und Ziel eines Auftrags in Proxmox VE, Grund einer gescheiterten Abfrage.
             new("version", "Version des Programms", "", true), new("about", "", "hidden"), new("stops", "", "hidden"), new("locked", "", "hidden"), new("failed", "", "hidden"), new("guests", "", "hidden"), new("store", "", "hidden"), new("fault", "", "hidden")], 1),
        new(BackupAreas.Runs, "backupruns", "Sicherungsverlauf", Security, "Alle Läufe der Sicherungen. Bastion behält sie länger als das Programm selbst.",
            "M12 21a9 9 0 1 0-9-9M3 5v7h5M12 7v5l3 2", "Noch keine Läufe.",
            [new("start", "Gestartet", "date"), new("title", "Sicherungsauftrag"), new("product", "Programm"), new("state", "Ergebnis", "badge"), new("end", "Beendet", "date", true), new("mode", "Art", "", true), new("duration", "Dauer"), new("size", "Größe", "bytes"),
             new("processed", "Verarbeitet", "bytes", true), new("read", "Gelesen", "bytes", true), new("sent", "Übertragen", "bytes", true), new("speed", "Geschwindigkeit", "rate", true), new("neck", "Engpass", "", true), new("target", "Ziel", "", true), new("version", "Version der Sicherung", "", true), new("note", "Meldung"),
             new("id", "", "hidden"), new(BackupAreas.Objects, "", "hidden"), new(BackupAreas.Log, "", "hidden")], 1),
        new(BackupAreas.Space, "veeam", "Veeam-Platzwarnungen", Security, "Ab wann der Veeam Agent bei wenig freiem Platz selbst warnt. Seine Sicherungen enden dann „Mit Warnung“.",
            "M4 6h16v12H4zM4 14h16M8 17h.01M12 9v2", "Kein Veeam Agent installiert.",
            [new("title", "Programm"), new("version", "Version"), new("target", "Warnung am Sicherungsziel"), new("disks", "Warnung für gesicherte Laufwerke", "badge"), new("note", "Hinweis", "", true), new("percent", "", "hidden"), new("quiet", "", "hidden")], 1),
        new("sys.defender", "defender", "Defender-Ausnahmen", Security, "Was der Virenschutz von Windows nicht prüft.",
            "M12 3l8 3v6c0 5-3.4 8-8 9-4.6-1-8-4-8-9V6zM8 8l8 8", "Keine Ausnahmen eingetragen.",
            [new("title", "Ausgenommen", "mono"), new("kind", "Art"), new("state", "Einschätzung", "badge"), new("origin", "Festgelegt durch")], 1),
        new("sys.secureboot", "secureboot", "Secure-Boot-Zertifikate", Security, "Microsofts alte Zertifikate von 2011 sind 2026 abgelaufen. Hier steht, ob das Gerät schon die neuen von 2023 hat. Ohne sie startet es weiter, bekommt aber keinen neuen Schutz für den Startvorgang.",
            "M12 3l8 3v6c0 5-3.4 8-8 9-4.6-1-8-4-8-9V6zM12 8v4l2.5 2.5", "Das Gerät startet ohne UEFI und kennt kein Secure Boot.",
            [new("title", "Secure Boot"), new("state", "Zertifikate von 2023", "badge"), new("windows", "Windows UEFI CA 2023"), new("kek", "KEK 2K CA 2023"), new("uefi", "Microsoft UEFI CA 2023"), new("boot", "Startprogramm"), new("note", "Hinweis"),
             new("rom", "Option ROM UEFI CA 2023", "", true), new("step", "Stand der Umstellung", "", true), new("error", "Fehlercode", "mono", true)], 6),
        new("sys.hardening", "hardening", "Härtung", Security, "Einstellungen, mit denen Windows Angriffe erschwert: Benutzerkontensteuerung, alte Anmeldeverfahren und die Regeln zur Verringerung der Angriffsfläche (ASR) von Defender.",
            "M12 3l8 3v6c0 5-3.4 8-8 9-4.6-1-8-4-8-9V6zM9 11h6v5H9zM10.5 11V9.5a1.5 1.5 0 0 1 3 0V11", "Keine Angaben.",
            [new("title", "Einstellung"), new("kind", "Bereich"), new("state", "Stand", "badge"), new("note", "Bedeutung"), new("origin", "Festgelegt durch"), new("ident", "Kennung", "mono", true)], 1),
        new("sys.audit", "audit", "Überwachungsrichtlinien", Security, "Was Windows im Sicherheitsprotokoll festhält. Ohne diese Einträge lässt sich ein Vorfall später nicht nachvollziehen.",
            "M5 4h14v16H5zM8 8h8M8 12h4M13 15l1.5 1.5L18 13", "Keine Angaben.",
            [new("title", "Ereignis"), new("kind", "Bereich"), new("state", "Wird protokolliert", "badge"), new("wanted", "Empfohlen"), new("note", "Bedeutung")], 6),
        new("sys.privacy", "privacy", "Kamera, Mikrofon, Standort", Security, "Welche Apps auf Kamera, Mikrofon und Standort zugreifen dürfen.",
            "M4 7h10v10H4zM14 11l6-3v8l-6-3M9 12h.01", "Noch keine App hat danach gefragt.",
            [new("title", "App"), new("kind", "Zugriff auf"), new("state", "Stand", "badge"), new("accounts", "Benutzer", "lines"), new("type", "Art der App"), new("ident", "Kennung", "mono", true)], 6),
        new("sys.sshkeys", "sshkeys", "SSH-Schlüssel", Security, "Schlüssel, mit denen man sich ohne Kennwort anmelden kann. Nur Name und Fingerabdruck.",
            "M15 7a4 4 0 1 1-3.9 4.9L4 19v2h3v-2h2v-2h2l1.1-1.1A4 4 0 0 1 15 7z", "Keine SSH-Schlüssel eingetragen.",
            [new("title", "Name"), new("account", "Benutzer"), new("kind", "Art"), new("state", "Einschätzung", "badge"), new("finger", "Fingerabdruck", "mono"), new("limits", "Einschränkungen", "", true), new("path", "Datei", "mono", true)], 1),
        new("sys.macsecurity", "macsecurity", "Mac-Schutz", Security, "FileVault, Gatekeeper, Systemschutz und die letzte Time-Machine-Sicherung.",
            "M12 3l8 3v6c0 5-3.4 8-8 9-4.6-1-8-4-8-9V6zM8.5 12l2.5 2.5 4.5-5", "Keine Angaben.",
            [new("title", "Punkt"), new("state", "Stand", "badge"), new("note", "Einzelheiten")], 1),
        new("sys.macprofiles", "macprofiles", "Verwaltungsprofile", Security, "Konfigurationsprofile und die Verwaltung (MDM) dieses Macs.",
            "M6 3h9l4 4v14H6zM9 11h6M9 15h4", "Keine Profile installiert.",
            [new("title", "Profil"), new("maker", "Organisation"), new("account", "Gilt für"), new("installed", "Installiert", "date"), new("state", "Entfernbar", "badge"), new("content", "Inhalt", "lines", true), new("ident", "Kennung", "mono", true)], 6),
        new("sys.profiles", "profiles", "Benutzerprofile", People, "Alle Profile mit Größe und letzter Nutzung.",
            "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0", "Keine Benutzerprofile.",
            [new("title", "Benutzer"), new("size", "Größe", "bytes"), new("used", "Zuletzt benutzt", "date"), new("state", "Stand", "badge"), new("path", "Ordner", "mono"), new("id", "Kennung", "mono", true), new("locked", "Löschen", "", true)], 24),
        new("sys.drives", "drives", "Netzlaufwerke", People, "Verbundene Netzlaufwerke je Benutzer, ohne Zugangsdaten.",
            "M4 6h16v8H4zM12 14v4M6 18h12M8 10h.01", "Keine Netzlaufwerke.",
            [new("title", "Laufwerk"), new("path", "Ziel", "mono"), new("account", "Benutzer"), new("state", "Stand", "badge"), new("sid", "", "hidden"), new("session", "", "hidden")]),
        new("sys.onedrive", "onedrive", "OneDrive", People, "Ob OneDrive eingerichtet ist und Desktop, Dokumente und Bilder sichert.",
            "M7 18a4 4 0 0 1-.5-8A6 6 0 0 1 18 9a4.5 4.5 0 0 1 0 9z", "OneDrive ist nicht eingerichtet.",
            [new("title", "Benutzer"), new("state", "Gesicherte Ordner", "badge"), new("mail", "Konto"), new("kind", "Art"), new("missing", "Nicht gesichert"), new("path", "Ordner", "mono", true), new("version", "Version", "mono", true)], 6),
        new("sys.outlook", "outlook", "Outlook-Dateien", People, "PST- und OST-Dateien mit Größe. Den Inhalt liest Bastion nie.",
            "M3 6h18v12H3zM3 7l9 7 9-7", "Keine PST- oder OST-Dateien.",
            [new("title", "Datei"), new("kind", "Art"), new("size", "Größe", "bytes"), new("state", "Hinweis", "badge"), new("account", "Benutzer"), new("changed", "Geändert", "date"), new("path", "Ordner", "mono")], 12),
        new("sys.entra", "entra", "Entra ID & Intune", People, "Ob und wo das Gerät angemeldet ist und wer es verwaltet.",
            "M12 3l9 9-9 9-9-9zM12 8v8M8.5 12h7", "Weder in Entra ID noch in einer Domäne.",
            [new("title", "Angemeldet bei"), new("kind", "Art"), new("state", "Stand", "badge"), new("account", "Benutzer"), new("manager", "Verwaltet durch"), new("since", "Seit", "day", true), new("ident", "Geräte-ID", "mono", true), new("tenant", "Mandanten-ID", "mono", true)], 3),
        new("sys.policies", "policies", "Gruppenrichtlinien", People, "Angewendete Gruppenrichtlinien, für den Computer und für jeden Benutzer.",
            "M5 4h14v16H5zM8 8h8M8 12h8M8 16h5", "Keine Gruppenrichtlinien angewendet.",
            [new("title", "Richtlinie"), new("scope", "Gilt für"), new("link", "Verknüpft mit"), new("last", "Zuletzt verarbeitet", "date"), new("ident", "Kennung", "mono", true), new("path", "Ordner", "mono", true)], 1),
        new("sys.wifi", "wifi", "WLAN-Profile", Network, "Gespeicherte WLANs. Nur Namen und Art, nie die Schlüssel.",
            "M4 10a12 12 0 0 1 16 0M7 13.5a7.5 7.5 0 0 1 10 0M10 17a3 3 0 0 1 4 0", "Keine WLANs gespeichert.",
            [new("title", "WLAN"), new("state", "Verschlüsselung", "badge"), new("auto", "Verbindet von selbst"), new("adapter", "Netzwerkkarte")], 6),
        new("sys.vpn", "vpn", "VPN-Verbindungen", Network, "Im Betriebssystem eingerichtete VPN-Verbindungen, ohne Zugangsdaten.",
            "M12 3l8 3v6c0 4.5-3.2 7.8-8 9-4.8-1.2-8-4.5-8-9V6z", "Keine VPN-Verbindungen eingerichtet.",
            [new("title", "Verbindung"), new("host", "Server", "mono"), new("kind", "Art"), new("account", "Benutzer")], 6),
        new("sys.cron", "cron", "Cronjobs und Timer", Server, "Zeitgesteuerte Befehle unter Linux und auf dem Mac. Anlegen und ändern geht hier und unter „Autostart / Aufgaben“.",
            "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2", "Keine Cronjobs und Timer.",
            [new("title", "Befehl", "mono"), new("when", "Wann"), new("next", "Nächste Ausführung", "date"), new("account", "Benutzer"), new("state", "Stand", "badge"), new("source", "Steht in", "mono"), new("note", "Kommentar"), new("expr", "Zeitplan", "mono", true), new("id", "", "hidden"), new("kind", "", "hidden"), new("locked", "Ändern", "", true)], 1),
        new("sys.sql", "sql", "SQL-Server", Server, "SQL-Server mit Version und Datenbanken.",
            "M12 3c4.4 0 8 1.3 8 3s-3.6 3-8 3-8-1.3-8-3 3.6-3 8-3zM4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3", "Kein SQL-Server gefunden.",
            [new("title", "Datenbank"), new("instance", "Server"), new("size", "Größe", "bytes"), new("logs", "Protokoll", "bytes"), new("state", "Stand", "badge"), new("version", "Version"), new("backup", "Letzte Sicherung", "date"), new("note", "Hinweis", "", true)], 6),
        new("sys.websites", "websites", "IIS-Webseiten", Server, "Webseiten des IIS mit Adressen und Zertifikat.",
            "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18", "Keine Webseiten.",
            [new("title", "Webseite"), new("state", "Stand", "badge"), new("hosts", "Adressen", "lines"), new("cert", "Zertifikat"), new("expires", "Läuft ab", "day"), new("path", "Ordner", "mono", true), new("pool", "Anwendungspool", "", true)], 1),
        new("sys.dhcp", "dhcp", "DHCP-Bereiche", Server, "Adressbereiche des DHCP-Servers und wie voll sie sind.",
            "M4 6h16v12H4zM8 10h.01M12 10h.01M16 10h.01M8 14h8", "Keine DHCP-Bereiche.",
            [new("title", "Bereich"), new("range", "Adressen", "mono"), new("state", "Belegt", "badge"), new("used", "Vergeben", "num"), new("free", "Frei", "num"), new("active", "Aktiv"), new("lease", "Lease-Dauer")], 1),
        new("sys.dns", "dns", "DNS-Zonen", Server, "Zonen des DNS-Servers.",
            "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3v18", "Keine DNS-Zonen.",
            [new("title", "Zone"), new("kind", "Art"), new("ad", "Im Active Directory"), new("dynamic", "Dynamische Einträge"), new("state", "Stand", "badge")], 6),
        new("sys.exchange", "exchange", "Exchange", Server, "Version, Datenbanken und Postfächer mit Größe. Den Inhalt liest Bastion nie.",
            "M3 6h18v12H3zM3 7l9 7 9-7M12 14v7", "Kein Exchange gefunden.",
            [new("title", "Eintrag"), new("kind", "Art"), new("size", "Größe", "bytes"), new("items", "Elemente", "num"), new("state", "Stand", "badge"), new("version", "Version"), new("store", "Datenbank"), new("last", "Letzte Anmeldung", "date")], 12),
        new("sys.domain", "domain", "Domänencontroller", Server, "Rollen und Replikation dieses Domänencontrollers.",
            "M12 3v6M5 21v-5h14v5M12 9v7M9 3h6v6H9z", "Kein Domänencontroller.",
            [new("title", "Punkt"), new("state", "Stand", "badge"), new("note", "Einzelheiten"), new("last", "Zuletzt erfolgreich", "date")], 3),
        new("sys.stale", "stale", "Ungenutzte Konten", Server, "Aktive Konten der Domäne, die sich seit 90 Tagen nicht angemeldet haben.",
            "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 9-7.9M16 16l5 5M21 16l-5 5", "Keine lange ungenutzten Konten.",
            [new("title", "Konto"), new("kind", "Art"), new("last", "Letzte Anmeldung", "day"), new("state", "Seit", "badge"), new("created", "Angelegt", "day"), new("path", "Ort im Verzeichnis", "mono", true)], 24),
        new("sys.licenses", "licenses", "Lizenzen", Server, "Ablaufende Testversionen von Windows Server und RDS-Lizenzen mit Anzahl.",
            "M4 5h16v11H4zM8 9h8M8 12h5M14 16v5l2-1.5 2 1.5v-5", "Keine ablaufenden Lizenzen und keine RDS-Lizenzen.",
            [new("title", "Lizenz"), new("state", "Stand", "badge"), new("until", "Gültig bis", "day"), new("total", "Anzahl", "num"), new("used", "Vergeben", "num"), new("kind", "Art")], 12),
        new("opn.system", "opnsystem", "OPNsense & pfSense", Firewall, "Version, Lizenzart, verfügbare Updates und was die Firewall sonst über sich meldet.",
            "M12 3l8 3v6c0 5-3.4 8-8 9-4.6-1-8-4-8-9V6zM8 10h8M8 14h5", "Keine Angaben.",
            [new("title", "Punkt"), new("value", "Wert"), new("state", "Stand", "badge")]),
        new("opn.interfaces", "opninterfaces", "Schnittstellen", Firewall, "Zugewiesene Schnittstellen mit Adresse, Tempo und Zustand.",
            "M4 7h16v10H4zM8 17v3M12 17v3M16 17v3M8 11h.01M12 11h.01M16 11h.01", "Keine Schnittstellen zugewiesen.",
            [new("title", "Schnittstelle"), new("device", "Netzwerkkarte", "mono"), new("state", "Stand", "badge"), new("ipv4", "IPv4", "lines"), new("ipv6", "IPv6", "lines"), new("kind", "Vergabe"), new("speed", "Tempo"), new("mac", "MAC-Adresse", "mono", true), new("mtu", "MTU", "num", true), new("key", "Kennung", "mono", true)]),
        new("opn.gateways", "opngateways", "Gateways", Firewall, "Wege ins Internet und ob sie gerade antworten.",
            "M4 12h13M13 7l5 5-5 5M20 4v16", "Keine Gateways eingerichtet.",
            [new("title", "Gateway"), new("address", "Adresse", "mono"), new("interface", "Schnittstelle"), new("state", "Stand", "badge"), new("delay", "Antwortzeit"), new("jitter", "Schwankung"), new("loss", "Paketverlust"), new("default", "Standard"), new("about", "Beschreibung", "", true)]),
        new("opn.vpn", "opnvpn", "VPN-Tunnel", Firewall, "WireGuard, OpenVPN und IPsec auf der Firewall: wer verbunden ist und wie viel übertragen wurde.",
            "M12 3l8 3v6c0 4.5-3.2 7.8-8 9-4.8-1.2-8-4.5-8-9V6zM9 12l2 2 4-4", "Kein VPN eingerichtet.",
            [new("title", "Name"), new("kind", "Art"), new("tunnel", "Tunnel"), new("state", "Stand", "badge"), new("remote", "Gegenstelle", "mono"), new("last", "Zuletzt verbunden", "date"), new("received", "Empfangen", "bytes"), new("sent", "Gesendet", "bytes")]),
        new("opn.plugins", "opnplugins", "Plugins", Firewall, "Installierte Erweiterungen der Firewall und ob es neuere gibt.",
            "M9 3v4M15 3v4M6 7h12v5a6 6 0 0 1-12 0zM12 18v3", "Keine Plugins installiert.",
            [new("title", "Plugin"), new("version", "Version", "mono"), new("newer", "Neuere Version", "mono"), new("state", "Stand", "badge"), new("about", "Beschreibung"), new("source", "Quelle", "", true), new("ident", "Paket", "mono", true)]),
        new(FirewallHistory, "opnhistory", "Änderungen an der Konfiguration", Firewall, "Wer wann etwas an der Firewall geändert hat, soweit sie es noch weiß.",
            "M12 21a9 9 0 1 0-9-9M3 5v7h5M12 7v5l3 2", "Keine Änderungen bekannt.",
            [new("title", "Änderung"), new("account", "Benutzer"), new("changed", "Zeitpunkt", "date"), new("state", "Stand", "badge"), new("size", "Größe", "bytes"), new("sha256", "Prüfsumme", "mono", true)]),
        new(HomeAssistantSystem, "hasystem", "Home Assistant", HomeAssistant, "Versionen, Zustand und letzte Sicherung.",
            "M12 3l9 8.5V20H3v-8.5zM12 20v-9M12 17l-3.5-3.5M12 15l3.5-3.5", "Keine Angaben.",
            [new("title", "Punkt"), new("value", "Wert"), new("state", "Stand", "badge")]),
        new(HomeAssistantApps, "haapps", "Apps", HomeAssistant, "Installierte Apps, früher Add-ons. Updates dafür stehen im Reiter „Updates“.",
            "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z", "Keine Apps installiert.",
            [new("title", "App"), new("state", "Stand", "badge"), new("version", "Version", "mono"), new("newer", "Neuere Version", "mono"), new("boot", "Startet von selbst"), new("source", "Quelle"), new("auto", "Automatische Updates", "", true), new("watchdog", "Watchdog", "", true), new("guarded", "Geschützter Modus", "", true), new("about", "Beschreibung", "", true), new("ident", "Kennung", "mono", true)]),
        new(HomeAssistantBackups, "habackups", "Sicherungen", HomeAssistant, "Sicherungen, die Home Assistant kennt, auch die automatischen.",
            "M4 6c0-1.7 3.6-3 8-3s8 1.3 8 3-3.6 3-8 3-8-1.3-8-3zM4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3", "Keine Sicherungen vorhanden.",
            [new("title", "Sicherung"), new("changed", "Erstellt", "date"), new("kind", "Umfang"), new("size", "Größe", "bytes"), new("state", "Schutz", "badge"), new("place", "Speicherort", "lines"), new("content", "Inhalt", "lines", true), new("ident", "Kennung", "mono", true)]),
        new("ha.issues", "haissues", "Meldungen", HomeAssistant, "Was Home Assistant selbst bemängelt, dort steht es unter „Reparaturen“.",
            "M12 4l9 16H3zM12 10v4M12 17h.01", "Home Assistant meldet keine Probleme.",
            [new("title", "Meldung"), new("state", "Stand", "badge"), new("place", "Bereich"), new("subject", "Betrifft"), new("hint", "Vorschläge", "lines"), new("ident", "Kennung", "mono", true)]),
    ];

    private static readonly Dictionary<string, SystemArea> ByKind = All.ToDictionary(a => a.Kind);
    public static SystemArea? Find(string? kind) => kind is not null && ByKind.TryGetValue(kind, out var area) ? area : null;
    public static SystemArea? FindKey(string? key) => All.FirstOrDefault(a => a.Key == key);
}
