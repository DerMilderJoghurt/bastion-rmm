//go:build unix

package areas

import (
	"cmp"
	"context"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

// ---- Sicherheit ----

func macFacts(ctx context.Context) []fact {
	list := []fact{}
	add := func(name, output, on, off, bad string) {
		if output = strings.ToLower(output); strings.Contains(output, strings.ToLower(on)) {
			list = append(list, newFact(name, "An", "ok"))
		} else if strings.Contains(output, strings.ToLower(off)) {
			list = append(list, newFact(name, "Aus", bad))
		}
	}
	add("FileVault", tool(ctx, "/usr/bin/fdesetup", "status"), "FileVault is On", "FileVault is Off", "warn")
	add("Systemintegritätsschutz (SIP)", tool(ctx, "/usr/bin/csrutil", "status"), "status: enabled", "status: disabled", "bad")
	add("Gatekeeper", tool(ctx, "/usr/sbin/spctl", "--status"), "assessments enabled", "assessments disabled", "bad")
	switch remote := strings.ToLower(tool(ctx, "/usr/sbin/systemsetup", "-getremotelogin")); {
	case strings.Contains(remote, ": on"):
		list = append(list, newFact("Entfernte Anmeldung (SSH)", "An", ""))
	case strings.Contains(remote, ": off"):
		list = append(list, newFact("Entfernte Anmeldung (SSH)", "Aus", "ok"))
	}
	return list
}

func macSecurity(ctx context.Context) []Row {
	list := []Row{}
	add := func(title, output, on, off, tone string) {
		if output == "" {
			return
		}
		if strings.Contains(output, on) {
			off, tone = "An", "ok"
		}
		list = append(list, row("title", title, "state", off, "tone", tone))
	}
	vault := tool(ctx, "/usr/bin/fdesetup", "status")
	add("FileVault", vault, "is On", "Aus", "bad")
	if strings.Contains(strings.ToLower(vault), "progress") {
		list[0].put("note", "Ver- oder Entschlüsselung läuft.")
	}
	add("Gatekeeper", tool(ctx, "/usr/sbin/spctl", "--status"), "enabled", "Aus", "bad")
	sip, off := tool(ctx, "/usr/bin/csrutil", "status"), "Angepasst"
	if strings.Contains(sip, "disabled") {
		off = "Aus"
	}
	add("Systemschutz (SIP)", sip, "enabled", off, "bad")
	add("Firewall", tool(ctx, "/usr/libexec/ApplicationFirewall/socketfilterfw", "--getglobalstate"), "enabled", "Aus", "warn")
	return append(list, timeMachine(tool(ctx, "/usr/bin/tmutil", "destinationinfo"), plist.ReadFile("/Library/Preferences/com.apple.TimeMachine.plist"), time.Now()))
}

var tmName = regexp.MustCompile(`(?m)^Name\s*:\s*(.+)$`)

func timeMachine(destinations string, settings plist.Dict, now time.Time) Row {
	var names []string
	for _, m := range tmName.FindAllStringSubmatch(destinations, -1) {
		names = append(names, strings.TrimSpace(m[1]))
	}
	target := "Ziel: " + strings.Join(names, ", ")
	if len(names) == 0 {
		return row("title", "Time Machine", "state", "Nicht eingerichtet", "tone", "warn")
	}
	var last time.Time
	for _, goal := range settings.List("Destinations") {
		d, _ := goal.(plist.Dict)
		for _, x := range d.List("SnapshotDates") {
			if at, ok := x.(time.Time); ok && at.After(last) {
				last = at
			}
		}
	}
	if last.IsZero() {
		return row("title", "Time Machine", "state", "Noch keine Sicherung", "tone", "bad", "note", target)
	}
	age, state, tone := now.Sub(last), "", "ok"
	switch days := age.Hours() / 24; {
	case days < 1:
		state = "Heute gesichert"
	case days < 2:
		state = "Vor 1 Tag gesichert"
	default:
		state = "Vor " + sys.JSON(int(days+0.5)) + " Tagen gesichert"
		if tone = "warn"; days >= 14 {
			tone = "bad"
		} else if days < 3 {
			tone = "ok"
		}
	}
	return row("title", "Time Machine", "state", state, "tone", tone, "note", "Letzte Sicherung "+last.Local().Format("02.01.2006, 15:04")+", "+target)
}

// ---- Profile der Verwaltung ----

var (
	mdmYes      = regexp.MustCompile(`(?i)MDM enrollment:\s*Yes`)
	mdmServer   = regexp.MustCompile(`(?i)MDM server:\s*https?://([^/\s]+)`)
	mdmAuto     = regexp.MustCompile(`(?i)Enrolled via DEP:\s*Yes`)
	profileLine = regexp.MustCompile(`(?m)^\s*(\S+\[\d+\]) (?:attribute: (\w+): (.*)|payload\[\d+\] type\s*=\s*(\S+))$`)
)

func macProfiles(ctx context.Context) []Row {
	const tools = "/usr/bin/profiles"
	list := parseProfiles(tool(ctx, tools, "-C", "-v"))
	mdm := tool(ctx, tools, "status", "-type", "enrollment")
	if mdm == "" {
		return list
	}
	r := row("title", "Verwaltung (MDM)", "state", "Nicht verwaltet", "maker", sys.Find(mdmServer, mdm), "account", "Dieser Mac")
	if mdmYes.MatchString(mdm) {
		r.put("state", "Verwaltet").put("tone", "info")
	}
	if mdmAuto.MatchString(mdm) {
		r.put("content", "Automatische Geräteregistrierung")
	}
	return slices.Insert(list, 0, r)
}

// parseProfiles: „_computerlevel[1] attribute: name: WLAN Büro“ und „_computerlevel[1] payload[1] type = com.apple.wifi.managed“.
func parseProfiles(text string) []Row {
	type profile struct {
		key     string
		facts   map[string]string
		content []string
	}
	var all []*profile
	for _, m := range profileLine.FindAllStringSubmatch(text, -1) {
		i := slices.IndexFunc(all, func(p *profile) bool { return p.key == m[1] })
		if i < 0 {
			i = len(all)
			all = append(all, &profile{key: m[1], facts: map[string]string{}})
		}
		if m[2] != "" {
			all[i].facts[m[2]] = strings.TrimSpace(m[3])
		} else {
			all[i].content = append(all[i].content, m[4])
		}
	}
	list := []Row{}
	for _, p := range all {
		account, _, _ := strings.Cut(p.key, "[")
		if account == "_computerlevel" {
			account = "Dieser Mac"
		}
		state := "Ja"
		if locked := strings.ToUpper(p.facts["removalDisallowed"]); locked == "TRUE" || locked == "YES" {
			state = "Nein"
		}
		r := row("title", cmp.Or(p.facts["name"], p.facts["profileIdentifier"]), "maker", p.facts["organization"], "account", account, "state", state, "content", p.content, "ident", p.facts["profileIdentifier"])
		if at, err := time.Parse("2006-01-02 15:04:05 -0700", p.facts["installationDate"]); err == nil {
			r.put("installed", at)
		}
		list = append(list, r)
	}
	return list
}

// ---- Systemerweiterungen, Abstürze ----

// driver ist DriverDto.
type driver struct {
	Name     string  `json:"name"`
	Provider *string `json:"provider"`
	Version  *string `json:"version"`
	Date     *string `json:"date"`
	Class    *string `json:"class"`
}

func macDrivers(ctx context.Context) []driver {
	list := parseExtensions(tool(ctx, "/usr/bin/systemextensionsctl", "list"))
	slices.SortStableFunc(list, func(a, b driver) int {
		return cmp.Or(cmp.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)), cmp.Compare(sys.Val(a.Version), sys.Val(b.Version)))
	})
	return list
}

