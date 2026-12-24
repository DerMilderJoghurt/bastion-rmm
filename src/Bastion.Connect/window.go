package main

import (
	"math"
	"sync"
)

// surface ist das Fenster des Betriebssystems, das ein Window zeigt.
type surface interface {
	invalidate()       // neues Bild zeigen
	place(center bool) // Größe ans Bild anpassen, am Anfang in der Mitte des Bildschirms
	animate()          // ab jetzt regelmäßig tick aufrufen
	wake()             // bald update aufrufen, aus jedem Thread erlaubt
	front()            // nach vorn holen
}

// Window zeigt nacheinander mehrere Views. Show und clicks gehören zum Ablauf, alles andere zum Fensterthread.
type Window struct {
	surface surface // nil, wenn es keinen Bildschirm gibt
	clicks  chan int

	mu   sync.Mutex
	next *View

	// Nur für die Liste der Verbindungen: anderer Inhalt und andere Knöpfe.
	draw func(p Pointer, scale float64, border bool) Picture
	act  func(button int)

	view    View
	pointer Pointer
	pic     Picture
	scale   float64
	pressed int
	grip    float64 // wo der Griff zum Scrollen angefasst ist
	border  bool
	corner  bool // unten rechts statt in der Mitte, ohne die Tastatur an sich zu ziehen
}

type key int

const (
	keyEscape key = iota
	keyEnter
	keyNext
	keyPrevious
	keyUp // Pfeiltasten: scrollen, wenn es etwas zu scrollen gibt, sonst wie Tabulator
	keyDown
)

func startWindow(first View) *Window {
	w := &Window{clicks: make(chan int, 1), view: first, pressed: hitNone, scale: 1, border: true}
	w.pointer = Pointer{Hover: hitNone, Focus: first.Focus, Progress: max(0, first.Progress)}
	return w
}

// flowWithoutWindow: Ohne Bildschirm gilt überall der vorsichtige Knopf.
func flowWithoutWindow(w *Window, flow func(w *Window)) {
	w.clicks = make(chan int, 16)
	for range cap(w.clicks) {
		w.clicks <- w.view.careful()
	}
	flow(w)
}

// Show wechselt den Inhalt.
func (w *Window) Show(v View) {
	w.mu.Lock()
	w.next = &v
	w.mu.Unlock()
	if w.surface != nil {
		w.surface.wake()
	}
}

// Front holt das Fenster nach vorn, etwa nach der Abfrage der Administratorrechte.
func (w *Window) Front() {
	if w.surface != nil {
		w.surface.front()
	}
}

func (w *Window) click(button int) {
	if w.act != nil {
		w.act(button)
		return
	}
	if button < 0 || button >= len(w.view.Buttons) {
		return
	}
	select {
	case w.clicks <- button:
	default: // schon geklickt, der Ablauf ist unterwegs
	}
}

func (w *Window) close() {
	if w.act != nil {
		w.act(hitClose)
		return
	}
	w.click(w.view.Cancel)
}

func (w *Window) redraw() {
	if w.draw != nil {
		w.pic = w.draw(w.pointer, w.scale, w.border)
	} else {
		w.pic = render(w.view, w.pointer, w.scale, w.border)
	}
	w.surface.invalidate()
}

func (w *Window) rescale(scale float64) {
	w.scale = scale
	w.redraw()
	w.surface.place(false)
}

func (w *Window) hover(hit int) {
	if w.pressed != hitNone && hit != w.pressed {
		hit = hitNone // gedrückt gehalten und weggezogen
	}
	if hit != w.pointer.Hover {
		w.pointer.Hover = hit
		w.redraw()
	}
}

func (w *Window) moved(x, y int) {
	if w.pressed == hitThumb {
		if w.pic.Travel > 0 {
			at := float64(y) / w.scale
			w.scroll((at - w.grip) / w.pic.Travel * w.pic.Hidden)
			w.grip = at
		}
		return
	}
	w.hover(w.pic.hit(x, y))
}

// scroll schiebt einen langen Text weiter.
func (w *Window) scroll(by float64) {
	if at := max(0, min(w.pointer.Scroll+by, w.pic.Hidden)); at != w.pointer.Scroll {
		w.pointer.Scroll = at
		w.redraw()
	}
}

func (w *Window) wheel(lines float64) { w.scroll(-lines * uiLine) }

func (w *Window) down(x, y int) {
	w.pressed, w.grip = w.pic.hit(x, y), float64(y)/w.scale
	w.pointer.Pressed, w.pointer.Keyboard = w.pressed != hitNone, false
	w.redraw()
}

func (w *Window) up(x, y int) {
	hit := w.pic.hit(x, y)
	same := hit == w.pressed
	w.pressed, w.pointer.Pressed = hitNone, false
	w.redraw()
	if same && hit == hitClose {
		w.close()
	} else if same {
		w.click(hit)
	}
}

func (w *Window) key(k key) {
	n := len(w.pic.Buttons)
	if k == keyUp || k == keyDown {
		if w.pic.Hidden > 0 {
			w.scroll(map[key]float64{keyUp: -uiLine, keyDown: uiLine}[k])
			return
		}
		k = map[key]key{keyUp: keyPrevious, keyDown: keyNext}[k]
	}
	switch k {
	case keyEscape:
		w.close()
	case keyEnter:
		w.click(w.pointer.Focus)
	case keyNext, keyPrevious:
		if n > 0 {
			step := 1
			if k == keyPrevious {
				step = n - 1
			}
			w.pointer.Focus, w.pointer.Keyboard = (w.pointer.Focus+step)%n, true
			w.redraw()
		}
	}
}

func (w *Window) update() {
	w.mu.Lock()
	next := w.next
	w.next = nil
	w.mu.Unlock()
	if next == nil {
		if w.draw != nil {
			w.redraw()
			w.surface.place(false)
		}
		return
	}
	if next.Heading == w.view.Heading && len(next.Buttons) == len(w.view.Buttons) { // nur die Zeit läuft weiter
		w.view = *next
		w.redraw()
		if next.Progress >= 0 {
			w.surface.animate()
		}
		return
	}
	if next.Progress < 0 || w.view.Progress < 0 {
		w.pointer.Progress = 0
	}
	w.view, w.pressed = *next, hitNone
	w.pointer.Focus, w.pointer.Hover, w.pointer.Pressed = next.Focus, hitNone, false
	w.redraw()
	w.surface.place(false)
	if next.Progress >= 0 {
		w.surface.animate()
	}
}

// tick lässt den Balken gleiten. false heißt: angekommen.
func (w *Window) tick() bool {
	left := w.view.Progress - w.pointer.Progress
	if w.view.Progress < 0 || math.Abs(left) < .002 {
		return false
	}
	w.pointer.Progress += left * .18
	w.redraw()
	return true
}

// showError zeigt einen Fehler, bis er weggeklickt wird.
func showError(heading string, err error) {
	showWindow(errorView(heading, err), false, func(w *Window) { <-w.clicks })
}
