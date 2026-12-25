package main

import (
	"encoding/base64"
	"encoding/json"
	"encoding/pem"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"net"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"sync"
	"time"

	"crypto/sha1"
	"crypto/sha256"
	"crypto/x509"
	"encoding/hex"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

// OPNsense und pfSense. Alles hier liest nur: Regeln und Einstellungen der Firewall ändert der Agent nicht.
// Beide stammen vom selben Vorfahren ab, deshalb gleicht sich der Aufbau ihrer config.xml.

const firewallConfig = "/conf/config.xml"

type row map[string]any

func isFirewall() bool { return system() == "opnsense" || system() == "pfsense" }

func firewallAreas() []area {
	if !isFirewall() {
		return nil
	}
	return []area{
		{"opn.system", func() (any, error) { return firewallSystem() }},
		{"opn.plugins", func() (any, error) { return firewallPlugins() }},
		{"opn.interfaces", func() (any, error) { return firewallInterfaceRows() }},
		{"opn.gateways", func() (any, error) { return firewallGateways() }},
		{"opn.vpn", func() (any, error) { return firewallVpn() }},
		{"opn.backup", func() (any, error) { return firewallHistory("/conf/backup") }},
		{"sys.certs", func() (any, error) { return firewallCertificates() }},
	}
}

// ---- config.xml ----

type node struct {
	name     string
	uuid     string
	text     string
	children []*node
}

func parseXML(r io.Reader) (*node, error) {
	d := xml.NewDecoder(r)
	root := &node{}
	stack := []*node{root}
	for {
		token, err := d.Token()
		if err == io.EOF {
			break
		}
		if err != nil {
			return nil, err
		}
		top := stack[len(stack)-1]
		switch t := token.(type) {
		case xml.StartElement:
			n := &node{name: t.Name.Local}
			for _, a := range t.Attr {
				if a.Name.Local == "uuid" {
					n.uuid = a.Value
				}
			}
			top.children = append(top.children, n)
			stack = append(stack, n)
		case xml.EndElement:
			top.text = strings.TrimSpace(top.text)
			stack = stack[:len(stack)-1]
		case xml.CharData:
			top.text += string(t)
		}
	}
	if len(root.children) == 0 {
		return nil, errors.New("die Datei ist leer")
	}
	return root.children[0], nil
}

// all folgt einem Pfad wie „interfaces/wan“ und liefert jeden Treffer. „*“ steht für jeden Namen.
func (n *node) all(path string) []*node {
	if n == nil {
		return nil
	}
	list := []*node{n}
	for _, part := range strings.Split(path, "/") {
		var next []*node
		for _, at := range list {
			for _, c := range at.children {
				if c.name == part || part == "*" {
					next = append(next, c)
				}
			}
		}
		list = next
	}
	return list
}

func (n *node) get(path string) string {
	if found := n.all(path); len(found) > 0 {
		return tool.Clean(found[0].text)
	}
	return ""
}

var configCache struct {
	sync.Mutex
	stamp time.Time
	root  *node
}

func readFirewallConfig() (*node, error) {
	configCache.Lock()
	defer configCache.Unlock()
	info, err := os.Stat(firewallConfig)
	if err != nil {
		return nil, err
	}
	if configCache.root != nil && info.ModTime().Equal(configCache.stamp) {
		return configCache.root, nil
	}
	f, err := os.Open(firewallConfig)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	root, err := parseXML(f)
	if err != nil {
		return nil, fmt.Errorf("config.xml ist nicht lesbar: %w", err)
	}
	configCache.root, configCache.stamp = root, info.ModTime()
	return root, nil
}

// ---- Version ----

type product struct {
	Name     string `json:"product_name"`
	Version  string `json:"product_version"`
	Nickname string `json:"product_nickname"`
	Series   string `json:"product_series"`
	ID       string `json:"product_id"`
	Arch     string `json:"product_arch"`
}

var opnsenseProduct = func() func() product {
	var last product
	var stamp time.Time
	var mu sync.Mutex
	return func() product {
		mu.Lock()
		defer mu.Unlock()
		const file = "/usr/local/opnsense/version/core"
		if info, err := os.Stat(file); err == nil && !info.ModTime().Equal(stamp) {
			var p product
			if data, err := os.ReadFile(file); err == nil && json.Unmarshal(data, &p) == nil {
				last, stamp = p, info.ModTime()
			}
		}
		if last.Version == "" {
			if text, err := tool.Output(10*time.Second, "opnsense-version"); err == nil {
				if f := strings.Fields(text); len(f) >= 2 {
					last.Name, last.Version = f[0], f[1]
				}
			}
		}
		return last
	}
}()

func firewallSystem() (any, error) {
	rows := []row{}
	add := func(title, value string, more ...string) {
		if value = strings.TrimSpace(value); value == "" {
			return
		}
		r := row{"title": title, "value": value}
		if len(more) == 2 {
			r["state"], r["tone"] = more[0], more[1]
		}
		rows = append(rows, r)
	}
	if system() == "pfsense" {
		add("Version", osDescription())
		add("Gebaut am", tool.ReadText("/etc/version.buildtime"))
	} else {
		p := opnsenseProduct()
		add("Version", strings.TrimSpace(p.Name+" "+p.Version))
		add("Name der Reihe", p.Nickname)
		add("Reihe", p.Series)
		switch p.ID {
		case "opnsense":
			add("Edition", "Community")
		case "opnsense-business":
			add("Edition", "Business")
		case "opnsense-devel":
			add("Edition", "Entwicklung")
		}
		if found, _, _ := pkgUpdates.state(); found != nil {
			if found.major != "" {
				add("Nächste Hauptversion", found.major, "Verfügbar", "warn")
			}
			for _, u := range found.packages {
				if u.name == p.ID {
					add("Neue Version", u.to, "Verfügbar", "warn")
				}
			}
			if n := len(found.packages); n > 0 {
				add("Updates", fmt.Sprintf("%d verfügbar", n), "Verfügbar", "warn")
			} else if found.major == "" {
				add("Updates", "Keine", "Aktuell", "ok")
			}
			add("Zuletzt gesucht", found.at.Local().Format("02.01.2006 15:04"))
			if found.reboot() {
				add("Update braucht Neustart", "Ja")
			}
		}
	}
	add("FreeBSD", kernelVersion())
	if pending, reasons := rebootPending(); pending != nil && *pending {
		add("Neustart", strings.Join(reasons, ", "), "Ausstehend", "warn")
	}
	if c, err := readFirewallConfig(); err == nil {
		add("Name", strings.Trim(c.get("system/hostname")+"."+c.get("system/domain"), "."))
		if n := len(c.all("filter/rule")) + len(c.all("OPNsense/Firewall/Filter/rules/rule")); n > 0 {
			add("Firewall-Regeln", strconv.Itoa(n))
		}
	}
	return rows, nil
}

// ---- Plugins ----

func firewallPlugins() (any, error) {
	prefix := map[string]string{"opnsense": "os-", "pfsense": "pfSense-pkg-"}[system()]
	text, err := tool.Output(30*time.Second, "pkg", "query", "-g", "%n\t%v\t%c\t%R\t%k", prefix+"*")
	if err != nil && text == "" && !strings.Contains(err.Error(), "No package") {
		logs.Debug("OPNsense", "Plugins: %v", err)
	}
	newer := map[string]string{}
	if found, _, _ := pkgUpdates.state(); found != nil {
		for _, u := range found.packages {
			newer[u.name] = u.to
		}
	}
	wanted := ""
	if c, err := readFirewallConfig(); err == nil && system() == "opnsense" {
		wanted = c.get("system/firmware/plugins")
	}
	return pluginRows(text, prefix, newer, wanted), nil
}

func pluginRows(text, prefix string, newer map[string]string, wanted string) []row {
	rows := []row{}
	installed := map[string]bool{}
	for _, line := range tool.SplitLines(text) {
		f := strings.Split(line, "\t")
		if len(f) < 5 {
			continue
		}
		installed[f[0]] = true
		r := row{"title": strings.TrimPrefix(f[0], prefix), "version": f[1], "about": f[2], "source": f[3], "state": "Aktuell", "tone": "ok", "ident": f[0]}
		if v := newer[f[0]]; v != "" {
			r["state"], r["tone"], r["newer"] = "Update auf "+v, "warn", v
		} else if f[4] == "1" {
			r["state"], r["tone"] = "Gesperrt", "warn"
		}
		rows = append(rows, r)
	}
	// Eingetragen, aber nicht installiert, etwa nach dem Einspielen einer Sicherung.
	for _, name := range strings.Split(wanted, ",") {
		if name = strings.TrimSpace(name); name != "" && !installed[name] {
			rows = append(rows, row{"title": strings.TrimPrefix(name, prefix), "state": "Fehlt", "tone": "bad", "ident": name})
		}
	}
	return rows
}

// ---- Schnittstellen ----

type firewallInterface struct {
	key, label, device, v4, v6 string
	enabled                    bool
	outside                    bool // Seite zum Internet: eigenes Gateway oder eine Adresse vom Anbieter
}

func firewallInterfaces() []firewallInterface {
	if !isFirewall() {
		return nil
	}
	c, err := readFirewallConfig()
	if err != nil {
		return nil
	}
	return interfacesOf(c)
}

func interfacesOf(c *node) []firewallInterface {
	var list []firewallInterface
	for _, n := range c.all("interfaces/*") {
		device := n.get("if")
		if device == "" || n.get("virtual") == "1" && n.get("descr") == "" {
			continue
		}
		on := n.all("enable")
		list = append(list, firewallInterface{key: n.name, label: tool.FirstOf(n.get("descr"), strings.ToUpper(n.name)), device: device, v4: n.get("ipaddr"), v6: n.get("ipaddrv6"), enabled: len(on) > 0 && on[0].text != "0", outside: outsideInterface(n)})
	}
	return list
}

func outsideInterface(n *node) bool {
	if n.name == "wan" || n.get("gateway") != "" {
		return true
	}
	switch n.get("ipaddr") {
	case "dhcp", "pppoe", "pptp", "l2tp", "ppp":
		return true
	}
	return false
}

func firewallInterfaceRows() (any, error) {
	c, err := readFirewallConfig()
	if err != nil {
		return nil, err
	}
	found := map[string]adapter{}
	for _, a := range adapters() {
		found[a.Name] = a
	}
	rows := []row{}
	for _, i := range interfacesOf(c) {
		if strings.HasPrefix(i.device, "lo") && i.device == i.key {
			continue // „Loopback“ legt OPNsense selbst an
		}
		r := row{"title": i.label, "device": i.device, "key": i.key, "kind": addressKind(i.v4, i.v6)}
		a, known := found[i.device]
		switch {
		case !i.enabled:
			r["state"], r["tone"] = "Ausgeschaltet", ""
		case !known:
			r["state"], r["tone"] = "Nicht vorhanden", "bad"
		case a.isUp():
			r["state"], r["tone"] = "Verbunden", "ok"
		default:
			r["state"], r["tone"] = "Getrennt", "warn"
		}
		if known {
			r["mac"] = macText(a.HardwareAddr)
			r["mtu"] = a.MTU
			var v4, v6 []string
			for _, ip := range a.v4 {
				v4 = append(v4, ip.String())
			}
			for _, ip := range a.v6 {
				v6 = append(v6, ip.String())
			}
			r["ipv4"], r["ipv6"] = strings.Join(v4, "\n"), strings.Join(v6, "\n")
			if s := linkSpeed(i.device); s > 0 {
				r["speed"] = speedText(s)
			}
		}
		rows = append(rows, r)
	}
	return rows, nil
}

func speedText(bps int64) string {
	if bps >= 1_000_000_000 {
		return strings.Replace(strconv.FormatFloat(float64(bps)/1e9, 'f', -1, 64), ".", ",", 1) + " Gbit/s"
	}
	return fmt.Sprintf("%d Mbit/s", bps/1_000_000)
}

func addressKind(v4, v6 string) string {
	var kinds []string
	for _, v := range []string{v4, v6} {
		kind := map[string]string{"dhcp": "DHCP", "pppoe": "PPPoE", "dhcp6": "DHCPv6", "track6": "IPv6 folgt einer Schnittstelle", "idassoc6": "IPv6 folgt einer Schnittstelle", "slaac": "SLAAC", "": ""}[v]
		if kind == "" && v != "" {
			kind = v
			if net.ParseIP(v) != nil {
				kind = "Fest"
			}
		}
		if kind != "" && (len(kinds) == 0 || kinds[0] != kind) {
			kinds = append(kinds, kind)
		}
	}
	return strings.Join(kinds, ", ")
}

// ---- Gateways ----

type gatewayState struct {
	name, address, status string
	loss, delay, jitter   float64
	known                 bool
}

func firewallGateways() (any, error) {
	states := map[string]gatewayState{}
	if system() == "opnsense" {
		text, err := tool.Output(20*time.Second, "configctl", "interface", "gateways", "status")
		if err == nil {
			states = parseGateways([]byte(text))
		}
		if len(states) == 0 {
			if text, err = tool.Output(20*time.Second, "pluginctl", "-r", "return_gateways_status"); err == nil {
				states = parseGateways([]byte(text))
			}
		}
	}
	if len(states) == 0 {
		// dpinger misst auf beiden Systemen und antwortet über einen Socket.
		sockets, _ := filepath.Glob("/var/run/dpinger_*.sock")
		for _, path := range sockets {
			if s, ok := askPinger(path); ok {
				states[s.name] = s
			}
		}
	}
	c, err := readFirewallConfig()
	if err != nil {
		return nil, err
	}
	labels := map[string]string{}
	for _, i := range interfacesOf(c) {
		labels[i.key] = i.label
	}
	return gatewayRows(c, states, labels), nil
}

func askPinger(path string) (gatewayState, bool) {
	conn, err := net.DialTimeout("unix", path, 2*time.Second)
	if err != nil {
		return gatewayState{}, false
	}
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(2 * time.Second))
	data, _ := io.ReadAll(io.LimitReader(conn, 4096))
	return parsePinger(string(data))
}

