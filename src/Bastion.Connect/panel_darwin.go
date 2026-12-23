package main

import (
	"bytes"
	"errors"
	"net"
	"os"
	"os/exec"
	"strings"
	"time"

	"github.com/ebitengine/purego/objc"
	"golang.org/x/image/bmp"
)

// Fenster des Agents auf dem Mac. Es gehört zum selben Programm wie das Symbol der VPNs, so gibt es immer nur eins in der
// Menüleiste. Der Agent startet das Programm bei dem Benutzer, der am Bildschirm arbeitet.

const agentWindowSocket = "/var/run/bastion-agent/ui.sock"

func dialAgent() (net.Conn, error) { return dialSocket(agentWindowSocket) }

type (
	nsPoint struct{ X, Y float64 }
	nsRect  struct {
		Origin nsPoint
		Size   nsSize
	}
)

type macPanel struct {
	*Panel
	app     *macApp
	window  objc.ID
	view    objc.ID
	posts   chan func()
	planned bool // Zeichnen ist schon bestellt
	offered bool // der Agent bietet sein Fenster hier an
}

func newMacPanel(a *macApp) *macPanel {
	m := &macPanel{app: a, posts: make(chan func(), 256)}
	m.Panel = newPanel(m, &agentClient{dial: dialAgent})
	l := deviceLook()
	m.english, m.light, m.look = l.English, l.Light, look(l.Light, "")
	return m
}

// deviceLook richtet sich nach macOS, bis der Benutzer selbst umschaltet.
func deviceLook() panelLook {
	l, ok := savedLook()
	if !ok {
		languages := class("NSLocale").Send(sel("preferredLanguages"))
		l.English = objc.Send[int](languages, sel("count")) > 0 && !strings.HasPrefix(goString(languages.Send(sel("objectAtIndex:"), 0)), "de")
		style := class("NSUserDefaults").Send(sel("standardUserDefaults")).Send(sel("stringForKey:"), nsString("AppleInterfaceStyle"))
		l.Light = goString(style) != "Dark"
	}
	return l
}

// follow fragt den Agent, bis das Programm endet. Bietet er das Fenster nicht mehr an, verschwindet es.
func (m *macPanel) follow() {
	last := time.Now()
	for {
		state, ok := m.refresh()
		if ok {
			last = time.Now()
		}
		away := time.Since(last)
		if ok || away > 5*time.Minute || away > 30*time.Second && !m.app.only { // ein offener Chat übersteht ein Agent-Update
			offered := ok && !state.Quit
			m.post(func() { m.offer(offered) })
		}
		time.Sleep(map[bool]time.Duration{true: 1500 * time.Millisecond, false: 3 * time.Second}[m.app.only])
	}
}

func (m *macPanel) offer(on bool) {
	if m.app.only {
		if !on {
			m.app.later("bastionQuit:")
		} else if !m.offered {
			m.offered = true
			m.show()
		}
		return
	}
	if m.offered != on {
		m.offered = on
		if !on && m.window != 0 {
			m.window.Send(sel("orderOut:"), objc.ID(0))
		}
	}
	m.app.mu.Lock()
	m.app.panelOffered = on
	m.app.mu.Unlock()
	m.app.showMenu()
}

// ---- panelHost ----

func (m *macPanel) invalidate() {
	if m.window != 0 && !m.planned {
		m.planned = true
		m.app.later("bastionPaint:")
	}
}

func (m *macPanel) post(f func()) {
	m.posts <- f
	m.app.later("bastionPosted:")
}

func (m *macPanel) posted() {
	for {
		select {
		case f := <-m.posts:
			f()
		default:
			return
		}
	}
}

func (m *macPanel) active() (shown, front bool) {
	return m.window != 0 && objc.Send[bool](m.window, sel("isVisible")), m.window != 0 && objc.Send[bool](m.window, sel("isKeyWindow"))
}

func (m *macPanel) raise() { m.show() }

func startForUser(call []string) error { return exec.Command(call[0], call[1:]...).Start() }

func (m *macPanel) copyText(text string) bool { return pasteboard(text) == nil }

func (m *macPanel) pasteText(done func(string)) {
	cmd := exec.Command("/usr/bin/pbpaste")
	cmd.Env = append(os.Environ(), "LC_CTYPE=UTF-8")
	if text, err := cmd.Output(); err == nil {
		done(string(text))
	}
}

func (m *macPanel) saveLook(english, light bool) {
	m.titleColor()
	m.app.showMenu()
	panelLook{english, light}.save()
}