// parseExtensions: „*  *  TEAMID  com.beispiel.vpn (1.2.3/45)  Beispiel VPN  [activated enabled]“
func parseExtensions(text string) []driver {
	list, group := []driver{}, ""
	for _, line := range strings.Split(text, "\n") {
		if head, ok := strings.CutPrefix(line, "--- "); ok {
			head, _, _ = strings.Cut(head, " ")
			group = head[strings.LastIndex(head, ".")+1:]
			if name := map[string]string{"network_extension": "Netzwerk", "endpoint_security": "Sicherheit", "driver_extension": "Treiber"}[group]; name != "" {
				group = name
			}
			continue
		}
		p := strings.Split(line, "\t")
		if len(p) < 6 || strings.TrimSpace(p[0]) == "enabled" {
			continue
		}
		id, version, _ := strings.Cut(strings.TrimSpace(p[3]), " (")
		version, _, _ = strings.Cut(strings.TrimSuffix(version, ")"), "/")
		list = append(list, driver{cmp.Or(strings.TrimSpace(p[4]), id), &id, sys.Str(version), nil, sys.Str(group)})
	}
	return list
}

var crashTime = regexp.MustCompile(`[-_]\d{4}-\d{2}-\d{2}.*$`)

// macCrashes: Das Protokoll von macOS zu durchsuchen dauert Minuten. Stattdessen die Absturzberichte der letzten Tage, nur Name und Zeit.
func macCrashes() []event {
	return crashes("/Library/Logs/DiagnosticReports", time.Now().AddDate(0, 0, -eventDays))
}

