package main

import (
	"fmt"
	"path/filepath"
	"slices"
	"sort"
	"strconv"
	"strings"
	"time"
	"unicode"
)

// Eingabefelder und Rechtsklickmenü des Agent-Fensters (ab 1.10.0). Das Fenster zeichnet sich selbst, deshalb muss es auch das
// Markieren, Kopieren und Einfügen selbst können.

const inputLimit = 200

func (p *Panel) limit() int {
	if p.section == "chat" {
		return chatLimit
	}
	if p.section == "actions" {
		return 100
	}
	if p.section == "home" {
		return homeLimit
	}
	return inputLimit
}

type textState struct {
	text          []rune
	caret, anchor int // gleich = nichts markiert
}

type textInput struct {
	textState
	undo, redo []textState
	typed      bool    // zuletzt getippt: Weitere Zeichen gehören zum selben Schritt
	offset     float64 // so weit ist langer Text nach links geschoben
}

func (in *textInput) selection() (from, to int) {
	return min(in.caret, in.anchor), max(in.caret, in.anchor)
}

// input ist das Feld des offenen Bereichs. Sein Text steht in p.search, dort lesen ihn die Listen.
func (p *Panel) input() *textInput {
	in := p.inputs[p.field()]
	if in == nil || string(in.text) != p.search[p.field()] {
		text := []rune(p.search[p.field()])
		in = &textInput{textState: textState{text: text, caret: len(text), anchor: len(text)}}
		p.inputs[p.field()] = in
	}
	return in
}

// replace setzt etwas an die Stelle der Markierung.
func (p *Panel) replace(insert []rune, typing bool) {
	in := p.input()
	from, to := in.selection()
	if room := p.limit() - len(in.text) + to - from; len(insert) > room {
		insert = insert[:max(0, room)]
	}
	if from == to && len(insert) == 0 {
		return
	}
	if !typing || !in.typed || from != to {
		in.undo = append(in.undo, in.textState)
	}
	in.redo, in.typed = nil, typing
	in.text = slices.Concat(in.text[:from], insert, in.text[to:])
	in.caret, in.anchor = from+len(insert), from+len(insert)
	p.textChanged()
}

func (p *Panel) textChanged() {
	p.search[p.field()] = string(p.input0().text)
	if p.section == "actions" {
		p.actions.wrong = ""
	} else if p.section != "chat" && p.section != "home" {
		p.scroll[p.section] = 0
	} else if p.section == "chat" {
		p.tellTyping()
	}
	p.searchChanged()
	p.host.invalidate()
}

func (p *Panel) input0() *textInput { return p.inputs[p.field()] }

func (p *Panel) typed(r rune) {
	if p.typing && !unicode.IsControl(r) {
		p.menu = nil
		p.replace([]rune{r}, true)
	}
}

func (p *Panel) backspace() { p.edit("back", false, false) }

func wordChar(r rune) bool { return unicode.IsLetter(r) || unicode.IsDigit(r) || r == '_' }

// wordStep geht von at bis zum nächsten Wortanfang (1) oder zum Anfang des Wortes davor (-1).
func wordStep(text []rune, at, step int) int {
	if step < 0 {
		for at > 0 && !wordChar(text[at-1]) {
			at--
		}
		for at > 0 && wordChar(text[at-1]) {
			at--
		}
		return at
	}
	for at < len(text) && wordChar(text[at]) {
		at++
	}
	for at < len(text) && !wordChar(text[at]) {
		at++
	}
	return at
}

// edit führt eine Taste im Eingabefeld aus. false: Es ist kein Feld aktiv, die Taste hat dann ihre übliche Bedeutung.
func (p *Panel) edit(op string, extend, word bool) bool {
	if !p.typing || !p.searching() {
		if file := p.fileAt(p.tab); op == "copy" && file != nil {
			p.copy(file.path)
			return true
		}
		return false
	}
	in := p.input()
	from, to := in.selection()
	move := func(at int) {
		in.caret, in.typed = max(0, min(at, len(in.text))), false
		if !extend {
			in.anchor = in.caret
		}
	}
	back := func(list, other *[]textState) {
		if n := len(*list); n > 0 {
			*other = append(*other, in.textState)
			in.textState, in.typed = (*list)[n-1], false
			*list = (*list)[:n-1]
			p.textChanged()
		}
	}
	p.menu = nil
	switch op {
	case "left", "right":
		step := 1
		if op == "left" {
			step = -1
		}
		switch {
		case word:
			move(wordStep(in.text, in.caret, step))
		case from != to && !extend && step < 0:
			move(from)
		case from != to && !extend:
			move(to)
		default:
			move(in.caret + step)
		}
	case "home":
		move(0)
	case "end":
		move(len(in.text))
	case "all":
		in.anchor, in.caret, in.typed = 0, len(in.text), false
	case "back", "delete":
		if from == to {
			step := -1
			if op == "delete" {
				step = 1
			}
			if in.anchor = max(0, min(in.caret+step, len(in.text))); word {
				in.anchor = wordStep(in.text, in.caret, step)
			}
		}
		p.replace(nil, false)
	case "copy", "cut":
		if from != to && p.host.copyText(string(in.text[from:to])) && op == "cut" {
			p.replace(nil, false)
		}
	case "paste":
		section, field := p.section, p.field()
		text := func() {
			p.host.pasteText(func(text string) {
				if p.section == section && p.field() == field && p.typing {
					p.replace(oneLine(text), false)
				}
			})
		}
		if section == "chat" {
			p.pasteChat(text)
		} else {
			text()
		}
	case "undo":
		back(&in.undo, &in.redo)
	case "redo":
		back(&in.redo, &in.undo)
	}
	p.host.invalidate()
	return true
}

