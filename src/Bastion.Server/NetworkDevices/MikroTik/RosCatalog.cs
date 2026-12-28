namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Ein Wert in einem Bereich.</summary>
/// <param name="Kind">text, bool, select, secret (nur zum Setzen, Bastion liest ihn nie), long (mehrzeilig), bytes, rate, on (steht im Eintrag umgekehrt als „disabled“).</param>
/// <param name="Options">Auswahl mit |, oder „@Bereich.Wert“ für die Einträge eines anderen Bereichs. Andere Werte bleiben eingebbar.</param>
/// <param name="Edit">Lässt sich setzen.</param>
/// <param name="Show">Steht als Spalte in der Tabelle.</param>
/// <param name="OnlyNew">Nur beim Anlegen.</param>
public sealed record RosField(string Key, string Label, string Kind = "text", string? Options = null, bool Edit = true, bool Show = true, bool Required = false, bool OnlyNew = false, string? Hint = null);

/// <summary>Ein Menü von RouterOS als Tabelle in Bastion.</summary>
/// <param name="Add">Einträge anlegen.</param>
/// <param name="Change">Einträge ändern.</param>
/// <param name="Toggle">Ein- und ausschalten.</param>
/// <param name="Move">Die Reihenfolge zählt.</param>
/// <param name="Harmless">Damit sperrt man sich nicht aus. Der Router braucht dafür keine Frist, nach der er es zurücknimmt.</param>
/// <param name="Power">Wer das ändert, kann am Router alles. Dafür braucht es das Recht für Befehle.</param>
/// <param name="Keep">Einträge mit diesem Wert „true“ lassen sich nicht ändern, etwa eingebaute.</param>
public sealed record RosArea(string Key, string Group, string Label, string Path, IReadOnlyList<RosField> Fields, bool Add = false, bool Change = false, bool Toggle = false, bool Remove = false, bool Move = false, bool Harmless = false,
    int Max = 1000, string? Hint = null, string? Keep = null, bool Power = false)
{
    /// <summary>Gelesene Werte. „dynamic“ und „invalid“ kommen immer mit.</summary>
    public IReadOnlyList<string> Props { get; } = [.. Fields.Where(f => f.Kind != "secret").Select(f => f.Key).Concat(["dynamic", "invalid", "disabled", "default"]).Distinct()];
    public RosQuery Query => new(Path, Props, Max: Max);
    public bool Fixed(IReadOnlyDictionary<string, string> row) => row.On("dynamic") || Keep is not null && row.On(Keep);
}

/// <summary>Einstellungen des Routers ohne Einträge.</summary>
/// <param name="Key">Wie in <see cref="RosCatalog.Singles"/>.</param>
public sealed record RosForm(string Key, string Label, string Path, IReadOnlyList<RosField> Fields, bool Harmless = false);

/// <summary>Welche Menüs Bastion liest und was sich darin ändern lässt.</summary>
public static class RosCatalog
{
    private static RosField F(string key, string label, string kind = "text", string? options = null, bool required = false, bool once = false, string? hint = null) => new(key, label, kind, options, Required: required, OnlyNew: once, Hint: hint);
    /// <summary>Nur zum Ansehen.</summary>
    private static RosField V(string key, string label, string kind = "text") => new(key, label, kind, Edit: false);
    /// <summary>Nur im Formular.</summary>
    private static RosField E(string key, string label, string kind = "text", string? options = null, bool required = false, string? hint = null) => new(key, label, kind, options, Show: false, Required: required, Hint: hint);
    private static readonly RosField Comment = new("comment", "Kommentar");
    private const string Ports = "@interfaces.name", Yes = "yes|no", Protocols = "tcp|udp|icmp|gre|ipsec-esp|ipsec-ah|ospf|igmp", States = "established,related|established,related,untracked|invalid|new";

