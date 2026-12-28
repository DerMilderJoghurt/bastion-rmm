namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    private static readonly IReadOnlyList<ServiceChoice> SessionTimes = [C("0", "Nie"), C("5", "Nach 5 Minuten"), C("15", "Nach 15 Minuten"), C("30", "Nach 30 Minuten"), C("60", "Nach 1 Stunde"), C("120", "Nach 2 Stunden"), C("240", "Nach 4 Stunden"), C("480", "Nach 8 Stunden"), C("720", "Nach 12 Stunden"), C("1440", "Nach 1 Tag"), C("2880", "Nach 2 Tagen"), C("7200", "Nach 5 Tagen")];

    /// <summary>Steht im Eintrag „Terminalserver“, dessen Sitzungen auch ältere Agents melden.</summary>
    public static readonly ServerService Rds = new("rds", "Terminalserver", "Sitzungen, RemoteApps, Profile und Lizenzen.", [C("TermService", "Remotedesktopdienste"), C("Tssdis", "Verbindungsbroker"), C("TermServLicensing", "Lizenzierung"), C("TSGateway", "Gateway"), C("frxsvc", "FSLogix")],
    [
        new("sessions", "Sitzungen", "Niemand ist angemeldet.",
            [new("title", "Benutzer"), new("state", "Stand", "badge"), new("since", "Angemeldet seit", "date"), new("idle", "Leerlauf"), new("device", "Verbunden von", "device"), new("cpu", "Prozessor in %", "num"), new("memory", "Arbeitsspeicher", "bytes"), new("programs", "Offene Programme", "lines", true),
             Hide("session"), Hide("stateKey"), Hide("idleSeconds"), Tone], ["state"]),
        new("collections", "Sammlungen", "Keine Sammlung. Dafür braucht es einen Verbindungsbroker.",
            [new("title", "Sammlung"), new("kind", "Art"), new("hosts", "Server", "lines"), new("groups", "Für wen", "lines"), new("description", "Beschreibung", "", true)]),
        new("apps", "RemoteApps", "Keine RemoteApps veröffentlicht. Dafür braucht es einen Verbindungsbroker.",
            [new("title", "Programm"), new("path", "Pfad", "mono"), new("collection", "Sammlung"), new("groups", "Für wen", "lines"), new("web", "Im Webzugriff", "badge"), new("alias", "Alias", "mono", true), Hide("shown"), Tone], ["collection"]),
        new("profiles", "Profile", "Keine Profile gefunden.",
            [new("title", "Benutzer"), new("kind", "Art"), new("size", "Größe", "bytes"), new("used", "Belegt", "percent"), new("last", "Zuletzt benutzt", "date"), new("state", "Stand", "badge"), new("path", "Pfad", "mono", true), Hide("inUse"), Hide("disk"), Locked, Tone], ["kind", "state"]),
    ],
    [
        new("drain.on", "Neue Anmeldungen sperren …", I.Lock) { When = "drain=open", Ok = "Sperren", Text = "Wer angemeldet ist, arbeitet weiter. Neue Anmeldungen lehnt der Server ab.", Fields = [new("until", "Gilt", "choice", Default: "reboot", Choices: [C("reboot", "Bis zum nächsten Neustart"), C("always", "Bis du sie wieder erlaubst")])] },
        new("drain.off", "Anmeldungen erlauben", I.Play) { When = "drain!=open" },
        new("limits", "Regeln für Sitzungen …", I.Pen)
        {
            Ok = "Speichern", Later = true, Text = "Gilt für alle Sitzungen auf diesem Server. Gibt eine Gruppenrichtlinie etwas anderes vor, gewinnt sie.",
            Fields = [new("disconnected", "Getrennte Sitzung beenden", "choice", "Offene Programme werden dabei geschlossen.", Default: "0", Choices: SessionTimes), new("idle", "Untätige Sitzung trennen", "choice", Default: "0", Choices: SessionTimes), new("active", "Aktive Sitzung begrenzen", "choice", Default: "0", Choices: SessionTimes),
                      new("drives", "Laufwerke der Benutzer verbinden", "bool", Default: "1"), new("clipboard", "Gemeinsame Zwischenablage", "bool", Default: "1")],
        },
        new("license", "Lizenzserver eintragen …", I.Page) { Ok = "Speichern", Later = true, Fields = [new("server", "Lizenzserver", "host", Required: true), new("mode", "Art der Lizenzen", "choice", Required: true, Default: "4", Choices: [C("4", "Je Benutzer"), C("2", "Je Gerät")])] },
        new("session.message", "Nachricht senden …", I.Msg, "sessions") { Quick = true, Ok = "Senden", Fields = [new("text", "Nachricht", "lines", Required: true)] },
        new("session.disconnect", "Trennen …", I.Pause, "sessions") { When = "stateKey=active", Danger = true, Ok = "Trennen", Text = "Die Programme laufen weiter. Der Benutzer kann sich wieder verbinden." },
        new("session.logoff", "Abmelden …", I.Out, "sessions")
        {
            Danger = true, Ok = "Abmelden", Text = "Alle Programme werden geschlossen.", Warn = "Was nicht gespeichert ist, geht verloren.", Long = true,
            Fields = [new("warn", "Vorher warnen", "choice", "Getrennte Benutzer sehen die Nachricht erst, wenn sie sich wieder verbinden.", Default: "0", Choices: [C("0", "Nein, sofort abmelden"), C("5", "5 Minuten vorher"), C("15", "15 Minuten vorher")]), Reason],
        },
        new("app.create", "Programm veröffentlichen …", I.Plus, "apps") { Create = true, Ok = "Veröffentlichen", Fields = [new("collection", "Sammlung", "id", Required: true, Rows: "collections"), new("name", "Name", Required: true, Max: 100), new("path", "Programm", "path", Required: true), new("web", "Im Webzugriff zeigen", "bool", Default: "1")] },
        new("app.edit", "Bearbeiten …", I.Pen, "apps") { Many = false, Quick = true, Ok = "Speichern", Fields = [new("name", "Name", Required: true, From: "title", Max: 100), new("web", "Im Webzugriff zeigen", "bool", From: "shown")] },
        new("app.delete", "Nicht mehr veröffentlichen …", I.Bin, "apps") { Danger = true, Ok = "Entfernen", Text = "Benutzer sehen das Programm nicht mehr. Installiert bleibt es." },
        new("profile.delete", "Profil löschen …", I.Bin, "profiles") { When = "inUse=0", Danger = true, Ok = "Löschen", Seconds = 200, Text = "Löscht das Profil mit allem, was darin liegt: Dokumente, Desktop und Einstellungen.", Warn = "Das lässt sich nicht zurücknehmen.", Fields = [Reason] },
    ]);
}
