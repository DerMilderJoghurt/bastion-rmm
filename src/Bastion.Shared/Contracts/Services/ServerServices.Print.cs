namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    public static readonly ServerService Print = new("print", "Druckserver", "Drucker, Aufträge, Treiber und Anschlüsse.", [C("Spooler", "Druckwarteschlange")],
    [
        new("printers", "Drucker", "Auf diesem Server ist kein Drucker eingerichtet.",
            [new("title", "Drucker"), new("place", "Standort", "sub"), new("state", "Stand", "badge"), new("jobs", "Aufträge", "num"), new("share", "Freigegeben als", "mono"), new("address", "Adresse", "mono"), new("driver", "Treiber"), new("port", "Anschluss", "mono", true), new("comment", "Kommentar", "", true),
             Hide("paused"), Hide("shared"), Locked, Tone], ["state"]),
        new("jobs", "Aufträge", "Es wartet kein Auftrag.",
            [new("title", "Dokument"), new("printer", "Drucker"), new("user", "Benutzer"), new("pages", "Seiten", "num"), new("size", "Größe", "bytes"), new("at", "Eingegangen", "date"), new("state", "Stand", "badge"), new("place", "Platz", "num"), new("device", "Von Gerät", "device", true), Hide("paused"), Tone], ["printer", "state"]),
        new("drivers", "Treiber", "Keine Druckertreiber installiert.",
            [new("title", "Treiber"), new("maker", "Hersteller"), new("version", "Version", "mono"), new("kind", "Art"), new("used", "Drucker", "num"), new("state", "Benutzt", "badge"), Hide("environment"), Locked, Tone], ["state"]),
        new("ports", "Anschlüsse", "Keine Anschlüsse.",
            [new("title", "Anschluss", "mono"), new("address", "Adresse", "mono"), new("kind", "Art"), new("printers", "Drucker", "lines"), new("state", "Benutzt", "badge"), Hide("deletable"), Tone], ["state"]),
    ],
    [
        new("printer.create", "Drucker hinzufügen …", I.Plus, "printers")
        {
            Create = true, Ok = "Hinzufügen", Later = true, Text = "Der Treiber muss schon auf dem Server liegen.",
            Fields = [new("name", "Name", Required: true, Max: 200), new("address", "Adresse im Netzwerk", "host", Required: true), new("driver", "Treiber", "id", Required: true, Rows: "drivers"), new("share", "Freigeben als", Hint: "Leer = nicht freigeben.", Max: 80), new("place", "Standort"), new("comment", "Kommentar")],
        },
        new("printer.pause", "Anhalten", I.Pause, "printers") { When = "paused=0", Quick = true, Later = true, Text = "Neue Aufträge warten, bis du den Drucker fortsetzt." },
        new("printer.resume", "Fortsetzen", I.Play, "printers") { When = "paused=1", Quick = true, Later = true },
        new("printer.test", "Testseite drucken", I.Page, "printers"),
        new("printer.purge", "Alle Aufträge verwerfen …", I.Broom, "printers") { When = "jobs!=0", Danger = true, Ok = "Verwerfen", Text = "Alle wartenden Aufträge gehen verloren und müssen neu gedruckt werden." },
        new("printer.delete", "Drucker entfernen …", I.Bin, "printers") { Danger = true, Ok = "Entfernen", Later = true, Text = "Auf PCs, die über diesen Server drucken, geht der Drucker danach nicht mehr.", Fields = [Reason] },
        new("job.fix", "Hängenden Auftrag beheben …", I.Broom, "jobs")
        {
            When = "place=1", Many = false, Danger = true, Ok = "Ausführen", Seconds = 180, Text = "Beginne mit dem kleinsten Eingriff und nimm den nächsten erst, wenn danach immer noch nichts gedruckt wird.",
            Fields = [new("step", "Schritt", "choice", Required: true, Default: "restart", Choices: [C("restart", "1. Auftrag neu starten, trifft nur diesen"), C("delete", "2. Auftrag löschen, alle anderen bleiben"), C("spooler", "3. Druckwarteschlange neu starten, alle Drucker sind kurz weg"), C("clean", "4. Alle Aufträge aller Drucker verwerfen")])],
        },
        new("job.restart", "Neu starten", I.Again, "jobs") { Quick = true },
        new("job.pause", "Anhalten", I.Pause, "jobs") { When = "paused=0" },
        new("job.resume", "Fortsetzen", I.Play, "jobs") { When = "paused=1" },
        new("job.delete", "Auftrag löschen …", I.Bin, "jobs") { Quick = true, Danger = true, Ok = "Löschen", Text = "Der Benutzer muss das Dokument neu drucken." },
        new("spooler.clean", "Hängende Aufträge wegräumen …", I.Broom) { Danger = true, Ok = "Wegräumen", Seconds = 180, Text = "Hält die Druckwarteschlange an, löscht alle Aufträge aus ihrem Ordner und startet sie wieder.", Warn = "Alle wartenden Aufträge aller Drucker gehen verloren. Das ist der letzte Ausweg, wenn sich ein Auftrag nicht löschen lässt." },
        new("driver.delete", "Treiber entfernen …", I.Bin, "drivers") { When = "used=0", Danger = true, Ok = "Entfernen", Text = "Kein Drucker benutzt diesen Treiber. Braucht ihn später jemand, muss er neu installiert werden." },
        new("port.create", "Neuer Anschluss …", I.Plus, "ports") { Create = true, Ok = "Anlegen", Fields = [new("address", "Adresse im Netzwerk", "host", Required: true)] },
        new("port.delete", "Anschluss entfernen …", I.Bin, "ports") { When = "deletable=1", Danger = true, Ok = "Entfernen", Text = "Kein Drucker benutzt diesen Anschluss." },
    ]);
}