func crashes(folder string, since time.Time) []event {
	var list []event
	for _, file := range inside(folder, "*", false) {
		level, message := "", ""
		switch filepath.Ext(file) {
		case ".panic":
			level, message = "critical", "Das System ist abgestürzt (Kernel Panic)."
		case ".ips", ".crash":
			level, message = "error", "Das Programm ist abgestürzt."
		case ".hang", ".spin":
			level, message = "warning", "Das Programm hat nicht reagiert oder zu viel Leistung gebraucht."
		}
		info, err := os.Stat(file)
		if message == "" || err != nil || !info.ModTime().After(since) || len(list) >= eventLimit {
			continue
		}
		// „Safari-2026-12-24-101530.ips“ → „Safari“.
		name := crashTime.ReplaceAllString(strings.TrimSuffix(filepath.Base(file), filepath.Ext(file)), "")
		list = append(list, event{Last: info.ModTime().UTC(), Level: level, Log: "Absturzberichte", Source: sys.Clean(name), Message: message, Count: 1})
	}
	return list
}

// ---- Geräte ----

func parseMacDevices(json string) []Row {
	list := []Row{}
	all, _ := sys.Parse(json)
	add := func(title, kind, maker, ident string) {
		if title != "" {
			list = append(list, row("title", title, "kind", kind, "state", "In Ordnung", "tone", "ok", "maker", maker, "ident", ident))
		}
	}
	var usb func(e sys.Node)
	usb = func(e sys.Node) {
		vendor, name := cmp.Or(e.Get("vendor_id").Str(), e.Get("USBDeviceKeyVendorID").Str()), e.Get("_name").Str()
		if vendor != "" && !strings.Contains(strings.ToLower(name), "hub") {
			kind := "USB"
			if e.Has("Media") {
				kind = "Speicher"
			}
			vendor, _, _ = strings.Cut(vendor, " ")
			add(name, kind, cmp.Or(e.Get("manufacturer").Str(), e.Get("USBDeviceKeyVendorName").Str()), strings.TrimSpace(vendor+" "+cmp.Or(e.Get("product_id").Str(), e.Get("USBDeviceKeyProductID").Str())))
		}
		for _, i := range e.Get("_items").Items() {
			usb(i)
		}
	}
	for _, part := range all.Keys() {
		for _, item := range all.Get(part).Items() {
			switch part {
			case "SPBluetoothDataType":
				for _, d := range item.Get("device_connected").Items() {
					for _, name := range d.Keys() {
						add(name, "Bluetooth", "", d.Get(name, "device_address").Str())
						list[len(list)-1].put("state", "Verbunden")
					}
				}
			case "SPCameraDataType":
				add(item.Get("_name").Str(), "Kamera", "", item.Get("spcamera_unique-id").Str())
			default:
				usb(item)
			}
		}
	}
	return distinct(list, func(r Row) [2]string { return [2]string{r.text("title"), r.text("ident")} })
}