// parsePinger liest „Name Antwortzeit Schwankung Verlust“, die Zeiten in Mikrosekunden.
func parsePinger(text string) (gatewayState, bool) {
	f := strings.Fields(text)
	if len(f) != 4 {
		return gatewayState{}, false
	}
	s := gatewayState{name: f[0], delay: float64(tool.Number(f[1])) / 1000, jitter: float64(tool.Number(f[2])) / 1000, loss: float64(tool.Number(f[3])), known: true, status: "none"}
	if s.loss >= 100 {
		s.status = "down"
	} else if s.loss >= 20 {
		s.status = "loss"
	}
	return s, true
}

// parseGateways sucht die Angaben in der Antwort, egal wie tief sie stecken: Der Aufbau hat sich zwischen den Versionen geändert.
func parseGateways(data []byte) map[string]gatewayState {
	states := map[string]gatewayState{}
	var doc any
	if json.Unmarshal(data, &doc) != nil {
		return states
	}
	var walk func(v any, key string)
	walk = func(v any, key string) {
		switch x := v.(type) {
		case []any:
			for _, e := range x {
				walk(e, "")
			}
		case map[string]any:
			_, hasLoss := x["loss"]
			_, hasDelay := x["delay"]
			if !hasLoss || !hasDelay {
				for k, e := range x {
					walk(e, k)
				}
				return
			}
			text := func(name string) string {
				if s, ok := x[name].(string); ok {
					return s
				}
				return ""
			}
			s := gatewayState{name: tool.FirstOf(text("name"), key), address: tool.FirstOf(text("address"), text("monitorip"), text("srcip")), status: strings.ToLower(text("status"))}
			s.delay, s.known = leadingFloat(text("delay"))
			s.jitter, _ = leadingFloat(text("stddev"))
			s.loss, _ = leadingFloat(text("loss"))
			if s.name != "" {
				states[s.name] = s
			}
		}
	}
	walk(doc, "")
	return states
}

