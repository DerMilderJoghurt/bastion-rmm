package main

import (
	"bufio"
	"encoding/json"
	"errors"
	"fmt"
	"image/png"
	"net"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"
)

const sampleHome = `{"ok":true,"quiet":null,"home":{"lights":[{"key":"backup","state":"ok","code":"good","at":"2026-12-28T21:05:00Z"},{"key":"antivirus","state":"ok","code":"good","value":"Microsoft Defender"},
{"key":"updates","state":"warn","code":"pending","value":"3"},{"key":"disk","state":"ok","code":"good","value":"312000000000"},{"key":"neu","state":"ok","code":"good"}],
"notes":[{"id":"n1","title":"Wartung am Samstag","text":"Der Server ist am Samstag von 8 bis 12 Uhr nicht erreichbar.\nBitte speichern Sie Ihre Arbeit am Freitag.","level":"warn","fromUtc":"2026-12-28T08:00:00Z"}],
"links":[{"id":"l1","label":"Hilfe und Anleitungen","url":"https://hilfe.example.com"},{"id":"l2","label":"Support anrufen","url":"tel:+4900000"},{"id":"l3","label":"Falsch","url":"file:///etc/passwd"}],
"report":true,"photo":true,"restart":{"planned":null,"mine":false,"needed":true},"quiet":true}}`

func homePanel(t *testing.T) (*Panel, *fakeHost, func() []string) {
	p, h := samplePanel(t)
	p.state.Sections, p.state.Online = []string{"home", "device", "chat"}, true
	p.section, p.blink = "home", 0
	var gate sync.Mutex
	var asked []string
	p.client.dial = func() (net.Conn, error) {
		a, b := net.Pipe()
		go func() {
			in := bufio.NewReader(b)
			for {
				line, err := in.ReadString('\n')
				if err != nil {
					return
				}
				var r struct{ Op, ID, Text string }
				_ = json.Unmarshal([]byte(line), &r)
				gate.Lock()
				asked = append(asked, strings.TrimSpace(r.Op+" "+r.ID+" "+r.Text))
				gate.Unlock()
				if r.Op == "home" {
					fmt.Fprintln(b, strings.ReplaceAll(sampleHome, "\n", ""))
				} else {
					fmt.Fprintln(b, `{"ok":true}`)
				}
			}
		}()
		return a, nil
	}
	return p, h, func() []string { gate.Lock(); defer gate.Unlock(); return slices.Clone(asked) }
}

func (p *Panel) picture2(t *testing.T, name string) {
	img := p.render(1590, 1500, 1.5)
	if out := os.Getenv("BASTION_UI_OUT"); out != "" {
		f, _ := os.Create(filepath.Join(out, name))
		_ = png.Encode(f, img)
		f.Close()
	}
}

func TestHome(t *testing.T) {
	p, h, asked := homePanel(t)
	if p.firstSection() != "home" {
		t.Fatal(p.firstSection())
	}
	go p.loadHome()
	p.until(t, h, func() bool { return p.home.view != nil })
	p.picture2(t, "home.png")
	var opened []string
	p.web = func(url string) error { opened = append(opened, url); return nil }
	p.clickOn(t, "home-link-l1")
	p.clickOn(t, "home-link-l3")
	if len(opened) != 1 || opened[0] != "https://hilfe.example.com" {
		t.Fatal(opened)
	}
	p.scroll["home"] = 400
	p.light, p.look = true, look(true, "")
	p.picture2(t, "home-unten.png")
	p.clickOn(t, "home-quiet-2")
	p.until(t, h, func() bool { return slices.Contains(asked(), "quiet 120") })
	at := restartTimes(time.Now())[0]
	p.render(1590, 1500, 1.5)
	p.clickOn(t, "home-restart-"+at.Format("02-15"))
	p.until(t, h, func() bool { return slices.Contains(asked(), "restartplan "+at.UTC().Format(time.RFC3339)) })
}

func TestReport(t *testing.T) {
	p, h, asked := homePanel(t)
	go p.loadHome()
	p.until(t, h, func() bool { return p.home.view != nil })
	p.render(1590, 1500, 1.5)
	p.clickOn(t, "home-report")
	for _, r := range "Der Drucker druckt nicht" {
		p.typed(r)
	}
	p.render(1590, 1500, 1.5)
	p.shoot = func() ([]byte, error) { return nil, errors.New("geht nicht") }
	p.clickOn(t, "home-photo")
	p.until(t, h, func() bool { return !p.home.taking })
	if p.home.photo != nil || p.toast == "" || !p.home.writing {
		t.Fatal("ohne Foto geht es weiter")
	}
	p.shoot = func() ([]byte, error) { return testPicture(1600, 900), nil }
	p.render(1590, 1500, 1.5)
	p.clickOn(t, "home-photo")
	p.until(t, h, func() bool { return !p.home.taking })
	p.picture2(t, "home-foto.png")
	if p.home.small == nil {
		t.Fatal("Vorschau fehlt")
	}
	p.clickOn(t, "home-photo-off")
	p.render(1590, 1500, 1.5)
	p.clickOn(t, "home-send")
	p.until(t, h, func() bool { return !p.home.sending })
	list := asked()
	i := slices.IndexFunc(list, func(s string) bool {
		return strings.HasPrefix(s, "chatsend ") && strings.HasSuffix(s, "Der Drucker druckt nicht")
	})
	if i < 0 || !slices.Contains(list[i:], "report") || slices.ContainsFunc(list, func(s string) bool { return strings.HasPrefix(s, "chatfile") }) {
		t.Fatal(list)
	}
	if p.home.writing || p.search[homeField] != "" {
		t.Fatal("der Text muss weg sein")
	}
}

func TestNotes(t *testing.T) {
	p, h, _ := homePanel(t)
	p.section = "device"
	soon := time.Now().Add(time.Hour)
	p.home.view, p.home.quiet = &homeView{Notes: []homeNote{{ID: "a", Title: "Eins"}}}, &soon
	if p.newNotes(); len(h.told) != 0 {
		t.Fatal("Bitte nicht stören")
	}
	p.home.quiet = nil
	p.newNotes()
	p.newNotes()
	if len(h.told) != 1 || h.told[0] != "Eins" || p.home.unread() != 1 {
		t.Fatal(h.told, p.home.unread())
	}
	p.section = "home"
	p.newNotes()
	p.home.known = nil // neu gestartet
	p.section = "device"
	if p.newNotes(); len(h.told) != 1 || p.home.unread() != 0 {
		t.Fatal(h.told, p.home.unread())
	}
}

func TestRestartTimes(t *testing.T) {
	got := restartTimes(time.Date(2026, 12, 31, 17, 50, 0, 0, time.Local))
	if len(got) != 4 || got[0].Hour() != 22 || got[1].Day() != 1 || got[1].Hour() != 7 {
		t.Fatal(got)
	}
}
