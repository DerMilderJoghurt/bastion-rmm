package main

import (
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"math/rand/v2"
	"net"
	"runtime"
	"runtime/debug"
	"slices"
	"sort"
	"strings"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

const (
	reasonStart    = "start"
	reasonConnect  = "connect"
	reasonSchedule = "schedule"
	reasonRequest  = "request"
	reasonUpdates  = "updates"

	maxSnapshot = 300_000
	maxDrives   = 32
	maxAdapters = 16
)

func (a *agent) wantInventory(reason string) {
	select {
	case a.reports <- reason:
	default: // es sind schon genug vorgemerkt
	}
}

// inventories meldet das Inventar: nach dem Verbinden, im Takt des Servers und auf Wunsch.
func (a *agent) inventories(ctx context.Context) {
	var last time.Time // letztes vollständiges
	next := time.Now().Add(time.Hour)
	for {
		wait := max(time.Until(next), 0)
		timer := time.NewTimer(wait)
		reason := reasonSchedule
		select {
		case <-ctx.Done():
			timer.Stop()
			return
		case reason = <-a.reports:
			timer.Stop()
		case <-timer.C:
		}
		interval := time.Duration(a.minutes.Load()) * time.Minute
		h := a.current()
		if h == nil {
			next = time.Now().Add(interval)
			continue
		}
		if reason == reasonConnect {
			// Immer zuerst das Nötigste, damit am Server gleich Name und Betriebssystem stehen. Frisch gestartet und das Gerät läuft schon länger:
			// sofort danach alles, dort warten womöglich leere Reiter.
			a.sendInventory(h, collectInventory(ctx, false), reason)
			if !last.IsZero() || uptime() < 10*time.Minute {
				if last.IsZero() || time.Since(last) > 15*time.Minute {
					next = time.Now().Add(time.Duration(15+rand.IntN(165)) * time.Second)
				}
				continue
			}
		}
		if a.fullInventory(ctx, h, reason) {
			last = time.Now()
			a.updater.delivered()
		}
		next = time.Now().Add(interval)
	}
}

func (a *agent) fullInventory(ctx context.Context, h *hub, reason string) bool {
	begun := time.Now()
	_ = h.send("ReportInventoryStarted")
	if reason == reasonRequest {
		logs.Settle()
		feature.Refresh()
	}
	data := collectInventory(ctx, true)
	collected := time.Since(begun)
	if a.serverSyncs() {
		// Nur schicken, was der Server noch nicht hat.
		data.Sync = &inventorySync{Sums: data.sums(), Reason: reason}
		var needed []string
		if err := h.invoke(&needed, "CompareInventory", data.Sync); err != nil {
			h.undelivered("Abgleich mit dem Server gescheitert", err)
			return false
		}
		data.only(needed)
	}
	if err := h.invoke(nil, "ReportInventory", data); err != nil {
		h.undelivered("Server hat das Inventar nicht angenommen", err)
		return false
	}
	logs.Debug("Inventar", "Gemeldet (%s), gesammelt in %.1f s", reason, collected.Seconds())
	debug.FreeOSMemory()
	return true
}

// undelivered: Ist nur die Verbindung abgerissen, ist das kein Fehler am Inventar und mit der nächsten Verbindung erledigt.
func (h *hub) undelivered(what string, err error) {
	source := "Inventar"
	if h.ctx.Err() != nil {
		source = "Verbindung"
	}
	logs.Warn(source, "%s: %v", what, err)
}

// liveSections nennt je Karte die Felder, die sie neu abfragt.
var liveSections = map[string]struct{ fields, hardware []string }{
	"general":  {fields: []string{"details"}},
	"drives":   {fields: []string{"drives"}},
	"network":  {fields: []string{"network"}, hardware: []string{"adapters"}},
	"hardware": {fields: []string{"details"}, hardware: []string{"firmware", "gpus"}},
	"memory":   {hardware: []string{"memory"}},
	"status":   {fields: []string{"details", "security"}},
	"monitors": {hardware: []string{"monitors"}},
}

// sectionAction meldet nur einen Teil des Inventars neu, für die Knöpfe zum Live-Abfragen an den Karten. Was nicht gefragt ist, bleibt null.
func (a *agent) sectionAction(ctx context.Context, name string) feature.Result {
	section, ok := liveSections[name]
	if !ok {
		return feature.Failed("Diesen Teil kennt der Agent nicht.")
	}
	keep := func(field string) bool { return slices.Contains(section.fields, field) }
	i := collectParts(ctx, false, keep("security"))
	i.Sync = &inventorySync{Sums: map[string]string{}, Reason: "section"}
	if !keep("security") {
		i.Health, i.extraHealth = nil, nil
	}
	if !keep("details") {
		i.Details = nil
	}
	if !keep("drives") {
		i.Drives = nil
	}
	if !keep("network") {
		i.Network = nil
	}
	maps.DeleteFunc(i.extraValues, func(field string, _ any) bool { return !keep(field) })
	answered := i.Details != nil || i.Drives != nil || i.Network != nil || len(i.extraValues) > 0
	if keep("security") {
		answered = i.Health != nil
	}
	if len(section.hardware) > 0 {
		var all any
		if s, ok := feature.FindSection("hardware"); ok {
			all, _ = s.Collect()
		} else {
			all = collectHardware()
		}
		parts := map[string]json.RawMessage{}
		data, _ := json.Marshal(all)
		_ = json.Unmarshal(data, &parts)
		maps.DeleteFunc(parts, func(field string, _ json.RawMessage) bool { return !slices.Contains(section.hardware, field) })
		first := string(parts[section.hardware[0]])
		answered = first != "" && first != "null"
		i.extraValues["hardware"] = parts
		// Der Server füllt den Rest aus dem gespeicherten Stand auf.
		i.Incomplete = append(i.Incomplete, "hardware")
	}
	if !answered {
		if len(section.hardware) > 0 {
			return feature.Failed("Das Gerät gibt dazu keine Auskunft. Meist fehlt dort das Programm „dmidecode“.")
		}
		return feature.Failed("Das Gerät hat darauf nicht geantwortet.")
	}
	if err := a.Invoke(nil, "ReportInventory", i); err != nil {
		return feature.Failed("Der Stand ließ sich nicht melden: " + err.Error())
	}
	return feature.Done("Neu abgefragt.")
}

func (a *agent) sendInventory(h *hub, data *inventory, reason string) {
	data.Sync = &inventorySync{Sums: map[string]string{}, Reason: reason}
	if err := h.invoke(nil, "ReportInventory", data); err != nil {
		h.undelivered("Server hat das Inventar nicht angenommen", err)
	}
}

func (i *inventory) sums() map[string]string {
	sums := map[string]string{}
	sum := func(data []byte) string {
		s := sha256.Sum256(data)
		return base64.StdEncoding.EncodeToString(s[:18])
	}
	add := func(section string, value any, has bool) {
		if has {
			data, _ := json.Marshal(value)
			sums[section] = sum(data)
		}
	}
	add("drives", i.Drives, i.Drives != nil)
	add("network", i.Network, i.Network != nil)
	add("hardware", i.Hardware, i.Hardware != nil)
	add("sw.list", i.Software, i.Software != nil)
	add("svc.list", i.Services, i.Services != nil)
	add("users.list", i.Users, i.Users != nil)
	for field, section := range i.extra {
		add(section.Sum, i.extraValues[field], section.Sum != "")
	}
	for kind, data := range i.Snapshots {
		sums[kind] = sum([]byte(data))
	}
	return sums
}

func (i *inventory) only(sections []string) {
	needed := map[string]bool{}
	for _, s := range sections {
		needed[s] = true
	}
	if !needed["drives"] {
		i.Drives = nil
	}
	if !needed["network"] {
		i.Network = nil
	}
	if !needed["hardware"] {
		i.Hardware = nil
	}
	if !needed["sw.list"] {
		i.Software = nil
	}
	if !needed["svc.list"] {
		i.Services = nil
	}
	if !needed["users.list"] {
		i.Users = nil
	}
	for field, section := range i.extra {
		if section.Sum != "" && !needed[section.Sum] {
			delete(i.extraValues, field)
		}
	}
	for kind := range i.Snapshots {
		if !needed[kind] {
			delete(i.Snapshots, kind)
		}
	}
}

// MarshalJSON setzt die angemeldeten Felder dazu.
func (i *inventory) MarshalJSON() ([]byte, error) {
	type plain inventory
	data, err := json.Marshal((*plain)(i))
	if err != nil || len(i.extraValues)+len(i.extraHealth) == 0 {
		return data, err
	}
	fields := map[string]json.RawMessage{}
	if err := json.Unmarshal(data, &fields); err != nil {
		return nil, err
	}
	if err := merge(fields, i.extraValues); err != nil {
		return nil, err
	}
	if len(i.extraHealth) > 0 && i.Health != nil {
		health := map[string]json.RawMessage{}
		if err := json.Unmarshal(fields["health"], &health); err != nil {
			return nil, err
		}
		if err := merge(health, i.extraHealth); err != nil {
			return nil, err
		}
		if fields["health"], err = json.Marshal(health); err != nil {
			return nil, err
		}
	}
	return json.Marshal(fields)
}

func merge(into map[string]json.RawMessage, values map[string]any) error {
	for name, v := range values {
		data, err := json.Marshal(v)
		if err != nil {
			return fmt.Errorf("%s: %w", name, err)
		}
		into[name] = data
	}
	return nil
}

// ---- Sammeln ----

// collectInventory trägt alles zusammen. Jeder Teil steht für sich: Scheitert einer, kommen die übrigen trotzdem.
// sumNames nennt Felder, die in der Liste der Prüfsummen anders heißen.
var sumNames = map[string]string{"software": "sw.list", "services": "svc.list", "users": "users.list"}

func collectInventory(ctx context.Context, full bool) *inventory {
	return collectParts(ctx, full, full)
}

// collectParts sammelt mit full alles, sonst nur das Nötigste. status liest auch ohne full jede Angabe zum Zustand.
func collectParts(ctx context.Context, full, status bool) *inventory {
	if full {
		// Jeder Lauf sammelt neu: Was beim letzten Mal fehlschlug und jetzt klappt, ist erledigt.
		logs.Resolve("Inventar", "Dienste")
	}
	host := hostName()
	memory, _ := memoryState()
	i := &inventory{
		Hostname: tool.Clip(tool.Clean(host), 255), OsPlatform: osPlatform, OsDescription: tool.Clip(osDescription(), 255), OsVersion: tool.Clip(reportedVersion(), 64),
		Architecture: architecture(), CPUModel: tool.Clip(cpuModel(), 255), CPUCores: runtime.NumCPU(), TotalMemoryBytes: memory,
		AgentVersion: version, RuntimeIdentifier: ownRid(),
	}
	if !feature.IsComplete() {
		i.Small = &smallAgent{System: system(), Service: serviceManager(), Actions: actionKinds(), Channels: channelKinds()}
	}
	i.extra, i.extraValues, i.extraHealth = map[string]feature.Section{}, map[string]any{}, map[string]any{}
	var mu sync.Mutex
	parts := map[string]func(){
		"details":  func() { d := collectDetails(); i.Details = &d },
		"drives":   func() { i.Drives = cap32(collectDrives()) },
		"network":  func() { i.Network = collectNetwork() },
		"security": func() { i.Health = collectHealth() },
	}
	if full {
		i.Snapshots, i.SnapshotErrors = map[string]string{}, map[string]string{}
		parts["hardware"] = func() { i.Hardware = collectHardware() }
		parts["software"] = func() { i.Software = collectSoftware() }
		parts["services"] = func() { i.Services = collectServices() }
		parts["users"] = func() { i.Users = collectUsers() }
		for _, area := range areas() {
			parts[area.kind] = func() {
				text, err := area.json()
				mu.Lock()
				defer mu.Unlock()
				if _, gap := errors.AsType[feature.Incomplete](err); gap {
					logs.Debug("Inventar", "%s %v", area.kind, err)
					i.Incomplete = append(i.Incomplete, area.kind)
				} else if err != nil {
					i.SnapshotErrors[area.kind] = tool.Clip(err.Error(), 300)
					return
				}
				if text != "" {
					i.Snapshots[area.kind] = text
				}
			}
		}
	}
	if status {
		for _, field := range feature.Health() {
			collect, _ := feature.FindHealth(field)
			parts["health."+field] = func() {
				v, err := collect()
				mu.Lock()
				defer mu.Unlock()
				if err != nil {
					logs.Warn("Inventar", "%s nicht gelesen: %v", field, err)
					if !slices.Contains(i.Incomplete, "security") {
						i.Incomplete = append(i.Incomplete, "security")
					}
				}
				if v != nil {
					i.extraHealth[field] = v
				}
			}
		}
	}
	for _, field := range feature.Sections() {
		if !full && parts[field] == nil {
			continue // gehört nur zum vollständigen Inventar
		}
		section, _ := feature.FindSection(field)
		// Unter demselben Namen ersetzt das, was der Kern sonst selbst sammelt.
		parts[field] = func() {
			v, err := section.Collect()
			mu.Lock()
			defer mu.Unlock()
			if err != nil {
				logs.Warn("Inventar", "%s nicht gelesen: %v", field, err)
				i.Incomplete = append(i.Incomplete, tool.FirstOf(section.Sum, field))
			}
			if v != nil {
				i.extra[field], i.extraValues[field] = section, v
			}
		}
	}
	// Höchstens zwei zugleich: Auf einem Router soll das Inventar niemanden bremsen.
	slots := make(chan struct{}, 2)
	var all sync.WaitGroup
	for name, collect := range parts {
		all.Add(1)
		go func() {
			defer all.Done()
			slots <- struct{}{}
			defer func() {
				if r := recover(); r != nil {
					logs.Warn("Inventar", "%s nicht gelesen: %v", name, r)
					mu.Lock()
					i.Incomplete = append(i.Incomplete, tool.FirstOf(sumNames[name], name))
					mu.Unlock()
				}
				<-slots
			}()
			if ctx.Err() == nil {
				collect()
			}
		}()
	}
	all.Wait()
	if i.Health != nil {
		i.Health.Problems = logs.Repeated() // erst jetzt, sonst fehlt, was dieser Lauf nicht lesen konnte
		if full {
			i.Health.complete(i)
		} else if status && !feature.IsComplete() {
			i.Health.complete(&inventory{Services: collectServices()})
		}
	}
	return i
}

// reportedVersion steht in der Geräteliste. Ein vollständiger Agent schreibt sie so wie der .NET-Agent.
var reportedVersion = func() string { return kernelVersion() }

func cap32(list []drive) []drive { return list[:min(len(list), maxDrives)] }

// area ist ein Bereich im Inventar, der als JSON ankommt.
type area struct {
	kind    string
	collect feature.Collector // nil = gibt es auf diesem System nicht
}

// json liefert mit feature.Incomplete womöglich beides, einen Text und den Fehler.
func (a area) json() (string, error) {
	v, gap := a.collect()
	if _, partly := errors.AsType[feature.Incomplete](gap); v == nil || gap != nil && !partly {
		return "", gap
	}
	text, packed := v.(string)
	if !packed {
		data, err := json.Marshal(v)
		if err != nil {
			return "", err
		}
		text = string(data)
	}
	if len(text) > maxSnapshot {
		return "", fmt.Errorf("der Bereich ist mit %d Zeichen zu groß", len(text))
	}
	return text, gap
}

func areas() []area {
	list := []area{
		{"updates.list", func() (any, error) {
			state, err := collectUpdates()
			if state == nil {
				return nil, err
			}
			if state.Job != nil {
				// Das Ergebnis kommt mit dem Inventar nach der Suche, bis dahin bleibt der alte Stand.
				return nil, feature.Incomplete{Reason: "Suche läuft"}
			}
			return state, err
		}},
		{"sys.network", func() (any, error) { return collectSystemNetwork(), nil }},
		{"sys.ports", func() (any, error) { return collectPorts() }},
		{"sys.security", func() (any, error) { return sshFacts(sshConfig()), nil }},
	}
	list = append(list, firewallAreas()...)
	for _, kind := range feature.Areas() {
		collect, _ := feature.FindArea(kind)
		list = slices.DeleteFunc(list, func(a area) bool { return a.kind == kind })
		list = append(list, area{kind, collect})
	}
	return list
}

func collectHealth() *health {
	h := &health{}
	pending, reasons := rebootPending()
	h.RebootPending, h.RebootReasons = pending, reasons
	if tool.Exists("/var/run/docker.sock") {
		h.Docker = tool.Ptr(true)
	}
	return h
}

// complete ergänzt den Zustand um das, was andere Bereiche ergeben haben.
func (h *health) complete(i *inventory) {
	if i.Services != nil {
		h.FailedServices = []string{}
		for _, s := range i.Services {
			if s.Status == "failed" {
				h.FailedServices = append(h.FailedServices, s.Name)
			}
		}
	}
	if text, ok := i.Snapshots["updates.list"]; ok {
		var state updateState
		if json.Unmarshal([]byte(text), &state) == nil && state.ScannedUtc != nil {
			h.OsUpdates = tool.Ptr(len(state.Available))
			h.OsUpdateList = state.Available[:min(len(state.Available), 100)]
		}
	}
}

func collectDetails() systemDetails {
	d := platformDetails()
	d.DeviceType = "Server"
	if boot := bootTime(); !boot.IsZero() {
		d.BootTimeUtc = tool.Ptr(boot.UTC().Truncate(time.Second))
	}
	d.TimeZone = tool.Ptr(tool.ZoneName()) // Home Assistant gibt seiner App die Zeitzone mit
	d.Virtualization = tool.Optional(virtualKind())
	return d
}

// ---- Netzwerk ----

func macText(mac net.HardwareAddr) string {
	if len(mac) != 6 {
		return ""
	}
	return strings.ToUpper(mac.String())
}

type adapter struct {
	net.Interface
	v4, v6 []*net.IPNet
}

func adapters() []adapter {
	list, err := net.Interfaces()
	if err != nil {
		logs.Warn("Inventar", "Netzwerkkarten nicht lesbar: %v", err)
	}
	var result []adapter
	for _, i := range list {
		if i.Flags&net.FlagLoopback != 0 || system() == "homeassistant" && haInternal(i.Name) {
			continue
		}
		a := adapter{Interface: i}
		addresses, _ := i.Addrs()
		for _, address := range addresses {
			if n, ok := address.(*net.IPNet); ok {
				if n.IP.To4() != nil {
					a.v4 = append(a.v4, n)
				} else {
					a.v6 = append(a.v6, n)
				}
			}
		}
		result = append(result, a)
	}
	// Was eine Adresse hat, steht vorn, damit bei vielen Schnittstellen nichts Wichtiges wegfällt.
	sort.SliceStable(result, func(x, y int) bool { return len(result[x].v4) > 0 && len(result[y].v4) == 0 })
	return result
}

func (a adapter) isUp() bool { return a.Flags&net.FlagUp != 0 && a.Flags&net.FlagRunning != 0 }

func collectNetwork() []networkAdapter {
	list := []networkAdapter{}
	for _, a := range adapters() {
		if len(a.HardwareAddr) != 6 && len(a.v4) == 0 {
			continue
		}
		n := networkAdapter{Name: a.Name, Mac: macText(a.HardwareAddr), IPv4: []string{}, Up: a.isUp()}
		for _, ip := range a.v4 {
			n.IPv4 = append(n.IPv4, ip.IP.String())
		}
		if list = append(list, n); len(list) == maxAdapters {
			break
		}
	}
	return list
}

func collectHardware() *hardware {
	f := platformFirmware()
	h := &hardware{Firmware: &f, Adapters: []nic{}}
	routes, dns := routes(), tool.UpstreamDNS(resolver().DNS)
	names := interfaceNames()
	for _, a := range adapters() {
		if len(a.HardwareAddr) != 6 && len(a.v4)+len(a.v6) == 0 {
			continue
		}
		n := nic{Name: a.Name, Type: adapterType(a.Name), Up: a.isUp(), Addresses: []string{}, Prefixes: []int{}, Gateways: []string{}, DNS: []string{}, SpeedBps: linkSpeed(a.Name), Mac: tool.Optional(macText(a.HardwareAddr)), Description: tool.Optional(names[a.Name])}
		for _, ip := range append(a.v4, a.v6...) {
			ones, _ := ip.Mask.Size()
			n.Addresses = append(n.Addresses, ip.IP.String())
			n.Prefixes = append(n.Prefixes, ones)
		}
		for _, r := range routes {
			if tool.Value(r.Interface) == a.Name && r.Gateway != nil && (r.Target == "0.0.0.0/0" || r.Target == "::/0") {
				n.Gateways = append(n.Gateways, *r.Gateway)
				n.Primary = n.Primary || r.Target == "0.0.0.0/0"
				n.Metric = r.Metric
			}
		}
		if n.Primary {
			n.DNS = dns
		}
		if h.Adapters = append(h.Adapters, n); len(h.Adapters) == 64 {
			break
		}
	}
	return h
}

func adapterType(name string) string {
	name = strings.ToLower(name)
	for _, t := range [][2]string{{"wg", "VPN"}, {"tun", "VPN"}, {"tap", "VPN"}, {"ovpn", "VPN"}, {"ipsec", "VPN"}, {"zt", "VPN"}, {"wlan", "WLAN"}, {"wl", "WLAN"}, {"ath", "WLAN"}, {"phy", "WLAN"},
		{"bridge", "Bridge"}, {"br", "Bridge"}, {"docker", "Bridge"}, {"virbr", "Bridge"}, {"lagg", "Bond"}, {"bond", "Bond"}, {"vlan", "VLAN"}, {"ppp", "PPP"}, {"wwan", "Mobilfunk"}} {
		if strings.HasPrefix(name, t[0]) {
			return t[1]
		}
	}
	if strings.Contains(name, ".") {
		return "VLAN"
	}
	return "Ethernet"
}

func resolver() (n systemNetwork) {
	n = systemNetwork{DNS: []string{}, Suffixes: []string{}, Routes: []route{}, Hosts: []hostEntry{}}
	if system() == "homeassistant" {
		n.DNS = haNameservers()
		return n
	}
	file := "/etc/resolv.conf"
	// OpenWrt fragt sich selbst und merkt sich die Server des Anbieters hier.
	if system() == "openwrt" && tool.Exists("/tmp/resolv.conf.d/resolv.conf.auto") {
		file = "/tmp/resolv.conf.d/resolv.conf.auto"
	}
	// systemd-resolved trägt sich selbst ein, die echten Server stehen daneben.
	const resolved = "/run/systemd/resolve/resolv.conf"
	if tool.Exists(resolved) && strings.Contains(tool.ReadText(file), "nameserver 127.0.0.53") {
		file = resolved
	}
	for _, line := range tool.ReadLines(file) {
		f := strings.Fields(line)
		if len(f) < 2 {
			continue
		}
		switch f[0] {
		case "nameserver":
			if len(n.DNS) < 16 {
				n.DNS = append(n.DNS, f[1])
			}
		case "search", "domain":
			n.Suffixes = f[1:min(len(f), 17)]
		}
	}
	return n
}

func collectSystemNetwork() *systemNetwork {
	n := resolver()
	n.DNS = tool.UpstreamDNS(n.DNS)
	n.Routes = routes()
	if n.Routes == nil {
		n.Routes = []route{}
	}
	n.Routes = n.Routes[:min(len(n.Routes), 500)]
	if system() == "homeassistant" {
		return &n // die Datei gehört nur dem Container
	}
	for _, line := range tool.ReadLines("/etc/hosts") {
		line, _, _ = strings.Cut(line, "#")
		f := strings.Fields(line)
		if len(f) >= 2 && f[0] != "127.0.0.1" && f[0] != "::1" && len(n.Hosts) < 200 {
			n.Hosts = append(n.Hosts, hostEntry{f[0], strings.Join(f[1:], " ")})
		}
	}
	return &n
}

func isLocal(address string) bool {
	ip := net.ParseIP(strings.Split(strings.Trim(address, "[]"), "%")[0])
	return ip != nil && ip.IsLoopback()
}

func sortPorts(list []openPort) []openPort {
	seen := map[string]bool{}
	result := []openPort{}
	for _, p := range list {
		key := fmt.Sprint(p.Protocol, p.Port, p.Address, tool.Value(p.Process))
		if !seen[key] {
			seen[key] = true
			result = append(result, p)
		}
	}
	sort.Slice(result, func(a, b int) bool {
		if result[a].Port != result[b].Port {
			return result[a].Port < result[b].Port
		}
		return result[a].Protocol+result[a].Address < result[b].Protocol+result[b].Address
	})
	return result[:min(len(result), 500)]
}

// ---- Benutzer ----

func collectUsers() *localUsers {
	if system() == "homeassistant" {
		return nil // im Container gibt es nur dessen eigene
	}
	return parseUsers(tool.ReadLines("/etc/passwd"), tool.ReadLines("/etc/group"), lockedAccounts())
}

func parseUsers(passwd, group []string, locked map[string]bool) *localUsers {
	admins := map[string]bool{}
	adminGroups := map[string]bool{}
	for _, line := range group {
		p := strings.Split(line, ":")
		if len(p) < 4 {
			continue
		}
		switch p[0] {
		case "wheel", "sudo", "admin", "administrators", "admins":
			adminGroups[p[2]] = true
			for _, name := range strings.Split(p[3], ",") {
				admins[name] = true
			}
		}
	}
	u := &localUsers{Mode: "local", Users: []localUser{}}
	seen := map[string]bool{}
	for _, line := range passwd {
		p := strings.Split(line, ":")
		if len(p) < 7 || seen[p[0]] {
			continue
		}
		id := tool.Number(p[2])
		// Dienstkonten bleiben weg. Manche NAS legen Benutzer schon ab 500 an.
		if id != 0 && (id < 500 || id >= 60000 || id < 1000 && strings.HasSuffix(p[6], "nologin")) {
			continue
		}
		seen[p[0]] = true
		off := strings.HasSuffix(p[6], "nologin") || strings.HasSuffix(p[6], "/false")
		full, _, _ := strings.Cut(p[4], ",")
		if osPlatform == "freebsd" && p[0] != "" { // dort steht „&“ für den Anmeldenamen: „Charlie &“ ist „Charlie Root“
			full = strings.ReplaceAll(full, "&", strings.ToUpper(p[0][:1])+p[0][1:])
		}
		u.Users = append(u.Users, localUser{Name: p[0], FullName: tool.Optional(full), Enabled: !off && !locked[p[0]], Admin: id == 0 || admins[p[0]] || adminGroups[p[3]], BuiltIn: id == 0, Locked: locked[p[0]]})
	}
	return u
}

// ---- SSH ----

func sshConfig() string {
	for _, file := range []string{"/usr/local/etc/ssh/sshd_config", "/etc/ssh/sshd_config", "/etc/config/ssh/sshd_config"} {
		if text := tool.ReadText(file); text != "" {
			return text
		}
	}
	return ""
}

func sshFacts(config string) any {
	if config == "" {
		return nil
	}
	first := map[string]string{}
	for _, line := range strings.Split(config, "\n") {
		line, _, _ = strings.Cut(line, "#")
		f := strings.FieldsFunc(line, func(r rune) bool { return r == ' ' || r == '\t' || r == '=' || r == '\r' })
		if len(f) < 2 {
			continue
		}
		key := strings.ToLower(f[0])
		if key == "match" {
			break
		}
		if _, ok := first[key]; !ok {
			first[key] = strings.ToLower(f[1])
		}
	}
	password := first["passwordauthentication"] != "no"
	root := fact{"SSH, Anmeldung als root", "Nur mit Schlüssel", tool.Ptr("ok")}
	switch first["permitrootlogin"] {
	case "yes":
		root.Value, root.Level = "Erlaubt", nil
		if password {
			root.Value, root.Level = "Mit Kennwort erlaubt", tool.Ptr("warn")
		}
	case "no":
		root.Value = "Gesperrt"
	}
	login := fact{"SSH, Anmeldung mit Kennwort", "Gesperrt", tool.Ptr("ok")}
	if password {
		login.Value, login.Level = "Erlaubt", nil
	}
	return []fact{root, login}
}