var floating = regexp.MustCompile(`^\s*(\d+(?:\.\d+)?)`)

func leadingFloat(s string) (float64, bool) {
	m := floating.FindStringSubmatch(s)
	if m == nil {
		return 0, false
	}
	v, _ := strconv.ParseFloat(m[1], 64)
	return v, true
}

func gatewayRows(c *node, states map[string]gatewayState, labels map[string]string) []row {
	rows := []row{}
	seen := map[string]bool{}
	add := func(name, address, device, about string, off, standard bool) {
		if name == "" || seen[name] {
			return
		}
		seen[name] = true
		s, measured := states[name]
		r := row{"title": name, "address": tool.FirstOf(s.address, address), "interface": tool.FirstOf(labels[device], device), "about": about}
		if standard {
			r["default"] = "Ja"
		}
		switch {
		case off:
			r["state"], r["tone"] = "Ausgeschaltet", ""
		case !measured:
			r["state"], r["tone"] = "Nicht überwacht", ""
		case strings.Contains(s.status, "down"):
			r["state"], r["tone"] = "Ausgefallen", "bad"
		case strings.Contains(s.status, "loss"):
			r["state"], r["tone"] = "Paketverlust", "warn"
		case strings.Contains(s.status, "delay"):
			r["state"], r["tone"] = "Langsam", "warn"
		default:
			r["state"], r["tone"] = "Erreichbar", "ok"
		}
		if s.known {
			r["delay"], r["jitter"], r["loss"] = milliseconds(s.delay), milliseconds(s.jitter), fmt.Sprintf("%.0f %%", s.loss)
		}
		rows = append(rows, r)
	}
	standard := map[string]bool{c.get("gateways/defaultgw4"): true, c.get("gateways/defaultgw6"): true}
	for _, g := range append(c.all("OPNsense/Gateways/gateway_item"), c.all("gateways/gateway_item")...) {
		name := g.get("name")
		off := g.get("disabled") == "1" || len(g.all("disabled")) > 0 && g.get("disabled") == "" && system() == "pfsense"
		address := g.get("gateway")
		if address == "dynamic" {
			address = ""
		}
		add(name, address, g.get("interface"), g.get("descr"), off, g.get("defaultgw") == "1" || standard[name])
	}
	// Was der Anbieter per DHCP oder PPPoE zuteilt, steht nicht in der Einstellung.
	var rest []string
	for name := range states {
		rest = append(rest, name)
	}
	sort.Strings(rest)
	for _, name := range rest {
		device := strings.ToLower(strings.SplitN(name, "_", 2)[0])
		add(name, "", device, "", false, standard[name])
	}
	return rows
}

