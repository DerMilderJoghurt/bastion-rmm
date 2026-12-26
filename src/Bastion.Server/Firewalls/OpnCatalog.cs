namespace Bastion.Server.Firewalls;

/// <summary>Aufruf an der OPNsense, der Gespeichertes in Kraft setzt.</summary>
public sealed record OpnCall(string Controller, string Action);

/// <summary>Ein Bereich mit Einträgen, etwa Regeln oder Routen.</summary>
/// <param name="Model">Klasse der OPNsense mit den Einstellungen, ohne „OPNsense\“. Fehlt sie, gibt es den Bereich in dieser Version nicht.</param>
/// <param name="Path">Wo die Einträge darin liegen.</param>
/// <param name="Controller">Teil und Name der Schnittstelle, etwa <c>Firewall\Filter</c>.</param>
/// <param name="Form">Unter diesem Namen erwartet sie die Werte.</param>
/// <param name="Verbs">Anlegen, Ändern, Löschen.</param>
/// <param name="Show">Spalten der Tabelle.</param>
/// <param name="Main">Diese Felder stehen im Fenster vorn, der Rest ist aufklappbar.</param>
/// <param name="Apply">Danach nötig, damit es gilt.</param>
/// <param name="Order">Feld, das die Reihenfolge bestimmt.</param>
/// <param name="Match">Woran eine Vorlage erkennt, dass es den Eintrag schon gibt.</param>
/// <param name="Only">Zeigt nur Einträge, bei denen dieses Feld diesen Wert hat.</param>
/// <param name="Keep">Diese Felder braucht die OPNsense bei jedem Speichern wieder.</param>
/// <param name="Virtual">Felder, die es nur beim Speichern gibt.</param>
/// <param name="Look">Nur ansehen und schalten. Diese Einträge sind zu verzweigt für ein Formular.</param>
public sealed record OpnArea(string Key, string Group, string Label, string[] Model, string Path, string Controller, string Form, (string Add, string Set, string Del) Verbs, string Show, string Main, OpnCall[] Apply,
    string? Order = null, string? Match = null, (string Field, string Value)? Only = null, string[]? Keep = null, string[]? Virtual = null, bool Toggle = true, bool Look = false, string? Hint = null, string Since = "", bool Harmless = false)
{
    public IReadOnlyList<string> Columns => Show.Split(' ');
    public IReadOnlyList<string> Front => Main.Split(' ');
    /// <summary>Unter diesem Namen liest Bastion den Bereich. Zwei Ansichten derselben Einträge teilen ihn sich.</summary>
    public string Source { get; init; } = Key;
    public OpnRead Read => new(Source, Model, Path);
}

/// <summary>Einstellungen ohne Einträge, etwa ob der DNS-Server läuft.</summary>
/// <param name="Prefix">Steht vor den Feldern, wenn die Schnittstelle mehr als diesen Teil kennt.</param>
public sealed record OpnForm(string Key, string Group, string Label, string[] Model, string Path, string Controller, string Form, string Prefix, string Main, OpnCall[] Apply)
{
    public IReadOnlyList<string> Front => Main.Split(' ');
    public OpnRead Read => new(Key, Model, Path);
}

/// <summary>Was der Agent aus den Einstellungen lesen soll.</summary>
public sealed record OpnRead(string Key, string[] Model, string Path);

/// <summary>Zustand, der nicht in den Einstellungen steht, etwa vergebene Adressen.</summary>
public sealed record OpnLive(string Key, string Group, string Label, OpnCall Call, string Show, string[]? Args = null);

/// <summary>
/// Alle Bereiche einer OPNsense, die Bastion liest und ändert (ab 0.85.0). Welche Felder es gibt, was sie erlauben und welche Vorgabe gilt, meldet die Firewall selbst, das
/// unterscheidet sich je Version. Hier stehen nur Einteilung, Wege und deutsche Namen. Felder ohne Namen erscheinen so, wie die OPNsense sie nennt.
/// </summary>
public static class OpnCatalog
{
    public const string Firewall = "Firewall", Network = "Netzwerk", Names = "DHCP und DNS", Vpn = "VPN", Speed = "Bandbreite", Guests = "Gäste";
    public const string Legacy = "legacy";

    private static readonly OpnCall Filter = new(@"Firewall\Filter", "apply"), Aliases = new(@"Firewall\Alias", "reconfigure"), Kea = new(@"Kea\Service", "reconfigure"), Dnsmasq = new(@"Dnsmasq\Service", "reconfigure"),
        Unbound = new(@"Unbound\Service", "reconfigure"), Blocklists = new(@"Unbound\Service", "dnsbl"), WireGuard = new(@"Wireguard\Service", "reconfigure"), Shaper = new(@"TrafficShaper\Service", "reconfigure"), Portal = new(@"CaptivePortal\Service", "reconfigure");

