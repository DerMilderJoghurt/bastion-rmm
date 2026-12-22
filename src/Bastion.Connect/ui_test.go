package main

import (
	"encoding/base64"
	"errors"
	"fmt"
	"image"
	"image/png"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func allViews() map[string]View {
	s := Server{URL: "https://rmm.example.de"}
	return map[string]View{
		"start": startView(s, ""), "update": startView(s, "0.9.0"), "repair": startView(s, version),
		"progress": progressView(appName+" wird installiert", .6, "Links werden eingerichtet"), "installed": installedView(s),
		"remove": removeView(), "removed": removedView(), "error": errorView("Verbindung nicht möglich", errors.New(strings.Repeat("Ein langer Grund. ", 12))),
		"ask":  Question{"technik", "VPN ins Agent-Netzwerk", "SRV-01"}.view(),
		"long": Question{strings.Repeat("x", 90), "RDP", strings.Repeat("LANGER-NAME-", 9)}.view(),
	}
}

// Mit BASTION_UI_OUT=<Ordner> entstehen Bilder aller Fenster zum Ansehen.
func TestWindowsFitTheirContent(t *testing.T) {
	out := os.Getenv("BASTION_UI_OUT")
	for name, v := range allViews() {
		for _, scale := range []float64{1, 1.25, 1.5, 2} {
			pic := render(v, Pointer{Hover: hitNone, Focus: v.Focus, Progress: v.Progress}, scale, true)
			b := pic.Image.Bounds()
			if len(pic.Buttons) != len(v.Buttons) || (v.Cancel >= 0) == pic.Close.Empty() {
				t.Fatal(name, "Knöpfe fehlen")
			}
			for i, r := range pic.Buttons {
				if !r.In(b) || pic.hit((r.Min.X+r.Max.X)/2, (r.Min.Y+r.Max.Y)/2) != i || (i > 0 && r.Overlaps(pic.Buttons[i-1])) {
					t.Fatal(name, scale, "Knopf liegt falsch", r)
				}
			}
			// Text bleibt im Fenster: Der Rand neben dem Inhalt ist leer.
			for y := pic.Bar; y < b.Max.Y-2; y++ {
				if x := b.Max.X - int(20*scale); pic.Image.RGBAAt(x, y) != colApp {
					t.Fatal(name, scale, "ragt hinaus bei Zeile", y)
				}
			}
			if out != "" && scale != 1.25 {
				f, _ := os.Create(filepath.Join(out, fmt.Sprintf("%s-%v.png", name, scale)))
				_ = png.Encode(f, pic.Image)
				f.Close()
			}
		}
	}
}

func TestQuestionNeedsAUser(t *testing.T) {
	enc := func(s string) string { return base64.StdEncoding.EncodeToString([]byte(s)) }
	if q, err := questionFromArg(enc(`{"user":"technik","label":"RDP","device":"SRV-01"}`)); err != nil || q.Device != "SRV-01" {
		t.Fatal(q, err)
	}
	for _, bad := range []string{"", "%", enc("{}"), enc("kaputt")} {
		if _, err := questionFromArg(bad); err == nil {
			t.Fatal(bad)
		}
	}
	// Ohne Hinsehen mit Eingabe oder Esc bestätigt niemand.
	if v := (Question{User: "x"}).view(); v.Buttons[v.Focus].Primary || v.Buttons[v.Cancel].Primary {
		t.Fatal("Vorgabe muss „Nicht erlauben“ sein")
	}
}

func someVPNs(n int) (out []OpenVPN) {
	for i := range n {
		s := OpenVPN{i, VpnStatus{Device: fmt.Sprintf("SRV-%02d", i+1), Mode: "device", Address: fmt.Sprintf("198.18.%d.7", i+3), Since: time.Date(2026, 1, 5, 9, 10+i, 0, 0, time.Local)}}
		if i%2 == 1 {
			s.Mode, s.Routes = "network", []Route{{"192.168.1.0/24", "198.18.140.0/24"}, {"10.20.0.0/24", "10.20.0.0/24"}, {"10.21.0.0/24", "10.21.0.0/24"}, {"10.22.0.0/24", "10.22.0.0/24"}}
		}
		if i == 2 {
			s.Device, s.Address = strings.Repeat("LANGER-NAME-", 6), ""
		}
		out = append(out, s)
	}
	return out
}

func TestTrayListButtons(t *testing.T) {
	for _, n := range []int{1, 2, 3, maxVPNs} {
		for _, scale := range []float64{1, 1.5, 2} {
			list := someVPNs(n)
			pic := renderTray(list, 0, Pointer{Hover: 0, Focus: 1, Keyboard: true}, scale, true)
			for i, r := range pic.Buttons {
				if r.Empty() {
					if list[i/2].Address != "" || i != trayCopy(i/2) {
						t.Fatal("Knopf fehlt", n, i)
					}
				} else if !r.In(pic.Image.Bounds()) || pic.hit((r.Min.X+r.Max.X)/2, (r.Min.Y+r.Max.Y)/2) != i {
					t.Fatal("Knopf liegt falsch", n, i, r)
				}
			}
			if (len(pic.Buttons) == trayStopAll(n)+1) != (n > 1) || float64(pic.Image.Bounds().Dy())/scale > 760 {
				t.Fatal(n, len(pic.Buttons), pic.Image.Bounds())
			}
			if out := os.Getenv("BASTION_UI_OUT"); out != "" && scale == 2 {
				f, _ := os.Create(filepath.Join(out, fmt.Sprintf("tray-%d.png", n)))
				_ = png.Encode(f, pic.Image)
				f.Close()
			}
		}
	}
}

// Mit BASTION_ICON_OUT=winres entstehen die Bilder für das Programmsymbol neu. Danach:
// go-winres make --in winres/winres.json --arch amd64 --out rsrc
func TestIcon(t *testing.T) {
	for _, size := range []int{16, 20, 24, 32, 48, 256} {
		c := &canvas{image.NewRGBA(image.Rect(0, 0, size, size)), float64(size) / 32}
		c.logo(0, 0, 32)
		if c.img.RGBAAt(size/2, size/8) != colLogo || c.img.RGBAAt(0, 0).A == 0xff {
			t.Fatal(size)
		}
		if out := os.Getenv("BASTION_ICON_OUT"); out != "" {
			f, _ := os.Create(filepath.Join(out, fmt.Sprintf("icon%d.png", size)))
			_ = png.Encode(f, c.img)
			f.Close()
		}
	}
}