func milliseconds(v float64) string {
	return strings.Replace(strconv.FormatFloat(v, 'f', 1, 64), ".", ",", 1) + " ms"
}

// ---- VPN ----

func firewallVpn() (any, error) {
	c, err := readFirewallConfig()
	if err != nil {
		return nil, err
	}
	rows := []row{}
	rows = append(rows, wireguardRows(c, wireguardState(), time.Now())...)
	if system() == "opnsense" {
		text, _ := tool.Output(20*time.Second, "configctl", "openvpn", "connections", "client,server")
		rows = append(rows, openvpnRows(c, []byte(text))...)
	} else {
		rows = append(rows, openvpnRows(c, nil)...)
	}
	if len(c.all("ipsec/phase1"))+len(c.all("OPNsense/Swanctl/Connections/Connection")) > 0 {
		sas, _ := tool.Output(20*time.Second, "swanctl", "--list-sas")
		rows = append(rows, ipsecRows(c, sas)...)
	}
	return rows, nil
}

type wireguardPeer struct {
	device, key, endpoint string
	shake, received, sent int64
}

// wireguardState fragt einzelne Angaben ab. „wg show all dump“ gäbe auch die privaten Schlüssel aus.
func wireguardState() []wireguardPeer {
	if !tool.Has("wg") {
		return nil
	}
	read := func(what string) string {
		text, _ := tool.Output(10*time.Second, "wg", "show", "all", what)
		return text
	}
	return parseWireguard(read("endpoints"), read("latest-handshakes"), read("transfer"))
}