// oneLine macht aus eingefügtem Text eine Zeile.
func oneLine(text string) []rune {
	return []rune(strings.TrimSpace(strings.Map(func(r rune) rune {
		switch {
		case r == '\n' || r == '\r' || r == '\t':
			return ' '
		case unicode.IsControl(r) || r == unicode.ReplacementChar:
			return -1
		}
		return r
	}, text)))
}

// shortcut sind die üblichen Tasten mit Strg, auf dem Mac mit Command.
func (p *Panel) shortcut(r rune, shift bool) bool {
	op, ok := map[rune]string{'a': "all", 'c': "copy", 'x': "cut", 'v': "paste", 'z': "undo", 'y': "redo"}[unicode.ToLower(r)]
	if ok && op == "undo" && shift {
		op = "redo"
	}
	return ok && p.edit(op, false, false)
}

// escape schließt erst das Menü, dann das Feld. false: Es war nichts davon offen.
func (p *Panel) escape() bool {
	if p.viewer != nil {
		p.viewer = nil
		p.host.invalidate()
		return true
	}
	open := p.menu != nil || p.typing
	if p.menu != nil {
		p.menu = nil
	} else {
		p.typing = false
	}
	p.host.invalidate()
	return open
}

// ---- Maus ----

// letterAt ist die Stelle im Text unter dem Mauszeiger.
func (p *Panel) letterAt(x int) int {
	in, measure := p.input(), &canvas{scale: p.scale}
	at := float64(x)/p.scale - p.fieldX + in.offset
	return sort.Search(len(in.text), func(i int) bool {
		return at < (measure.width(string(in.text[:i]), false, 13)+measure.width(string(in.text[:i+1]), false, 13))/2
	})
}

func (p *Panel) pressField(x, y int, extend bool) {
	in, at := p.input(), p.letterAt(x)
	near := x-p.lastX < 5 && p.lastX-x < 5
	if p.clicks++; !near || time.Since(p.lastPress) > 450*time.Millisecond || extend {
		p.clicks = 1
	}
	p.lastPress, p.lastX = time.Now(), x
	in.typed = false
	switch {
	case p.clicks == 2:
		in.anchor, in.caret = at, at
		for in.anchor > 0 && wordChar(in.text[in.anchor-1]) {
			in.anchor--
		}
		for in.caret < len(in.text) && wordChar(in.text[in.caret]) {
			in.caret++
		}
	case p.clicks > 2:
		in.anchor, in.caret = 0, len(in.text)
	default:
		if in.caret = at; !extend {
			in.anchor = at
		}
	}
	p.typing, p.down = true, "search"
}

type menuItem struct {
	label, keys string
	off         bool
	act         func()
}

// rightPressed öffnet das Menü zu dem, was unter der Maus liegt.
func (p *Panel) rightPressed(x, y int) {
	p.menu, p.menuX, p.menuY = nil, float64(x)/p.scale, float64(y)/p.scale
	h := p.at(x, y)
	if h != nil && h.id == "search" {
		in, at := p.input(), p.letterAt(x)
		if from, to := in.selection(); !p.typing || at < from || at > to {
			in.caret, in.anchor = at, at
		}
		p.typing, p.tab = true, ""
		p.fieldMenu()
	} else if h != nil {
		if file := p.fileAt(h.id); file != nil {
			p.menu = []menuItem{
				{label: "Pfad kopieren", act: func() { p.copy(file.path) }},
				{label: "Namen kopieren", act: func() { p.copy(filepath.Base(file.path)) }},
				{label: "Ordner kopieren", act: func() { p.copy(filepath.Dir(file.path)) }},
				{label: "Im Ordner zeigen", act: func() { p.reveal(file.path) }},
			}
		}
	}
	p.hover = ""
	p.host.invalidate()
}

func (p *Panel) fieldMenu() {
	in := p.input()
	from, to := in.selection()
	control := "Strg+"
	if p.mac {
		control = "Cmd+"
	} else if p.english {
		control = "Ctrl+"
	}
	do := func(op string) func() { return func() { p.edit(op, false, false) } }
	p.menu = []menuItem{
		{"Rückgängig", control + "Z", len(in.undo) == 0, do("undo")},
		{"Ausschneiden", control + "X", from == to, do("cut")},
		{"Kopieren", control + "C", from == to, do("copy")},
		{"Einfügen", control + "V", false, do("paste")},
		{"Alles markieren", control + "A", len(in.text) == 0, do("all")},
	}
}

