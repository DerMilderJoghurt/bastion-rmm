package main

import (
	"encoding/binary"
	"image"
	"io"
	"os"
	"strconv"
	"strings"
	"time"

	"github.com/jezek/xgb"
	"github.com/jezek/xgb/xproto"
)

// Fenster unter Linux über X11. Unter Wayland übernimmt das XWayland, das GNOME, KDE und die anderen mitbringen.

// x11Window ist, was jedes Fenster braucht: Verbindung, Eigenschaften, Bild und Zwischenablage.
type x11Window struct {
	conn       *xgb.Conn
	screen     *xproto.ScreenInfo
	id         xproto.Window
	gc         xproto.Gcontext
	atoms      map[string]xproto.Atom
	pixels     []byte
	pixelWidth int
	copied     string // Inhalt der Zwischenablage, solange sie diesem Fenster gehört
}

type x11Surface struct {
	*Window
	*x11Window
	events chan func() // läuft auf dem Fensterthread
	done   chan struct{}
	ticker *time.Ticker
	shown  bool
	closed bool
	edge   func() bool
	avoid  string // Name der Meldung, der diese ausweicht
}

// openX11 legt ein noch unsichtbares Fenster an; nil, wenn es keinen Bildschirm gibt.
func openX11(title, class string, events uint32) *x11Window {
	if os.Getenv("DISPLAY") == "" {
		return nil
	}
	xgb.Logger.SetOutput(io.Discard)
	conn, err := xgb.NewConn()
	if err != nil {
		return nil
	}
	s := &x11Window{conn: conn, atoms: map[string]xproto.Atom{}, screen: xproto.Setup(conn).DefaultScreen(conn)}
	s.id, _ = xproto.NewWindowId(conn)
	xproto.CreateWindow(conn, s.screen.RootDepth, s.id, s.screen.Root, 0, 0, 100, 100, 0, xproto.WindowClassInputOutput, s.screen.RootVisual,
		xproto.CwBackPixel|xproto.CwEventMask, []uint32{uint32(colApp.R)<<16 | uint32(colApp.G)<<8 | uint32(colApp.B), events})
	s.gc, _ = xproto.NewGcontextId(conn)
	xproto.CreateGC(conn, s.gc, xproto.Drawable(s.id), 0, nil)
	s.title(title)
	s.text("WM_CLASS", "STRING", class+"\x00"+class+"\x00")
	s.words("WM_PROTOCOLS", "ATOM", uint32(s.atom("WM_DELETE_WINDOW")))
	s.words("_NET_WM_PID", "CARDINAL", uint32(os.Getpid()))
	s.words("_NET_WM_ICON", "CARDINAL", iconWords(logoImage(48))...)
	return s
}

func (x *x11Window) title(text string) {
	x.text("WM_NAME", "STRING", text)
	x.text("_NET_WM_NAME", "UTF8_STRING", text)
}

func newWindow(first View, topmost bool) *x11Surface {
	x := openX11(appName, "bastion-connect", xproto.EventMaskExposure|xproto.EventMaskKeyPress|xproto.EventMaskButtonPress|xproto.EventMaskButtonRelease|
		xproto.EventMaskPointerMotion|xproto.EventMaskLeaveWindow|xproto.EventMaskStructureNotify)
	if x == nil {
		return nil
	}
	s := &x11Surface{Window: startWindow(first), x11Window: x, events: make(chan func(), 64), done: make(chan struct{})}
	s.scale = screenScale(x.conn, x.screen)
	s.ticker = time.NewTicker(time.Hour)
	s.ticker.Stop()
	s.words("_MOTIF_WM_HINTS", "_MOTIF_WM_HINTS", 2, 0, 0, 0, 0) // ohne Titelleiste, die zeichnet das Fenster selbst
	s.words("_NET_WM_WINDOW_TYPE", "ATOM", uint32(s.atom("_NET_WM_WINDOW_TYPE_DIALOG")))
	if topmost {
		s.words("_NET_WM_STATE", "ATOM", uint32(s.atom("_NET_WM_STATE_ABOVE")))
	}
	s.surface = s
	s.redraw()
	s.place(true)
	return s
}

