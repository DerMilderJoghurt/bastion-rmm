package main

import (
	"bytes"
	"runtime"
	"time"

	"github.com/ebitengine/purego/objc"
	"golang.org/x/image/bmp"
)

// Frage und Meldung zur Fernwartung auf dem Mac, als Fenster ohne Rahmen über allen anderen. Dafür läuft ein eigener Prozess,
// nicht das Programm in der Menüleiste.

type macSurface struct {
	*Window
	window objc.ID
	view   objc.ID
	events chan func() // läuft auf dem ersten Thread
	done   chan struct{}
	edge   func() bool
	moving bool // tick läuft
	closed bool
}

var macDialog *macSurface // je Prozess gibt es nur ein Fenster

func loadDesktop() bool {
	if !loadAppKit() {
		return false
	}
	runtime.LockOSThread()
	at := func(event objc.ID) (int, int) {
		p, size := objc.Send[nsPoint](event, sel("locationInWindow")), objc.Send[nsRect](macDialog.view, sel("bounds")).Size
		return int(p.X * macDialog.scale), int((size.Height - p.Y) * macDialog.scale)
	}
	with := func(f func(x, y int)) func(objc.ID, objc.SEL, objc.ID) {
		return func(_ objc.ID, _ objc.SEL, event objc.ID) {
			if macDialog != nil {
				f(at(event))
			}
		}
	}
	_, err := objc.RegisterClass("BastionDialogView", objc.GetClass("NSImageView"), nil, nil, []objc.MethodDef{
		{Cmd: sel("acceptsFirstMouse:"), Fn: func(objc.ID, objc.SEL, objc.ID) bool { return true }},
		{Cmd: sel("mouseDownCanMoveWindow"), Fn: func(objc.ID, objc.SEL) bool { return false }},
		{Cmd: sel("mouseDown:"), Fn: with(func(x, y int) { macDialog.down(x, y) })},
		{Cmd: sel("mouseUp:"), Fn: with(func(x, y int) { macDialog.up(x, y) })},
		{Cmd: sel("mouseMoved:"), Fn: with(func(x, y int) { macDialog.moved(x, y) })},
		{Cmd: sel("mouseDragged:"), Fn: with(func(x, y int) { macDialog.moved(x, y) })},
		{Cmd: sel("scrollWheel:"), Fn: func(_ objc.ID, _ objc.SEL, event objc.ID) {
			if lines := objc.Send[float64](event, sel("scrollingDeltaY")); macDialog != nil {
				if objc.Send[bool](event, sel("hasPreciseScrollingDeltas")) {
					lines /= 20 // Trackpad: Punkte statt Zeilen
				}
				macDialog.wheel(lines)
			}
		}},
	})
	if err != nil {
		return false
	}
	application := class("NSApplication").Send(sel("sharedApplication"))
	objc.Send[bool](application, sel("setActivationPolicy:"), 1) // nicht im Dock
	application.Send(sel("finishLaunching"))
	return true
}

func newMacSurface(first View) *macSurface {
	s := &macSurface{Window: startWindow(first), events: make(chan func(), 64), done: make(chan struct{})}
	const nonactivating = 1 << 7
	s.window = objc.Send[objc.ID](class("NSPanel").Send(sel("alloc")), sel("initWithContentRect:styleMask:backing:defer:"), nsRect{Size: nsSize{100, 100}}, uint(nonactivating), uint(2), false)
	if s.window == 0 {
		return nil
	}
	s.window.Send(sel("setReleasedWhenClosed:"), false)
	s.window.Send(sel("setHidesOnDeactivate:"), false)
	s.window.Send(sel("setLevel:"), 25)                        // über allen Fenstern und der Menüleiste
	s.window.Send(sel("setCollectionBehavior:"), uint(1|1<<8)) // auf allen Schreibtischen, auch neben Vollbildprogrammen
	s.window.Send(sel("setHasShadow:"), true)
	s.window.Send(sel("setAcceptsMouseMovedEvents:"), true)
	s.view = class("BastionDialogView").Send(sel("new"))
	s.view.Send(sel("setImageScaling:"), uint(1))
	s.window.Send(sel("setContentView:"), s.view)
	s.scale = max(1, objc.Send[float64](s.window, sel("backingScaleFactor")))
	s.surface = s
	macDialog = s
	return s
}