func parseWireguard(endpoints, shakes, transfer string) []wireguardPeer {
	var list []wireguardPeer
	at := map[string]int{}
	each := func(text string, set func(p *wireguardPeer, rest []string)) {
		for _, line := range tool.SplitLines(text) {
			f := strings.Fields(line)
			if len(f) < 3 {
				continue
			}
			key := f[0] + " " + f[1]
			i, ok := at[key]
			if !ok {
				i = len(list)
				at[key] = i
				list = append(list, wireguardPeer{device: f[0], key: f[1]})
			}
			set(&list[i], f[2:])
		}
	}
	each(endpoints, func(p *wireguardPeer, f []string) {
		if f[0] != "(none)" {
			p.endpoint = f[0]
		}
	})
	each(shakes, func(p *wireguardPeer, f []string) { p.shake = tool.Number(f[0]) })
	each(transfer, func(p *wireguardPeer, f []string) {
		p.received = tool.Number(f[0])
		if len(f) > 1 {
			p.sent = tool.Number(f[1])
		}
	})
	return list
}

func wireguardRows(c *node, peers []wireguardPeer, now time.Time) []row {
	names, tunnels := map[string]string{}, map[string]string{}
	for _, n := range c.all("OPNsense/wireguard/client/clients/client") {
		names[n.get("pubkey")] = n.get("name")
	}
	for _, n := range c.all("OPNsense/wireguard/server/servers/server") {
		tunnels["wg"+n.get("instance")] = n.get("name")
	}
	// pfSense
	for _, n := range c.all("installedpackages/wireguard/tunnels/item") {
		tunnels[n.get("name")] = tool.FirstOf(n.get("descr"), n.get("name"))
	}
	for _, n := range c.all("installedpackages/wireguard/peers/item") {
		names[n.get("publickey")] = n.get("descr")
	}
	rows := []row{}
	for _, p := range peers {
		r := row{"title": tool.FirstOf(names[p.key], p.key[:min(8, len(p.key))]+"…"), "kind": "WireGuard", "tunnel": tool.FirstOf(tunnels[p.device], p.device), "remote": p.endpoint, "received": p.received, "sent": p.sent}
		age := now.Sub(time.Unix(p.shake, 0))
		switch {
		case p.shake == 0:
			r["state"], r["tone"] = "Noch nie verbunden", ""
		case age < 3*time.Minute:
			// Bei einer lebenden Verbindung folgt spätestens nach drei Minuten ein neuer Handschlag.
			r["state"], r["tone"] = "Verbunden", "ok"
		default:
			r["state"], r["tone"] = "Getrennt", ""
		}
		if p.shake > 0 {
			r["last"] = time.Unix(p.shake, 0).UTC()
		}
		rows = append(rows, r)
	}
	return rows
}