func parseMacMemory(json string) []Row {
	size := func(text string) int64 {
		n, unit, _ := strings.Cut(text, " ")
		if v, ok := sys.Int(n); ok && unit == "GB" {
			return v << 30
		}
		return 0
	}
	all, err := sys.Parse(json)
	if err != nil {
		return nil
	}
	var sticks []stick
	var names []string
	for _, part := range all.Get("SPMemoryDataType").Items() {
		// Apple-Prozessoren: Der Speicher sitzt fest im Prozessor.
		if !part.Get("_items").IsList() {
			if total := size(part.Get("SPMemoryDataType").Str()); total > 0 {
				return []Row{row("title", "Insgesamt", "state", "Fest verbaut", "size", total, "max", total, "kind", part.Get("dimm_type").Str(), "maker", part.Get("dimm_manufacturer").Str())}
			}
			return nil
		}
		for _, i := range part.Get("_items").Items() {
			s := stick{cmp.Or(i.Get("_name").Str(), "Steckplatz"), size(i.Get("dimm_size").Str()), i.Get("dimm_type").Str(), i.Get("dimm_speed").Str(), i.Get("dimm_manufacturer").Str(), i.Get("dimm_part_number").Str()}
			names = append(names, s.slot)
			if s.size > 0 {
				sticks = append(sticks, s)
			}
		}
	}
	return memoryRows(sticks, len(names), 0, names)
}

func parseMacBattery(json string) []Row {
	list := []Row{}
	all, _ := sys.Parse(json)
	for _, p := range all.Get("SPPowerDataType").Items() {
		health := p.Get("sppower_battery_health_info")
		if !health.IsObject() {
			continue
		}
		number := func(name string) int64 {
			if n, ok := sys.Int(strings.TrimRight(health.Get(name).Text(), "% ")); ok {
				return n
			}
			return -1
		}
		if r := batteryRow("Akku", 0, 0, number("sppower_battery_cycle_count"), "Apple", "", p.Get("sppower_battery_model_info", "sppower_battery_serial_number").Str(), number("sppower_battery_health_maximum_capacity")); r != nil {
			list = append(list, r)
		}
	}
	return list
}

var macVpn = regexp.MustCompile(`"([^"\n]+)"\s+\[([^\]]+)\]`)

// parseScutil: „* (Disconnected)   0A1B… IPSec  "Büro" [VPN:IPSec]“.
func parseScutil(text string) []Row {
	list := []Row{}
	for _, m := range macVpn.FindAllStringSubmatch(text, -1) {
		kind := m[2][strings.LastIndex(m[2], ":")+1:]
		switch m[2] {
		case "PPP:L2TP":
			kind = "L2TP/IPsec"
		case "IKEv2", "VPN:com.apple.IKEv2":
			kind = "IKEv2"
		}
		list = append(list, row("title", m[1], "kind", kind, "account", allUsers))
	}
	return list
}

// ---- Programmnutzung ----

func macUsage(ctx context.Context) []Row {
	list := []Row{}
	for _, app := range inside("/Applications", "*.app", true) {
		if facts := tool(ctx, "/usr/bin/mdls", "-name", "kMDItemLastUsedDate", "-name", "kMDItemVersion", "-name", "kMDItemDateAdded", app); facts != "" {
			list = append(list, usageRow(strings.TrimSuffix(filepath.Base(app), ".app"), facts))
		}
	}
	slices.SortStableFunc(list, func(a, b Row) int { return cmp.Compare(a.number("last"), b.number("last")) })
	return list
}

var (
	usedDay   = regexp.MustCompile(`kMDItemLastUsedDate\s*=\s*(\d{4}-\d\d-\d\d)`)
	addedDay  = regexp.MustCompile(`kMDItemDateAdded\s*=\s*(\d{4}-\d\d-\d\d)`)
	usageVers = regexp.MustCompile(`kMDItemVersion\s*=\s*"([^"]+)"`)
)

// usageRow: „kMDItemLastUsedDate = 2026-11-02 08:15:00 +0000“, bei nie gestarteten „(null)“. Bastion speichert nur den Tag.
func usageRow(name, facts string) Row {
	day := func(re *regexp.Regexp) time.Time {
		at, err := time.Parse(time.DateOnly, sys.Find(re, facts))
		if err != nil {
			return time.Time{}
		}
		return at.Add(12 * time.Hour)
	}
	return row("title", name, "last", day(usedDay), "version", sys.Find(usageVers, facts), "installed", day(addedDay))
}
