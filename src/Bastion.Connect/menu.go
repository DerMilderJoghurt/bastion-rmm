package main

import (
	"fmt"
	"slices"
	"strings"
)

// Menü am Symbol. Zeichnen übernimmt das Betriebssystem, unter Windows für das Agent-Fenster popup.go.

type MenuItem struct {
	ID       int // 0 = Trennlinie
	Label    string
	Disabled bool
	Children []MenuItem
	Icon     string // aus glyphs
	Badge    string // Anzahl als kleines Schild
}

// text ist die Beschriftung, wo es keine Schilder gibt.
func (i MenuItem) text() string {
	if i.Badge == "" {
		return i.Label
	}
	return i.Label + " (" + i.Badge + ")"
}

const (
	menuShow, menuStopAll, menuTitle     = 1, 2, 3
	menuInventory                        = 4
	menuSection                          = 20                  // plus Platz in menuSections
	menuVPN, menuCopy, menuStop, menuNet = 100, 200, 300, 1000 // plus Platz des VPNs
)

// menuSections gibt jedem Bereich seine feste Nummer, egal, welche gerade zu sehen sind.
var menuSections = []string{"device", "hardware", "software", "search", "tools", "updates", "remote", "chat", "vpn", "home", "actions", "kiosk"}

// sectionOf ist der Bereich zu einem Menüpunkt, sonst leer.
func sectionOf(id int) string {
	if i := id - menuSection; i >= 0 && i < len(menuSections) {
		return menuSections[i]
	}
	return ""
}

func trayMenu(list []OpenVPN) (out []MenuItem) {
	for _, s := range list {
		label := s.Device
		if s.Address != "" {
			label += "   " + s.Address
		}
		children := []MenuItem{{ID: menuNet + 100*s.Slot, Label: tr(s.label() + ", seit " + s.Since.Local().Format("15:04")), Disabled: true}}
		for i, line := range trayRouteLines(s, len(list)) {
			children = append(children, MenuItem{ID: menuNet + 100*s.Slot + i + 1, Label: line, Disabled: true})
		}
		children = append(children, MenuItem{})
		if s.Address != "" {
			children = append(children, MenuItem{ID: menuCopy + s.Slot, Label: tr("IP-Adresse kopieren"), Icon: "copy"})
		}
		out = append(out, MenuItem{ID: menuVPN + s.Slot, Label: label, Icon: "vpn", Children: append(children, MenuItem{ID: menuStop + s.Slot, Label: tr("Trennen"), Icon: "unplug"})})
	}
	if len(list) == 0 {
		out = append(out, MenuItem{ID: menuVPN, Label: tr("Gerade ist kein VPN offen"), Disabled: true})
	}
	if len(list) > 1 {
		out = append(out, MenuItem{}, MenuItem{ID: menuStopAll, Label: tr("Alle trennen"), Icon: "unplug"})
	}
	return out
}

// agentMenu steht über den VPNs, solange der Agent hier sein Fenster anbietet: dieselben Bereiche wie im Fenster (ab 1.13.0).
// Ohne VPN gibt es sonst nichts zu sagen.
func agentMenu(p *Panel, list []OpenVPN) []MenuItem {
	out := []MenuItem{{ID: menuTitle, Label: p.name(), Disabled: true}, {ID: menuShow, Label: p.t("Agent-Fenster öffnen"), Icon: "window"}}
	sections := p.sections()
	if slices.Contains(sections, "device") { // dort steht derselbe Knopf, ohne den Bereich lehnt ihn der Agent ab
		take := MenuItem{ID: menuInventory, Label: p.t("Jetzt inventarisieren"), Icon: "inventory", Disabled: !p.state.Online || !p.alive}
		if p.state.InventoryRunning {
			take.Label, take.Disabled = p.t("Inventarisierung läuft …"), true
		}
		out = append(out, take)
	}
	if len(sections) > 0 {
		out = append(out, MenuItem{})
		for _, s := range sections {
			i := slices.Index(menuSections, s)
			if i < 0 {
				continue // kennt erst ein neueres Fenster
			}
			out = append(out, MenuItem{ID: menuSection + i, Label: p.t(p.sectionTitle(s)), Icon: s, Badge: p.badge(s)})
		}
	}
	if len(list) > 0 {
		out = append(append(out, MenuItem{}), trayMenu(list)...)
	}
	return out
}

// jump öffnet das Fenster gleich im gewählten Bereich, auch wenn es schon offen ist.
func (p *Panel) jump(section string) {
	p.host.raise()
	if section != "" && section != p.section && slices.Contains(p.sections(), section) {
		p.open(section)
	}
}

// menuClick führt einen Menüpunkt aus. Unbekanntes, etwa von einem gerade beendeten VPN, bewirkt nichts.
func menuClick(id int, watcher *Watcher, show func(section string), copyText func(string)) {
	if section := sectionOf(id); id == menuShow || section != "" {
		show(section)
		return
	}
	for _, s := range watcher.list() {
		switch id {
		case menuStopAll, menuStop + s.Slot:
			watcher.stop(s.Slot)
		case menuCopy + s.Slot:
			copyText(s.Address)
		}
	}
}

// samePath vergleicht mit dem Pfad, den Windows sich zu einem Symbol merkt. Bekannte Ordner stehen dort als Kennung in
// geschweiften Klammern, etwa „{6D809377-…}\Bastion\…“ für „C:\Program Files\Bastion\…“.
func samePath(stored, exe string) bool {
	stored, exe = strings.ToLower(stored), strings.ToLower(exe)
	if strings.HasPrefix(stored, "{") {
		_, rest, ok := strings.Cut(stored, "}")
		return ok && strings.Count(rest, `\`) > 1 && strings.HasSuffix(exe, rest)
	}
	return stored != "" && stored == exe
}

// connectedText ist die Meldung zu einem neuen VPN.
func connectedText(s OpenVPN) string {
	if s.Address == "" {
		return s.Device
	}
	return tr(fmt.Sprintf("%s ist unter %s erreichbar.", s.Device, s.Address))
}
