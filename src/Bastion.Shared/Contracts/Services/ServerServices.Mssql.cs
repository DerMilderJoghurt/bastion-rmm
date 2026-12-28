namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    private const string CanManage = "can=1";

    /// <summary>
    /// Was der Agent liest, entscheidet das Recht des Systemkontos im SQL Server: Ohne Zugriff kommen nur Dienst, Version und Dateien (ab 0.104.0).
    /// Datenbanken löschen, wiederherstellen und freie Abfragen gibt es bewusst nicht.
    /// </summary>
    public static readonly ServerService Mssql = new("mssql", "SQL Server", "Datenbanken, Sicherungen, Agent-Jobs, Sitzungen und Einstellungen.",
        [C("MSSQLSERVER", "SQL Server"), C("MSSQL$*", "SQL Server"), C("SQLSERVERAGENT", "SQL Server-Agent (führt die Jobs aus)"), C("SQLAgent$*", "SQL Server-Agent (führt die Jobs aus)"), C("SQLBrowser", "SQL Server Browser (nur für mehrere Instanzen nötig)"), C("SQLWriter", "VSS Writer (Sicherungen anderer Programme)")],
    [
        new("instances", "Instanzen", "Kein SQL Server gefunden.",
            [new("title", "Instanz"), new("product", "Version", "sub"), new("state", "Stand", "badge"), new("accessText", "Zugriff von Bastion", "badge"), new("build", "Build", "mono"), new("memory", "Arbeitsspeicher"), new("started", "Läuft seit", "date"), new("login", "Anmeldung"), new("sa", "Anmeldung „sa“"),
             new("cluster", "Hochverfügbarkeit"), new("port", "TCP-Port", "mono"), new("account", "Bastion arbeitet als", "mono", true), new("backupDir", "Sicherungsordner", "mono", true), new("free", "Frei auf dem Sicherungslaufwerk", "bytes", true), new("agentText", "Agent-Dienst"), new("note", "Hinweis", "lines", true),
             Hide("access"), Hide("run"), Hide("agent"), Hide("can"), Hide("express"), Tone]),
        new("databases", "Datenbanken", "Auf dieser Instanz gibt es keine Datenbank.",
            [new("title", "Datenbank"), new("model", "Wiederherstellungsmodell", "sub"), new("state", "Zustand", "badge"), new("size", "Größe", "bytes"), new("log", "Protokoll belegt", "percent"), new("backup", "Letzte Sicherung", "date"), new("backupBy", "Gesichert als"), new("logBackup", "Protokoll gesichert", "date"),
             new("check", "Prüfung auf Schäden", "date"), new("users", "Verbindungen", "num"), new("kind", "Art"), new("logSize", "Protokoll", "bytes", true), new("owner", "Besitzer", "", true), new("created", "Angelegt", "date", true), new("compat", "Kompatibilität", "", true), new("collation", "Sortierung", "mono", true), new("path", "Dateien", "lines", true), new("wait", "Protokoll wartet auf", "", true),
             Hide("online"), Hide("system"), Hide("full"), Hide("can"), Hide("backupDir"), Hide("neverChecked"), Hide("instance"), Locked, Tone], ["state", "kind"]),
        new("jobs", "Agent-Jobs", "Es gibt keine Agent-Jobs. Die Express-Ausgaben haben keinen Agent.",
            [new("title", "Job"), new("category", "Kategorie", "sub"), new("on", "An", "badge"), new("state", "Letztes Ergebnis", "badge"), new("last", "Letzter Lauf", "date"), new("duration", "Dauer"), new("next", "Nächster Lauf", "date"), new("schedule", "Zeitplan"), new("fails", "Hintereinander gescheitert", "num", true), new("step", "Schritt", "", true),
             new("message", "Letzte Meldung", "lines", true), new("owner", "Läuft als", "mono", true), Hide("enabled"), Hide("running"), Hide("can"), Hide("result"), Hide("instance"), Tone], ["state", "on"]),
        new("sessions", "Sitzungen", "Gerade ist niemand verbunden.",
            [new("title", "Nr.", "num"), new("device", "Gerät", "device"), new("user", "Benutzer"), new("program", "Programm"), new("database", "Datenbank"), new("state", "Zustand", "badge"), new("since", "Seit", "date"), new("command", "Tut gerade", "", true), new("cpu", "Prozessorzeit in Sekunden", "num", true), new("open", "Offene Transaktionen", "num", true),
             Hide("blockedBy"), Hide("blocks"), Hide("wait"), Hide("can"), Hide("instance"), Tone], ["database", "state"]),
        new("settings", "Einstellungen", "Ohne Zugriff zeigt der SQL Server seine Einstellungen nicht.",
            [new("title", "Einstellung"), new("text", "Erklärung", "sub"), new("shown", "Wert", "badge"), new("advice", "Vorschlag"), new("value", "Rohwert", "", true), Hide("edit"), Hide("can"), Hide("instance"), Tone]),
    ],
    [
        new("access.grant", "Zugriff einrichten …", I.Lock, "instances")
        {
            Many = false, Quick = true, When = "run=1;access!=manage", Ok = "Einrichten", Seconds = 60,
            Text = "Seit SQL Server 2012 darf das Systemkonto von Windows dort nichts lesen. Melde dich einmal mit einem Konto an, das Vollzugriff (sysadmin) hat. Danach arbeitet Bastion mit dem Systemkonto. Das Kennwort wird nur dieses eine Mal benutzt und nicht gespeichert.",
            Fields = [new("level", "Was soll Bastion dürfen?", "choice", "Sichern, Jobs starten und Sitzungen beenden geht nur mit Vollzugriff.", true, "view", Choices: [C("view", "Nur ansehen (empfohlen zum Start)"), C("manage", "Ansehen und bedienen (Vollzugriff)")]),
                      new("login", "Anmeldung", "choice", "", true, "windows", Choices: [C("windows", "Windows-Konto"), C("sql", "Konto im SQL Server, zum Beispiel sa")]),
                      new("user", "Benutzer", "account", "Bei einem Windows-Konto mit Domäne, zum Beispiel FIRMA\\Name.", true, Max: 128), new("password", "Kennwort", "secret", Required: true, Max: 128)],
        },
        new("access.command", "Befehl dafür anzeigen …", I.Copy, "instances") { Many = false, Query = true, When = "access!=manage", Ok = "Befehl zeigen", Text = "Diesen Befehl kannst du selbst im SQL Server Management Studio ausführen, dann braucht Bastion kein Kennwort.", Fields = [new("level", "Was soll Bastion dürfen?", "choice", "", true, "view", Choices: [C("view", "Nur ansehen (empfohlen zum Start)"), C("manage", "Ansehen und bedienen (Vollzugriff)")])] },
        new("access.revoke", "Zugriff entziehen …", I.X, "instances") { Many = false, Danger = true, When = "can=1", Ok = "Entziehen", Text = "Bastion sieht danach nur noch Dienst, Version und Dateien. Sicherungen und Agent-Jobs laufen weiter.", Fields = [Reason] },
        new("backup.all", "Alle Datenbanken sichern …", I.Load, "instances") { Many = false, When = CanManage, Long = true, Ok = "Jetzt sichern", Fields = BackupFields, Text = "Sichert alle eigenen Datenbanken, die online sind, eine nach der anderen." },

        new("db.backup", "Jetzt sichern …", I.Load, "databases") { Quick = true, When = "can=1;online=1", Long = true, Ok = "Jetzt sichern", Fields = BackupFields, Text = "Jede Datenbank bekommt eine eigene Datei mit Name, Datum und Uhrzeit." },
        new("db.check", "Auf Schäden prüfen …", I.Ok, "databases") { When = "can=1;online=1", Long = true, Ok = "Prüfen", Text = "Liest die ganze Datenbank einmal durch (DBCC CHECKDB) und ändert nichts. Bei großen Datenbanken macht das den Server für eine Weile langsamer." },
        new("db.sessions", "Verbindungen zeigen", I.Glass, "databases") { Many = false, Query = true, When = "can=1;online=1", Columns = [new("title", "Gerät", "device"), new("user", "Benutzer"), new("program", "Programm"), new("count", "Verbindungen", "num"), new("last", "Zuletzt aktiv", "date")] },
        new("db.shrink", "Protokoll verkleinern …", I.Broom, "databases")
        {
            Many = false, When = "can=1;online=1;system=0", Danger = true, Ok = "Verkleinern", Seconds = 300, Text = "Gibt den leeren Platz in der Protokolldatei an Windows zurück. Daten gehen dabei nicht verloren.", Warn = "Hilft nur einmalig. Wächst das Protokoll immer wieder, fehlen Sicherungen des Protokolls.",
            Fields = [new("target", "Danach noch so viele MB", "int", "Nicht zu klein, sonst wächst es gleich wieder und bremst dabei.", true, "1024", Min: 64, Max: 10_000_000)],
        },
        new("db.online", "Online nehmen", I.Play, "databases") { Quick = true, When = "can=1;online=0;system=0", Seconds = 300, Text = "Die Datenbank ist danach wieder erreichbar." },
        new("db.offline", "Offline nehmen …", I.Stop, "databases") { When = "can=1;online=1;system=0", Danger = true, Ok = "Offline nehmen", Seconds = 300, Text = "Alle Verbindungen zu dieser Datenbank werden sofort getrennt. Bis du sie wieder online nimmst, kommt niemand daran.", Warn = "Nicht gespeicherte Eingaben gehen verloren.", Fields = [Reason] },

        new("job.start", "Jetzt starten", I.Play, "jobs") { Quick = true, When = "can=1;running=0", Text = "Der Job läuft sofort, der Zeitplan bleibt." },
        new("job.stop", "Anhalten …", I.Stop, "jobs") { Quick = true, When = "can=1;running=1", Danger = true, Ok = "Anhalten", Text = "Der laufende Schritt wird abgebrochen. Was der Job schon getan hat, bleibt so." },
        new("job.history", "Letzte Läufe und Meldungen", I.Clock, "jobs") { Many = false, Query = true, Columns = [new("title", "Zeitpunkt", "date"), new("step", "Schritt"), new("result", "Ergebnis", "badge"), new("duration", "Dauer"), new("message", "Meldung", "lines"), Tone] },
        new("job.on", "Einschalten", I.Ok, "jobs") { When = "can=1;enabled=0", Later = true },
        new("job.off", "Ausschalten …", I.Pause, "jobs") { When = "can=1;enabled=1", Danger = true, Ok = "Ausschalten", Later = true, Text = "Der Job läuft dann nicht mehr nach Zeitplan, bis ihn jemand wieder einschaltet.", Fields = [Reason] },

        new("session.kill", "Sitzung beenden …", I.X, "sessions") { Quick = true, When = CanManage, Danger = true, Ok = "Beenden", Text = "Der SQL Server trennt die Verbindung und macht alles rückgängig, was darin noch nicht gespeichert war. Das kann dauern.", Warn = "Das Programm des Benutzers meldet danach meist einen Fehler.", Fields = [Reason] },
        new("setting.set", "Ändern …", I.Pen, "settings") { Many = false, Quick = true, When = "can=1;edit=1", Ok = "Speichern", Later = true, Text = "Gilt sofort, ohne Neustart des SQL Servers.", Fields = [new("value", "Neuer Wert", "int", "Bei Schaltern: 1 = an, 0 = aus.", true, From: "value", Max: int.MaxValue)] },
    ]) { Instances = "instances" };

    private static ServiceField[] BackupFields =>
    [
        Folder("Leer lassen geht nicht. Vorgeschlagen ist der Sicherungsordner der Instanz.", "backupDir"),
        new("copy", "Kopiesicherung", "bool", "Die Sicherungskette von Veeam oder anderen Programmen bleibt dadurch heil. Nur ausschalten, wenn du weißt, was das bewirkt.", Default: "1"),
        new("compress", "Komprimieren", "bool", "Kleiner, kostet kurz Prozessorleistung.", Default: "1"),
        new("verify", "Danach überprüfen", "bool", "Liest die Datei einmal ganz zurück.", Default: "1"),
    ];
}
