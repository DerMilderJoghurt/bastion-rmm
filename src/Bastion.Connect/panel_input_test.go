package main

import (
	"image/png"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func fieldPanel(t *testing.T, text string) (*Panel, *fakeHost) {
	p, h := samplePanel(t)
	p.section = "software"
	p.focusSearch()
	for _, r := range text {
		p.typed(r)
	}
	p.render(1000, 700, 1)
	return p, h
}

func (p *Panel) marked() string {
	from, to := p.input().selection()
	return string(p.input().text[from:to])
}

func TestInputShortcuts(t *testing.T) {
	p, h := fieldPanel(t, "alte Übersicht")
	p.shortcut('a', false)
	if p.shortcut('c', false); h.copied != "alte Übersicht" || p.search["software"] != "alte Übersicht" {
		t.Fatal(h.copied)
	}
	if p.shortcut('X', false); p.search["software"] != "" {
		t.Fatal(p.search)
	}
	p.shortcut('v', false)
	p.shortcut('v', false)
	if p.search["software"] != "alte Übersichtalte Übersicht" {
		t.Fatal(p.search)
	}
	p.shortcut('z', false)
	if p.search["software"] != "alte Übersicht" {
		t.Fatal(p.search)
	}
	p.shortcut('z', false)
	p.shortcut('z', false)
	p.shortcut('z', false) // das Getippte ist ein einziger Schritt
	p.shortcut('z', false)
	if p.search["software"] != "" {
		t.Fatal(p.search)
	}
	p.shortcut('z', true)
	if p.search["software"] != "alte Übersicht" {
		t.Fatal(p.search)
	}
	h.copied = " zwei\r\nZeilen\x00\t" + strings.Repeat("x", 500)
	p.shortcut('a', false)
	if p.shortcut('v', false); !strings.HasPrefix(p.search["software"], "zwei  Zeilen x") || len(p.search["software"]) != inputLimit {
		t.Fatal(p.search)
	}
	p.typing = false
	if p.shortcut('a', false) {
		t.Fatal("Strg+A ohne aktives Feld")
	}
}

func TestInputKeys(t *testing.T) {
	p, _ := fieldPanel(t, "eins zwei-drei")
	step := func(want string, op string, shift, word bool) {
		t.Helper()
		if p.edit(op, shift, word); p.marked() != want {
			t.Fatalf("%s: %q statt %q", op, p.marked(), want)
		}
	}
	step("i", "left", true, false)
	step("drei", "left", true, true)
	step("zwei-drei", "left", true, true)
	step("", "left", false, false)
	if p.input().caret != 5 {
		t.Fatal(p.input().caret)
	}
	step("zwei-drei", "end", true, false)
	p.typed('X') // ersetzt die Markierung
	p.edit("home", false, false)
	p.edit("delete", false, false)
	if p.search["software"] != "ins X" {
		t.Fatal(p.search)
	}
	p.edit("end", false, false)
	if p.edit("back", false, true); p.search["software"] != "ins " {
		t.Fatal(p.search)
	}
}

func TestInputMouse(t *testing.T) {
	p, h := fieldPanel(t, "eins zwei drei")
	at := func(n int) (int, int) {
		return int(p.fieldX + (&canvas{scale: 1}).width("eins zwei drei"[:n], false, 13)), p.fieldY - 17
	}
	drag := func(from, to int) {
		p.press(first(at(from)), p.fieldY-17, false)
		p.moved(at(to))
		p.released(at(to))
		p.clicks = 0
	}
	if drag(5, 9); p.marked() != "zwei" {
		t.Fatal(p.marked())
	}
	x, y := at(12)
	p.press(x, y, true)
	p.released(x, y)
	if p.marked() != "zwei dr" {
		t.Fatal("Umschalt und Klick: ", p.marked())
	}
	p.clicks = 0
	for i, want := range []string{"", "eins", "eins zwei drei"} {
		x, y := at(2)
		p.pressed(x, y)
		p.released(x, y)
		if p.marked() != want {
			t.Fatal(i, p.marked())
		}
	}
	if p.moved(x, y) || !p.beam {
		t.Fatal("kein Textzeiger")
	}
	// Rechtsklick in die Markierung lässt sie stehen.
	p.rightPressed(x, y)
	p.render(1000, 700, 1)
	p.clickOn(t, "menu-2")
	if h.copied != "eins zwei drei" || p.menu != nil || !p.typing {
		t.Fatal(h.copied)
	}
	p.rightPressed(x, y)
	p.render(1000, 700, 1)
	p.pressed(500, 500)
	p.released(500, 500)
	if p.menu != nil || !p.typing {
		t.Fatal("Klick daneben schließt nur das Menü")
	}
	p.rightPressed(x, y)
	if !p.escape() || p.menu != nil || !p.typing || !p.escape() || p.typing || p.escape() {
		t.Fatal("Esc")
	}
	// Mit den Treffern der Dateisuche geht es genauso.
	p.section, p.files = "search", fileSearch{query: "bericht", found: []foundFile{{path: "/home/erika/Bericht.pdf"}}}
	p.search["search"] = "bericht"
	p.render(1000, 700, 1)
	for _, hit := range p.hits {
		if hit.id == "file-0" {
			p.rightPressed(hit.r.Min.X+5, hit.r.Min.Y+5)
		}
	}
	if len(p.menu) != 4 {
		t.Fatal(p.menu)
	}
	img := p.render(1000, 700, 1)
	if out := os.Getenv("BASTION_UI_OUT"); out != "" {
		f, _ := os.Create(filepath.Join(out, "panel-menue.png"))
		_ = png.Encode(f, img)
		f.Close()
	}
	p.clickOn(t, "menu-0")
	if h.copied != "/home/erika/Bericht.pdf" {
		t.Fatal(h.copied)
	}
}

func first(x, _ int) int { return x }

func TestInputLongText(t *testing.T) {
	p, _ := fieldPanel(t, strings.Repeat("lang ", 30))
	if p.input().offset == 0 {
		t.Fatal("Schreibmarke außerhalb des Felds")
	}
	p.edit("home", false, false)
	p.render(1000, 700, 1)
	if p.input().offset != 0 || p.letterAt(int(p.fieldX)) != 0 {
		t.Fatal(p.input().offset)
	}
}