func showQuestion(first View, flow func(w *Window)) { showWindow(first, true, flow) }

func showNotice(n noticeWindow, flow func(w *Window)) {
	s := newWindow(View{Progress: -1}, true)
	if s == nil {
		time.Sleep(2 * time.Second) // Der Bildschirm kommt vielleicht gleich wieder.
		return
	}
	own, avoid := n.name()
	s.text(noticeProperty, "STRING", own)
	s.corner, s.edge, s.avoid = true, n.atEdge, avoid
	s.draw, s.act = n.draw, func(button int) { n.act(s.Window, button) }
	// Kein Fenstermanager soll sie verschieben, einrahmen oder ihr die Tastatur geben.
	xproto.ChangeWindowAttributes(s.conn, s.id, xproto.CwOverrideRedirect, []uint32{1})
	s.words("_NET_WM_WINDOW_TYPE", "ATOM", uint32(s.atom("_NET_WM_WINDOW_TYPE_NOTIFICATION")))
	s.redraw()
	s.place(true)
	xproto.MapWindow(s.conn, s.id)
	s.shown = true
	go func() {
		flow(s.Window)
		s.run(func() { s.closed = true })
	}()
	s.loop()
}

func showWindow(first View, topmost bool, flow func(w *Window)) {
	s := newWindow(first, topmost)
	if s == nil {
		flowWithoutWindow(startWindow(first), flow)
		return
	}
	s.show()
	go func() {
		flow(s.Window)
		s.run(func() { s.closed = true })
	}()
	s.loop()
}

func (s *x11Surface) show() {
	xproto.MapWindow(s.conn, s.id)
	s.shown = true
	s.front()
}

// run führt f auf dem Fensterthread aus.
func (s *x11Surface) run(f func()) {
	select {
	case s.events <- f:
	case <-s.done:
	}
}

func (s *x11Surface) loop() {
	defer s.conn.Close()
	defer close(s.done)
	incoming := make(chan xgb.Event)
	go func() {
		defer close(incoming)
		for {
			event, err := s.conn.WaitForEvent()
			if event == nil && err == nil {
				return // Bildschirm weg
			}
			if event == nil {
				continue
			}
			select {
			case incoming <- event:
			case <-s.done:
				return
			}
		}
	}()
	for !s.closed {
		select {
		case event, ok := <-incoming:
			if !ok {
				s.closeForGood()
				return
			}
			s.handle(event)
		case f := <-s.events:
			f()
		case <-s.ticker.C:
			if !s.tick() {
				s.ticker.Stop()
			}
		}
	}
}

// closeForGood: Ohne Bildschirm kann niemand mehr antworten, das gilt als der vorsichtige Knopf.
func (s *x11Surface) closeForGood() {
	select {
	case s.clicks <- s.view.careful():
	default:
	}
}