    public static readonly IReadOnlyList<OpnArea> Areas =
    [
        new("rules", Firewall, "Regeln", [@"Firewall\Filter"], "rules.rule", @"Firewall\Filter", "rule", ("addRule", "setRule", "delRule"),
            "description interface action protocol source_net destination_net destination_port direction ipprotocol source_port gateway", "enabled action quick interface direction ipprotocol protocol source_net source_not source_port destination_net destination_not destination_port gateway log description categories",
            [Filter], Order: "sequence", Match: "description", Hint: "Die Firewall prüft zuerst Regeln für mehrere oder alle Schnittstellen, dann die für Gruppen, dann die einer einzelnen Schnittstelle, jeweils von oben nach unten."),
        new("aliases", Firewall, "Aliase", [@"Firewall\Alias"], "aliases.alias", @"Firewall\Alias", "alias", ("addItem", "setItem", "delItem"),
            "name type content description", "enabled name type content description", [Aliases], Match: "name", Hint: "Namen für Adressen, Netze, Ports und Listen, die du in Regeln verwendest."),
        new("dnat", Firewall, "Portfreigaben", [@"Firewall\DNat"], "rule", @"Firewall\DNat", "rule", ("addRule", "setRule", "delRule"),
            "interface protocol source.network destination.network destination.port target local-port descr", "disabled interface ipprotocol protocol source.network source.port destination.network destination.port target local-port pass natreflection log descr", [Filter], Order: "sequence", Match: "descr", Since: "26.1",
            Hint: "Ziel-NAT: leitet Verbindungen von außen auf ein Gerät im Netz um. „Regel dazu“ legt fest, ob die Firewall die Verbindung gleich durchlässt."),
        new("snat", Firewall, "Ausgehendes NAT", [@"Firewall\Filter"], "snatrules.rule", @"Firewall\SourceNat", "rule", ("addRule", "setRule", "delRule"),
            "interface protocol source_net destination_net destination_port target target_port description", "enabled nonat interface ipprotocol protocol source_net source_not source_port destination_net destination_not destination_port target target_port staticnatport log description", [Filter], Order: "sequence", Match: "description"),
        new("onetoone", Firewall, "1:1-NAT", [@"Firewall\Filter"], "onetoone.rule", @"Firewall\OneToOne", "rule", ("addRule", "setRule", "delRule"),
            "interface type external source_net destination_net description", "enabled interface type external source_net destination_net natreflection log description", [Filter], Order: "sequence", Match: "description"),
        new("npt", Firewall, "IPv6-Präfixe", [@"Firewall\Filter"], "npt.rule", @"Firewall\Npt", "rule", ("addRule", "setRule", "delRule"),
            "interface source_net destination_net description", "enabled interface source_net destination_net trackif log description", [Filter], Order: "sequence", Match: "description"),
        new("groups", Firewall, "Schnittstellengruppen", [@"Firewall\Group"], "ifgroupentry", @"Firewall\Group", "group", ("addItem", "setItem", "delItem"), "ifname members descr", "ifname members descr", [new(@"Firewall\Group", "reconfigure"), Filter], Match: "ifname", Toggle: false, Hint: "Mehrere Schnittstellen unter einem Namen, für den du Regeln anlegen kannst."),
        new("categories", Firewall, "Kategorien", [@"Firewall\Category"], "categories.category", @"Firewall\Category", "category", ("addItem", "setItem", "delItem"), "name color", "name color", [], Match: "name", Toggle: false, Harmless: true),

        new("routes", Network, "Routen", [@"Routes\Route"], "route", @"Routes\Routes", "route", ("addroute", "setroute", "delroute"), "network gateway descr", "enabled disabled network gateway descr", [new(@"Routes\Routes", "reconfigure")], Match: "network"),
        new("gateways", Network, "Gateways", [@"Routing\Gateways"], "gateway_item", @"Routing\Settings", "gateway_item", ("addGateway", "setGateway", "delGateway"),
            "name interface ipprotocol gateway defaultgw priority monitor descr", "disabled name interface ipprotocol gateway defaultgw fargw priority monitor_disable monitor descr", [new(@"Routing\Settings", "reconfigure")], Match: "name",
            Hint: "Nur Gateways, die hier eingetragen sind. Die von DHCP und PPPoE legt die Firewall selbst an."),
        new("gatewaygroups", Network, "Gateway-Gruppen", [@"Routing\GatewayGroups"], "gateway_group", @"Routing\GroupSettings", "gateway_group", ("add", "set", "del"), "name item item2 trigger poolopts descr", "name item item2 item3 trigger poolopts descr", [new(@"Routing\GroupSettings", "reconfigure"), Filter], Match: "name", Toggle: false, Since: "26.7"),
        new("vlans", Network, "VLANs", [@"Interfaces\Vlan"], "vlan", @"Interfaces\VlanSettings", "vlan", ("addItem", "setItem", "delItem"), "vlanif if tag pcp descr", "if tag pcp descr vlanif", [new(@"Interfaces\VlanSettings", "reconfigure")], Match: "tag if", Toggle: false,
            Hint: "Ein neues VLAN musst du an der Firewall noch einer Schnittstelle zuweisen, unter „Schnittstellen“, „Zuweisungen“."),
        new("vips", Network, "Virtuelle Adressen", [@"Interfaces\Vip"], "vip", @"Interfaces\VipSettings", "vip", ("addItem", "setItem", "delItem"), "interface mode subnet subnet_bits vhid descr", "interface mode network vhid password descr", [new(@"Interfaces\VipSettings", "reconfigure")], Match: "descr", Toggle: false, Virtual: ["network"]),
        new("neighbors", Network, "Feste Nachbarn", [@"Interfaces\Neighbor"], "neighbor", @"Interfaces\NeighborSettings", "neighbor", ("addItem", "setItem", "delItem"), "etheraddr ipaddress descr", "etheraddr ipaddress descr", [new(@"Interfaces\NeighborSettings", "reconfigure")], Match: "ipaddress", Toggle: false, Hint: "Welche MAC-Adresse zu einer Adresse gehört, für ARP und NDP."),

        new("kea-subnets", Names, "Kea: Netze", [@"Kea\KeaDhcpv4"], "subnets.subnet4", @"Kea\Dhcpv4", "subnet4", ("addSubnet", "setSubnet", "delSubnet"), "subnet pools option_data.routers option_data.domain_name_servers description",
            "subnet description pools option_data_autocollect option_data.routers option_data.domain_name_servers option_data.domain_name option_data.domain_search option_data.ntp_servers", [Kea], Match: "subnet", Toggle: false),
        new("kea-reservations", Names, "Kea: feste Adressen", [@"Kea\KeaDhcpv4"], "reservations.reservation", @"Kea\Dhcpv4", "reservation", ("addReservation", "setReservation", "delReservation"), "ip_address hw_address hostname subnet description", "subnet ip_address hw_address hostname description", [Kea], Match: "hw_address", Toggle: false),
        new("kea6-subnets", Names, "Kea IPv6: Netze", [@"Kea\KeaDhcpv6"], "subnets.subnet6", @"Kea\Dhcpv6", "subnet6", ("addSubnet", "setSubnet", "delSubnet"), "subnet interface pools option_data.dns_servers description", "subnet interface pools option_data.dns_servers option_data.domain_search description", [Kea], Match: "subnet", Toggle: false),
        new("kea6-reservations", Names, "Kea IPv6: feste Adressen", [@"Kea\KeaDhcpv6"], "reservations.reservation", @"Kea\Dhcpv6", "reservation", ("addReservation", "setReservation", "delReservation"), "ip_address duid hw_address hostname subnet description", "subnet ip_address duid hw_address hostname description", [Kea], Match: "duid", Toggle: false),
        new("dnsmasq-hosts", Names, "Dnsmasq: Geräte und Namen", [@"Dnsmasq\Dnsmasq"], "hosts", @"Dnsmasq\Settings", "host", ("addHost", "setHost", "delHost"), "host domain ip hwaddr descr", "host domain ip hwaddr set_tag cnames aliases descr", [Dnsmasq], Match: "host domain", Toggle: false, Hint: "Name und Adresse eines Geräts. Mit MAC-Adresse bekommt es seine Adresse fest über DHCP."),
        new("dnsmasq-ranges", Names, "Dnsmasq: DHCP-Bereiche", [@"Dnsmasq\Dnsmasq"], "dhcp_ranges", @"Dnsmasq\Settings", "range", ("addRange", "setRange", "delRange"), "interface start_addr end_addr lease_time domain description", "interface start_addr end_addr subnet_mask constructor mode lease_time domain_type domain description", [Dnsmasq], Match: "start_addr", Toggle: false),
        new("dnsmasq-options", Names, "Dnsmasq: DHCP-Optionen", [@"Dnsmasq\Dnsmasq"], "dhcp_options", @"Dnsmasq\Settings", "option", ("addOption", "setOption", "delOption"), "type option option6 interface tag value description", "type option option6 interface tag value force description", [Dnsmasq], Match: "description", Toggle: false),
        new("dnsmasq-domains", Names, "Dnsmasq: Domänen weiterleiten", [@"Dnsmasq\Dnsmasq"], "domainoverrides", @"Dnsmasq\Settings", "domainoverride", ("addDomain", "setDomain", "delDomain"), "domain ip port srcip descr", "domain ip port srcip descr", [Dnsmasq], Order: "sequence", Match: "domain", Toggle: false),
        new("dnsmasq-tags", Names, "Dnsmasq: Markierungen", [@"Dnsmasq\Dnsmasq"], "dhcp_tags", @"Dnsmasq\Settings", "tag", ("addTag", "setTag", "delTag"), "tag", "tag", [Dnsmasq], Match: "tag", Toggle: false),
        new("dns-hosts", Names, "Unbound: eigene Namen", [@"Unbound\Unbound"], "hosts.host", @"Unbound\Settings", "host", ("addHostOverride", "setHostOverride", "delHostOverride"), "hostname domain rr server description", "enabled hostname domain rr server mxprio mx txtdata addptr description", [Unbound], Match: "hostname domain rr"),
        new("dns-aliases", Names, "Unbound: weitere Namen", [@"Unbound\Unbound"], "aliases.alias", @"Unbound\Settings", "alias", ("addHostAlias", "setHostAlias", "delHostAlias"), "hostname domain host description", "enabled host hostname domain description", [Unbound], Match: "hostname domain", Hint: "Weitere Namen für ein Gerät aus „Unbound: eigene Namen“."),
        new("dns-forwards", Names, "Unbound: Domänen weiterleiten", [@"Unbound\Unbound"], "dots.dot", @"Unbound\Settings", "dot", ("addForward", "setForward", "delForward"), "domain server port description", "enabled domain server port forward_first description", [Unbound], Match: "domain server", Only: ("type", "forward")) { Source = "dns-dots" },
        new("dns-dots", Names, "Unbound: DNS über TLS", [@"Unbound\Unbound"], "dots.dot", @"Unbound\Settings", "dot", ("addDot", "setDot", "delDot"), "domain server port verify description", "enabled domain server port verify description", [Unbound], Match: "domain server", Only: ("type", "dot")),
        new("dns-access", Names, "Unbound: Zugriff", [@"Unbound\Unbound"], "acls.acl", @"Unbound\Settings", "acl", ("addAcl", "setAcl", "delAcl"), "name action networks description", "enabled name action networks description", [Unbound], Match: "name"),
        new("dns-blocklists", Names, "Unbound: Sperrlisten", [@"Unbound\Unbound"], "dnsbl.blocklist", @"Unbound\Settings", "blocklist", ("addDnsbl", "setDnsbl", "delDnsbl"), "description type lists source_nets", "enabled description type lists allowlists blocklists wildcards source_nets address nxdomain", [Unbound, Blocklists], Match: "description", Since: "26.1"),

        new("wg-servers", Vpn, "WireGuard: Instanzen", [@"Wireguard\Server"], "servers.server", @"Wireguard\Server", "server", ("addServer", "setServer", "delServer"), "name tunneladdress port peers pubkey", "enabled name privkey pubkey port tunneladdress peers disableroutes gateway dns mtu", [WireGuard], Match: "name", Hint: "Die Firewall selbst: Schlüssel, Port und Adresse im Tunnel."),
        new("wg-peers", Vpn, "WireGuard: Gegenstellen", [@"Wireguard\Client"], "clients.client", @"Wireguard\Client", "client", ("addClient", "setClient", "delClient"), "name tunneladdress serveraddress serverport servers pubkey", "enabled name pubkey psk tunneladdress serveraddress serverport servers keepalive", [WireGuard], Match: "name", Keep: ["servers"], Virtual: ["servers"], Hint: "Wer sich verbinden darf: Geräte unterwegs und andere Standorte."),
        new("ovpn", Vpn, "OpenVPN: Instanzen", [@"OpenVPN\OpenVPN"], "Instances.Instance", @"OpenVPN\Instances", "instance", ("add", "set", "del"), "description role proto port server remote", "enabled", [new(@"OpenVPN\Service", "reconfigure")], Look: true, Hint: "Ansehen und schalten. Anlegen geht an der Firewall."),
        new("ipsec", Vpn, "IPsec: Verbindungen", [@"IPsec\Swanctl"], "Connections.Connection", @"IPsec\Connections", "connection", ("addConnection", "setConnection", "delConnection"), "description local_addrs remote_addrs version proposals", "enabled", [new(@"IPsec\Service", "reconfigure")], Look: true, Hint: "Ansehen und schalten. Anlegen geht an der Firewall."),

        new("pipes", Speed, "Leitungen", [@"TrafficShaper\TrafficShaper"], "pipes.pipe", @"TrafficShaper\Settings", "pipe", ("addPipe", "setPipe", "delPipe"), "description bandwidth bandwidthMetric mask scheduler", "enabled description bandwidth bandwidthMetric mask scheduler codel_enable delay", [Shaper], Match: "description", Hint: "Eine Leitung begrenzt, wie schnell Daten durch sie fließen. Was hineinkommt, sagen die Regeln."),
        new("queues", Speed, "Warteschlangen", [@"TrafficShaper\TrafficShaper"], "queues.queue", @"TrafficShaper\Settings", "queue", ("addQueue", "setQueue", "delQueue"), "description pipe weight mask", "enabled description pipe weight mask codel_enable", [Shaper], Match: "description", Hint: "Teilen eine Leitung nach Gewicht auf."),
        new("shaper-rules", Speed, "Regeln für Bandbreite", [@"TrafficShaper\TrafficShaper"], "rules.rule", @"TrafficShaper\Settings", "rule", ("addRule", "setRule", "delRule"), "interface proto source src_port destination dst_port direction target description", "enabled interface proto source source_not src_port destination destination_not dst_port direction target description", [Shaper], Order: "sequence", Match: "description"),

        new("zones", Guests, "Gäste-Portale", [@"CaptivePortal\CaptivePortal"], "zones.zone", @"CaptivePortal\Settings", "zone", ("addZone", "setZone", "delZone"), "description zoneid interfaces authservers idletimeout hardtimeout", "enabled description interfaces authservers idletimeout hardtimeout concurrentlogins certificate servername allowedAddresses allowedMACAddresses", [Portal], Match: "description",
            Hint: "Wer sich im gewählten Netz verbindet, muss sich zuerst anmelden. Für Gutscheine brauchst du an der Firewall unter „System“, „Zugang“, „Server“ einen Server vom Typ „Voucher“."),
    ];

