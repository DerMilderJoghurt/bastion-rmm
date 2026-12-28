namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    // PostgreSQL und MySQL merken sich nicht, wann sie zuletzt gesichert wurden. „backup“ sind deshalb nur Sicherungen über Bastion.
    private static readonly IReadOnlyList<ServiceOp> OpenDbInstanceOps =
    [
        new("backup.all", "Alle Datenbanken sichern …", I.Load, "instances") { Many = false, When = CanManage, Long = true, Ok = "Jetzt sichern", Fields = [DumpFolder, DumpKeep], Text = "Sichert eine Datenbank nach der anderen, jede in eine eigene Datei. Alle können dabei weiterarbeiten." },
        new("instance.reload", "Einstellungen neu laden", I.Again, "instances") { Many = false, When = "can=1;reload=1", Text = "Übernimmt geänderte Einstellungen, ohne jemanden zu trennen." },
        new("instance.restart", "Neu starten …", I.Again, "instances") { Many = false, When = "restart=1", Danger = true, Ok = "Neu starten", Seconds = 180, Text = "Alle Verbindungen werden getrennt. Programme, die die Datenbank brauchen, stehen für kurze Zeit still.", Fields = [Reason] },
    ];

    private static ServiceField DumpFolder => new("folder", "Zielordner", "file", "Liegt die Datenbank in einem Container, landet die Datei trotzdem auf dem Gerät selbst.", true, "/var/backups/bastion", Max: 300);
    private static ServiceField DumpKeep => new("keep", "Sicherungen von Bastion behalten", "choice", "Betrifft nur Dateien, die Bastion in diesem Ordner angelegt hat.", true, "0", Choices: [C("0", "Alle"), C("7", "7 Tage"), C("14", "14 Tage"), C("30", "30 Tage"), C("90", "90 Tage")]);
    private static ServiceOp DumpOp => new("db.backup", "Jetzt sichern …", I.Load, "databases") { Quick = true, When = CanManage, Long = true, Ok = "Jetzt sichern", Fields = [DumpFolder, DumpKeep], Text = "Bastion legt je Datenbank eine Datei mit Name, Datum und Uhrzeit an. Alle können dabei weiterarbeiten." };

    /// <summary>Unter Linux im Dienst und in Docker-Containern, unter Windows nur Dienst, Version und Datenordner (ab 0.104.0).</summary>
    public static readonly ServerService Postgres = new("postgres", "PostgreSQL", "Datenbanken, Sitzungen, Benutzer, Replikation und Einstellungen.", [],
    [
        new("instances", "Instanzen", "Kein PostgreSQL gefunden.",
            [new("title", "Instanz"), new("product", "Version", "sub"), new("state", "Stand", "badge"), new("accessText", "Zugriff von Bastion", "badge"), new("support", "Updates bis", "day"), new("connections", "Verbindungen"), new("hit", "Treffer im Zwischenspeicher"), new("started", "Läuft seit", "date"), new("listen", "Erreichbar von"), new("ssl", "Verschlüsselte Verbindung"),
             new("vacuum", "Automatisches Aufräumen"), new("path", "Datenordner", "mono"), new("free", "Frei auf dem Laufwerk", "bytes"), new("source", "Installiert als"), new("note", "Hinweis", "lines", true), Hide("can"), Hide("reload"), Hide("restart"), Hide("run"), Hide("used"), Hide("max"), Hide("pending"), Hide("access"), Tone]),
        new("databases", "Datenbanken", "Es gibt keine eigene Datenbank.",
            [new("title", "Datenbank"), new("owner", "Besitzer", "sub"), new("size", "Größe", "bytes"), new("connections", "Verbindungen", "num"), new("hit", "Treffer im Zwischenspeicher"), new("dead", "Aufräumbedarf"), new("backup", "Gesichert über Bastion", "date"), new("encoding", "Zeichensatz"), new("deadlocks", "Gegenseitige Sperren", "num", true),
             new("age", "Alter der Transaktionen", "percent", true), new("collation", "Sortierung", "mono", true), Hide("can"), Hide("instance"), Locked, Tone]),
        new("sessions", "Sitzungen", "Gerade ist niemand verbunden.",
            [new("title", "Nr.", "num"), new("user", "Benutzer"), new("device", "Von", "device"), new("database", "Datenbank"), new("state", "Zustand", "badge"), new("since", "Seit", "date"), new("query", "Abfrage", "mono"), new("program", "Programm", "", true), new("wait", "Wartet auf", "", true),
             Hide("blockedBy"), Hide("blocks"), Hide("active"), Hide("can"), Hide("instance"), Tone], ["database", "state"]),
        new("users", "Benutzer", "Ohne Zugriff zeigt PostgreSQL seine Benutzer nicht.",
            [new("title", "Benutzer"), new("rights", "Rechte", "lines"), new("state", "Anmeldung", "badge"), new("member", "Mitglied in", "lines"), new("limit", "Höchstens Verbindungen", "num"), new("until", "Kennwort gültig bis", "date"), Hide("on"), Hide("super"), Hide("can"), Hide("instance"), Locked, Tone], ["state"]),
        new("replication", "Replikation", "Keine Replikation eingerichtet.",
            [new("title", "Partner"), new("role", "Rolle", "sub"), new("state", "Stand", "badge"), new("lag", "Rückstand"), new("held", "Hält zurück", "bytes"), new("mode", "Art"), new("address", "Adresse", "mono"), Hide("lagSeconds"), Hide("slot"), Hide("can"), Hide("instance"), Tone]),
        new("settings", "Einstellungen", "Ohne Zugriff zeigt PostgreSQL seine Einstellungen nicht.",
            [new("title", "Einstellung"), new("text", "Erklärung", "sub"), new("value", "Wert", "mono"), new("fallback", "Ab Werk", "mono"), new("when", "Wirkt"), new("source", "Festgelegt in", "mono", true), Hide("edit"), Hide("can"), Hide("instance"), Tone]),
    ],
    [
        .. OpenDbInstanceOps, DumpOp,
        new("db.vacuum", "Aufräumen und Statistik erneuern …", I.Broom, "databases") { When = CanManage, Long = true, Ok = "Aufräumen", Text = "Macht den Platz gelöschter Zeilen wieder frei und erneuert die Statistik (VACUUM ANALYZE). Alle können dabei weiterarbeiten." },
        new("session.cancel", "Abfrage abbrechen", I.Stop, "sessions") { When = "can=1;active=1", Text = "Bricht nur die laufende Abfrage ab, die Verbindung bleibt." },
        new("session.kill", "Sitzung beenden …", I.X, "sessions") { Quick = true, When = CanManage, Danger = true, Ok = "Beenden", Text = "Die Verbindung wird getrennt. Was darin noch nicht gespeichert war, macht PostgreSQL rückgängig.", Fields = [Reason] },
        new("user.off", "Anmeldung sperren …", I.Lock, "users") { When = "can=1;on=1", Danger = true, Ok = "Sperren", Text = "Der Benutzer kann sich nicht mehr neu anmelden. Offene Verbindungen bleiben, bis jemand sie beendet.", Warn = "Programme mit diesem Benutzer funktionieren dann nicht mehr.", Fields = [Reason] },
        new("user.on", "Anmeldung erlauben", I.Ok, "users") { When = "can=1;on=0" },
        new("setting.set", "Ändern …", I.Pen, "settings") { Many = false, Quick = true, When = "can=1;edit=1", Ok = "Speichern", Text = "Bastion speichert den Wert und lädt die Einstellungen neu. Steht bei „Wirkt“ etwas von Neustart, gilt er erst danach.", Fields = [new("value", "Neuer Wert", Hint: "Mit Einheit, zum Beispiel 256MB oder 30s. Leer = wieder wie ab Werk.", From: "value")] },
    ]) { Instances = "instances" };

    /// <summary>MySQL und MariaDB sprechen dieselbe Sprache und teilen sich deshalb Beschreibung und Stand (ab 0.104.0).</summary>
    public static readonly ServerService Mysql = new("mysql", "MySQL und MariaDB", "Datenbanken, Sitzungen, Benutzer, Replikation und Einstellungen.", [],
    [
        new("instances", "Instanzen", "Weder MySQL noch MariaDB gefunden.",
            [new("title", "Instanz"), new("product", "Version", "sub"), new("state", "Stand", "badge"), new("accessText", "Zugriff von Bastion", "badge"), new("support", "Updates bis", "day"), new("connections", "Verbindungen"), new("hit", "Treffer im Zwischenspeicher"), new("started", "Läuft seit", "date"), new("listen", "Erreichbar von"), new("ssl", "Verschlüsselte Verbindung"),
             new("slow", "Langsame Abfragen"), new("path", "Datenordner", "mono"), new("free", "Frei auf dem Laufwerk", "bytes"), new("source", "Installiert als"), new("note", "Hinweis", "lines", true), Hide("can"), Hide("reload"), Hide("restart"), Hide("run"), Hide("used"), Hide("max"), Hide("access"), Tone]),
        new("databases", "Datenbanken", "Es gibt keine eigene Datenbank.",
            [new("title", "Datenbank"), new("engine", "Speicherart", "sub"), new("size", "Größe", "bytes"), new("tables", "Tabellen", "num"), new("charset", "Zeichensatz"), new("connections", "Verbindungen", "num"), new("backup", "Gesichert über Bastion", "date"), new("waste", "Leerer Platz darin", "bytes"), new("collation", "Sortierung", "mono", true), Hide("old"), Hide("can"), Hide("instance"), Tone]),
        new("sessions", "Sitzungen", "Gerade ist niemand verbunden.",
            [new("title", "Nr.", "num"), new("user", "Benutzer"), new("device", "Von", "device"), new("database", "Datenbank"), new("state", "Zustand", "badge"), new("since", "Seit", "date"), new("query", "Abfrage", "mono"), Hide("blockedBy"), Hide("blocks"), Hide("active"), Hide("can"), Hide("instance"), Locked, Tone], ["database", "state"]),
        new("users", "Benutzer", "Ohne Zugriff zeigt der Server seine Benutzer nicht.",
            [new("title", "Benutzer"), new("host", "Darf von", "mono"), new("rights", "Rechte"), new("state", "Anmeldung", "badge"), new("method", "Anmeldeart"), Hide("on"), Hide("super"), Hide("open"), Hide("can"), Hide("instance"), Locked, Tone], ["state"]),
        new("replication", "Replikation", "Keine Replikation eingerichtet.",
            [new("title", "Partner"), new("role", "Rolle", "sub"), new("state", "Stand", "badge"), new("lag", "Rückstand"), new("error", "Fehler", "lines"), Hide("lagSeconds"), Hide("instance"), Tone]),
        new("settings", "Einstellungen", "Ohne Zugriff zeigt der Server seine Einstellungen nicht.",
            [new("title", "Einstellung"), new("text", "Erklärung", "sub"), new("shown", "Wert"), new("value", "Rohwert", "mono", true), new("when", "Wirkt"), Hide("edit"), Hide("can"), Hide("instance"), Tone]),
    ],
    [
        .. OpenDbInstanceOps.Where(o => o.Key != "instance.reload"), DumpOp,
        new("db.optimize", "Prüfen und optimieren …", I.Ok, "databases") { When = CanManage, Long = true, Ok = "Prüfen und optimieren", Text = "Prüft alle Tabellen, repariert alte MyISAM-Tabellen und gibt leeren Platz zurück.", Warn = "Große Tabellen lassen sich dabei zeitweise nicht ändern. Am besten außerhalb der Arbeitszeit." },
        new("session.cancel", "Abfrage abbrechen", I.Stop, "sessions") { When = "can=1;active=1", Text = "Bricht nur die laufende Abfrage ab, die Verbindung bleibt." },
        new("session.kill", "Sitzung beenden …", I.X, "sessions") { Quick = true, When = CanManage, Danger = true, Ok = "Beenden", Text = "Die Verbindung wird getrennt. Was darin noch nicht gespeichert war, macht der Server rückgängig.", Fields = [Reason] },
        new("user.off", "Anmeldung sperren …", I.Lock, "users") { When = "can=1;on=1", Danger = true, Ok = "Sperren", Text = "Der Benutzer kann sich nicht mehr neu anmelden. Offene Verbindungen bleiben, bis jemand sie beendet.", Warn = "Programme mit diesem Benutzer funktionieren dann nicht mehr.", Fields = [Reason] },
        new("user.on", "Anmeldung erlauben", I.Ok, "users") { When = "can=1;on=0" },
        new("setting.set", "Ändern …", I.Pen, "settings") { Many = false, Quick = true, When = "can=1;edit=1", Ok = "Speichern", Text = "Gilt sofort. Bei einem Dienst schreibt Bastion den Wert auch in eine eigene Datei, damit er einen Neustart überlebt. In einem Container gilt er nur bis zu dessen Neustart.", Fields = [new("value", "Neuer Wert", Hint: "Größen in Byte oder mit K, M, G.", Required: true, From: "value", Max: 60)] },
    ]) { Instances = "instances" };
}
