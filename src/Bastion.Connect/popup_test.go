package main

import (
	"encoding/json"
	"fmt"
	"image/png"
	"net"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func samplePopup(t *testing.T, vpns int) (*popup, *Panel, *fakeHost) {
	p, h := samplePanel(t)
	p.vpns = someVPNs(vpns)
	return newPopup(p, false, func() []MenuItem { return agentMenu(p, p.vpns) }), p, h
}

func TestPopupKeyboard(t *testing.T) {
	m, _, _ := samplePopup(t, 1)
	m.render(1, 2000)
	m.step(1)
	if m.current != menuShow || !m.keys {
		t.Fatal(m.current)
	}
	m.step(-1) // vom ersten zum letzten
	if m.current != menuVPN {
		t.Fatal(m.current)
	}
	if id, end := m.pick(); id != 0 || end || m.open != menuVPN {
		t.Fatal("VPN klappt auf", id, end, m.open)
	}
	m.render(1, 2000)
	m.step(1)
	m.step(1)
	if m.current != menuStop {
		t.Fatal("die Zeile mit der Dauer lässt sich nicht wählen", m.current)
	}
	if id, end := m.pick(); id != menuStop || !end {
		t.Fatal(id, end)
	}
	if m.expand(false); m.current != menuVPN || m.open != 0 {
		t.Fatal("links geht zurück", m.current, m.open)
	}
	m.render(1, 2000)
	m.letter('h')
	if sectionOf(m.current) != "hardware" {
		t.Fatal(m.current)
	}
}

func TestPopupMouseAndSmallScreens(t *testing.T) {
	m, _, _ := samplePopup(t, 2)
	for _, scale := range []float64{1, 1.25, 2} {
		img := m.render(scale, 2000)
		for _, r := range m.rows {
			if !r.usable() {
				continue
			}
			m.moved(int((r.y + r.h/2) * scale))
			if m.current != r.item.ID {
				t.Fatal(scale, r.item, m.current)
			}
		}
		if m.moved(int(10 * scale)); m.current != 0 || m.hidden != 0 {
			t.Fatal("im Kopf ist nichts zu wählen")
		}
		if img.Rect.Dx() > int(popMaxW*scale)+1 {
			t.Fatal("zu breit")
		}
	}
	if img := m.render(1, 440); img.Rect.Dy() > 440 || m.hidden != 0 || m.rows[0].h >= popRowH {
		t.Fatal("wird flacher", img.Rect, m.hidden)
	}
	img := m.render(1, 260)
	if img.Rect.Dy() > 260 || m.hidden == 0 {
		t.Fatal("dann wird gescrollt", img.Rect, m.hidden)
	}
	m.step(-1)
	m.render(1, 260)
	if m.scroll != m.hidden {
		t.Fatal("die gewählte Zeile ist zu sehen", m.scroll, m.hidden)
	}
	if m.moved(250); m.current != menuStopAll {
		t.Fatal("die letzte Zeile liegt unten", m.current)
	}
}

func TestPopupStaysOnTheScreen(t *testing.T) {
	for _, c := range [][4]int{{1900, 1070, 1640, 570}, {100, 10, 100, 10}, {1900, 5, 1640, 8}, {-1000, 1070, 8, 570}} {
		if x, y := popupPlace(c[0], c[1], 260, 500, 8, 8, 1912, 1072); x != c[2] || y != c[3] {
			t.Error(c, x, y)
		}
	}
}

func TestInventoryFromTheMenu(t *testing.T) {
	m, p, h := samplePopup(t, 0)
	m.render(1, 2000)
	m.current = menuInventory
	if id, end := m.pick(); id != menuInventory || end {
		t.Fatal("bleibt offen und zeigt den Stand", id, end)
	}
	answer, state := `{"ok":true}`, ""
	p.client = &agentClient{dial: func() (net.Conn, error) {
		here, there := net.Pipe()
		go func() {
			var in struct{ Op string }
			reader := json.NewDecoder(there)
			for reader.Decode(&in) == nil {
				out := state
				if in.Op == "inventory" {
					out = answer
				}
				fmt.Fprintln(there, out)
			}
		}()
		return here, nil
	}}
	settle := func(done func() bool) {
		t.Helper()
		for !done() {
			select {
			case f := <-h.posts:
				f()
			case <-time.After(5 * time.Second):
				t.Fatal("kein neuer Stand")
			}
		}
	}
	const running, idle = `{"sections":["device"],"online":true,"inventoryRunning":true,"inventory":"2026-01-05T08:10:00Z"}`, `{"sections":["device"],"online":true,"inventory":"%s"}`
	state = running
	p.takeInventory()
	if item := agentMenu(p, nil)[2]; !item.Disabled || item.Label != "Inventarisierung läuft …" {
		t.Fatal(item)
	}
	settle(func() bool { return p.asked != nil && p.asked.seen })
	if len(h.told) > 0 {
		t.Fatal(h.told)
	}
	state = fmt.Sprintf(idle, "2026-01-05T08:20:00Z")
	p.refresh()
	settle(func() bool { return len(h.told) == 1 })
	if h.told[0] != "Die Inventarisierung ist fertig." || p.asked != nil {
		t.Fatal(h.told)
	}
	answer = `{"ok":false,"error":"wait"}`
	p.takeInventory()
	settle(func() bool { return len(h.told) == 2 && !p.state.InventoryRunning })
	if h.told[1] != "Bitte eine Minute warten." || p.asked != nil {
		t.Fatal(h.told)
	}
}

// Mit BASTION_UI_OUT=<Ordner> entstehen Bilder zum Ansehen.
func TestPopupLooks(t *testing.T) {
	for _, light := range []bool{false, true} {
		m, p, _ := samplePopup(t, 1)
		p.light = light
		m.light, m.look = light, look(light, "")
		m.render(2, 2000)
		m.current = menuInventory
		if light {
			m.open = menuVPN
		}
		img := m.render(2, 2000)
		if out := os.Getenv("BASTION_UI_OUT"); out != "" {
			f, _ := os.Create(filepath.Join(out, fmt.Sprintf("menu-%v.png", light)))
			_ = png.Encode(f, img)
			f.Close()
		}
	}
}
