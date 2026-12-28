package main

import (
	"bufio"
	"fmt"
	"image/png"
	"net"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"
)

func sampleKiosk() []KioskGroup {
	return []KioskGroup{{ID: "a", Name: "Büroprogramme", Remove: true, Items: []KioskItem{
		{ID: "winget:TheDocumentFoundation.LibreOffice", Name: "LibreOffice", Source: "WinGet", Version: "26.2.1", State: "running"},
		{ID: "winget:geeksoftwareGmbH.PDF24Creator", Name: "PDF24 Creator", Source: "WinGet", Installed: "11.29.0", Version: "11.30.1", State: "update"},
		{ID: "winget:Notepad++.Notepad++", Name: "Notepad++", Source: "WinGet", Installed: "8.9.2", State: "current"}}},
		{ID: "b", Name: "Werkzeuge", Items: []KioskItem{
			{ID: "winget:Bitwarden.Bitwarden", Name: "Bitwarden", Source: "WinGet", Version: "2026.12.0", State: "none", Message: "Die Installation ist gescheitert: Der Download war nicht erreichbar (0x80072ee7)."},
			{ID: "winget:Greenshot.Greenshot", Name: "Greenshot", Source: "WinGet", Installed: "1.3.312", State: "current"},
			{ID: "winget:Beispiel.Gesperrt", Name: "Ein Programm mit einem ausgesprochen langen Namen für die kleinste Fensterbreite", Source: "WinGet", State: "blocked"},
			{ID: "winget:VideoLAN.VLC", Name: "VLC media player", Source: "WinGet", State: "none"}}}}
}

func TestKiosk(t *testing.T) {
	p, h := samplePanel(t)
	p.state.Sections = []string{"device", "software", "kiosk"}
	p.section, p.kiosk.groups, p.kiosk.loaded = "kiosk", sampleKiosk(), true
	asked := make(chan string, 10)
	p.client.dial = func() (net.Conn, error) {
		a, b := net.Pipe()
		go func() {
			in := bufio.NewReader(b)
			for {
				line, err := in.ReadString('\n')
				if err != nil {
					return
				}
				asked <- line
				if strings.Contains(line, "kioskstart") {
					fmt.Fprintln(b, `{"ok":false,"error":"busy"}`)
				} else {
					fmt.Fprintln(b, `{"ok":true,"groups":[]}`)
				}
			}
		}()
		return a, nil
	}
	has := func(id string) bool { return slices.ContainsFunc(p.hits, func(h hit) bool { return h.id == id }) }
	out := os.Getenv("BASTION_UI_OUT")
	for _, light := range []bool{false, true} {
		p.light, p.english, p.look = light, light, look(light, "")
		img := p.render(1590, 1215, 1.5)
		if out != "" {
			f, _ := os.Create(filepath.Join(out, fmt.Sprintf("kiosk-%v.png", light)))
			_ = png.Encode(f, img)
			f.Close()
		}
	}
	img := p.render(int(panelMinW), int(panelMinH), 1)
	if out != "" {
		f, _ := os.Create(filepath.Join(out, "kiosk-klein.png"))
		_ = png.Encode(f, img)
		f.Close()
	}
	p.render(1000, 900, 1)
	// Deinstallieren nur, wo es erlaubt ist, und nicht bei Laufendem oder Gesperrtem.
	for id, want := range map[string]bool{"kiosk-remove-a-winget:Notepad++.Notepad++": true, "kiosk-remove-b-winget:Greenshot.Greenshot": false, "kiosk-update-a-winget:geeksoftwareGmbH.PDF24Creator": true,
		"kiosk-install-a-winget:TheDocumentFoundation.LibreOffice": false, "kiosk-install-b-winget:Beispiel.Gesperrt": false, "kiosk-install-b-winget:VideoLAN.VLC": true} {
		if has(id) != want {
			t.Errorf("%s: %v", id, !want)
		}
	}
	p.clickOn(t, "kiosk-filter-update")
	if has("kiosk-install-b-winget:VideoLAN.VLC") || !has("kiosk-update-a-winget:geeksoftwareGmbH.PDF24Creator") {
		t.Error("Filter wirkt nicht")
	}
	p.clickOn(t, "kiosk-filter-update")
	p.clickOn(t, "kiosk-group-a")
	if has("kiosk-remove-a-winget:Notepad++.Notepad++") {
		t.Error("Gruppe lässt sich nicht zuklappen")
	}
	p.clickOn(t, "kiosk-group-a")
	// Deinstallieren fragt zurück.
	p.clickOn(t, "kiosk-remove-a-winget:Notepad++.Notepad++")
	p.clickOn(t, "kiosk-no-a-winget:Notepad++.Notepad++")
	p.clickOn(t, "kiosk-remove-a-winget:Notepad++.Notepad++")
	if len(asked) != 0 {
		t.Fatal("ohne Rückfrage deinstalliert")
	}
	p.clickOn(t, "kiosk-yes-a-winget:Notepad++.Notepad++")
	if p.kiosk.groups[0].Items[2].State != "waiting" {
		t.Error("nicht als wartend gezeigt")
	}
	select {
	case line := <-asked:
		if !strings.Contains(line, `"text":"uninstall winget:Notepad++.Notepad++"`) || !strings.Contains(line, `"id":"a"`) {
			t.Error(line)
		}
	case <-time.After(5 * time.Second):
		t.Fatal("nichts gefragt")
	}
	(<-h.posts)()
	if p.toast != p.t("Es läuft gerade schon etwas. Bitte kurz warten.") {
		t.Error(p.toast)
	}
	(<-h.posts)()
	if len(p.kiosk.groups) != 0 {
		t.Error("Liste nicht neu geladen")
	}
	p.state.Online, p.kiosk.groups = false, sampleKiosk()
	p.render(1000, 900, 1)
	if has("kiosk-install-b-winget:VideoLAN.VLC") {
		t.Error("ohne Verbindung angeboten")
	}
}
