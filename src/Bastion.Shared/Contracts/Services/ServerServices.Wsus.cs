namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    /// <summary>Updates über WSUS. Große Server brauchen Minuten für eine Antwort, deshalb liest das Inventar nur alle sechs Stunden.</summary>
    public static readonly ServerService Wsus = new("wsus", "WSUS", "Computer, Updates, Gruppen und die Synchronisierung mit Microsoft.", [C("WsusService", "Windows Server Update Services"), C("W3SVC", "Webserver (IIS)")],
    [
        new("computers", "Computer", "Bei diesem Server hat sich noch kein Computer gemeldet.",
            [new("title", "Computer"), new("device", "Gerät in Bastion", "device"), new("state", "Stand", "badge"), new("group", "Gruppe"), new("os", "Betriebssystem"), new("current", "Aktuell", "progress"), new("needed", "Fehlende Updates", "num"), new("failed", "Mit Fehler", "num"), new("last", "Letzte Meldung", "date"), new("ip", "Adresse", "mono", true), new("model", "Modell", "", true), Hide("groupId"), Tone], ["group", "state"]),
        new("updates", "Updates", "Kein Update wartet auf eine Entscheidung, und keins fehlt einem Computer.",
            [new("title", "Update"), new("kb", "KB", "sub"), new("kind", "Art"), new("severity", "Schweregrad"), new("needed", "Benötigt von", "num"), new("installed", "Installiert", "num"), new("failed", "Mit Fehler", "num"), new("released", "Erschienen", "date"), new("state", "Freigabe", "badge"), new("groups", "Freigegeben für", "lines", true), new("product", "Produkt", "", true), Hide("approved"), Tone], ["state", "kind"]),
        new("groups", "Gruppen", "Es gibt nur die Gruppen von Windows selbst.",
            [new("title", "Gruppe"), new("computers", "Computer", "num"), new("parent", "Gehört zu"), Locked]),
        new("syncs", "Synchronisierung", "Der Server hat sich noch nie mit seiner Quelle abgeglichen.",
            [new("title", "Beginn", "date"), new("end", "Fertig", "date"), new("state", "Ergebnis", "badge"), new("started", "Gestartet"), new("error", "Meldung"), Tone]),
    ],
    [
        new("computer.move", "In Gruppe verschieben …", I.Move, "computers") { Ok = "Verschieben", Text = "Der Computer bekommt danach die Updates, die für die neue Gruppe freigegeben sind. Aus seinen bisherigen Gruppen kommt er heraus.", Fields = [new("group", "Neue Gruppe", "id", Required: true, Rows: "groups")] },
        new("computer.delete", "Aus WSUS entfernen …", I.Bin, "computers") { Danger = true, Ok = "Entfernen", Text = "Der Computer verschwindet aus der Liste. Meldet er sich wieder, legt WSUS ihn neu an." },
        new("update.approve", "Freigeben …", I.Ok, "updates")
        {
            Quick = true, Ok = "Freigeben", Text = "Die Computer der Gruppe installieren das Update nach ihren eigenen Regeln. Lizenzbedingungen nimmt der Server dabei an.",
            Fields = [new("group", "Für wen", "id", "Leer = alle Computer.", Rows: "groups"), new("days", "Spätestens nach so vielen Tagen installieren", "int", "Leer = ohne Frist. Nach der Frist startet Windows bei Bedarf auch neu.", Min: 1, Max: 90)],
        },
        new("update.decline", "Ablehnen …", I.X, "updates") { Danger = true, Ok = "Ablehnen", Text = "Kein Computer bekommt das Update mehr. Über die WSUS-Konsole lässt sich das später wieder ändern." },
        new("group.create", "Neue Gruppe …", I.Plus, "groups") { Create = true, Ok = "Anlegen", Fields = [new("name", "Name", Required: true, Max: 200)] },
        new("group.delete", "Gruppe löschen …", I.Bin, "groups") { Danger = true, Ok = "Löschen", Text = "Ihre Computer landen unter „Nicht zugewiesene Computer“. Freigaben für diese Gruppe verfallen." },
        new("sync.now", "Jetzt synchronisieren", I.Again) { Text = "Holt die Liste neuer Updates. Das dauert meist einige Minuten." },
        new("sync.plan", "Zeitplan ändern …", I.Clock)
        {
            Ok = "Speichern", Later = true, Fields = [new("on", "Von selbst synchronisieren", "bool", Default: "1"), new("time", "Erste Synchronisierung", "time", "Uhrzeit des Servers.", true, "03:00", When: "on=1"), new("times", "So oft am Tag", "int", Required: true, Default: "1", Min: 1, Max: 24, When: "on=1")],
        },
        new("cleanup", "Aufräumen …", I.Broom)
        {
            Danger = true, Long = true, Ok = "Aufräumen", Seconds = 21600, Text = "Macht WSUS schneller und schafft Platz.", Warn = "Das kann über eine Stunde dauern und bremst den Server so lange.",
            Fields = [new("superseded", "Überholte Updates ablehnen", "bool", "Updates, für die es ein neueres gibt und die seit 30 Tagen kein Computer mehr braucht.", Default: "1"), new("expired", "Zurückgezogene Updates ablehnen", "bool", "Microsoft hat sie wieder entfernt.", Default: "1"),
                      new("files", "Nicht mehr benötigte Dateien löschen", "bool", Default: "1"), new("obsolete", "Alte Updates und Fassungen aus der Datenbank löschen", "bool", "Macht die Konsole schneller.", Default: "1"),
                      new("computers", "Computer entfernen, die sich 30 Tage nicht gemeldet haben", "bool"), new("when", "Wann", "choice", Required: true, Default: "now", Choices: [C("now", "Jetzt"), C("night", "In der nächsten Nacht um 02:00")])],
        },
    ]) { Hours = 6 };

    /// <summary>Zertifizierungsstelle von Windows. Den privaten Schlüssel der Stelle holt Bastion nie ab.</summary>
    public static readonly ServerService Ca = new("ca", "Zertifizierungsstelle", "Ausgestellte und gesperrte Zertifikate, Anfragen, Vorlagen und die Sperrliste.", [C("CertSvc", "Active Directory-Zertifikatdienste"), C("ocspsvc", "Online-Responder")],
    [
        new("issued", "Ausgestellt", "Diese Stelle hat noch kein gültiges Zertifikat ausgestellt.",
            [new("title", "Ausgestellt für"), new("serial", "Seriennummer", "sub"), new("template", "Vorlage"), new("requester", "Beantragt von"), new("until", "Gültig bis", "date"), new("state", "Stand", "badge"), new("device", "Gerät in Bastion", "device"), new("renew", "Verlängert sich"), new("from", "Gültig ab", "date", true), new("request", "Nummer", "mono", true), Tone], ["template", "state"]),
        new("requests", "Anfragen", "Es wartet keine Anfrage, und in den letzten 30 Tagen ist keine gescheitert.",
            [new("title", "Für"), new("request", "Nummer", "mono"), new("state", "Stand", "badge"), new("template", "Vorlage"), new("requester", "Beantragt von"), new("at", "Am", "date"), new("check", "Prüfung"), new("message", "Meldung", "", true), Hide("open"), Tone], ["state"]),
        new("revoked", "Gesperrt", "Kein Zertifikat ist gesperrt.",
            [new("title", "Ausgestellt für"), new("serial", "Seriennummer", "sub"), new("template", "Vorlage"), new("reason", "Grund"), new("at", "Gesperrt am", "date"), new("until", "Gültig bis", "date"), Hide("hold")], ["reason"]),
        new("templates", "Vorlagen", "Diese Stelle bietet keine Vorlagen an. Eigenständige Stellen haben keine.",
            [new("title", "Vorlage"), new("offered", "Angeboten"), new("purpose", "Zweck", "lines"), new("validity", "Gültigkeit"), new("who", "Beantragen dürfen", "lines"), new("issued", "Ausgestellt", "num"), new("state", "Einschätzung", "badge"), new("why", "Warum", "", true), new("name", "Kurzname", "mono", true), Hide("on"), Tone], ["offered", "state"]),
        new("crls", "Sperrliste", "Es gibt noch keine veröffentlichte Sperrliste.",
            [new("title", "Sperrliste"), new("kind", "Art"), new("from", "Veröffentlicht", "date"), new("until", "Gültig bis", "date"), new("state", "Stand", "badge"), new("path", "Datei", "mono"), Tone]),
    ],
    [
        new("cert.revoke", "Sperren …", I.X, "issued")
        {
            Quick = true, Danger = true, Ok = "Sperren", Text = "Das Zertifikat gilt danach nicht mehr. Wer es benutzt, bekommt Warnungen oder keine Verbindung.", Warn = "Nur „Vorläufig sperren“ lässt sich wieder aufheben. Alle anderen Gründe sind endgültig.",
            Fields = [new("reason", "Grund", "choice", Required: true, Default: "6", Choices: [C("6", "Vorläufig sperren"), C("1", "Schlüssel ist in falsche Hände geraten"), C("4", "Durch ein neues ersetzt"), C("5", "Wird nicht mehr gebraucht"), C("3", "Gerät oder Person gehört nicht mehr dazu"), C("0", "Ohne Angabe")]), new("publish", "Sperrliste gleich neu veröffentlichen", "bool", "Sonst erfahren die Geräte es erst mit der nächsten Liste.", Default: "1")],
        },
        new("cert.unrevoke", "Sperrung aufheben …", I.Play, "revoked") { When = "hold=1", Why = "Nur eine vorläufige Sperrung lässt sich aufheben.", Ok = "Aufheben", Text = "Das Zertifikat gilt wieder, sobald die Geräte die nächste Sperrliste haben.", Fields = [new("publish", "Sperrliste gleich neu veröffentlichen", "bool", Default: "1")] },
        new("request.issue", "Ausstellen …", I.Ok, "requests") { When = "open=1", Quick = true, Ok = "Ausstellen", Text = "Der Antragsteller bekommt damit ein gültiges Zertifikat auf genau diesen Namen." },
        new("request.deny", "Ablehnen …", I.X, "requests") { When = "open=1", Quick = true, Danger = true, Ok = "Ablehnen", Text = "Der Antragsteller muss danach neu anfragen." },
        new("template.offer", "Vorlage anbieten …", I.Plus, "templates") { When = "on=0", Ok = "Anbieten", Text = "Wer laut Vorlage darf, kann danach Zertifikate damit beantragen." },
        new("template.remove", "Nicht mehr anbieten …", I.Bin, "templates") { When = "on=1", Danger = true, Ok = "Nicht mehr anbieten", Text = "Neue Zertifikate gibt es mit dieser Vorlage dann nicht mehr. Ausgestellte gelten weiter, verlängern sich aber nicht." },
        new("crl.publish", "Sperrliste neu veröffentlichen", I.Again) { Text = "Die Geräte holen sich die neue Liste, sobald ihre alte abläuft." },
        new("ca.cert", "Zertifikat der Stelle", I.Page) { Query = true, Text = "Das öffentliche Zertifikat. Geräte, die der Stelle vertrauen sollen, brauchen es unter „Vertrauenswürdige Stammzertifizierungsstellen“." },
    ]) { Hours = 1 };
}