    public static readonly IReadOnlyList<OpnForm> Forms =
    [
        new("unbound", Names, "DNS-Server (Unbound)", [@"Unbound\Unbound"], "general", @"Unbound\Settings", "unbound", "general.", "enabled port active_interface dnssec regdhcp regdhcpstatic local_zone_type", [Unbound]),
        new("unbound-forwarding", Names, "Unbound: Weiterleiten", [@"Unbound\Unbound"], "forwarding", @"Unbound\Settings", "unbound", "forwarding.", "enabled", [Unbound]),
        new("dnsmasq", Names, "Dnsmasq (DNS und DHCP)", [@"Dnsmasq\Dnsmasq"], "", @"Dnsmasq\Settings", "dnsmasq", "", "enable interface port dhcp.domain dhcp.authoritative dhcp.enable_ra", [Dnsmasq]),
        new("kea", Names, "Kea DHCPv4", [@"Kea\KeaDhcpv4"], "", @"Kea\Dhcpv4", "dhcpv4", "", "general.enabled general.interfaces general.valid_lifetime general.fwrules", [Kea]),
        new("kea6", Names, "Kea DHCPv6", [@"Kea\KeaDhcpv6"], "", @"Kea\Dhcpv6", "dhcpv6", "", "general.enabled general.interfaces general.valid_lifetime general.fwrules", [Kea]),
        new("wireguard", Vpn, "WireGuard", [@"Wireguard\General"], "", @"Wireguard\General", "general", "", "enabled", [WireGuard]),
    ];

