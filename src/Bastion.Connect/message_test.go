package main

import (
	"image"
	"strings"
	"testing"
	"time"
)

func TestMessage(t *testing.T) {
	logo := image.NewRGBA(image.Rect(0, 0, 40, 20))
	for i := range logo.Pix {
		logo.Pix[i] = 0x60 | uint8(i%4/3*0xff)
	}
	short := message{ID: "1", Title: "Wartung heute Abend", Text: "Guten Tag,\n\nder Server wird heute um 18 Uhr neu gestartet. Bitte speichern Sie Ihre Arbeit vorher.\n\nVielen Dank!", Author: "Alex Beispiel",
		Reply: true, At: time.Now(), Company: "Muster IT", Color: "#2563eb"}
	long := short
	long.Text, long.Total, long.Left = strings.Repeat("Eine Zeile mit etwas Text, die umbrochen werden muss, weil sie nicht in das Fenster passt.\n", 40), 60000, 42000
	for _, scale := range []float64{1, 1.5, 2} {
		u := &messenger{light: scale == 2, logo: logo}
		none := Pointer{Hover: hitNone, Focus: hitNone}
		pic := render(u.view(short, 0), none, scale, false)
		if len(pic.Buttons) != 2 || !pic.Close.Empty() || !pic.Thumb.Empty() {
			t.Fatal(scale, "kurz", pic.Buttons, pic.Close, pic.Thumb)
		}
		scrolled := render(u.view(long, 42*time.Second), none, scale, false)
		if height := float64(scrolled.Image.Bounds().Dy()) / scale; scrolled.Thumb.Empty() || height > 520 {
			t.Fatal(scale, "lang", scrolled.Thumb, height)
		}
		if scale == 2 {
			save(t, "nachricht-hell", pic.Image)
			save(t, "nachricht-lang", scrolled.Image)
			u.light = false
			save(t, "nachricht-dunkel", render(u.view(short, 0), none, scale, false).Image)
		}
	}
	short.Reply = false
	if v := (&messenger{}).view(short, 0); len(v.Buttons) != 1 || v.careful() != hitNone || v.Focus != hitNone {
		t.Fatal("ohne Antwort", v.Buttons)
	}
}

type stillSurface struct{}

func (stillSurface) invalidate() {}
func (stillSurface) place(bool)  {}
func (stillSurface) animate()    {}
func (stillSurface) wake()       {}
func (stillSurface) front()      {}

// Tasten bestätigen nichts, solange niemand einen Knopf gewählt hat, und ein langer Text lässt sich bis zum Ende schieben.
func TestMessageKeysAndScroll(t *testing.T) {
	u := &messenger{}
	w := startWindow(u.view(message{ID: "1", Title: "Hallo", Text: strings.Repeat("Zeile\n", 60), At: time.Now(), Reply: true}, 0))
	w.surface = stillSurface{}
	w.redraw()
	for _, k := range []key{keyEnter, keyEscape, keyEnter} {
		w.key(k)
	}
	if len(w.clicks) != 0 {
		t.Fatal("aus Versehen bestätigt")
	}
	w.key(keyDown)
	if w.pointer.Scroll != uiLine {
		t.Fatal("Pfeiltaste", w.pointer.Scroll)
	}
	w.wheel(-1000)
	if w.pointer.Scroll != w.pic.Hidden || w.pic.Hidden <= 0 {
		t.Fatal("Mausrad", w.pointer.Scroll, w.pic.Hidden)
	}
	// Am Griff ganz nach oben ziehen, danach loslassen: Das ist kein Klick.
	grip := w.pic.Thumb
	w.down(grip.Min.X+2, grip.Min.Y+2)
	w.moved(grip.Min.X+2, -500)
	w.up(grip.Min.X+2, -500)
	if w.pointer.Scroll != 0 || len(w.clicks) != 0 {
		t.Fatal("Griff", w.pointer.Scroll, len(w.clicks))
	}
	w.key(keyNext)
	w.key(keyNext)
	w.key(keyEnter)
	if button := <-w.clicks; button != 1 {
		t.Fatal("OK mit der Tastatur", button)
	}
}