// launch öffnet ein Dienstprogramm mit den Rechten des Benutzers.
func (m *macPanel) launch(tool string) error {
	target, ok := macTools[tool]
	if !ok {
		return errors.New("Unbekanntes Werkzeug.")
	}
	if strings.Contains(target, ":") {
		return exec.Command("/usr/bin/open", target).Run()
	}
	return exec.Command("/usr/bin/open", "-b", target).Run()
}

func pasteboard(text string) error {
	cmd := exec.Command("/usr/bin/pbcopy")
	cmd.Env = append(os.Environ(), "LC_CTYPE=UTF-8") // sonst gehen Umlaute verloren
	cmd.Stdin = strings.NewReader(text)
	return cmd.Run()
}

// ---- Fenster ----

// Die Fläche ist ein Bild, das über die ganze Größe geht. Maus und Tastatur kommen bei ihr an.
func registerPanelView() error {
	with := func(f func(m *macPanel, event objc.ID)) func(objc.ID, objc.SEL, objc.ID) {
		return func(_ objc.ID, _ objc.SEL, event objc.ID) {
			if app != nil && app.panel != nil {
				f(app.panel, event)
			}
		}
	}
	at := func(m *macPanel, event objc.ID) (int, int) {
		p, size := objc.Send[nsPoint](event, sel("locationInWindow")), m.size()
		return int(p.X * m.dpi()), int((size.Height - p.Y) * m.dpi()) // macOS zählt von unten
	}
	move := with(func(m *macPanel, event objc.ID) {
		cursor := "arrowCursor"
		if m.moved(at(m, event)) {
			cursor = "pointingHandCursor"
		} else if m.beam {
			cursor = "IBeamCursor"
		}
		class("NSCursor").Send(sel(cursor)).Send(sel("set"))
	})
	_, err := objc.RegisterClass("BastionPanelView", objc.GetClass("NSImageView"), nil, nil, []objc.MethodDef{
		{Cmd: sel("acceptsFirstResponder"), Fn: func(objc.ID, objc.SEL) bool { return true }},
		{Cmd: sel("mouseDownCanMoveWindow"), Fn: func(objc.ID, objc.SEL) bool { return false }},
		{Cmd: sel("mouseDown:"), Fn: with(func(m *macPanel, event objc.ID) {
			x, y := at(m, event)
			flags := objc.Send[uint](event, sel("modifierFlags"))
			if flags&(1<<18) != 0 { // Ctrl und Klick ist auf dem Mac der Rechtsklick
				m.rightPressed(x, y)
				return
			}
			m.press(x, y, flags&(1<<17) != 0)
		})},
		{Cmd: sel("rightMouseDown:"), Fn: with(func(m *macPanel, event objc.ID) { m.rightPressed(at(m, event)) })},
		{Cmd: sel("mouseUp:"), Fn: with(func(m *macPanel, event objc.ID) { m.released(at(m, event)) })},
		{Cmd: sel("mouseMoved:"), Fn: move},
		{Cmd: sel("mouseDragged:"), Fn: move},
		{Cmd: sel("scrollWheel:"), Fn: with(func(m *macPanel, event objc.ID) {
			lines := objc.Send[float64](event, sel("scrollingDeltaY"))
			if objc.Send[bool](event, sel("hasPreciseScrollingDeltas")) {
				lines /= 20 // Trackpad: Punkte statt Zeilen
			}
			m.wheel(lines)
		})},
		{Cmd: sel("keyDown:"), Fn: with((*macPanel).keyDown)},
	})
	return err
}

func (m *macPanel) create() bool {
	if m.window != 0 {
		return true
	}
	frame := nsRect{Size: nsSize{1000, 780}}
	const style = 1 | 2 | 4 | 8 // Titel, Schließen, Ablegen, Größe
	m.window = objc.Send[objc.ID](class("NSWindow").Send(sel("alloc")), sel("initWithContentRect:styleMask:backing:defer:"), frame, uint(style), uint(2), false)
	if m.window == 0 {
		return false
	}
	m.window.Send(sel("setReleasedWhenClosed:"), false) // das Symbol bleibt, das Fenster kommt wieder
	m.window.Send(sel("setTitle:"), nsString("Bastion Agent"))
	objc.Send[objc.ID](m.window, sel("setContentMinSize:"), nsSize{panelMinW, panelMinH})
	m.view = class("BastionPanelView").Send(sel("new"))
	m.view.Send(sel("setImageScaling:"), uint(1)) // füllt die Fläche auch, während sich die Größe ändert
	for direction := range 2 {                    // Das Bild darf dem Fenster keine Größe vorgeben.
		objc.Send[objc.ID](m.view, sel("setContentCompressionResistancePriority:forOrientation:"), float32(1), direction)
		objc.Send[objc.ID](m.view, sel("setContentHuggingPriority:forOrientation:"), float32(1), direction)
	}
	m.window.Send(sel("setContentView:"), m.view)
	m.window.Send(sel("setAcceptsMouseMovedEvents:"), true)
	m.window.Send(sel("setDelegate:"), m.app.target)
	m.window.Send(sel("makeFirstResponder:"), m.view)
	m.window.Send(sel("center"))
	m.titleColor()
	return true
}