    public static readonly IReadOnlyList<OpnLive> Lives =
    [
        new("leases", Names, "Vergebene Adressen", new(@"Dnsmasq\Leases", "search"), "address hwaddr hostname expire is_reserved if_descr"),
        new("leases-kea", Names, "Vergebene Adressen", new(@"Kea\Leases4", "search"), "address hwaddr hostname expire is_reserved if_descr"),
        new("wg-status", Vpn, "WireGuard: Zustand", new(@"Wireguard\Service", "show"), ""),
        new("sessions", Guests, "Angemeldete Gäste", new(@"CaptivePortal\Session", "search"), "userName ipAddress macAddress startTime bytes_in bytes_out"),
        new("voucher-servers", Guests, "Gutscheine", new(@"CaptivePortal\Voucher", "listProviders"), ""),
    ];

    /// <summary>Verkehrsmeldung der Firewall. Dafür gibt es eine eigene Seite.</summary>
    public static readonly OpnRead NetFlow = new("netflow", [@"Diagnostics\Netflow"], "");

    public static OpnArea? Find(string? key) => Areas.FirstOrDefault(a => a.Key == key);
    public static OpnForm? FindForm(string? key) => Forms.FirstOrDefault(f => f.Key == key);

    /// <summary>Felder für den eigenen Gebrauch der OPNsense, die niemand ausfüllt.</summary>
    public static readonly IReadOnlySet<string> Inner = new HashSet<string>
    {
        "sort_order", "prio_group", "sequence", "origin", "current_items", "last_updated", "eval_nomatch", "eval_match", "in_block_p", "in_block_b", "in_pass_p", "in_pass_b", "out_block_p", "out_block_b", "out_pass_p", "out_pass_b", "associated-rule-id", "categories.", "vhid_txt", "address.",
        "created.username", "created.time", "created.description", "updated.username", "updated.time", "updated.description", "cnfFilename", "statFilename", "instance", "vpnid", "zoneid", "endpoint.", "nosync",
    };

