package main

import (
	"bytes"
	"image"
	"runtime"
	"time"

	"github.com/ebitengine/purego"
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
	avoid  bool // weicht der Meldung zur Fernwartung aus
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
	own, avoid := n.name()
	if own == remoteNoticeName {
		s.window.Send(sel("setLevel:"), remoteNoticeLevel)
	}
	s.corner, s.edge, s.avoid = true, n.atEdge, avoid == remoteNoticeName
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

// remoteNoticeLevel ist eine Ebene über den übrigen Fenstern von Bastion. Daran erkennt der Chat die Meldung zur Fernwartung.
const remoteNoticeLevel = 26

// dodge rückt das Fenster unter die Meldung zur Fernwartung. Die Liste der Fenster zählt von oben, Cocoa von unten.
func (s *macSurface) dodge(frame, area nsRect) nsRect {
	screens := class("NSScreen").Send(sel("screens"))
	if objc.Send[uint](screens, sel("count")) == 0 {
		return frame
	}
	height := objc.Send[nsRect](objc.Send[objc.ID](screens, sel("objectAtIndex:"), uint(0)), sel("frame")).Size.Height
	flip := func(r nsRect) image.Rectangle {
		return image.Rect(int(r.Origin.X), int(height-r.Origin.Y-r.Size.Height), int(r.Origin.X+r.Size.Width), int(height-r.Origin.Y))
	}
	spot := flip(frame)
	at := makeRoom(spot, remoteNotices(), flip(area), noticeSpace, false)
	frame.Origin.X += float64(at.Min.X - spot.Min.X)
	frame.Origin.Y -= float64(at.Min.Y - spot.Min.Y)
	return frame
}

var windowList func(option, relative uint32) objc.ID

// remoteNotices fragt macOS nach den sichtbaren Fenstern. Platz, Ebene und Programm nennt es ohne besondere Freigabe.
func remoteNotices() (found []image.Rectangle) {
	if windowList == nil {
		library, err := purego.Dlopen("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics", purego.RTLD_GLOBAL|purego.RTLD_LAZY)
		if err != nil {
			return nil
		}
		address, err := purego.Dlsym(library, "CGWindowListCopyWindowInfo")
		if err != nil {
			return nil
		}
		purego.RegisterFunc(&windowList, address)
	}
	const onScreen = 1
	list := windowList(onScreen, 0)
	if list == 0 {
		return nil
	}
	defer list.Send(sel("release"))
	self := goString(class("NSRunningApplication").Send(sel("currentApplication")).Send(sel("localizedName")))
	entry := func(of objc.ID, key string) objc.ID { return of.Send(sel("objectForKey:"), nsString(key)) }
	for i := range objc.Send[uint](list, sel("count")) {
		w := objc.Send[objc.ID](list, sel("objectAtIndex:"), i)
		if objc.Send[int32](entry(w, "kCGWindowLayer"), sel("intValue")) != remoteNoticeLevel || goString(entry(w, "kCGWindowOwnerName")) != self {
			continue
		}
		bounds := entry(w, "kCGWindowBounds")
		side := func(key string) int { return int(objc.Send[float64](entry(bounds, key), sel("doubleValue"))) }
		found = append(found, image.Rect(side("X"), side("Y"), side("X")+side("Width"), side("Y")+side("Height")))
	}
	return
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
		if s.avoid {
			frame = s.dodge(frame, area)
			if objc.Send[nsRect](s.window, sel("frame")) == frame {
				return
			}
		}
	case center:
		frame.Origin = nsPoint{area.Origin.X + (area.Size.Width-size.Width)/2, area.Origin.Y + (area.Size.Height-size.Height)/2}
	default:
		old := objc.Send[nsRect](s.window, sel("frame"))
		frame.Origin = nsPoint{old.Origin.X, old.Origin.Y + old.Size.Height - size.Height}
	}
	objc.Send[objc.ID](s.window, sel("setFrame:display:"), frame, true)
}
