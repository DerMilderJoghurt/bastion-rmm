package main

import (
	"image"
	"strings"
	"testing"
	"time"
)

func TestRestartSaysWhatHappens(t *testing.T) {
	logo := image.NewRGBA(image.Rect(0, 0, 64, 64))
	for i := range logo.Pix {
		logo.Pix[i] = 0x60 | uint8(i%4/3*0xff)
	}
	midday := time.Date(2027, 1, 12, 12, 0, 0, 0, time.Local)
	s := restartState{ID: "1", More: 2, Every: 60, Asks: 3, End: midday.Add(210 * time.Minute).UnixMilli(), Left: 1800000, Total: 1800000, Company: "Muster IT", Color: "#2563eb"}
	u := &restarter{light: true, now: func() time.Time { return midday }}
	v := u.view(s, 12*time.Minute)
	if v.Title != "Muster IT" || v.Buttons[0].Label != "Um 1 Stunde verschieben" || v.Buttons[1].Label != "Jetzt neu starten" || v.Note != "0 von 3 Mal verschoben. Ihr Computer startet spätestens um 15:30 Uhr von selbst neu." || v.Step != "Wird in 12 Minuten automatisch verschoben" {
		t.Fatal(v.Title, v.Buttons, v.Note, v.Step)
	}
	// Weder die Eingabetaste noch Esc dürfen das Gerät neu starten.
	if v.Focus != hitNone || v.careful() != hitNone || v.Cancel != hitNone {
		t.Fatal(v.Focus, v.careful(), v.Cancel)
	}
	none := Pointer{Hover: hitNone, Focus: hitNone}
	draw := func(name string, v View) {
		none.Progress = v.Progress
		for _, scale := range []float64{1, 1.5, 2} {
			pic := render(v, none, scale, true)
			if len(pic.Buttons) != 2 || pic.Buttons[0].Overlaps(pic.Buttons[1]) || !pic.Close.Empty() {
				t.Fatal(name, scale, pic.Buttons, pic.Close)
			}
			for _, b := range pic.Buttons {
				if !b.In(pic.Image.Bounds()) {
					t.Fatal(name, scale, "Knopf ragt hinaus", b)
				}
			}
			if scale == 2 {
				save(t, name, pic.Image)
			}
		}
	}
	draw("neustart-verschieben", v)
	if !strings.Contains(v.Text, "Updates wurden installiert und benötigen einen Neustart") {
		t.Fatal(v.Text)
	}

	s.More, s.Every, s.End = 1, 120, midday.Add(14*time.Hour+30*time.Minute).UnixMilli()
	if v = u.view(s, 30*time.Minute); v.Note != "1 von 3 Mal verschoben. Ihr Computer startet spätestens am 13.01. um 02:30 Uhr von selbst neu." || v.Buttons[0].Label != "Um 2 Stunden verschieben" {
		t.Fatal(v.Note, v.Buttons)
	}
	draw("neustart-morgen", v)

	s.More, s.Every, s.End = 0, 240, midday.Add(270*time.Minute).UnixMilli()
	if v = u.view(s, 90*time.Second); !strings.HasPrefix(v.Note, "2 von 3 Mal verschoben. ") || v.Buttons[0].Label != "Um 4 Stunden verschieben" || v.Step != "Wird in 90 Sekunden automatisch verschoben" {
		t.Fatal(v.Note, v.Buttons, v.Step)
	}
	draw("neustart-letztes-mal", v)

	// Ab Agent 0.95.1 steht die Uhrzeit am Knopf, auch wenn die Frage schon eine Weile offen ist.
	s.Next = midday.Add(4 * time.Hour).UnixMilli()
	if v = u.view(s, 90*time.Second); v.Buttons[0].Label != "Bis 16:00 Uhr verschieben" {
		t.Fatal(v.Buttons)
	}
	draw("neustart-uhrzeit", v)
	s.Next = midday.Add(14*time.Hour + 30*time.Minute).UnixMilli()
	if v = u.view(s, 90*time.Second); v.Buttons[0].Label != "Bis 02:30 Uhr verschieben" {
		t.Fatal(v.Buttons)
	}
	u.english = true
	if v = u.view(s, 90*time.Second); v.Buttons[0].Label != "Postpone until 02:30" {
		t.Fatal(v.Buttons)
	}
	u.english, s.Next = false, 0

	s.Due, s.End = true, midday.Add(28*time.Minute).UnixMilli()
	if v = u.view(s, 28*time.Minute); v.Step != "Neustart in 28 Minuten" || v.Buttons[0].Label != "OK" || !strings.Contains(v.Text, "startet um 12:28 Uhr von selbst neu") || v.Note != "3 von 3 Mal verschoben." {
		t.Fatal(v.Step, v.Buttons, v.Text)
	}
	draw("neustart-vorwarnung", v)
	s.Total = 300000
	draw("neustart-vorwarnung-5", u.view(s, 5*time.Minute))
	s.Total = 60000
	if v = u.view(s, 57*time.Second); v.Heading != "Ihr Computer startet gleich neu" || v.Step != "Neustart in 57 Sekunden" {
		t.Fatal(v.Heading, v.Step)
	}
	draw("neustart-vorwarnung-1", v)

	s.Asks, s.End = 2, midday.Add(14*time.Hour+30*time.Minute).UnixMilli()
	s.Due, s.Every, s.More, u.english, u.light, u.logo = false, 15, 1, true, false, logo
	if v = u.view(s, time.Second); v.Buttons[0].Label != "Postpone by 15 minutes" || v.Step != "Will be postponed automatically in 1 second" || v.Note != "Postponed 0 of 2 times. Your computer will restart by itself on 13 January at 02:30 at the latest." {
		t.Fatal(v.Buttons, v.Step, v.Note)
	}
	draw("neustart-englisch-dunkel", v)

	// Aus einem Job geht es nicht um Updates, und das Gerät kann auch herunterfahren.
	s.ForJob, u.english, u.light, u.logo = true, false, true, nil
	if v = u.view(s, 90*time.Second); v.Heading != "Ihr Computer soll neu starten" || strings.Contains(v.Text, "Updates") || !strings.Contains(v.Note, "startet spätestens") {
		t.Fatal(v.Heading, v.Text, v.Note)
	}
	draw("job-neustart-verschieben", v)
	s.Off, s.Due = true, true
	if v = u.view(s, 5*time.Minute); v.Heading != "Ihr Computer fährt bald herunter" || v.Buttons[1].Label != "Jetzt herunterfahren" || v.Step != "Herunterfahren in 5 Minuten" {
		t.Fatal(v.Heading, v.Buttons, v.Step)
	}
	draw("job-herunterfahren-vorwarnung", v)
	u.english = true
	if v = u.view(s, 30*time.Second); v.Heading != "Your computer is about to shut down" || strings.Contains(v.Text, "restart") {
		t.Fatal(v.Heading, v.Text)
	}
	if v = u.view(restartState{Due: true}, -time.Second); v.Progress != 0 {
		t.Fatal(v.Progress)
	}
}
