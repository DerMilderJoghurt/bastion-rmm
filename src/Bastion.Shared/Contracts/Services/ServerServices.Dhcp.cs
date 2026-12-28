namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    private static ServiceField[] ScopeFields(bool fresh) =>
    [
        new("name", "Name", Required: true, From: "title", Max: 100),
        .. fresh ? new ServiceField[] { new("prefix", "Netzgröße", "choice", "Zusammen mit der ersten Adresse ergibt das den Bereich.", true, "24", Choices: [C("24", "/24, bis 254 Geräte"), C("25", "/25, bis 126 Geräte"), C("26", "/26, bis 62 Geräte"), C("27", "/27, bis 30 Geräte"), C("23", "/23, bis 510 Geräte"), C("22", "/22, bis 1.022 Geräte"), C("21", "/21, bis 2.046 Geräte"), C("20", "/20, bis 4.094 Geräte"), C("16", "/16, bis 65.534 Geräte")]) } : [],
        new("start", "Erste Adresse", "ip", Required: true, From: "start"),
        new("end", "Letzte Adresse", "ip", Required: true, From: "end"),
        new("lease", "Lease-Dauer in Stunden", "int", "So lange behält ein Gerät seine Adresse. 192 Stunden sind 8 Tage, 0 heißt unbegrenzt.", true, "192", "leaseHours", Max: 100_000),
        new("router", "Router", "ips", From: "router"),
        new("dns", "DNS-Server", "ips", "Mehrere durch Komma getrennt.", From: "dns"),
        new("domain", "DNS-Domäne", "host", From: "domain"),
        new("exclude", "Nicht vergeben", "lines", "Diese Adressen lässt der Server aus. Je Zeile eine Adresse oder „von - bis“.", From: "exclude"),
        new("description", "Beschreibung", From: "description"),
    ];

    public static readonly ServerService Dhcp = new("dhcp", "DHCP", "Bereiche, vergebene Adressen, Reservierungen, Optionen und Filter.", [C("DHCPServer", "DHCP-Server")],
    [
        new("scopes", "Bereiche", "Auf diesem Server gibt es noch keinen Bereich.",
            [new("title", "Bereich"), new("net", "Netz", "mono"), new("range", "Adressen", "mono"), new("used", "Belegt", "percent"), new("free", "Frei", "num"), new("lease", "Lease-Dauer"), new("state", "Stand", "badge"), new("router", "Router", "mono"),
             new("dns", "DNS-Server", "mono", true), new("domain", "DNS-Domäne", "", true), new("exclude", "Nicht vergeben", "lines", true), new("failover", "Failover", "", true), new("description", "Beschreibung", "", true),
             Hide("start"), Hide("end"), Hide("leaseHours"), Hide("on"), Hide("inUse"), Tone], ["state"]),
        new("leases", "Vergebene Adressen", "Es ist keine Adresse vergeben.",
            [new("title", "IP-Adresse", "mono"), new("name", "Name"), new("device", "Gerät in Bastion", "device"), new("mac", "MAC-Adresse", "mono"), new("vendor", "Hersteller", "", true), new("expires", "Läuft ab", "date"), new("kind", "Art", "badge"), new("scope", "Bereich"), new("description", "Beschreibung", "", true),
             Hide("scopeId"), Hide("type"), Tone], ["scope", "kind"]),
        new("reservations", "Reservierungen", "Es gibt keine Reservierungen.",
            [new("title", "IP-Adresse", "mono"), new("name", "Name"), new("device", "Gerät in Bastion", "device"), new("mac", "MAC-Adresse", "mono"), new("state", "Stand", "badge"), new("scope", "Bereich"), new("description", "Beschreibung"), Hide("scopeId"), Tone], ["scope", "state"]),
        new("options", "Optionen", "Es sind keine Optionen gesetzt.",
            [new("title", "Option"), new("number", "Nummer", "num"), new("value", "Wert", "lines"), new("where", "Gilt für"), Hide("scopeId")], ["where"]),
        new("filters", "MAC-Filter", "Es gibt keine Filter. Jedes Gerät bekommt eine Adresse.",
            [new("title", "MAC-Adresse", "mono"), new("list", "Liste", "badge"), new("description", "Beschreibung"), Hide("type"), Tone], ["list"]),
        new("failover", "Failover", "Kein zweiter DHCP-Server eingerichtet.",
            [new("title", "Beziehung"), new("partner", "Partner"), new("mode", "Art"), new("state", "Stand", "badge"), new("scopes", "Bereiche", "lines"), Tone]),
    ],
    [
        new("scope.create", "Neuer Bereich …", I.Plus, "scopes") { Create = true, Fields = ScopeFields(true), Ok = "Anlegen", Check = "scope.check", Later = true, Text = "Der Bereich gibt gleich nach dem Anlegen Adressen aus." },
        new("scope.edit", "Bearbeiten …", I.Pen, "scopes") { Many = false, Quick = true, Fields = ScopeFields(false), Ok = "Speichern", Check = "scope.check", Later = true },
        new("scope.check", "Auf Konflikte prüfen", I.Glass, "scopes") { Create = true, Query = true, Seconds = 200, Text = "Bastion fragt jede Adresse im Bereich einmal an. Wer antwortet, benutzt sie schon.", Ok = "Prüfen", Columns = [new("title", "IP-Adresse", "mono"), new("name", "Name"), new("mac", "MAC-Adresse", "mono"), new("state", "Vergeben an", "badge"), Tone], Fields = [new("start", "Erste Adresse", "ip", Required: true), new("end", "Letzte Adresse", "ip", Required: true), new("exclude", "Nicht vergeben", "lines")] },
        new("scope.on", "Einschalten", I.Play, "scopes") { When = "on=0", Later = true },
        new("scope.off", "Ausschalten …", I.Pause, "scopes") { When = "on=1", Danger = true, Text = "Geräte bekommen aus diesem Bereich keine neuen Adressen mehr. Vergebene gelten weiter, bis sie ablaufen.", Ok = "Ausschalten", Later = true },
        new("scope.delete", "Bereich löschen …", I.Bin, "scopes") { Danger = true, Text = "Der Bereich verschwindet samt Reservierungen und Optionen.", Warn = "Geräte mit einer Adresse aus diesem Bereich verlieren sie spätestens nach Ablauf der Lease.", Ok = "Löschen", Fields = [Reason] },
        new("lease.reserve", "In Reservierung umwandeln …", I.Pin, "leases") { When = "type=lease", Many = true, Quick = true, Text = "Das Gerät bekommt künftig immer diese Adresse.", Ok = "Reservieren", Fields = [new("description", "Beschreibung")] },
        new("lease.free", "Wieder freigeben …", I.Again, "leases") { When = "type=bad", Quick = true, Text = "Der Server vergibt die Adresse danach wieder. Hat ein Gerät sie noch fest eingestellt, taucht der Konflikt gleich wieder auf.", Ok = "Freigeben" },
        new("lease.delete", "Lease löschen …", I.Bin, "leases") { When = "type=lease", Danger = true, Text = "Das Gerät behält die Adresse, bis es sich neu verbindet. Vergibt der Server sie vorher neu, haben zwei Geräte dieselbe.", Ok = "Löschen" },
        new("mac.block", "MAC-Adresse sperren …", I.Lock, "leases") { When = "type!=bad", Danger = true, Text = "Das Gerät bekommt von diesem Server keine Adresse mehr. Die Sperre steht danach unter „MAC-Filter“.", Ok = "Sperren", Fields = [new("description", "Beschreibung")] },
        new("reservation.create", "Neue Reservierung …", I.Plus, "reservations")
        {
            Create = true, Ok = "Reservieren", Later = true,
            Fields = [new("scope", "Bereich", "id", Required: true, Rows: "scopes"), new("ip", "IP-Adresse", "ip", "Leer = die nächste freie Adresse."), new("mac", "MAC-Adresse", "mac", Required: true), new("name", "Name", "host", Required: true), new("description", "Beschreibung")],
        },
        new("reservation.edit", "Bearbeiten …", I.Pen, "reservations") { Many = false, Quick = true, Ok = "Speichern", Later = true, Fields = [new("mac", "MAC-Adresse", "mac", Required: true, From: "mac"), new("name", "Name", "host", Required: true, From: "name"), new("description", "Beschreibung", From: "description")] },
        new("reservation.delete", "Reservierung löschen …", I.Bin, "reservations") { Danger = true, Text = "Das Gerät bekommt danach irgendeine freie Adresse. Zeigen Drucker oder Freigaben darauf, finden sie es nicht mehr.", Ok = "Löschen", Fields = [Reason] },
        new("option.set", "Option setzen …", I.Plus, "options")
        {
            Create = true, Ok = "Setzen", Later = true, Fields = [new("scope", "Gilt für", "id", "Leer = der ganze Server.", Rows: "scopes"), new("number", "Nummer der Option", "int", "Zum Beispiel 66 für den Startserver oder 42 für die Zeit.", true, Min: 1, Max: 254), new("value", "Wert", "lines", "Mehrere Werte je Zeile einer.", true)],
        },
        new("option.edit", "Bearbeiten …", I.Pen, "options") { Many = false, Quick = true, Ok = "Speichern", Later = true, Fields = [new("value", "Wert", "lines", "Mehrere Werte je Zeile einer.", true, From: "value")] },
        new("option.delete", "Option entfernen …", I.Bin, "options") { Danger = true, Text = "Geräte bekommen die Angabe ab der nächsten Verlängerung nicht mehr.", Ok = "Entfernen" },
        new("filter.add", "Neuer Filter …", I.Plus, "filters")
        {
            Create = true, Ok = "Hinzufügen", Later = true, Warn = "Sobald die Liste „Erlaubt“ eingeschaltet ist, bekommen nur noch Geräte darauf eine Adresse.",
            Fields = [new("mac", "MAC-Adresse", "mac", Required: true), new("list", "Liste", "choice", Required: true, Default: "Deny", Choices: [C("Deny", "Gesperrt"), C("Allow", "Erlaubt")]), new("description", "Beschreibung")],
        },
        new("filter.delete", "Aus der Liste nehmen …", I.Bin, "filters") { Danger = true, Text = "Der Filter gilt für diese Geräte dann nicht mehr.", Ok = "Entfernen" },
        new("failover.sync", "Jetzt abgleichen", I.Again, "failover") { Text = "Überträgt Bereiche, Optionen und Reservierungen von diesem Server auf den Partner." },
        new("backup", "Konfiguration sichern", I.Load) { Text = "Legt eine Sicherung im Sicherungsordner des DHCP-Servers an." },
    ]);
}
