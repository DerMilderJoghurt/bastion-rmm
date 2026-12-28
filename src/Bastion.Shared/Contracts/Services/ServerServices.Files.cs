namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    private static readonly ServiceField[] QuotaFields = [new("limit", "Grenze in GB", "int", Required: true, From: "limitGb", Min: 1, Max: 1_000_000), new("kind", "Art", "choice", Required: true, Default: "hard", From: "kindKey", Choices: [C("hard", "Hart: danach ist Schluss"), C("soft", "Weich: meldet nur")]), new("warn", "Meldung ab Prozent", "int", "Steht im Ereignisprotokoll des Servers.", true, "85", "warn", Min: 1, Max: 100)];

    /// <summary>Freigaben ändert Bastion über den Bereich „sys.shares“, der auch die Rechte am Ordner kennt.</summary>
    public static readonly ServerService Files = new("files", "Dateiserver", "Freigaben, offene Dateien, Schattenkopien, Kontingente und DFS.",
        [C("LanmanServer", "Server (Freigaben)"), C("DFSR", "DFS-Replikation"), C("Dfs", "DFS-Namespace"), C("SrmSvc", "Ressourcen-Manager für Dateiserver"), C("VSS", "Volumeschattenkopie")],
    [
        new("shares", "Freigaben", "Auf diesem Server ist nichts freigegeben.",
            [new("title", "Freigabe"), new("path", "Ordner", "mono"), new("rights", "Rechte der Freigabe", "lines"), new("state", "Einschätzung", "badge"), new("users", "Benutzer", "num"), new("caching", "Offline-Dateien"), new("description", "Beschreibung", "sub"), new("encrypted", "Verschlüsselt", "", true), new("abe", "Zeigt nur Erlaubtes", "", true),
             Hide("hidden"), Hide("special"), Locked, Tone], ["state"]),
        new("open", "Offene Dateien", "Gerade ist keine Datei offen.",
            [new("title", "Datei"), new("folder", "Ordner", "mono"), new("user", "Benutzer"), new("device", "Von Gerät", "device"), new("since", "Sitzung seit", "date"), new("mode", "Zum", "badge"), new("path", "Ganzer Pfad", "mono", true), Hide("session"), Tone], ["user", "mode"]),
        new("sessions", "Sitzungen", "Niemand ist verbunden.",
            [new("title", "Benutzer"), new("device", "Von Gerät", "device"), new("files", "Offene Dateien", "num"), new("since", "Verbunden seit", "date"), new("idle", "Leerlauf"), new("dialect", "SMB-Version"), new("state", "Schutz", "badge"), Tone]),
        new("volumes", "Laufwerke", "Keine Laufwerke gefunden.",
            [new("title", "Laufwerk"), new("used", "Belegt", "percent"), new("free", "Frei", "bytes"), new("size", "Größe", "bytes"), new("shadow", "Schattenkopien", "badge"), new("shadowUsed", "Belegt von Schattenkopien", "bytes"), new("shadowMax", "Höchstens", "bytes"), new("schedule", "Zeitplan"), new("oldest", "Reicht zurück bis", "date"),
             Hide("on"), Hide("maxGb"), Hide("times"), Hide("days"), Tone]),
        new("shadows", "Schattenkopien", "Es gibt keine Schattenkopien. Benutzer können gelöschte Dateien nicht selbst zurückholen.",
            [new("title", "Zeitpunkt", "date"), new("volume", "Laufwerk"), new("origin", "Angelegt durch"), new("visible", "Für Benutzer sichtbar")], ["volume"]),
        new("quotas", "Kontingente", "Kein Kontingent eingerichtet.",
            [new("title", "Ordner", "mono"), new("used", "Belegt", "percent"), new("usedBytes", "Belegt", "bytes", true), new("limit", "Grenze", "bytes"), new("kind", "Art", "badge"), new("warn", "Meldung ab %", "num"), Hide("kindKey"), Hide("limitGb"), Tone]),
        new("dfsn", "DFS-Namespaces", "Dieser Server hält keinen DFS-Namespace.",
            [new("title", "Pfad für Benutzer", "mono"), new("targets", "Ziele", "lines"), new("state", "Stand", "badge"), new("root", "Namespace", "mono"), new("description", "Beschreibung", "", true), Hide("type"), Tone], ["root"]),
        new("dfstargets", "DFS-Ziele", "Keine Ziele.",
            [new("title", "Ziel", "mono"), new("path", "Pfad für Benutzer", "mono"), new("state", "Stand", "badge"), new("priority", "Reihenfolge"), Hide("on"), Hide("folder"), Tone], ["state"]),
        new("dfsr", "DFS-Replikation", "Dieser Server repliziert keine Ordner.",
            [new("title", "Ordner"), new("group", "Gruppe", "sub"), new("path", "Pfad", "mono"), new("partners", "Partner", "lines"), new("backlog", "Rückstau", "num"), new("state", "Stand", "badge"), new("staging", "Zwischenspeicher", "percent"), new("conflicts", "Konfliktordner", "bytes"), new("last", "Zuletzt abgeglichen", "date"),
             new("counted", "Rückstau gezählt", "date", true), Hide("folderId"), Hide("groupId"), Hide("volume"), Hide("paused"), Hide("stagingMb"), Hide("vector"), Tone], ["group", "state"]),
    ],
    [
        new("file.close", "Datei schließen …", I.X, "open") { Quick = true, Danger = true, Ok = "Schließen", Text = "Der Server trennt die Datei vom Programm des Benutzers.", Warn = "Nicht gespeicherte Änderungen gehen dabei verloren. Bastion kann nicht sehen, ob es welche gibt.", Fields = [Reason] },
        new("session.close", "Sitzung trennen …", I.X, "sessions") { Quick = true, Danger = true, Ok = "Trennen", Text = "Alle Dateien dieser Verbindung schließen sich. Das Gerät verbindet sich beim nächsten Zugriff von selbst neu.", Warn = "Nicht gespeicherte Änderungen gehen dabei verloren.", Fields = [Reason] },
        new("shadow.setup", "Schattenkopien einrichten …", I.Clock, "volumes")
        {
            Quick = true, Many = false, Ok = "Speichern", Later = true, Text = "Benutzer holen sich gelöschte und überschriebene Dateien dann selbst zurück, mit einem Rechtsklick auf den Ordner und „Vorgängerversionen“.",
            Fields = [new("on", "Schattenkopien nach Zeitplan", "bool", Default: "1", From: "on"), new("times", "Uhrzeiten", Hint: "Durch Komma getrennt.", Required: true, Default: "07:00, 12:00", From: "times", Max: 60, When: "on=1"),
                      new("days", "Tage", "choice", Default: "week", From: "days", Choices: [C("week", "Montag bis Freitag"), C("all", "Jeden Tag")], When: "on=1"), new("max", "Höchstens so viele GB", "int", "Ist der Platz voll, fallen die ältesten weg.", true, "20", "maxGb", Min: 1, Max: 100_000, When: "on=1")],
        },
        new("shadow.create", "Schattenkopie anlegen", I.Camera, "volumes"),
        new("shadow.delete", "Schattenkopie löschen …", I.Bin, "shadows") { Danger = true, Ok = "Löschen", Text = "Der Stand von diesem Zeitpunkt ist danach weg." },
        new("quota.create", "Neues Kontingent …", I.Plus, "quotas") { Create = true, Ok = "Anlegen", Later = true, Fields = [new("path", "Ordner", "path", Required: true), .. QuotaFields] },
        new("quota.edit", "Bearbeiten …", I.Pen, "quotas") { Many = false, Quick = true, Ok = "Speichern", Later = true, Fields = QuotaFields },
        new("quota.delete", "Kontingent löschen …", I.Bin, "quotas") { Danger = true, Ok = "Löschen", Text = "Der Ordner darf danach wieder unbegrenzt wachsen. Die Dateien bleiben." },
        new("dfs.create", "Neuer Ordner …", I.Plus, "dfsn") { Create = true, Ok = "Anlegen", Fields = [new("path", "Pfad für Benutzer", "unc", @"Zum Beispiel \\firma.example\Dateien\Projekte.", true, Max: 400), new("target", "Zeigt auf", "unc", @"Zum Beispiel \\server1\Projekte.", true, Max: 400), new("description", "Beschreibung")] },
        new("dfs.delete", "Ordner entfernen …", I.Bin, "dfsn") { When = "type=folder", Danger = true, Ok = "Entfernen", Text = "Benutzer finden den Pfad nicht mehr. Die Dateien auf den Servern bleiben.", Fields = [Reason] },
        new("target.add", "Ziel hinzufügen …", I.Plus, "dfsn") { When = "type=folder", Many = false, Ok = "Hinzufügen", Text = "Bei mehreren Zielen sollten die Ordner gleich sein, zum Beispiel über die DFS-Replikation.", Fields = [new("target", "Zeigt auf", "unc", Required: true, Max: 400)] },
        new("target.on", "Einschalten", I.Play, "dfstargets") { When = "on=0", Quick = true },
        new("target.off", "Ausschalten …", I.Pause, "dfstargets") { When = "on=1", Danger = true, Ok = "Ausschalten", Text = "Benutzer landen dann beim nächsten Ziel. Gibt es keins, geht der Pfad nicht mehr." },
        new("target.delete", "Ziel entfernen …", I.Bin, "dfstargets") { Danger = true, Ok = "Entfernen", Text = "Der Pfad zeigt nicht mehr auf diesen Server. Die Dateien dort bleiben." },
        new("dfsr.resume", "Replikation fortsetzen …", I.Play, "dfsr")
        {
            When = "paused=1", Quick = true, Ok = "Fortsetzen", Text = "Windows hat die Replikation angehalten, weil der Server nicht sauber heruntergefahren wurde. Danach gleicht er alles ab, was sich geändert hat.",
            Warn = "Sichere die Daten vorher. Hat jemand dieselbe Datei an zwei Standorten geändert, gewinnt die neuere, die andere landet im Konfliktordner.",
        },
        new("dfsr.staging", "Zwischenspeicher ändern …", I.Pen, "dfsr") { Many = false, Ok = "Speichern", Text = "Ist er zu klein, bremst das die Replikation. Empfohlen ist die Größe der 32 größten Dateien.", Fields = [new("mb", "Größe in MB", "int", Required: true, From: "stagingMb", Min: 10, Max: 10_000_000)] },
        new("dfsr.poll", "Einstellungen neu holen", I.Again, "dfsr") { Text = "Der Server liest die Einstellungen der Replikation neu aus dem Active Directory." },
        new("dfsr.count", "Wartende Dateien zählen", I.Glass, "dfsr") { Query = true, Many = false, Side = "partners", Ok = "Noch einmal zählen", Text = "Bastion fragt diesen Server und jeden Partner, wie viele Dateien noch fehlen.", Columns = [new("title", "Richtung"), new("count", "Wartende Dateien", "num"), new("state", "Stand", "badge"), Tone] },
        new("dfsr.vector", "Stand für den Partner", I.Glass, "dfsr") { Query = true, Inner = true, Many = false },
        new("dfsr.backlog", "Wartende Dateien", I.Page, "dfsr") { Query = true, Inner = true, Many = false, Fields = [new("vector", "Stand des Partners", "lines", Required: true, Max: 200_000)] },
    ]);
}