func showQuestion(first View, flow func(w *Window)) {
	s := newMacSurface(first)
	if s == nil {
		flowWithoutWindow(startWindow(first), flow)
		return
	}
	s.redraw()
	s.place(true)
	s.run(flow)
}

func showNotice(n noticeWindow, flow func(w *Window)) {
	s := newMacSurface(View{Progress: -1})
	if s == nil {
		time.Sleep(2 * time.Second)
		return
	}
	s.corner, s.edge = true, n.atEdge
	s.draw, s.act = n.draw, func(button int) { n.act(s.Window, button) }
	s.redraw()
	s.place(true)
	s.run(flow)
}

// run bedient das Fenster, bis flow zurückkehrt.
func (s *macSurface) run(flow func(w *Window)) {
	s.window.Send(sel("orderFrontRegardless"))
	go func() {
		flow(s.Window)
		s.later(func() { s.closed = true })
	}()
	application := class("NSApplication").Send(sel("sharedApplication"))
	mode := nsString("kCFRunLoopDefaultMode").Send(sel("retain"))
	for !s.closed {
		pool := class("NSAutoreleasePool").Send(sel("new"))
		wait := .05
		if s.moving {
			wait, s.moving = .016, s.tick()
		}
		until := objc.Send[objc.ID](class("NSDate"), sel("dateWithTimeIntervalSinceNow:"), wait)
		if event := objc.Send[objc.ID](application, sel("nextEventMatchingMask:untilDate:inMode:dequeue:"), ^uint(0), until, mode, true); event != 0 {
			application.Send(sel("sendEvent:"), event)
		}
		for more := true; more; {
			select {
			case f := <-s.events:
				f()
			default:
				more = false
			}
		}
		pool.Send(sel("drain"))
	}
	close(s.done)
	s.window.Send(sel("orderOut:"), objc.ID(0))
	macDialog = nil
}

func (s *macSurface) later(f func()) {
	select {
	case s.events <- f:
	case <-s.done:
	}
}

func (s *macSurface) wake()    { go s.later(s.update) }
func (s *macSurface) animate() { s.moving = true }
func (s *macSurface) front()   { s.window.Send(sel("orderFrontRegardless")) }

func (s *macSurface) points() nsSize {
	b := s.pic.Image.Bounds()
	return nsSize{float64(b.Dx()) / s.scale, float64(b.Dy()) / s.scale}
}

func (s *macSurface) invalidate() {
	var data bytes.Buffer
	if bmp.Encode(&data, s.pic.Image) != nil {
		return
	}
	raw := data.Bytes()
	bytesObject := class("NSData").Send(sel("dataWithBytes:length:"), &raw[0], len(raw))
	picture := class("NSImage").Send(sel("alloc")).Send(sel("initWithData:"), bytesObject).Send(sel("autorelease"))
	objc.Send[objc.ID](picture, sel("setSize:"), s.points())
	s.view.Send(sel("setImage:"), picture)
}

// place: Die Frage kommt in die Mitte, die Meldung nach oben rechts, wo macOS seine Mitteilungen zeigt.
func (s *macSurface) place(center bool) {
	screen := class("NSScreen").Send(sel("mainScreen"))
	if screen == 0 {
		return
	}
	area, size := objc.Send[nsRect](screen, sel("visibleFrame")), s.points()
	frame := nsRect{Size: size}
	switch {
	case s.corner:
		gap := 14.0
		frame.Origin = nsPoint{area.Origin.X + area.Size.Width - size.Width - gap, area.Origin.Y + area.Size.Height - size.Height - gap}
		if s.edge() {
			frame.Origin.X = area.Origin.X + area.Size.Width - size.Width
		}
	case center:
		frame.Origin = nsPoint{area.Origin.X + (area.Size.Width-size.Width)/2, area.Origin.Y + (area.Size.Height-size.Height)/2}
	default:
		old := objc.Send[nsRect](s.window, sel("frame"))
		frame.Origin = nsPoint{old.Origin.X, old.Origin.Y + old.Size.Height - size.Height}
	}
	objc.Send[objc.ID](s.window, sel("setFrame:display:"), frame, true)
}