// plainPeer nimmt „udp4:“ und Ähnliches vor der Adresse weg, das neuere OpenVPN-Fassungen davorsetzen.
func plainPeer(address string) string { return peerProtocol.ReplaceAllString(address, "") }

var peerProtocol = regexp.MustCompile(`^(?:udp|tcp)[46]?(?:-server|-client)?:`)

func openvpnRows(c *node, status []byte) []row {
	type tunnel struct {
		id, name, role string
		off            bool
	}
	var tunnels []tunnel
	for _, role := range []string{"server", "client"} {
		for _, n := range c.all("openvpn/openvpn-" + role) {
			tunnels = append(tunnels, tunnel{n.get("vpnid"), tool.FirstOf(n.get("description"), "OpenVPN "+n.get("vpnid")), role, len(n.all("disable")) > 0 && n.get("disable") != "0"})
		}
	}
	for _, n := range c.all("OPNsense/OpenVPN/Instances/Instance") {
		tunnels = append(tunnels, tunnel{n.uuid, tool.FirstOf(n.get("description"), "OpenVPN "+n.get("vpnid")), tool.FirstOf(n.get("role"), "server"), n.get("enabled") == "0"})
	}
	var state map[string]map[string]map[string]any
	_ = json.Unmarshal(status, &state)
	rows := []row{}
	for _, t := range tunnels {
		s := state[t.role][t.id]
		r := row{"title": t.name, "kind": "OpenVPN, " + map[string]string{"server": "Server", "client": "Client"}[t.role], "tunnel": t.name}
		text := func(m map[string]any, names ...string) string {
			for _, name := range names {
				if v, ok := m[name]; ok && v != nil && fmt.Sprint(v) != "" {
					if f, ok := v.(float64); ok {
						return strconv.FormatInt(int64(f), 10)
					}
					return tool.Clean(fmt.Sprint(v))
				}
			}
			return ""
		}
		how := strings.ToLower(text(s, "status", "state"))
		clients, _ := s["client_list"].([]any)
		switch {
		case t.off:
			r["state"], r["tone"] = "Ausgeschaltet", ""
		case status == nil:
			r["state"], r["tone"] = "Unbekannt", ""
		case s == nil || how == "failed" || how == "stopped":
			r["state"], r["tone"] = "Läuft nicht", "bad"
		case t.role == "server":
			r["state"], r["tone"] = fmt.Sprintf("%d verbunden", len(clients)), "ok"
		case how == "connected" || how == "ok":
			r["state"], r["tone"] = "Verbunden", "ok"
		default:
			r["state"], r["tone"] = "Getrennt", "warn"
		}
		if t.role == "client" && s != nil {
			r["remote"], r["received"], r["sent"] = plainPeer(text(s, "real_address", "remote_host")), tool.Number(text(s, "bytes_received")), tool.Number(text(s, "bytes_sent"))
		}
		rows = append(rows, r)
		for _, raw := range clients {
			m, ok := raw.(map[string]any)
			if !ok {
				continue
			}
			// Ohne Client-Zertifikat steht als Name „UNDEF“ da, dann zählt der Benutzername.
			name, user := strings.TrimPrefix(text(m, "common_name"), "UNDEF"), strings.TrimPrefix(text(m, "username"), "UNDEF")
			who := row{"title": tool.FirstOf(name, user, "Unbekannt"), "kind": "OpenVPN, Einwahl", "tunnel": t.name, "state": "Verbunden", "tone": "ok",
				"remote": plainPeer(text(m, "real_address")), "received": tool.Number(text(m, "bytes_received")), "sent": tool.Number(text(m, "bytes_sent"))}
			if at := tool.Number(text(m, "connected_since__time_t_")); at > 0 {
				who["last"] = time.Unix(at, 0).UTC()
			}
			rows = append(rows, who)
		}
	}
	return rows
}

var (
	ikeLine   = regexp.MustCompile(`^(\S+): #\d+, (\w+), (IKEv\d)`)
	ikeRemote = regexp.MustCompile(`^\s+remote '([^']*)' @ (\S+?)(?:\[|\s|$)`)
	espBytes  = regexp.MustCompile(`^\s+(in|out)\s+\w+,\s+(\d+) bytes`)
)

