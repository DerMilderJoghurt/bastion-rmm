package main

import "fmt"

// Menü am Symbol für Desktops, die es selbst zeichnen (Linux, macOS).

type MenuItem struct {
	ID       int // 0 = Trennlinie
	Label    string
	Disabled bool
	Children []MenuItem
}

const (
	menuShow, menuStopAll, menuTitle     = 1, 2, 3
	menuVPN, menuCopy, menuStop, menuNet = 100, 200, 300, 1000 // plus Platz des VPNs
)

func trayMenu(list []OpenVPN) (out []MenuItem) {
	for _, s := range list {
		label := s.Device
		if s.Address != "" {
			label += "   " + s.Address
		}
		children := []MenuItem{{ID: menuNet + 100*s.Slot, Label: s.label() + ", seit " + s.Since.Local().Format("15:04"), Disabled: true}}
		for i, line := range trayRouteLines(s, len(list)) {
			children = append(children, MenuItem{ID: menuNet + 100*s.Slot + i + 1, Label: line, Disabled: true})
		}
		children = append(children, MenuItem{})
		if s.Address != "" {
			children = append(children, MenuItem{ID: menuCopy + s.Slot, Label: "IP-Adresse kopieren"})
		}
		out = append(out, MenuItem{ID: menuVPN + s.Slot, Label: label, Children: append(children, MenuItem{ID: menuStop + s.Slot, Label: "Trennen"})})
	}
	if len(list) == 0 {
		out = append(out, MenuItem{ID: menuVPN, Label: "Gerade ist kein VPN offen", Disabled: true})
	}
	if len(list) > 1 {
		out = append(out, MenuItem{}, MenuItem{ID: menuStopAll, Label: "Alle trennen"})
	}
	return out
}

// agentMenu steht über den VPNs, solange der Agent auf diesem Mac sein Fenster anbietet. Ohne VPN gibt es sonst nichts zu sagen.
func agentMenu(p *Panel, list []OpenVPN) []MenuItem {
	title := "Bastion Agent"
	if p.state != nil && p.state.Company != "" {
		title = p.state.Company
	}
	out := []MenuItem{{ID: menuTitle, Label: title, Disabled: true}, {ID: menuShow, Label: p.t("Agent-Fenster öffnen")}}
	if len(list) > 0 {
		out = append(append(out, MenuItem{}), trayMenu(list)...)
	}
	return out
}

// menuClick führt einen Menüpunkt aus. Unbekanntes, etwa von einem gerade beendeten VPN, bewirkt nichts.
func menuClick(id int, watcher *Watcher, show func(), copyText func(string)) {
	if id == menuShow {
		show()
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

// connectedText ist die Meldung zu einem neuen VPN.
func connectedText(s OpenVPN) string {
	if s.Address == "" {
		return s.Device
	}
	return fmt.Sprintf("%s ist unter %s erreichbar.", s.Device, s.Address)
}
