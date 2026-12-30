package main

import (
	"image"
	"image/png"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestQuestionSaysWhatHappens(t *testing.T) {
	q := &remoteQuestion{ID: "1", User: "Erika Muster", Left: 30000, Total: 30000}
	state := remoteState{Ask: q, Company: "Beispiel GmbH", Color: "#1f6feb"}
	u := &remoteUser{light: true}
	v := u.question(state, 21*time.Second)
	if v.Title != "Beispiel GmbH" || !strings.Contains(v.Text, "Erika Muster") || v.Step != "Wird in 21 Sekunden automatisch abgelehnt" || v.Progress < 0.69 || v.Progress > 0.71 {
		t.Fatal(v.Title, v.Text, v.Step, v.Progress)
	}
	if v.Buttons[0].Label != "Ablehnen" || v.Buttons[1].Label != "Annehmen" {
		t.Fatal(v.Buttons)
	}
	save(t, "remote-frage", render(v, Pointer{Hover: hitNone, Focus: v.Focus, Progress: v.Progress}, 2, true).Image)

	q.Connect, q.ViewOnly = true, true
	if v = u.question(state, 900*time.Millisecond); v.Step != "Wird in 1 Sekunde automatisch verbunden" || !strings.Contains(v.Note, "nichts bedienen") {
		t.Fatal(v.Step, v.Note)
	}
	u.english = true
	if v = u.question(state, 5*time.Second); v.Step != "Will connect automatically in 5 seconds" || v.Buttons[1].Label != "Accept" {
		t.Fatal(v.Step, v.Buttons)
	}
	// Abgelaufen oder ohne Dauer: der Balken bleibt im Rahmen.
	q.Total = 0
	if v = u.question(state, -time.Second); v.Progress != 0 {
		t.Fatal(v.Progress)
	}
}

func TestDuration(t *testing.T) {
	for d, want := range map[time.Duration]string{-time.Second: "0:00 min", 9 * time.Second: "0:09 min", 754 * time.Second: "12:34 min", 3847 * time.Second: "1:04:07 h"} {
		if got := duration(d); got != want {
			t.Error(d, got, want)
		}
	}
}

func TestNoticeStates(t *testing.T) {
	since := time.Date(2026, 1, 1, 9, 30, 0, 0, time.Local)
	n := &notice{u: &remoteUser{light: true}, state: remoteState{Company: "Beispiel GmbH", Color: "#1f6feb", Visits: []remoteVisit{
		{ID: "1", User: "Erika Muster", Since: since}, {ID: "2", User: strings.Repeat("Sehr langer Name ", 6), Since: since, ViewOnly: true}}}}
	none := Pointer{Hover: hitNone}
	for _, scale := range []float64{1, 1.5, 2} {
		n.folded, n.ended = false, false
		open := n.draw(none, scale, false)
		if len(open.Buttons) != 1 || open.Close.Empty() || !open.Buttons[0].In(open.Image.Bounds()) || open.Buttons[0].Overlaps(open.Close) {
			t.Fatal(scale, "Knöpfe liegen falsch", open.Buttons, open.Close)
		}
		if scale == 2 {
			save(t, "remote-meldung", open.Image)
		}
		n.folded = true
		tab := n.draw(none, scale, false)
		if !n.atEdge() || tab.Image.Bounds().Dx() >= open.Image.Bounds().Dx()/4 || tab.Buttons[0] != tab.Image.Bounds() {
			t.Fatal(scale, "Reiter", tab.Image.Bounds(), tab.Buttons)
		}
		// Zum Schluss erscheint die Meldung wieder ganz, aber ohne Knopf.
		n.ended = true
		if end := n.draw(none, scale, false); n.atEdge() || len(end.Buttons) != 0 || end.Image.Bounds().Dx() != open.Image.Bounds().Dx() {
			t.Fatal(scale, "Ende", end.Buttons)
		}
	}
}

func TestNoticeSaysWhatTheTechnicianDoes(t *testing.T) {
	visit := remoteVisit{ID: "1", User: "Erika Muster", Since: time.Now(), Recording: true, Locked: true, Code: "012345"}
	for _, english := range []bool{false, true} {
		n := &notice{u: &remoteUser{light: true, english: english}, state: remoteState{Visits: []remoteVisit{visit}}}
		full := n.draw(Pointer{Hover: hitNone}, 2, false)
		save(t, "remote-meldung-aufnahme", full.Image)
		n.state.Visits = []remoteVisit{{ID: "1", User: "Erika Muster", Since: visit.Since}}
		if plain := n.draw(Pointer{Hover: hitNone}, 2, false); full.Image.Bounds().Dy()-plain.Image.Bounds().Dy() != 4*2*noticeLine {
			t.Error("Vier Zeilen fehlen", full.Image.Bounds(), plain.Image.Bounds())
		}
		if !full.Buttons[0].In(full.Image.Bounds()) {
			t.Error("„Beenden“ liegt außerhalb")
		}
	}
	if lines := (&remoteUser{}).lines(visit); lines[3].text != "Sicherheitscode 012 345" {
		t.Error(lines)
	}
}

func save(t *testing.T, name string, img image.Image) {
	if out := os.Getenv("BASTION_UI_OUT"); out != "" {
		f, err := os.Create(filepath.Join(out, name+".png"))
		if err != nil {
			t.Fatal(err)
		}
		defer f.Close()
		_ = png.Encode(f, img)
	}
}