func ipsecRows(c *node, sas string) []row {
	type sa struct {
		up             bool
		remote         string
		received, sent int64
	}
	found := map[string]*sa{}
	var at *sa
	for _, line := range tool.SplitLines(sas) {
		if m := ikeLine.FindStringSubmatch(line); m != nil {
			if at = found[m[1]]; at == nil {
				at = &sa{}
				found[m[1]] = at
			}
			at.up = at.up || m[2] == "ESTABLISHED"
		} else if m := ikeRemote.FindStringSubmatch(line); m != nil && at != nil {
			at.remote = m[2]
		} else if m := espBytes.FindStringSubmatch(line); m != nil && at != nil {
			if m[1] == "in" {
				at.received += tool.Number(m[2])
			} else {
				at.sent += tool.Number(m[2])
			}
		}
	}
	rows := []row{}
	add := func(name, id, remote string, off bool) {
		r := row{"title": tool.FirstOf(name, id), "kind": "IPsec", "tunnel": id, "remote": remote, "state": "Getrennt", "tone": "warn"}
		if s := found[id]; s != nil {
			r["remote"], r["received"], r["sent"] = tool.FirstOf(s.remote, remote), s.received, s.sent
			if s.up {
				r["state"], r["tone"] = "Verbunden", "ok"
			}
		} else if off {
			r["state"], r["tone"] = "Ausgeschaltet", ""
		}
		rows = append(rows, r)
	}
	for _, n := range c.all("ipsec/phase1") {
		add(n.get("descr"), "con"+n.get("ikeid"), n.get("remote-gateway"), len(n.all("disabled")) > 0)
	}
	for _, n := range c.all("OPNsense/Swanctl/Connections/Connection") {
		add(n.get("description"), n.uuid, n.get("remote_addrs"), n.get("enabled") == "0")
	}
	return rows
}

// ---- Zertifikate ----

func firewallCertificates() (any, error) {
	c, err := readFirewallConfig()
	if err != nil {
		return nil, err
	}
	return certificatesOf(c, map[string]string{"opnsense": "OPNsense", "pfsense": "pfSense"}[system()]), nil
}

func certificatesOf(c *node, store string) []certificate {
	list := []certificate{}
	for _, kind := range []string{"cert", "ca"} {
		for _, n := range c.all(kind) {
			// Den privaten Schlüssel liest der Agent nicht, nur ob es ihn gibt.
			raw, err := base64.StdEncoding.DecodeString(strings.Join(strings.Fields(n.get("crt")), ""))
			if err != nil {
				continue
			}
			block, _ := pem.Decode(raw)
			if block == nil {
				continue
			}
			x, err := x509.ParseCertificate(block.Bytes)
			if err != nil {
				continue
			}
			sum := sha1.Sum(x.Raw) // so zeigt der Server den Fingerabdruck überall
			names := append([]string{}, x.DNSNames...)
			for _, ip := range x.IPAddresses {
				names = append(names, ip.String())
			}
			place := store + ", " + tool.FirstOf(n.get("descr"), kind)
			if kind == "ca" {
				place = store + ", Aussteller " + n.get("descr")
			}
			list = append(list, certificate{Subject: tool.Clip(tool.Clean(x.Subject.String()), 300), Issuer: tool.Clip(tool.Clean(x.Issuer.String()), 300), From: x.NotBefore.UTC(), To: x.NotAfter.UTC(),
				Thumbprint: strings.ToUpper(hex.EncodeToString(sum[:])), Store: tool.Clip(place, 200), HasKey: tool.Ptr(n.get("prv") != ""), Names: tool.Optional(tool.Clip(strings.Join(names, ", "), 500))})
		}
	}
	return list
}

// ---- Sicherung der Einstellungen ----

var revisions = struct {
	sync.Mutex
	known map[string]row
}{known: map[string]row{}}

// firewallHistory nennt die Stände, die die Firewall selbst aufhebt: wann, von wem und warum. Den Inhalt nicht, er enthält Geheimnisse.
func firewallHistory(dir string) (any, error) {
	data, err := os.ReadFile(firewallConfig)
	if err != nil {
		return nil, err
	}
	rows := []row{revisionRow(data, "Aktuell", "ok")}
	files, _ := filepath.Glob(filepath.Join(dir, "config-*.xml"))
	sort.Sort(sort.Reverse(sort.StringSlice(files)))
	revisions.Lock()
	defer revisions.Unlock()
	known := map[string]row{}
	for _, file := range files[:min(len(files), 100)] {
		r := revisions.known[file]
		if r == nil {
			old, err := os.ReadFile(file)
			if err != nil {
				continue
			}
			r = revisionRow(old, "Früherer Stand", "")
		}
		known[file] = r
		if len(rows) > 1 || r["sha256"] != rows[0]["sha256"] { // der jetzige Stand liegt dort noch einmal
			rows = append(rows, r)
		}
	}
	revisions.known = known
	return rows, nil
}