func (s *x11Surface) handle(event xgb.Event) {
	switch e := event.(type) {
	case xproto.ExposeEvent:
		if e.Count == 0 {
			s.paint()
		}
	case xproto.MotionNotifyEvent:
		s.moved(int(e.EventX), int(e.EventY))
	case xproto.LeaveNotifyEvent:
		s.hover(hitNone)
	case xproto.ButtonPressEvent:
		if e.Detail == 4 || e.Detail == 5 {
			s.wheel(map[xproto.Button]float64{4: 3, 5: -3}[e.Detail])
			return
		}
		if e.Detail != 1 {
			return
		}
		if int(e.EventY) < s.pic.Bar && s.pic.hit(int(e.EventX), int(e.EventY)) == hitNone {
			xproto.UngrabPointer(s.conn, e.Time)
			s.tell("_NET_WM_MOVERESIZE", uint32(e.RootX), uint32(e.RootY), 8, 1, 1) // Titelleiste: verschieben
			return
		}
		s.down(int(e.EventX), int(e.EventY))
	case xproto.ButtonReleaseEvent:
		if e.Detail == 1 {
			s.up(int(e.EventX), int(e.EventY))
		}
	case xproto.KeyPressEvent:
		// Tastennummern des Kernels plus 8, bei jeder Belegung gleich.
		if k, ok := map[xproto.Keycode]key{9: keyEscape, 36: keyEnter, 104: keyEnter, 65: keyEnter, 23: keyNext, 114: keyNext, 116: keyDown, 113: keyPrevious, 111: keyUp}[e.Detail]; ok {
			if e.Detail == 23 && e.State&xproto.ModMaskShift != 0 {
				k = keyPrevious
			}
			s.key(k)
		}
	case xproto.ClientMessageEvent:
		if e.Format == 32 && xproto.Atom(e.Data.Data32[0]) == s.atom("WM_DELETE_WINDOW") {
			s.close()
		}
	case xproto.SelectionRequestEvent:
		s.answerPaste(e)
	case xproto.SelectionClearEvent:
		s.copied = ""
	}
}

func (s *x11Surface) wake()    { go s.run(s.update) }
func (s *x11Surface) animate() { s.ticker.Reset(16 * time.Millisecond) }
func (s *x11Surface) front() {
	xproto.ConfigureWindow(s.conn, s.id, xproto.ConfigWindowStackMode, []uint32{xproto.StackModeAbove})
	s.tell("_NET_ACTIVE_WINDOW", 1, 0, 0)
}

func (s *x11Surface) invalidate() {
	s.picture(s.pic.Image)
	if s.shown {
		s.paint()
	}
}

func (s *x11Window) picture(img *image.RGBA) {
	if len(s.pixels) != len(img.Pix) {
		s.pixels = make([]byte, len(img.Pix))
	}
	s.pixelWidth = img.Rect.Dx()
	toBGRA(s.pixels, img.Pix)
}

func (s *x11Window) paint() {
	if s.pixelWidth == 0 {
		return
	}
	stride := s.pixelWidth * 4
	rows := max(1, 200_000/stride) // eine Nachricht an X11 fasst höchstens 256 KB
	height := len(s.pixels) / stride
	for y := 0; y < height; y += rows {
		n := min(rows, height-y)
		xproto.PutImage(s.conn, xproto.ImageFormatZPixmap, xproto.Drawable(s.id), s.gc, uint16(s.pixelWidth), uint16(n), 0, int16(y), 0, s.screen.RootDepth, s.pixels[y*stride:(y+n)*stride])
	}
}

func (s *x11Surface) place(center bool) {
	b := s.pic.Image.Bounds()
	width, height := uint32(b.Dx()), uint32(b.Dy())
	const position, size, fixedSize = 1 << 2, 1 << 3, 1<<4 | 1<<5
	hints := make([]uint32, 18)
	hints[0] = size | fixedSize
	hints[3], hints[4], hints[5], hints[6], hints[7], hints[8] = width, height, width, height, width, height
	if s.corner {
		area, gap := s.workArea(), int(16*s.scale)
		x, y := area.Max.X-b.Dx()-gap, area.Max.Y-b.Dy()-gap
		if s.edge() {
			x = area.Max.X - b.Dx()
		}
		if s.avoid != "" {
			at := makeRoom(b.Sub(b.Min).Add(image.Pt(x, y)), s.notices(s.avoid), area, int(noticeSpace*s.scale), true)
			x, y = at.Min.X, at.Min.Y
		}
		xproto.ConfigureWindow(s.conn, s.id, xproto.ConfigWindowX|xproto.ConfigWindowY|xproto.ConfigWindowWidth|xproto.ConfigWindowHeight|xproto.ConfigWindowStackMode,
			[]uint32{uint32(x), uint32(y), width, height, xproto.StackModeAbove})
		return
	}
	if center { // Wo das Fenster hinkommt, entscheidet sonst der Desktop.
		area := s.workArea()
		x, y := area.Min.X+(area.Dx()-b.Dx())/2, area.Min.Y+(area.Dy()-b.Dy())/2
		hints[0] |= position
		hints[1], hints[2] = uint32(x), uint32(y)
		s.words("WM_NORMAL_HINTS", "WM_SIZE_HINTS", hints...)
		xproto.ConfigureWindow(s.conn, s.id, xproto.ConfigWindowX|xproto.ConfigWindowY|xproto.ConfigWindowWidth|xproto.ConfigWindowHeight, []uint32{uint32(x), uint32(y), width, height})
		return
	}
	s.words("WM_NORMAL_HINTS", "WM_SIZE_HINTS", hints...)
	xproto.ConfigureWindow(s.conn, s.id, xproto.ConfigWindowWidth|xproto.ConfigWindowHeight, []uint32{width, height})
}

