namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    private static readonly IReadOnlyList<ServiceChoice> RecordTypes = [C("A", "A, Name zu IPv4"), C("AAAA", "AAAA, Name zu IPv6"), C("CNAME", "CNAME, Zweitname"), C("MX", "MX, Mailserver"), C("TXT", "TXT, Text"), C("SRV", "SRV, Dienst"), C("PTR", "PTR, Adresse zu Name"), C("NS", "NS, Namensserver")];

    public static readonly ServerService Dns = new("dns", "DNS", "Zonen, Einträge, Weiterleitungen und Zwischenspeicher.", [C("DNS", "DNS-Server")],
    [
        new("zones", "Zonen", "Auf diesem Server gibt es keine Zone.",
            [new("title", "Zone"), new("kind", "Art"), new("ad", "Im Active Directory"), new("dynamic", "Dynamische Einträge"), new("aging", "Aufräumen"), new("records", "Einträge", "num"), new("state", "Stand", "badge"), new("masters", "Fragt bei", "mono", true),
             Hide("type"), Hide("on"), Hide("agingOn"), Hide("own"), Tone], ["kind"]),
        new("records", "Einträge", "In den Zonen steht nichts.",
            [new("title", "Name"), new("type", "Art"), new("data", "Ziel", "mono"), new("device", "Gerät in Bastion", "device"), new("state", "Eingetragen", "badge"), new("ttl", "Gültig (TTL)"), new("zone", "Zone"), new("age", "Zuletzt gemeldet", "day", true),
             Hide("ttlSeconds"), Hide("priority"), Hide("text"), Locked, Tone], ["zone", "type", "state"]),
        new("forwarders", "Weiterleitungen", "Keine Weiterleitungen. Der Server fragt direkt die Stammserver im Internet.",
            [new("title", "Server", "mono"), new("state", "Antwortet", "badge"), new("time", "Dauer"), new("order", "Reihenfolge", "num"), Tone]),
        new("cache", "Zwischenspeicher", "Der Zwischenspeicher ist leer.",
            [new("title", "Name"), new("type", "Art"), new("data", "Antwort", "mono"), new("ttl", "Noch gültig")], ["type"]),
    ],
    [
        new("test", "Namen testen …", I.Glass) { Query = true, Columns = [new("title", "Gefragt"), new("answer", "Antwort", "lines"), new("time", "Dauer"), new("state", "Ergebnis", "badge"), Tone], Ok = "Testen", Text = "Bastion fragt diesen Server und danach jede Weiterleitung einzeln.", Fields = [new("name", "Name", "host", Required: true), new("type", "Art", "choice", Default: "A", Choices: [C("A", "A"), C("AAAA", "AAAA"), C("CNAME", "CNAME"), C("MX", "MX"), C("TXT", "TXT"), C("SRV", "SRV"), C("PTR", "PTR"), C("NS", "NS")])] },
        new("scavenging", "Aufräumen einstellen …", I.Broom)
        {
            Ok = "Speichern", Later = true, Text = "Der Server löscht dynamische Einträge von Geräten, die sich so lange nicht gemeldet haben. Feste Einträge bleiben immer.",
            Fields = [new("on", "Alte Einträge von selbst löschen", "bool"), new("days", "Nach so vielen Tagen", "int", "Windows schlägt 7 Tage vor. Zusammen mit der Sperrzeit dauert es doppelt so lange.", true, "7", Min: 1, Max: 365, When: "on=1"), new("zones", "Gleich in allen eigenen Zonen einschalten", "bool", When: "on=1")],
        },
        new("scavenge", "Jetzt aufräumen …", I.Broom) { Danger = true, Ok = "Aufräumen", Text = "Löscht sofort alle dynamischen Einträge, die in Zonen mit eingeschaltetem Aufräumen abgelaufen sind." },
        new("zone.create", "Neue Zone …", I.Plus, "zones")
        {
            Create = true, Ok = "Anlegen", Later = true,
            Fields = [new("name", "Name der Zone", "host", "Zum Beispiel firma.example.", true), new("kind", "Art", "choice", Required: true, Default: "Primary", Choices: [C("Primary", "Eigene Zone"), C("Secondary", "Kopie eines anderen Servers"), C("Forwarder", "Weiterleitung nur für diese Zone")]),
                      new("ad", "Im Active Directory speichern", "bool", "Dann kennen sie alle Domänencontroller. Geht nur auf einem Domänencontroller.", When: "kind=Primary|Forwarder"), new("masters", "Fragt bei", "ips", "Adressen der Server, die die Zone kennen.", true, When: "kind=Secondary|Forwarder")],
        },
        new("zone.pause", "Anhalten …", I.Pause, "zones") { When = "on=1;own=0;type=Primary|Secondary", Danger = true, Ok = "Anhalten", Text = "Der Server beantwortet keine Fragen mehr zu dieser Zone." },
        new("zone.resume", "Fortsetzen", I.Play, "zones") { When = "on=0;type=Primary|Secondary", Quick = true },
        new("zone.aging", "Aufräumen ein- oder ausschalten …", I.Broom, "zones") { When = "type=Primary", Ok = "Speichern", Later = true, Fields = [new("on", "Alte Einträge dieser Zone löschen", "bool", From: "agingOn"), new("days", "Nach so vielen Tagen", "int", Required: true, Default: "7", Min: 1, Max: 365, When: "on=1")] },
        new("zone.delete", "Zone löschen …", I.Bin, "zones") { When = "own=0", Why = "Ohne diese Zone funktioniert die Domäne nicht mehr.", Danger = true, Ok = "Löschen", Text = "Alle Einträge der Zone gehen verloren. Liegt sie im Active Directory, verschwindet sie auf allen Domänencontrollern.", Fields = [Reason] },
        new("record.create", "Neuer Eintrag …", I.Plus, "records")
        {
            Create = true, Ok = "Anlegen", Later = true,
            Fields = [new("zone", "Zone", "id", Required: true, Rows: "zones"), new("name", "Name", "host", "Leer oder @ steht für die Zone selbst."), new("type", "Art", "choice", Required: true, Default: "A", Choices: RecordTypes), new("data", "Ziel", Required: true, Hint: "Je nach Art eine IP-Adresse, ein Name oder ein Text.", Max: 1000),
                      new("priority", "Priorität", "int", Default: "10", Max: 65535, When: "type=MX|SRV"), new("weight", "Gewicht", "int", Default: "100", Max: 65535, When: "type=SRV"), new("port", "Port", "int", Required: true, Min: 1, Max: 65535, When: "type=SRV"),
                      new("ttl", "Gültig in Sekunden (TTL)", "int", "So lange merken sich andere die Antwort.", Default: "3600", Max: 604_800), new("ptr", "Auch rückwärts eintragen", "bool", "Legt den Eintrag von der Adresse zum Namen an, wenn es die Zone dafür gibt.", When: "type=A|AAAA")],
        },
        new("record.edit", "Bearbeiten …", I.Pen, "records") { Many = false, Quick = true, When = "type=A|AAAA|CNAME|MX|TXT|PTR|NS", Ok = "Speichern", Later = true, Fields = [new("data", "Ziel", Required: true, From: "text", Max: 1000), new("priority", "Priorität", "int", "Nur bei MX.", From: "priority", Max: 65535), new("ttl", "Gültig in Sekunden (TTL)", "int", Required: true, From: "ttlSeconds", Max: 604_800)] },
        new("record.delete", "Löschen …", I.Bin, "records") { Danger = true, Ok = "Löschen", Text = "Andere finden diese Namen danach nicht mehr, sobald ihr Zwischenspeicher abläuft.", Fields = [Reason] },
        new("forwarder.add", "Weiterleitung hinzufügen …", I.Plus, "forwarders") { Create = true, Ok = "Hinzufügen", Later = true, Fields = [new("ip", "Adresse", "ip", Required: true)] },
        new("forwarder.delete", "Weiterleitung entfernen …", I.Bin, "forwarders") { Danger = true, Quick = true, Ok = "Entfernen", Text = "Ohne Weiterleitungen fragt der Server direkt die Stammserver im Internet." },
        new("cache.clear", "Zwischenspeicher leeren", I.Broom, "cache") { Create = true, Text = "Der Server fragt danach alles neu. Die ersten Antworten dauern etwas länger." },
    ]);
}