var revisionBlock = regexp.MustCompile(`(?s)<revision>.*?</revision>`)

func revisionRow(data []byte, state, tone string) row {
	r := row{"title": "Unbekannte Änderung", "size": len(data), "state": state, "tone": tone, "sha256": sha(data)}
	if n, err := parseXML(strings.NewReader(string(revisionBlock.Find(data)))); err == nil {
		r["title"] = tool.Clip(tool.FirstOf(n.get("description"), "Ohne Beschreibung"), 300)
		r["account"] = tool.Clip(n.get("username"), 200)
		if at, ok := leadingFloat(n.get("time")); ok {
			r["changed"] = time.Unix(int64(at), 0).UTC()
		}
	}
	return r
}

func sha(data []byte) string { s := sha256.Sum256(data); return hex.EncodeToString(s[:]) }

// firewallBackup liefert die ganze config.xml. Sie enthält Kennwörter und Schlüssel: Nur auf Auftrag, nie im Inventar und nie im Log.
func firewallBackup() feature.Result {
	if !isFirewall() {
		return feature.Failed("Das gibt es nur bei OPNsense und pfSense.")
	}
	data, err := os.ReadFile(firewallConfig)
	if err != nil {
		return feature.Failed("Die Einstellungen lassen sich nicht lesen: " + err.Error())
	}
	if _, err := parseXML(strings.NewReader(string(data))); err != nil {
		return feature.Failed("Die Einstellungen sind gerade unvollständig, bitte noch einmal versuchen.")
	}
	r := revisionRow(data, "", "")
	delete(r, "state")
	delete(r, "tone")
	r["version"] = osDescription()
	r["data"] = logs.Gzip(data)
	text, _ := json.Marshal(r)
	return feature.Result{Ok: true, Output: tool.Ptr(string(text))}
}

// ---- Dienste ----

func opnsenseServices() ([]service, error) {
	text, err := tool.Output(30*time.Second, "configctl", "service", "list")
	list, parsed := parseFirewallServices([]byte(text))
	if err != nil || parsed != nil {
		if text, err = tool.Output(30*time.Second, "pluginctl", "-S"); err != nil {
			return nil, err
		}
		list, parsed = parseFirewallServices([]byte(text))
	}
	return list, parsed
}

func parseFirewallServices(data []byte) ([]service, error) {
	var raw any
	if json.Unmarshal(data, &raw) != nil {
		return nil, errors.New("die Liste der Dienste ist nicht lesbar")
	}
	var items []any
	switch x := raw.(type) {
	case []any:
		items = x
	case map[string]any:
		for _, v := range x {
			items = append(items, v)
		}
	}
	list := []service{}
	for _, item := range items {
		m, ok := item.(map[string]any)
		if !ok {
			continue
		}
		text := func(name string) string {
			if v := m[name]; v != nil {
				return tool.Clean(fmt.Sprint(v))
			}
			return ""
		}
		name := text("name")
		if name == "" {
			continue
		}
		if id := text("id"); id != "" && id != "0" {
			name += ":" + id
		}
		s := service{Name: name, DisplayName: tool.FirstOf(text("description"), name), Status: "stopped", StartType: "auto", Description: tool.Optional(text("name"))}
		if status := text("status"); strings.Contains(status, "is running") || status == "running" || text("running") == "1" || text("status") == "true" {
			s.Status = "running"
			if m := rcRunning.FindStringSubmatch(status); m != nil {
				s.Pid = int(tool.Number(m[1]))
			}
		}
		list = append(list, s)
	}
	return list, nil
}

func pfsenseServices() ([]service, error) {
	const script = `require_once("config.inc"); require_once("service-utils.inc"); $r = []; foreach (get_services() as $s) { $r[] = ["name" => $s["name"], "id" => $s["vpnid"] ?? ($s["zone"] ?? ""), "description" => $s["description"] ?? "", "running" => get_service_status($s) ? "1" : "0"]; } echo json_encode($r);`
	text, err := tool.Output(60*time.Second, "php", "-d", "display_errors=0", "-r", script)
	if err != nil {
		return nil, err
	}
	if at := strings.Index(text, "["); at > 0 {
		text = text[at:]
	}
	return parseFirewallServices([]byte(text))
}