    private static RosField[] Rule(string chains, string actions) =>
    [
        F("chain", "Kette", "select", chains, required: true), F("action", "Aktion", "select", actions, required: true), F("protocol", "Protokoll", "select", Protocols),
        F("src-address", "Quelle"), F("dst-address", "Ziel"), F("src-port", "Quellport"), F("dst-port", "Zielport"), F("in-interface", "Eingang", "select", Ports), F("out-interface", "Ausgang", "select", Ports),
        E("in-interface-list", "Eingang (Liste)", "select", "@interface-lists.name"), E("out-interface-list", "Ausgang (Liste)", "select", "@interface-lists.name"),
        E("src-address-list", "Quelle (Adressliste)"), E("dst-address-list", "Ziel (Adressliste)"),
    ];

    public static readonly IReadOnlyList<RosArea> All =
    [
        // ---- Netzwerk ----
        new("interfaces", "Netzwerk", "Schnittstellen", "interface",
            [F("name", "Name", required: true), V("type", "Art"), V("running", "Verbunden", "bool"), V("mac-address", "MAC-Adresse"), F("mtu", "MTU"), V("rx-byte", "Empfangen", "bytes"), V("tx-byte", "Gesendet", "bytes"), V("rx-error", "Fehler ein"), V("tx-error", "Fehler aus"),
                V("rx-drop", "Verworfen ein"), V("tx-drop", "Verworfen aus"), V("link-downs", "Ausfälle"), V("last-link-up-time", "Verbunden seit"), Comment], Change: true, Toggle: true),
        new("ethernet", "Netzwerk", "Ethernet und PoE", "interface ethernet",
            [V("name", "Name"), V("default-name", "Anschluss"), V("running", "Verbunden", "bool"), F("auto-negotiation", "Automatisch aushandeln", "select", Yes), V("speed", "Eingestellt"), F("advertise", "Angebotene Geschwindigkeiten"), F("poe-out", "PoE-Ausgang", "select", "auto-on|forced-on|off"),
                V("poe-out-status", "PoE-Zustand"), F("poe-priority", "PoE-Vorrang"), F("l2mtu", "L2 MTU"), Comment], Change: true, Toggle: true),
        new("bridges", "Netzwerk", "Bridges", "interface bridge",
            [F("name", "Name", required: true), V("running", "Verbunden", "bool"), V("mac-address", "MAC-Adresse"), F("protocol-mode", "STP", "select", "none|stp|rstp|mstp"), F("vlan-filtering", "VLAN-Filterung", "select", Yes), F("pvid", "PVID"), F("igmp-snooping", "IGMP Snooping", "select", Yes), Comment],
            Add: true, Change: true, Toggle: true, Remove: true),
        new("bridge-ports", "Netzwerk", "Bridge-Anschlüsse", "interface bridge port",
            [F("bridge", "Bridge", "select", "@bridges.name", required: true), F("interface", "Schnittstelle", "select", Ports, required: true), F("pvid", "PVID"), F("frame-types", "Zugelassen", "select", "admit-all|admit-only-vlan-tagged|admit-only-untagged-and-priority-tagged"), V("status", "Status"), V("role", "Rolle"), F("hw", "Hardware", "select", Yes), Comment],
            Add: true, Change: true, Toggle: true, Remove: true),
        new("bridge-vlans", "Netzwerk", "VLANs der Bridge", "interface bridge vlan",
            [F("bridge", "Bridge", "select", "@bridges.name", required: true), F("vlan-ids", "VLANs", required: true), F("tagged", "Mit Tag"), F("untagged", "Ohne Tag"), V("current-tagged", "Jetzt mit Tag"), V("current-untagged", "Jetzt ohne Tag"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("vlans", "Netzwerk", "VLAN-Schnittstellen", "interface vlan",
            [F("name", "Name", required: true), F("vlan-id", "VLAN", required: true), F("interface", "Schnittstelle", "select", Ports, required: true), V("running", "Verbunden", "bool"), F("mtu", "MTU"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("bonding", "Netzwerk", "Bündel (Bonding)", "interface bonding",
            [F("name", "Name", required: true), F("slaves", "Anschlüsse", required: true), F("mode", "Verfahren", "select", "802.3ad|active-backup|balance-rr|balance-xor|balance-tlb|balance-alb|broadcast"), F("lacp-rate", "LACP", "select", "30secs|1sec"), F("transmit-hash-policy", "Verteilung", "select", "layer-2|layer-2-and-3|layer-3-and-4"), V("running", "Verbunden", "bool"), Comment],
            Add: true, Change: true, Toggle: true, Remove: true),
        new("interface-lists", "Netzwerk", "Schnittstellen-Listen", "interface list", [F("name", "Name", required: true), F("include", "Enthält auch"), F("exclude", "Ohne"), Comment], Add: true, Change: true, Remove: true, Keep: "builtin"),
        new("interface-list-members", "Netzwerk", "Mitglieder der Listen", "interface list member",
            [F("list", "Liste", "select", "@interface-lists.name", required: true), F("interface", "Schnittstelle", "select", Ports, required: true), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("addresses", "Netzwerk", "IP-Adressen", "ip address",
            [F("address", "Adresse", required: true, hint: "Mit Netz, z. B. 192.0.2.1/24"), V("network", "Netz"), F("interface", "Schnittstelle", "select", Ports, required: true), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("addresses6", "Netzwerk", "IPv6-Adressen", "ipv6 address",
            [F("address", "Adresse", required: true), F("interface", "Schnittstelle", "select", Ports, required: true), F("advertise", "Bekannt geben", "select", Yes), F("from-pool", "Aus Bereich"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("routes", "Netzwerk", "Routen", "ip route",
            [F("dst-address", "Ziel", required: true), F("gateway", "Gateway", required: true), V("immediate-gw", "Über"), V("gateway-status", "Zustand"), F("distance", "Distanz"), F("check-gateway", "Gateway prüfen", "select", "none|ping|arp"), F("routing-table", "Tabelle"), V("active", "Aktiv", "bool"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("arp", "Netzwerk", "ARP-Tabelle", "ip arp",
            [F("address", "Adresse", required: true), F("mac-address", "MAC-Adresse", required: true), F("interface", "Schnittstelle", "select", Ports, required: true), V("status", "Status"), Comment], Add: true, Toggle: true, Remove: true, Harmless: true),
        new("hosts", "Netzwerk", "Geräte an der Bridge", "interface bridge host", [V("mac-address", "MAC-Adresse"), V("on-interface", "Anschluss"), V("vid", "VLAN"), V("bridge", "Bridge"), V("local", "Eigene", "bool"), V("age", "Zuletzt")]),
        new("neighbors", "Netzwerk", "Nachbarn", "ip neighbor", [V("identity", "Name"), V("address", "Adresse"), V("mac-address", "MAC-Adresse"), V("interface", "Anschluss"), V("platform", "Hersteller"), V("board", "Modell"), V("version", "Version"), V("uptime", "Betriebszeit"), V("discovered-by", "Gefunden über")], Max: 300),
        // ---- DHCP und DNS ----
        new("leases", "DHCP und DNS", "DHCP-Geräte", "ip dhcp-server lease",
            [F("address", "Adresse", required: true), F("mac-address", "MAC-Adresse", required: true), V("host-name", "Name"), F("server", "Server", "select", "@dhcp-servers.name"), V("status", "Status"), V("expires-after", "Läuft ab in"), V("last-seen", "Zuletzt gesehen"), F("rate-limit", "Bandbreite"), F("block-access", "Gesperrt", "select", Yes), Comment],
            Add: true, Change: true, Toggle: true, Remove: true, Harmless: true),
        new("dhcp-servers", "DHCP und DNS", "DHCP-Server", "ip dhcp-server",
            [F("name", "Name", required: true), F("interface", "Schnittstelle", "select", Ports, required: true), F("address-pool", "Bereich", "select", "@pools.name"), F("lease-time", "Dauer"), F("authoritative", "Maßgeblich", "select", "yes|no|after-2sec-delay|after-10sec-delay"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("dhcp-networks", "DHCP und DNS", "DHCP-Netze", "ip dhcp-server network",
            [F("address", "Netz", required: true), F("gateway", "Gateway"), F("dns-server", "DNS-Server"), F("domain", "Domäne"), F("ntp-server", "Zeitserver"), F("dhcp-option", "Optionen"), Comment], Add: true, Change: true, Remove: true),
        new("pools", "DHCP und DNS", "Adressbereiche", "ip pool", [F("name", "Name", required: true), F("ranges", "Bereiche", required: true), F("next-pool", "Danach", "select", "@pools.name"), V("used", "Belegt"), V("total", "Gesamt"), Comment], Add: true, Change: true, Remove: true, Harmless: true),
        new("dhcp-clients", "DHCP und DNS", "DHCP-Client", "ip dhcp-client",
            [F("interface", "Schnittstelle", "select", Ports, required: true), V("status", "Status"), V("address", "Adresse"), V("gateway", "Gateway"), V("primary-dns", "DNS"), V("expires-after", "Läuft ab in"), F("add-default-route", "Standardroute", "select", "yes|no|special-classless"), F("use-peer-dns", "DNS übernehmen", "select", "yes|no|exclusively"), F("default-route-distance", "Distanz"), Comment],
            Add: true, Change: true, Toggle: true, Remove: true),
        new("dns-static", "DHCP und DNS", "DNS-Einträge", "ip dns static",
            [F("name", "Name"), F("type", "Art", "select", "A|AAAA|CNAME|FWD|MX|NS|NXDOMAIN|SRV|TXT"), F("address", "Adresse"), F("cname", "Zeigt auf"), F("forward-to", "Weiterleiten an"), F("regexp", "Muster"), F("ttl", "Dauer"), Comment], Add: true, Change: true, Toggle: true, Remove: true, Harmless: true),
        // ---- Firewall ----
        new("filter", "Firewall", "Filterregeln", "ip firewall filter",
            [.. Rule("input|forward|output", "accept|drop|reject|fasttrack-connection|jump|log|passthrough|return|tarpit|add-src-to-address-list|add-dst-to-address-list"), F("connection-state", "Zustand", "select", States), E("address-list", "In diese Adressliste"), E("address-list-timeout", "Dauer in der Liste"), E("jump-target", "Sprungziel"), E("log", "Protokollieren", "select", Yes), E("log-prefix", "Text im Protokoll"), V("bytes", "Daten", "bytes"), V("packets", "Datenpakete"), Comment],
            Add: true, Change: true, Toggle: true, Remove: true, Move: true),
        new("nat", "Firewall", "NAT und Portfreigaben", "ip firewall nat",
            [.. Rule("srcnat|dstnat", "masquerade|src-nat|dst-nat|netmap|redirect|accept|jump|return|log|passthrough"), F("to-addresses", "An Adresse"), F("to-ports", "An Port"), E("jump-target", "Sprungziel"), E("log", "Protokollieren", "select", Yes), V("bytes", "Daten", "bytes"), V("packets", "Datenpakete"), Comment], Add: true, Change: true, Toggle: true, Remove: true, Move: true),
        new("mangle", "Firewall", "Mangle", "ip firewall mangle",
            [.. Rule("prerouting|input|forward|output|postrouting", "mark-connection|mark-packet|mark-routing|change-mss|change-ttl|change-dscp|accept|fasttrack-connection|jump|log|passthrough|return"), E("new-connection-mark", "Neue Verbindungsmarke"), E("new-packet-mark", "Neue Paketmarke"), E("new-routing-mark", "Neue Routingmarke"), E("connection-mark", "Verbindungsmarke"), E("packet-mark", "Paketmarke"), E("passthrough", "Weiter prüfen", "select", Yes),
                V("bytes", "Daten", "bytes"), V("packets", "Datenpakete"), Comment], Add: true, Change: true, Toggle: true, Remove: true, Move: true),
        new("raw", "Firewall", "Raw", "ip firewall raw", [.. Rule("prerouting|output", "accept|drop|notrack|jump|log|passthrough|return|add-src-to-address-list|add-dst-to-address-list"), V("bytes", "Daten", "bytes"), V("packets", "Datenpakete"), Comment], Add: true, Change: true, Toggle: true, Remove: true, Move: true),
        new("address-lists", "Firewall", "Adresslisten", "ip firewall address-list", [F("list", "Liste", required: true), F("address", "Adresse", required: true), F("timeout", "Dauer", hint: "Leer = dauerhaft"), V("creation-time", "Angelegt"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("filter6", "Firewall", "IPv6-Filterregeln", "ipv6 firewall filter", [.. Rule("input|forward|output", "accept|drop|reject|fasttrack-connection|jump|log|passthrough|return|add-src-to-address-list|add-dst-to-address-list"), F("connection-state", "Zustand", "select", States), V("bytes", "Daten", "bytes"), V("packets", "Datenpakete"), Comment],
            Add: true, Change: true, Toggle: true, Remove: true, Move: true),
        // ---- Bandbreite ----
        new("queues", "Bandbreite", "Bandbreite begrenzen", "queue simple",
            [F("name", "Name", required: true), F("target", "Für", required: true, hint: "Adresse, Netz oder Schnittstelle"), F("max-limit", "Höchstens", hint: "Hochladen/Herunterladen, z. B. 10M/50M"), F("limit-at", "Zugesichert"), F("priority", "Vorrang"), F("parent", "Teil von", "select", "@queues.name"), F("time", "Uhrzeit"), V("rate", "Gerade"), V("bytes", "Daten"), V("dropped", "Verworfen"), Comment],
            Add: true, Change: true, Toggle: true, Remove: true, Move: true, Harmless: true),
        // ---- VPN ----
        new("wireguard", "VPN", "WireGuard", "interface wireguard", [F("name", "Name", required: true), F("listen-port", "Port"), F("mtu", "MTU"), V("public-key", "Öffentlicher Schlüssel"), V("running", "Verbunden", "bool"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("wireguard-peers", "VPN", "WireGuard-Gegenstellen", "interface wireguard peers",
            [F("interface", "WireGuard", "select", "@wireguard.name", required: true), F("name", "Name"), F("public-key", "Öffentlicher Schlüssel", required: true), F("allowed-address", "Erlaubte Adressen", required: true), F("endpoint-address", "Gegenstelle"), F("endpoint-port", "Port"), F("persistent-keepalive", "Verbindung halten"), E("preshared-key", "Gemeinsamer Schlüssel", "secret"),
                V("current-endpoint-address", "Jetzt verbunden von"), V("last-handshake", "Letzter Kontakt"), V("rx", "Empfangen", "bytes"), V("tx", "Gesendet", "bytes"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("ppp-secrets", "VPN", "Einwahl-Benutzer", "ppp secret",
            [F("name", "Name", required: true), E("password", "Kennwort", "secret"), F("service", "Dienst", "select", "any|l2tp|ovpn|pppoe|pptp|sstp"), F("profile", "Profil"), F("local-address", "Adresse am Router"), F("remote-address", "Adresse des Benutzers"), V("last-logged-out", "Zuletzt abgemeldet"), Comment], Add: true, Change: true, Toggle: true, Remove: true),
        new("ppp-active", "VPN", "Eingewählt", "ppp active", [V("name", "Name"), V("service", "Dienst"), V("caller-id", "Von"), V("address", "Adresse"), V("uptime", "Seit"), V("encoding", "Verschlüsselung")], Remove: true, Harmless: true),
        new("ipsec", "VPN", "IPsec-Verbindungen", "ip ipsec active-peers", [V("remote-address", "Gegenstelle"), V("local-address", "Eigene Adresse"), V("state", "Zustand"), V("side", "Rolle"), V("uptime", "Seit"), V("rx-bytes", "Empfangen", "bytes"), V("tx-bytes", "Gesendet", "bytes")]),
        // ---- WLAN ----
        new("wifi", "WLAN", "WLAN", "interface wifi",
            [F("name", "Name"), V("master-interface", "Teil von"), F("configuration.ssid", "SSID"), F("configuration.mode", "Betrieb", "select", "ap|station|station-bridge"), F("configuration.country", "Land"), F("channel.band", "Band"), F("channel.frequency", "Frequenz"), F("channel.width", "Breite"), F("configuration.tx-power", "Sendeleistung"), F("security.authentication-types", "Anmeldung"),
                E("security.passphrase", "WLAN-Kennwort", "secret"), F("configuration.hide-ssid", "Verborgen", "select", Yes), V("running", "Verbunden", "bool"), V("mac-address", "MAC-Adresse"), Comment], Change: true, Toggle: true),
        new("wifi-clients", "WLAN", "WLAN-Geräte", "interface wifi registration-table",
            [V("mac-address", "MAC-Adresse"), V("interface", "Schnittstelle"), V("ssid", "SSID"), V("signal", "Signal"), V("tx-rate", "Rate aus"), V("rx-rate", "Rate ein"), V("band", "Band"), V("uptime", "Seit"), V("bytes", "Daten")], Remove: true, Harmless: true),
        new("wireless", "WLAN", "WLAN (älterer Treiber)", "interface wireless",
            [F("name", "Name"), F("ssid", "SSID"), F("mode", "Betrieb", "select", "ap-bridge|bridge|station|station-bridge"), F("band", "Band"), F("frequency", "Frequenz"), F("channel-width", "Breite"), F("country", "Land"), F("tx-power", "Sendeleistung"), F("security-profile", "Sicherheit"), F("hide-ssid", "Verborgen", "select", Yes), V("running", "Verbunden", "bool"), V("mac-address", "MAC-Adresse"), Comment],
            Change: true, Toggle: true),
        new("wireless-clients", "WLAN", "WLAN-Geräte (älterer Treiber)", "interface wireless registration-table",
            [V("mac-address", "MAC-Adresse"), V("interface", "Schnittstelle"), V("signal-strength", "Signal"), V("signal-to-noise", "Abstand zum Rauschen"), V("tx-ccq", "CCQ"), V("tx-rate", "Rate aus"), V("rx-rate", "Rate ein"), V("last-ip", "Adresse"), V("uptime", "Seit"), V("bytes", "Daten")], Remove: true, Harmless: true),
        // ---- Gäste ----
        new("hotspots", "Gäste", "Gäste-Portale", "ip hotspot", [F("name", "Name", required: true), F("interface", "Schnittstelle", "select", Ports, required: true), F("address-pool", "Bereich", "select", "@pools.name"), F("profile", "Profil"), F("idle-timeout", "Trennen bei Ruhe"), F("addresses-per-mac", "Adressen je Gerät"), V("proxy-status", "Zustand")], Change: true, Toggle: true, Remove: true),
        new("hotspot-users", "Gäste", "Gutscheine und Gäste", "ip hotspot user",
            [F("name", "Name", required: true), E("password", "Kennwort", "secret"), F("server", "Portal"), F("profile", "Profil"), F("limit-uptime", "Zeit insgesamt"), F("limit-bytes-total", "Daten insgesamt"), V("uptime", "Genutzt"), V("bytes-in", "Gesendet", "bytes"), V("bytes-out", "Empfangen", "bytes"), Comment], Add: true, Change: true, Toggle: true, Remove: true, Harmless: true, Keep: "default"),
        new("hotspot-active", "Gäste", "Angemeldete Gäste", "ip hotspot active", [V("user", "Name"), V("address", "Adresse"), V("mac-address", "MAC-Adresse"), V("server", "Portal"), V("uptime", "Seit"), V("session-time-left", "Noch"), V("bytes-in", "Gesendet", "bytes"), V("bytes-out", "Empfangen", "bytes")], Remove: true, Harmless: true),
        new("hotspot-profiles", "Gäste", "Gäste-Profile", "ip hotspot user profile",
            [F("name", "Name", required: true), F("rate-limit", "Bandbreite", hint: "Hochladen/Herunterladen, z. B. 5M/20M"), F("shared-users", "Geräte zugleich"), F("session-timeout", "Dauer je Anmeldung"), F("idle-timeout", "Trennen bei Ruhe"), F("mac-cookie-timeout", "Anmeldung merken")], Add: true, Change: true, Remove: true, Harmless: true, Keep: "default"),
        // ---- System ----
        new("services", "System", "Dienste am Router", "ip service", [V("name", "Dienst"), F("port", "Port"), F("address", "Nur von", hint: "Netze mit Komma, leer = von überall"), F("certificate", "Zertifikat", "select", "@certificates.name"), F("tls-version", "TLS", "select", "any|only-1.2")], Change: true, Toggle: true),
        new("users", "System", "Benutzer am Router", "user", [F("name", "Name", required: true), E("password", "Kennwort", "secret"), F("group", "Gruppe", "select", "@user-groups.name", required: true), F("address", "Nur von"), V("last-logged-in", "Zuletzt angemeldet"), V("expired", "Ohne Kennwort", "bool"), Comment], Add: true, Change: true, Toggle: true, Remove: true, Power: true),
        new("user-groups", "System", "Gruppen", "user group", [F("name", "Name", required: true), F("policy", "Rechte", required: true), Comment], Add: true, Change: true, Remove: true, Power: true),
        new("sessions", "System", "Gerade angemeldet", "user active", [V("name", "Name"), V("address", "Von"), V("via", "Über"), V("when", "Seit"), V("group", "Gruppe")]),
        new("schedulers", "System", "Zeitpläne", "system scheduler", [F("name", "Name", required: true), F("start-date", "Am"), F("start-time", "Um"), F("interval", "Alle"), V("next-run", "Nächster Lauf"), V("run-count", "Läufe"), E("on-event", "Befehle", "long", required: true), Comment], Add: true, Change: true, Toggle: true, Remove: true, Harmless: true, Power: true),
        new("scripts", "System", "Skripte", "system script", [F("name", "Name", required: true), V("owner", "Angelegt von"), V("last-started", "Zuletzt gestartet"), V("run-count", "Läufe"), E("source", "Befehle", "long", required: true), Comment], Add: true, Change: true, Remove: true, Harmless: true, Power: true),
        new("packages", "System", "Pakete", "system package", [V("name", "Name"), V("version", "Version"), V("build-time", "Stand"), V("scheduled", "Beim Neustart")], Toggle: true),
        new("certificates", "System", "Zertifikate", "certificate", [V("name", "Name"), V("common-name", "Für"), V("subject-alt-name", "Weitere Namen"), V("invalid-after", "Gültig bis"), V("expires-after", "Noch"), V("trusted", "Vertraut", "bool"), V("private-key", "Mit Schlüssel", "bool"), V("fingerprint", "Fingerabdruck")]),
        new("logging", "System", "Protokollierung", "system logging", [F("topics", "Themen", required: true), F("action", "Ziel", "select", "memory|disk|echo|remote"), F("prefix", "Text davor")], Add: true, Change: true, Toggle: true, Remove: true, Harmless: true),
        new("files", "System", "Dateien", "file", [V("name", "Name"), V("type", "Art"), V("size", "Größe", "bytes"), V("last-modified", "Geändert"), V("creation-time", "Angelegt")], Remove: true, Harmless: true, Max: 500),
        new("log", "System", "Protokoll", "log", [V("time", "Zeit"), V("topics", "Themen"), V("message", "Meldung")], Max: 1000),
    ];

    /// <summary>Einzelne Angaben des Routers, die nicht als Tabelle erscheinen.</summary>
    public static readonly IReadOnlyDictionary<string, RosQuery> Singles = new Dictionary<string, RosQuery>
    {
        ["identity"] = new("system identity", ["name"], true),
        ["resource"] = new("system resource", ["uptime", "version", "build-time", "free-memory", "total-memory", "cpu", "cpu-count", "cpu-frequency", "cpu-load", "free-hdd-space", "total-hdd-space", "bad-blocks", "architecture-name", "board-name", "platform", "write-sect-total"], true),
        ["routerboard"] = new("system routerboard", ["routerboard", "model", "serial-number", "firmware-type", "current-firmware", "upgrade-firmware", "factory-firmware"], true),
        ["update"] = new("system package update", ["channel", "installed-version", "latest-version", "status"], true),
        ["license"] = new("system license", ["level", "nlevel", "software-id", "system-id", "expires-at", "deadline-at"], true),
        ["dns"] = new("ip dns", ["servers", "dynamic-servers", "allow-remote-requests", "use-doh-server", "cache-size", "cache-used"], true),
        ["cloud"] = new("ip cloud", ["ddns-enabled", "public-address", "public-address-ipv6", "dns-name", "status"], true),
        ["ntp"] = new("system ntp client", ["enabled", "servers", "status", "synced-server", "primary-ntp", "secondary-ntp"], true),
        ["clock"] = new("system clock", ["date", "time", "time-zone-name", "time-zone-autodetect", "gmt-offset"], true),
        ["snmp"] = new("snmp", ["enabled", "contact", "location", "trap-target"], true),
        ["flow"] = new("ip traffic-flow", ["enabled", "interfaces", "active-flow-timeout"], true),
        // RouterOS 6 nennt Temperatur und Spannung als einen Eintrag, RouterOS 7 als Liste.
        ["health6"] = new("system health", ["voltage", "temperature", "cpu-temperature", "board-temperature1", "fan1-speed", "fan2-speed", "psu1-state", "psu2-state", "power-consumption"], true),
    };

    public static readonly IReadOnlyList<RosForm> Forms =
    [
        new("identity", "Name des Routers", "system identity", [F("name", "Name", required: true)], true),
        new("dns", "DNS", "ip dns", [F("servers", "DNS-Server", hint: "Mehrere mit Komma"), V("dynamic-servers", "Vom Anbieter"), F("allow-remote-requests", "Für Geräte im Netz antworten", "select", Yes), F("use-doh-server", "DNS über HTTPS"), F("cache-size", "Zwischenspeicher"), V("cache-used", "Davon belegt")]),
        new("ntp", "Zeitserver", "system ntp client", [F("enabled", "Eingeschaltet", "select", Yes), F("servers", "Server"), V("status", "Zustand"), V("synced-server", "Abgeglichen mit")], true),
        new("clock", "Uhr", "system clock", [F("time-zone-name", "Zeitzone", hint: "Zum Beispiel Europe/Berlin"), F("time-zone-autodetect", "Zeitzone selbst erkennen", "select", Yes), V("date", "Datum"), V("time", "Uhrzeit")], true),
        new("cloud", "MikroTik Cloud", "ip cloud", [F("ddns-enabled", "DynDNS", "select", "yes|no|auto"), V("dns-name", "Name im Internet"), V("public-address", "Öffentliche Adresse"), V("status", "Zustand")], true),
        new("snmp", "SNMP", "snmp", [F("enabled", "Eingeschaltet", "select", Yes), F("contact", "Kontakt"), F("location", "Ort")], true),
        new("update", "Updates", "system package update", [F("channel", "Kanal", "select", "stable|long-term|testing|development|upgrade"), V("installed-version", "Installiert"), V("latest-version", "Neueste Version"), V("status", "Zustand")], true),
    ];

    public static readonly RosQuery Health = new("system health", ["name", "value", "type"], Max: 50);

    /// <summary>Alles einer regelmäßigen Abfrage. Das Protokoll und die Dateien liest Bastion erst, wenn jemand hinsieht.</summary>
    public static readonly IReadOnlyList<(string Key, RosQuery Query)> Regular = [.. Singles.Select(s => (s.Key, s.Value)), ("health", Health), .. All.Where(a => a.Key is not ("log" or "files")).Select(a => (a.Key, a.Query))];

    public static RosArea? Find(string? key) => All.FirstOrDefault(a => a.Key == key);
}