// menuKey ist die Menütaste der Tastatur.
func (p *Panel) menuKey() {
	if p.typing && p.searching() {
		p.menuX, p.menuY = p.fieldX, float64(p.fieldY)/p.scale
		p.fieldMenu()
		p.host.invalidate()
	}
}

func (p *Panel) copy(text string) {
	if p.host.copyText(text) {
		p.say(p.t("Kopiert"))
	}
}

// fileAt ist der Treffer zu einer anklickbaren Fläche.
func (p *Panel) fileAt(id string) *foundFile {
	number, ok := strings.CutPrefix(id, "file-")
	if !ok {
		number, ok = strings.CutPrefix(id, "copy-")
	}
	if i, err := strconv.Atoi(number); ok && err == nil && p.section == "search" && i < len(p.files.found) {
		file := p.files.found[i]
		return &file
	}
	return nil
}

// ---- Zeichnen ----

func (p *Panel) searchBox(hint string, x, y, w float64) { p.textField(hint, "search", x, y, w, 34) }

// textField ist das Eingabefeld des Bereichs. Ohne Symbol hat es auch kein Kreuz zum Leeren.
func (p *Panel) textField(hint, icon string, x, y, w, h float64) {
	border := p.look.line
	if p.typing {
		border = p.look.brand
	}
	p.click("search", x, y, w, h, func() { p.focusSearch() })
	p.c.framed(p.look.card, border, x, y, w, h, 8, 1)
	left, right, middle := 14.0, 14.0, y+h/2
	if icon != "" {
		p.c.glyph(icon, x+10, middle-8, 16, p.look.muted)
		left, right = 34, 36
	}
	in := p.input()
	p.fieldX, p.fieldY = x+left, int((y+h)*p.scale)
	if len(in.text) == 0 && !p.typing {
		p.c.text(x+left, middle+4.7, p.t(hint), false, 13, p.look.muted)
		return
	}
	room := w - left - right
	at := func(i int) float64 { return p.c.width(string(in.text[:i]), false, 13) }
	caret := at(in.caret)
	in.offset = max(0, min(in.offset, at(len(in.text))-room), caret-room)
	in.offset = min(in.offset, caret)
	if !p.typing {
		in.offset = 0
	}
	whole := p.c
	if clip := p.area(x+left-1, y+2, room+4, h-4).Intersect(p.c.img.Bounds()); !clip.Empty() {
		p.c = &canvas{sub(p.c.img, clip), p.scale}
		start := x + left - in.offset
		if from, to := in.selection(); p.typing && from != to {
			p.c.box(mix(p.look.card, p.look.brand, .4), start+at(from), middle-10, at(to)-at(from), 20, 2)
		}
		p.c.text(start, middle+4.7, string(in.text), false, 13, p.look.ink)
		if p.typing {
			p.c.box(p.look.brandText, start+caret, middle-8, 1.5, 16, 0)
		}
		p.c = whole
	}
	if len(in.text) > 0 && icon != "" {
		p.click("search-clear", x+w-32, y+3, 28, 28, func() {
			in := p.input()
			in.anchor, in.caret = 0, len(in.text)
			p.replace(nil, false)
			p.typing = true
		})
		p.c.glyph("close", x+w-26, y+9, 16, p.look.muted)
	}
}

func (p *Panel) drawMenu() {
	if p.menu == nil {
		return
	}
	const row, pad = 32.0, 5.0
	w := 0.0
	for _, m := range p.menu {
		w = max(w, p.c.width(p.t(m.label), false, 13)+p.c.width(m.keys, false, 12)+64)
	}
	h := row*float64(len(p.menu)) + 2*pad
	x, y := max(4, min(p.menuX, p.width-w-6)), max(4, min(p.menuY, p.height-h-6))
	p.c.box(mix(p.look.app, darkLook.app, .5), x+1, y+3, w, h, 9)
	p.c.framed(p.look.card, p.look.line, x, y, w, h, 8, 1)
	for i, m := range p.menu {
		top, col := y+pad+row*float64(i), p.look.ink
		if m.off {
			col = mix(p.look.card, p.look.muted, .5)
		}
		if p.click(fmt.Sprintf("menu-%d", i), x+pad, top, w-2*pad, row, func() {
			if !m.off {
				p.menu = nil
				m.act()
			}
		}) && !m.off {
			p.c.box(p.look.hover, x+pad, top, w-2*pad, row, 6)
		}
		p.c.text(x+16, top+20.6, p.t(m.label), false, 13, col)
		p.c.text(x+w-16-p.c.width(m.keys, false, 12), top+20.3, m.keys, false, 12, mix(p.look.card, p.look.muted, map[bool]float64{true: .5, false: 1}[m.off]))
	}
}