const noticeProperty = "_BASTION_NOTICE"

// notices sucht sichtbare Meldungen mit diesem Namen, auch die anderer Prozesse. Sie hängen direkt am Bildschirm, weil kein
// Fenstermanager sie einrahmt.
func (s *x11Window) notices(name string) (found []image.Rectangle) {
	tree, err := xproto.QueryTree(s.conn, s.screen.Root).Reply()
	if err != nil {
		return nil
	}
	property := s.atom(noticeProperty)
	for _, id := range tree.Children {
		r, err := xproto.GetProperty(s.conn, false, id, property, xproto.AtomString, 0, 16).Reply()
		if err != nil || string(r.Value) != name {
			continue
		}
		if a, err := xproto.GetWindowAttributes(s.conn, id).Reply(); err != nil || a.MapState != xproto.MapStateViewable {
			continue
		}
		if g, err := xproto.GetGeometry(s.conn, xproto.Drawable(id)).Reply(); err == nil {
			found = append(found, image.Rect(int(g.X), int(g.Y), int(g.X)+int(g.Width), int(g.Y)+int(g.Height)))
		}
	}
	return
}

// workArea ist der Bildschirm mit der Maus, ersatzweise die ganze Fläche.
func (s *x11Window) workArea() image.Rectangle {
	whole := image.Rect(0, 0, int(s.screen.WidthInPixels), int(s.screen.HeightInPixels))
	pointer, err := xproto.QueryPointer(s.conn, s.screen.Root).Reply()
	if err != nil {
		return whole
	}
	for _, m := range monitors(s.conn, s.screen.Root) {
		if image.Pt(int(pointer.RootX), int(pointer.RootY)).In(m) {
			whole = m
			break
		}
	}
	// Leisten des Desktops aussparen.
	if r, err := xproto.GetProperty(s.conn, false, s.screen.Root, s.atom("_NET_WORKAREA"), xproto.AtomCardinal, 0, 4).Reply(); err == nil && len(r.Value) == 16 {
		v := func(i int) int { return int(binary.LittleEndian.Uint32(r.Value[4*i:])) }
		if free := whole.Intersect(image.Rect(v(0), v(1), v(0)+v(2), v(1)+v(3))); free.Dx() > whole.Dx()/2 && free.Dy() > whole.Dy()/2 {
			return free
		}
	}
	return whole
}

func (s *x11Window) atom(name string) xproto.Atom {
	if a, ok := s.atoms[name]; ok {
		return a
	}
	r, err := xproto.InternAtom(s.conn, false, uint16(len(name)), name).Reply()
	if err != nil {
		return 0
	}
	s.atoms[name] = r.Atom
	return r.Atom
}

func (s *x11Window) text(property, kind, value string) {
	xproto.ChangeProperty(s.conn, xproto.PropModeReplace, s.id, s.atom(property), s.atom(kind), 8, uint32(len(value)), []byte(value))
}