func (m *macPanel) titleColor() {
	if m.window == 0 {
		return
	}
	name := "NSAppearanceNameDarkAqua"
	if m.light {
		name = "NSAppearanceNameAqua"
	}
	m.window.Send(sel("setAppearance:"), class("NSAppearance").Send(sel("appearanceNamed:"), nsString(name)))
}

func (m *macPanel) size() nsSize { return objc.Send[nsRect](m.view, sel("bounds")).Size }
func (m *macPanel) dpi() float64 {
	return max(1, objc.Send[float64](m.window, sel("backingScaleFactor")))
}

func (m *macPanel) show() {
	if !m.offered || !m.create() {
		return
	}
	if !objc.Send[bool](m.window, sel("isVisible")) {
		if len(m.vpns) > 0 {
			m.section = "vpn"
		}
		m.open(m.section)
	}
	m.window.Send(sel("makeKeyAndOrderFront:"), objc.ID(0))
	class("NSApplication").Send(sel("sharedApplication")).Send(sel("activateIgnoringOtherApps:"), true)
	m.invalidate()
}

func (m *macPanel) close() {
	if m.app.only {
		m.app.later("bastionQuit:")
		return
	}
	m.window.Send(sel("orderOut:"), objc.ID(0))
}

func (m *macPanel) paint() {
	m.planned = false
	size, scale := m.size(), m.dpi()
	if size.Width < 1 || size.Height < 1 {
		return
	}
	// Als Bitmap statt als PNG: Beim Scrollen zählt die Zeit, nicht die Größe.
	var data bytes.Buffer
	if bmp.Encode(&data, m.render(int(size.Width*scale), int(size.Height*scale), scale)) != nil {
		return
	}
	pool := class("NSAutoreleasePool").Send(sel("new"))
	raw := data.Bytes()
	bytesObject := class("NSData").Send(sel("dataWithBytes:length:"), &raw[0], len(raw))
	picture := class("NSImage").Send(sel("alloc")).Send(sel("initWithData:"), bytesObject).Send(sel("autorelease"))
	objc.Send[objc.ID](picture, sel("setSize:"), size)
	m.view.Send(sel("setImage:"), picture)
	pool.Send(sel("drain"))
}

func (m *macPanel) keyDown(event objc.ID) {
	flags := objc.Send[uint](event, sel("modifierFlags"))
	shift, command, option := flags&(1<<17) != 0, flags&(1<<20) != 0, flags&(1<<19) != 0
	switch objc.Send[uint16](event, sel("keyCode")) {
	case 53: // Esc
		if !m.escape() {
			m.close()
		}
		return
	case 48:
		if shift {
			m.next(-1)
		} else {
			m.next(1)
		}
		return
	case 36, 76:
		m.enter()
		return
	case 49:
		if !m.typing {
			m.enter()
			return
		}
	case 51:
		if command && m.typing { // bis zum Anfang löschen
			m.edit("home", true, false)
		}
		m.edit("back", false, option)
		return
	case 117:
		m.edit("delete", false, option)
		return
	case 123, 124, 115, 119:
		op := map[uint16]string{123: "left", 124: "right", 115: "home", 119: "end"}[objc.Send[uint16](event, sel("keyCode"))]
		if command {
			op = map[string]string{"left": "home", "right": "end"}[op]
		}
		m.edit(op, shift, option)
		return
	case 126:
		m.wheel(2)
		return
	case 125:
		m.wheel(-2)
		return
	case 116:
		m.wheel(m.Panel.view / 20)
		return
	case 121:
		m.wheel(-m.Panel.view / 20)
		return
	}
	text := goString(event.Send(sel("characters")))
	if command {
		switch strings.ToLower(text) {
		case "f":
			m.focusSearch()
		case "w":
			m.close()
		default:
			for _, r := range text {
				m.shortcut(r, shift)
			}
		}
		return
	}
	for _, r := range text {
		if r < 0xf700 || r > 0xf8ff { // dort liegen Pfeil- und Funktionstasten
			m.typed(r)
		}
	}
}