    public static bool IsInner(string field) => Inner.Contains(field) || Inner.Any(i => i.EndsWith('.') && field.StartsWith(i, StringComparison.Ordinal));

    /// <summary>Werte, die eine Firewall nur auf Englisch nennt: „Feld:Wert“.</summary>
    private static readonly Dictionary<string, string> Values = new()
    {
        ["action:pass"] = "Erlauben", ["action:block"] = "Verwerfen", ["action:reject"] = "Ablehnen", ["direction:in"] = "Eingehend", ["direction:out"] = "Ausgehend", ["direction:any"] = "Beide Richtungen", ["ipprotocol:inet"] = "IPv4", ["ipprotocol:inet6"] = "IPv6", ["ipprotocol:inet46"] = "IPv4 und IPv6",
    };
    public static string? Value(string field, string value) => Values.GetValueOrDefault($"{field}:{value}");
    /// <summary>Felder, deren Auswahl Bastion selbst benennt und deshalb auch übersetzt.</summary>
    public static bool Named(string field) => field is "action" or "direction" or "ipprotocol";

    /// <summary>Deutsche Namen. Erst „Bereich:Feld“, dann „Feld“.</summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["enabled"] = "Aktiv", ["enable"] = "Aktiv", ["disabled"] = "Ausgeschaltet", ["description"] = "Beschreibung", ["descr"] = "Beschreibung", ["name"] = "Name", ["interface"] = "Schnittstelle", ["interfaces"] = "Schnittstellen", ["type"] = "Art", ["action"] = "Aktion", ["quick"] = "Sofort anwenden",
        ["direction"] = "Richtung", ["ipprotocol"] = "IP-Version", ["protocol"] = "Protokoll", ["proto"] = "Protokoll", ["source_net"] = "Quelle", ["source_not"] = "Quelle umkehren", ["source_port"] = "Quellport", ["destination_net"] = "Ziel", ["destination_not"] = "Ziel umkehren", ["destination_port"] = "Zielport",
        ["gateway"] = "Gateway", ["log"] = "Protokollieren", ["categories"] = "Kategorien", ["interfacenot"] = "Schnittstelle umkehren", ["statetype"] = "Verbindungen merken", ["sched"] = "Zeitplan", ["icmptype"] = "ICMP-Art", ["tag"] = "Markierung setzen", ["tagged"] = "Nur mit Markierung", ["content"] = "Inhalt",
        ["updatefreq"] = "Aktualisieren alle … Tage", ["counters"] = "Zähler führen", ["username"] = "Benutzer", ["password"] = "Kennwort", ["source.network"] = "Quelle", ["source.port"] = "Quellport", ["source.not"] = "Quelle umkehren", ["destination.network"] = "Ziel", ["destination.port"] = "Zielport", ["destination.not"] = "Ziel umkehren",
        ["target"] = "Weiter an", ["local-port"] = "Port dort", ["target_port"] = "Port dort", ["pass"] = "Regel dazu", ["natreflection"] = "Auch von innen erreichbar", ["nordr"] = "Ausnahme (nicht umleiten)", ["nonat"] = "Ausnahme (nicht umsetzen)", ["staticnatport"] = "Quellport behalten", ["snat:target"] = "Umsetzen auf", ["snat:target_port"] = "Port danach",
        ["external"] = "Adresse außen", ["onetoone:source_net"] = "Adresse innen", ["npt:source_net"] = "Präfix innen", ["npt:destination_net"] = "Präfix außen", ["trackif"] = "Präfix übernehmen von", ["ifname"] = "Name", ["members"] = "Mitglieder", ["nogroup"] = "Nicht in Regeln anbieten", ["color"] = "Farbe", ["network"] = "Netz",
        ["defaultgw"] = "Standard", ["fargw"] = "Außerhalb des eigenen Netzes", ["priority"] = "Rang", ["weight"] = "Gewicht", ["monitor_disable"] = "Nicht überwachen", ["monitor"] = "Prüfadresse", ["force_down"] = "Als ausgefallen behandeln", ["item"] = "Stufe 1", ["item2"] = "Stufe 2", ["item3"] = "Stufe 3", ["item4"] = "Stufe 4", ["item5"] = "Stufe 5", ["trigger"] = "Wechseln bei", ["poolopts"] = "Verteilung",
        ["vlanif"] = "Gerätename", ["if"] = "Anschluss", ["vlans:tag"] = "VLAN-Nummer", ["pcp"] = "Priorität", ["mode"] = "Art", ["subnet"] = "Netz", ["vips:subnet"] = "Adresse", ["subnet_bits"] = "Präfix", ["vips:network"] = "Adresse mit Präfix", ["vhid"] = "VHID-Gruppe", ["advbase"] = "Meldet sich alle … s", ["advskew"] = "Nachrang",
        ["etheraddr"] = "MAC-Adresse", ["ipaddress"] = "IP-Adresse", ["hw_address"] = "MAC-Adresse", ["hwaddr"] = "MAC-Adresse", ["ip_address"] = "IP-Adresse", ["ip"] = "IP-Adresse", ["hostname"] = "Name", ["host"] = "Name", ["domain"] = "Domäne", ["pools"] = "Adressbereiche", ["option_data_autocollect"] = "Router und DNS von selbst eintragen", ["option_data.routers"] = "Router", ["option_data.domain_name_servers"] = "DNS-Server",
        ["option_data.dns_servers"] = "DNS-Server", ["option_data.domain_name"] = "Domäne", ["option_data.domain_search"] = "Suchdomänen", ["option_data.ntp_servers"] = "Zeitserver", ["option_data.tftp_server_name"] = "TFTP-Server", ["option_data.boot_file_name"] = "Startdatei", ["option_data.static_routes"] = "Statische Routen", ["duid"] = "DUID", ["valid_lifetime"] = "Gültig (Sekunden)", ["match-client-id"] = "Geräte-ID beachten",
        ["cnames"] = "Weitere Namen (CNAME)", ["dnsmasq-hosts:aliases"] = "Weitere Namen", ["set_tag"] = "Markierung setzen", ["client_id"] = "Geräte-ID", ["lease_time"] = "Gültig (Sekunden)", ["ignore"] = "Keine Adresse vergeben", ["comments"] = "Notizen", ["start_addr"] = "Von", ["end_addr"] = "Bis", ["subnet_mask"] = "Netzmaske", ["constructor"] = "IPv6-Präfix von", ["domain_type"] = "Domäne gilt für",
        ["option"] = "Option", ["option6"] = "Option (IPv6)", ["value"] = "Wert", ["force"] = "Immer senden", ["dnsmasq-options:tag"] = "Nur mit Markierung", ["dnsmasq-tags:tag"] = "Name", ["port"] = "Port", ["srcip"] = "Absenderadresse", ["dnsmasq-domains:ip"] = "DNS-Server", ["rr"] = "Eintrag", ["server"] = "Server", ["dns-hosts:server"] = "IP-Adresse", ["mxprio"] = "MX-Rang", ["mx"] = "Mailserver", ["txtdata"] = "Text", ["addptr"] = "Auch rückwärts auflösen", ["ttl"] = "Gültig (Sekunden)",
        ["dns-aliases:host"] = "Gehört zu", ["dns-aliases:hostname"] = "Weiterer Name", ["verify"] = "Name im Zertifikat", ["forward_first"] = "Sonst selbst auflösen", ["forward_tcp_upstream"] = "Über TCP", ["networks"] = "Netze", ["dns-blocklists:type"] = "Listen", ["lists"] = "Eigene Listen (URL)", ["allowlists"] = "Immer erlaubt", ["blocklists"] = "Zusätzlich gesperrt", ["wildcards"] = "Ganze Domänen sperren", ["source_nets"] = "Gilt für diese Netze", ["address"] = "Antwortadresse", ["nxdomain"] = "Als nicht vorhanden melden",
        ["tunneladdress"] = "Adresse im Tunnel", ["wg-peers:tunneladdress"] = "Erlaubte Adressen", ["peers"] = "Gegenstellen", ["pubkey"] = "Öffentlicher Schlüssel", ["privkey"] = "Privater Schlüssel", ["psk"] = "Zusätzlicher Schlüssel (PSK)", ["disableroutes"] = "Keine Routen anlegen", ["dns"] = "DNS-Server", ["mtu"] = "MTU", ["serveraddress"] = "Erreichbar unter", ["serverport"] = "Port dort", ["servers"] = "Instanzen", ["keepalive"] = "Verbindung halten (Sekunden)", ["wg-servers:port"] = "Port (UDP)",
        ["role"] = "Rolle", ["remote"] = "Gegenstelle", ["path_expression"] = "Stelle in der Liste", ["sequence"] = "Nummer", ["ovpn:server"] = "Netz im Tunnel", ["local_addrs"] = "Eigene Adresse", ["remote_addrs"] = "Gegenstelle", ["version"] = "Version", ["proposals"] = "Verschlüsselung",
        ["bandwidth"] = "Bandbreite", ["bandwidthMetric"] = "Einheit", ["mask"] = "Aufteilen nach", ["scheduler"] = "Verfahren", ["codel_enable"] = "CoDel gegen Verzögerung", ["delay"] = "Verzögerung (ms)", ["pipe"] = "Leitung", ["source"] = "Quelle", ["destination"] = "Ziel", ["src_port"] = "Quellport", ["dst_port"] = "Zielport", ["shaper-rules:target"] = "Leitung oder Warteschlange", ["interface2"] = "Zweite Schnittstelle",
        ["authservers"] = "Anmeldung über", ["idletimeout"] = "Abmelden bei Ruhe nach (Minuten)", ["hardtimeout"] = "Abmelden nach (Minuten)", ["concurrentlogins"] = "Mehrere Geräte je Benutzer", ["certificate"] = "Zertifikat", ["servername"] = "Name des Portals", ["allowedAddresses"] = "Ohne Anmeldung (Adressen)", ["allowedMACAddresses"] = "Ohne Anmeldung (MAC-Adressen)", ["template"] = "Aussehen", ["roaming"] = "Wechsel der Adresse erlauben", ["authEnforceGroup"] = "Nur diese Gruppe",
        ["active_interface"] = "Antwortet an", ["outgoing_interface"] = "Fragt nach außen über", ["dnssec"] = "DNSSEC prüfen", ["regdhcp"] = "Namen aus DHCP übernehmen", ["regdhcpstatic"] = "Feste DHCP-Einträge übernehmen", ["local_zone_type"] = "Eigene Zone", ["safesearch"] = "Sichere Suche erzwingen", ["dns64"] = "DNS64", ["unbound-forwarding:enabled"] = "Die DNS-Server der Firewall verwenden", ["dnsmasq:port"] = "DNS-Port",
        ["dhcp.domain"] = "Domäne", ["dhcp.authoritative"] = "Einziger DHCP-Server im Netz", ["dhcp.enable_ra"] = "Router Advertisements senden", ["dhcp.fqdn"] = "Vollständige Namen", ["dhcp.default_fw_rules"] = "Firewallregeln für DHCP anlegen", ["general.enabled"] = "Aktiv", ["general.interfaces"] = "Schnittstellen", ["general.valid_lifetime"] = "Adresse gültig (Sekunden)", ["general.fwrules"] = "Firewallregeln für DHCP anlegen",
        ["hwaddress"] = "MAC-Adresse", ["expire"] = "Läuft ab", ["is_reserved"] = "Fest", ["if_descr"] = "Schnittstelle", ["userName"] = "Benutzer", ["ipAddress"] = "IP-Adresse", ["macAddress"] = "MAC-Adresse", ["startTime"] = "Seit", ["bytes_in"] = "Herunter", ["bytes_out"] = "Hoch",
    };

    /// <summary>Hinweise unter einem Feld.</summary>
    public static readonly IReadOnlyDictionary<string, string> Hints = new Dictionary<string, string>
    {
        ["rules:source_net"] = "Adresse, Netz, Alias, Name einer Schnittstelle oder „any“", ["rules:destination_net"] = "Adresse, Netz, Alias, Name einer Schnittstelle oder „any“", ["rules:destination_port"] = "Port, Bereich wie 8000-8010, Dienst oder Alias", ["rules:quick"] = "Trifft die Regel zu, zählen die folgenden nicht mehr.",
        ["aliases:content"] = "Je Zeile ein Eintrag", ["dnat:target"] = "Adresse oder Alias des Geräts im Netz", ["dnat:destination.network"] = "Meist die eigene Adresse der Firewall, etwa „wanip“", ["snat:target"] = "Leer = Adresse der Schnittstelle", ["vips:network"] = "Zum Beispiel 192.0.2.10/24", ["vlans:vlanif"] = "Leer = die Firewall vergibt ihn",
        ["kea-subnets:pools"] = "Je Zeile ein Bereich, etwa 192.0.2.100 - 192.0.2.200", ["dnsmasq-hosts:ip"] = "Mehrere mit Komma", ["dnsmasq-hosts:hwaddr"] = "Mehrere mit Komma", ["wg-peers:tunneladdress"] = "Mehrere mit Komma, etwa 198.51.100.2/32", ["wg-servers:tunneladdress"] = "Mehrere mit Komma, etwa 198.51.100.1/24", ["wg-peers:serveraddress"] = "Leer bei Geräten, die sich von unterwegs melden",
        ["gateways:priority"] = "Die kleinste Zahl gewinnt", ["gateways:monitor"] = "Leer = das Gateway selbst", ["dns-forwards:domain"] = "Leer = alle Anfragen", ["dns-dots:domain"] = "Leer = alle Anfragen", ["queues:weight"] = "1 bis 100, mehr bekommt mehr", ["zones:idletimeout"] = "0 = nie", ["zones:hardtimeout"] = "0 = nie",
    };

    public static string Label(string area, string field) => Labels.GetValueOrDefault($"{area}:{field}") ?? Labels.GetValueOrDefault(field) ?? field;
    public static string? Hint(string area, string field) => Hints.GetValueOrDefault($"{area}:{field}");
    /// <summary>Ganze Kennung einer Klasse der OPNsense.</summary>
    public static string Class(string name) => @"OPNsense\" + name;
    public static string ControllerClass(string name) => name.Split('\\') is [var part, var own] ? $@"OPNsense\{part}\Api\{own}Controller" : throw new ArgumentException(name);
}