func (s *x11Window) words(property, kind string, values ...uint32) {
	data := make([]byte, 0, 4*len(values))
	for _, v := range values {
		data = binary.LittleEndian.AppendUint32(data, v)
	}
	xproto.ChangeProperty(s.conn, xproto.PropModeReplace, s.id, s.atom(property), s.atom(kind), 32, uint32(len(values)), data)
}

// tell bittet den Fenstermanager um etwas.
func (s *x11Window) tell(message string, values ...uint32) {
	data := make([]uint32, 5)
	copy(data, values)
	event := xproto.ClientMessageEvent{Format: 32, Window: s.id, Type: s.atom(message), Data: xproto.ClientMessageDataUnionData32New(data)}
	xproto.SendEvent(s.conn, false, s.screen.Root, xproto.EventMaskSubstructureNotify|xproto.EventMaskSubstructureRedirect, string(event.Bytes()))
}

// ---- Zwischenablage: Unter X11 liefert sie das Programm selbst, solange es läuft. ----
func (s *x11Window) copyText(text string) {
	s.copied = text
	xproto.SetSelectionOwner(s.conn, s.id, s.atom("CLIPBOARD"), xproto.TimeCurrentTime)
}

func (s *x11Window) answerPaste(e xproto.SelectionRequestEvent) {
	property := e.Property
	if property == 0 {
		property = e.Target
	}
	put := func(kind xproto.Atom, format byte, n int, data []byte) {
		xproto.ChangeProperty(s.conn, xproto.PropModeReplace, e.Requestor, property, kind, format, uint32(n), data)
	}
	switch e.Target {
	case s.atom("TARGETS"):
		var data []byte
		for _, name := range []string{"TARGETS", "UTF8_STRING", "STRING", "TEXT", "text/plain;charset=utf-8", "text/plain"} {
			data = binary.LittleEndian.AppendUint32(data, uint32(s.atom(name)))
		}
		put(s.atom("ATOM"), 32, len(data)/4, data)
	case s.atom("UTF8_STRING"), s.atom("STRING"), s.atom("TEXT"), s.atom("text/plain;charset=utf-8"), s.atom("text/plain"):
		put(e.Target, 8, len(s.copied), []byte(s.copied))
	default:
		property = 0
	}
	answer := xproto.SelectionNotifyEvent{Time: e.Time, Requestor: e.Requestor, Selection: e.Selection, Target: e.Target, Property: property}
	xproto.SendEvent(s.conn, false, e.Requestor, 0, string(answer.Bytes()))
}

// screenScale liest die Vergrößerung des Desktops.
func screenScale(conn *xgb.Conn, screen *xproto.ScreenInfo) float64 {
	if r, err := xproto.GetProperty(conn, false, screen.Root, xproto.AtomResourceManager, xproto.AtomString, 0, 16384).Reply(); err == nil {
		if scale, ok := scaleFromResources(string(r.Value)); ok {
			return scale
		}
	}
	if n, err := strconv.ParseFloat(os.Getenv("GDK_SCALE"), 64); err == nil && n >= 1 && n <= 4 {
		return n
	}
	return 1
}

func scaleFromResources(text string) (float64, bool) {
	for _, line := range strings.Split(text, "\n") {
		if value, ok := strings.CutPrefix(line, "Xft.dpi:"); ok {
			if dpi, err := strconv.ParseFloat(strings.TrimSpace(value), 64); err == nil && dpi >= 72 && dpi <= 480 {
				return max(1, dpi/96), true
			}
		}
	}
	return 1, false
}

func iconWords(img *image.RGBA) []uint32 {
	size := img.Bounds().Dx()
	out := []uint32{uint32(size), uint32(size)}
	for i := 0; i < len(img.Pix); i += 4 {
		out = append(out, uint32(img.Pix[i+3])<<24|uint32(img.Pix[i])<<16|uint32(img.Pix[i+1])<<8|uint32(img.Pix[i+2]))
	}
	return out
}
