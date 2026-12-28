namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    /// <summary>
    /// Exchange 2016, 2019 und SE auf dem Gerät selbst (ab 0.104.0). Inhalte von Postfächern liest Bastion nie. Die Nachverfolgung nennt Absender, Empfänger,
    /// Betreff und Weg einer Mail, hat ein eigenes Recht, wird nicht gespeichert, und jede Suche steht im Activity Feed.
    /// </summary>
    public static readonly ServerService Exchange = new("exchange", "Exchange", "Datenbanken, Postfächer, Warteschlangen und Nachverfolgung.",
        [C("MSExchangeIS", "Informationsspeicher"), C("MSExchangeTransport", "Transport (Versand und Empfang)"), C("MSExchangeFrontEndTransport", "Transport nach außen"), C("MSExchangeADTopology", "Verbindung zum Active Directory"), C("MSExchangeServiceHost", "Diensthost"), C("MSExchangeMailboxAssistants", "Postfach-Assistenten"),
         C("MSExchangeRPC", "Outlook-Zugriff"), C("MSExchangeHM", "Integritätsüberwachung"), C("MSExchangeSearch", "Suche"), C("W3SVC", "Webdienste (IIS)")],
    [
        new("server", "Server", "Keine Angaben.",
            [new("title", "Server"), new("product", "Version", "sub"), new("state", "Stand", "badge"), new("updated", "Programmstand vom", "day"), new("build", "Build", "mono"), new("role", "Rolle"), new("mode", "Betrieb"), new("address", "Adresse im Internet", "mono"), new("free", "Frei für Warteschlangen", "bytes"), new("protection", "Extended Protection"), new("mailsIn", "Mails heute", "num"), new("failed", "Davon abgewiesen", "num"),
             Hide("maintenance"), Hide("can"), Tone]),
        new("components", "Komponenten", "Keine Angaben.",
            [new("title", "Komponente"), new("text", "Aufgabe", "sub"), new("state", "Stand", "badge"), new("by", "Ausgeschaltet durch"), Tone], ["state"]),
        new("databases", "Datenbanken", "Auf diesem Server liegt keine Postfachdatenbank.",
            [new("title", "Datenbank"), new("path", "Datei", "mono"), new("state", "Zustand", "badge"), new("size", "Größe", "bytes"), new("empty", "Leerer Platz darin", "bytes"), new("mailboxes", "Postfächer", "num"), new("backup", "Letzte Sicherung", "date"), new("backupKind", "Gesichert als"), new("logs", "Protokolle", "num"), new("logSize", "Protokolle belegen", "bytes"), new("free", "Frei auf dem Laufwerk", "bytes"),
             new("copies", "Kopien (DAG)", "lines", true), new("circular", "Umlaufprotokollierung", "", true), Hide("mounted"), Hide("can"), Tone], ["state"]),
        new("mailboxes", "Postfächer", "Auf diesem Server gibt es keine Postfächer.",
            [new("title", "Postfach"), new("mail", "Adresse", "sub"), new("used", "Belegt", "percent"), new("size", "Größe", "bytes"), new("state", "Stand", "badge"), new("kind", "Art"), new("database", "Datenbank"), new("items", "Elemente", "num"), new("forward", "Weiterleitung"), new("last", "Zuletzt benutzt", "date"), new("limit", "Grenze", "bytes", true), new("archive", "Archiv", "", true),
             Hide("limitGb"), Hide("outside"), Hide("can"), Tone], ["state", "kind", "database"]),
        new("queues", "Warteschlangen", "Keine Mail wartet.",
            [new("title", "Ziel"), new("kind", "Art", "sub"), new("state", "Stand", "badge"), new("count", "Mails", "num"), new("oldest", "Älteste seit", "date"), new("next", "Nächster Versuch", "date"), new("error", "Letzter Fehler", "lines"), Hide("suspended"), Hide("retry"), Hide("can"), Tone], ["state"]),
    ],
    [
        new("maintenance.on", "Wartungsmodus einschalten …", I.Pause, "server") { Many = false, When = "maintenance=0;can=1", Danger = true, Ok = "Einschalten", Seconds = 300, Text = "Der Server nimmt keine neuen Mails mehr an und leert vorher seine Warteschlangen.", Warn = "Ist es der einzige Exchange, kommen bis zum Ausschalten keine Mails an. Andere Server versuchen es später noch einmal.", Fields = [Reason] },
        new("maintenance.off", "Wartungsmodus ausschalten", I.Play, "server") { Many = false, When = "maintenance=1;can=1", Seconds = 300, Text = "Alle Komponenten arbeiten danach wieder." },
        new("mail.trace", "Mails nachverfolgen …", I.Glass, "server")
        {
            Many = false, Query = true, Noted = true, Seconds = 180, Ok = "Suchen", Text = "Zeigt Absender, Empfänger, Betreff und den Weg der Mail, nie den Inhalt. Jede Suche steht im Activity Feed.",
            Columns = [new("title", "Zeitpunkt", "date"), new("from", "Von"), new("to", "An", "lines"), new("subject", "Betreff"), new("state", "Ergebnis", "badge"), new("way", "Weg", "lines"), new("size", "Größe", "bytes"), Tone],
            Fields = [new("from", "Von", Hint: "Adresse oder nur @firma.example.", Max: 254), new("to", "An", Hint: "Adresse oder nur @firma.example.", Max: 254), new("subject", "Betreff enthält", Max: 120), new("hours", "Zeitraum", "choice", "", true, "24", Choices: [C("24", "Letzte 24 Stunden"), C("168", "Letzte 7 Tage"), C("720", "Letzte 30 Tage")])],
        },
        new("db.mount", "Einbinden", I.Play, "databases") { Quick = true, When = "mounted=0;can=1", Seconds = 300, Text = "Die Postfächer darin sind danach wieder erreichbar." },
        new("db.dismount", "Trennen …", I.Stop, "databases") { When = "mounted=1;can=1", Danger = true, Ok = "Trennen", Seconds = 300, Text = "Alle Postfächer in dieser Datenbank sind sofort nicht mehr erreichbar, bis du sie wieder einbindest. Mails warten solange in der Warteschlange.", Fields = [Reason] },
        new("mailbox.quota", "Grenze ändern …", I.Pen, "mailboxes") { Quick = true, When = CanManage, Ok = "Speichern", Text = "Ab dieser Größe kann das Postfach nichts mehr senden. Gewarnt wird 10 % vorher, empfangen geht noch bis 10 % darüber.", Warn = "Exchange übernimmt neue Grenzen erst nach bis zu zwei Stunden.", Fields = [new("gb", "Grenze in GB", "int", "0 = wieder wie in der Datenbank eingestellt.", true, "50", "limitGb", Max: 2000)] },
        new("queue.retry", "Jetzt erneut senden", I.Play, "queues") { Quick = true, When = "retry=1;can=1", Text = "Exchange versucht es sofort noch einmal." },
        new("queue.suspend", "Anhalten …", I.Pause, "queues") { When = "suspended=0;can=1", Danger = true, Ok = "Anhalten", Text = "Mails an dieses Ziel bleiben liegen, bis du die Warteschlange fortsetzt." },
        new("queue.resume", "Fortsetzen", I.Play, "queues") { When = "suspended=1;can=1" },
        new("queue.mails", "Wartende Mails zeigen", I.Msg, "queues") { Many = false, Query = true, Noted = true, Text = "Zeigt Absender, Empfänger und Betreff. Die Abfrage steht im Activity Feed.", Columns = [new("title", "Angekommen", "date"), new("from", "Von"), new("to", "An", "lines"), new("subject", "Betreff"), new("size", "Größe", "bytes"), new("error", "Fehler")] },
    ]) { Instances = "server" };
}
