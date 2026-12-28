package main

import (
	"encoding/binary"
	"errors"
	"net"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strings"
	"sync/atomic"
	"syscall"
	"time"

	"github.com/jezek/xgb"
	"github.com/jezek/xgb/xproto"
)

// Fenster des Agents unter Linux. Es gehört zum selben Programm wie das Symbol der VPNs, so gibt es immer nur eins. Der Agent
// startet das Programm bei dem Benutzer, der am Bildschirm arbeitet.

const agentWindowSocket = "/run/bastion-agent/ui.sock"

func dialAgent() (net.Conn, error) { return dialSocket(agentWindowSocket) }

func loadDesktop() bool { return true }

// deviceLook richtet sich nach dem Desktop, bis der Benutzer selbst umschaltet.
func deviceLook() panelLook {
	l, ok := savedLook()
	if ok {
		return l
	}
	for _, name := range []string{"LANGUAGE", "LC_ALL", "LC_MESSAGES", "LANG"} {
		if value := os.Getenv(name); value != "" {
			l.English = !strings.HasPrefix(value, "de")
			break
		}
	}
	out, _ := exec.Command("gsettings", "get", "org.gnome.desktop.interface", "color-scheme").Output()
	l.Light = !strings.Contains(string(out), "dark")
	return l
}

type linuxPanel struct {
	*Panel
	x       *x11Window
	posts   chan func()
	events  chan xgb.Event
	gone    chan struct{} // Bildschirm weg
	size    [2]int
	visible atomic.Bool
	offered atomic.Bool // der Agent bietet sein Fenster hier an
	waiting bool        // öffnen, sobald der Agent geantwortet hat
	dirty   bool
	plain   xproto.Cursor
	finger  xproto.Cursor
	beamed  xproto.Cursor
	shape   xproto.Cursor                  // gerade gezeigt
	paste   func(kind string, data []byte) // wartet auf die Zwischenablage
	pasting []byte                         // große Inhalte kommen in Stücken
	kind    string
	keys    *xproto.GetKeyboardMappingReply
	first   xproto.Keycode
	changed func() // Menü und Symbol neu
	tell    func(title, text string)
	front   atomic.Bool
	only    bool // eigenes Fenster nur mit dem Chat, ohne Symbol
}

const panelEvents = xproto.EventMaskExposure | xproto.EventMaskKeyPress | xproto.EventMaskButtonPress | xproto.EventMaskButtonRelease |
	xproto.EventMaskPointerMotion | xproto.EventMaskLeaveWindow | xproto.EventMaskStructureNotify | xproto.EventMaskFocusChange | xproto.EventMaskPropertyChange

func newLinuxPanel(watch *Watcher, open bool, changed func()) *linuxPanel {
	x := openX11("Bastion Agent", "bastion-agent", panelEvents)
	if x == nil {
		return nil
	}
	m := &linuxPanel{x: x, posts: make(chan func(), 256), events: make(chan xgb.Event), gone: make(chan struct{}), waiting: open, changed: changed}
	m.Panel = newPanel(m, &agentClient{dial: dialAgent})
	m.watch = watch
	l := deviceLook()
	m.english, m.light, m.look = l.English, l.Light, look(l.Light, "")
	m.scale = screenScale(x.conn, x.screen)
	m.plain, m.finger, m.beamed = m.cursor(68), m.cursor(60), m.cursor(152) // Nummern aus der Zeigerschrift von X11
	m.x.words("_NET_WM_WINDOW_TYPE", "ATOM", uint32(m.x.atom("_NET_WM_WINDOW_TYPE_NORMAL")))
	m.titleColor()
	m.readKeys()
	return m
}

func (m *linuxPanel) cursor(shape uint16) xproto.Cursor {
	font, _ := xproto.NewFontId(m.x.conn)
	id, _ := xproto.NewCursorId(m.x.conn)
	xproto.OpenFont(m.x.conn, font, uint16(len("cursor")), "cursor")
	xproto.CreateGlyphCursor(m.x.conn, id, font, font, shape, shape+1, 0, 0, 0, 0xffff, 0xffff, 0xffff)
	xproto.CloseFont(m.x.conn, font)
	return id
}

// runChatWindow zeigt nur den Chat. Er gehört dem Benutzer und braucht kein eingeschaltetes Agent-Fenster.
func runChatWindow() int {
	m := newLinuxPanel(newWatcher(dialStatus, func() {}), true, func() {})
	if m == nil {
		return 1
	}
	m.only, m.mode, m.section = true, "chat", "chat"
	go m.follow()
	go m.followChat()
	m.loop()
	return 0
}

// loop ist der Fensterthread. Nur er fasst Panel und Fenster an.
func (m *linuxPanel) loop() {
	go func() {
		defer close(m.gone)
		for {
			event, err := m.x.conn.WaitForEvent()
			if event == nil && err == nil {
				return
			}
			if event != nil {
				m.events <- event
			}
		}
	}()
	for {
		select {
		case <-m.gone:
			return
		case event := <-m.events:
			m.handle(event)
		case f := <-m.posts:
			f()
		}
		if m.dirty && len(m.events) == 0 && len(m.posts) == 0 {
			m.paint()
		}
	}
}

// follow fragt den Agent, bis das Programm endet. Bietet er das Fenster nicht mehr an, verschwindet es.
func (m *linuxPanel) follow() {
	exe, _ := os.Executable()
	last := time.Now()
	for {
		state, ok := m.refresh()
		if ok {
			last = time.Now()
		}
		away := time.Since(last)
		if ok || away > 5*time.Minute || away > 30*time.Second && !m.only { // ein offener Chat übersteht ein Agent-Update
			offered := ok && !state.Quit
			// Der Agent hat eine neuere Version davon: Platz machen, sobald niemand mehr etwas davon braucht. Er startet sie dann.
			if offered && state.Program != "" && filepath.Clean(state.Program) != exe && !m.visible.Load() && len(m.watch.list()) == 0 {
				offered = false
			}
			m.post(func() { m.offer(offered) })
		}
		pause := 4 * time.Second
		if m.visible.Load() {
			pause = 1500 * time.Millisecond
		}
		time.Sleep(pause)
	}
}

func (m *linuxPanel) offer(on bool) {
	if m.offered.Swap(on) != on && !on || m.only && !on {
		m.hide()
	}
	if on && m.waiting {
		m.waiting = false
		m.show()
	}
	m.changed()
}

// ---- panelHost ----

func (m *linuxPanel) invalidate()                 { m.dirty = m.visible.Load() }
func (m *linuxPanel) post(f func())               { m.posts <- f }
func (m *linuxPanel) active() (shown, front bool) { return m.visible.Load(), m.front.Load() }
func (m *linuxPanel) raise()                      { m.show() }
func (m *linuxPanel) notify(title, text string) {
	if m.tell != nil {
		go m.tell(title, text)
	}
}
func (m *linuxPanel) copyText(text string) bool {
	m.x.copyText(text)
	return true
}

// fetch fragt das Programm, dem die Zwischenablage gehört. Die Antwort kommt als Ereignis, ohne Inhalt dieser Art ist sie leer.
func (m *linuxPanel) fetch(kind string, done func(kind string, data []byte)) {
	m.paste, m.pasting, m.kind = done, nil, ""
	xproto.ConvertSelection(m.x.conn, m.x.id, m.x.atom("CLIPBOARD"), m.x.atom(kind), m.x.atom("BASTION_PASTE"), xproto.TimeCurrentTime)
}

func (m *linuxPanel) pasteText(done func(string)) {
	if m.x.copied != "" {
		done(m.x.copied)
		return
	}
	m.fetch("UTF8_STRING", func(_ string, data []byte) {
		if len(data) > 0 && len(data) < 1<<20 {
			done(strings.ToValidUTF8(string(data), ""))
		}
	})
}

func (m *linuxPanel) pasteFiles(done func([]string, []byte)) {
	if m.x.copied != "" {
		done(nil, nil)
		return
	}
	m.fetch("TARGETS", func(_ string, data []byte) {
		offers := func(kind string) bool {
			for i := 0; i+4 <= len(data); i += 4 {
				if xproto.Atom(binary.LittleEndian.Uint32(data[i:])) == m.x.atom(kind) {
					return true
				}
			}
			return false
		}
		switch {
		case offers("text/uri-list"):
			m.fetch("text/uri-list", func(_ string, list []byte) { done(pathsOf(string(list)), nil) })
		case offers("image/png") && !offers("UTF8_STRING"):
			m.fetch("image/png", func(_ string, picture []byte) { done(nil, picture) })
		default:
			done(nil, nil)
		}
	})
}

// pathsOf liest die Dateien aus einer Liste von Adressen.
func pathsOf(list string) (out []string) {
	for _, line := range strings.Fields(list) {
		if u, err := url.Parse(line); err == nil && u.Scheme == "file" {
			out = append(out, u.Path)
		}
	}
	return out
}

const pasteLimit = 300 << 20

func (m *linuxPanel) pasted(e xproto.SelectionNotifyEvent) {
	if m.paste == nil {
		return
	}
	if e.Property == 0 {
		m.pasteDone(nil)
		return
	}
	kind, data := m.property(e.Property)
	if kind == m.x.atom("INCR") { // kommt in Stücken, jedes meldet sich als geänderte Eigenschaft
		m.kind = "INCR"
		return
	}
	m.pasteDone(data)
}

func (m *linuxPanel) pastedPart(e xproto.PropertyNotifyEvent) {
	if m.kind != "INCR" || e.State != xproto.PropertyNewValue || e.Atom != m.x.atom("BASTION_PASTE") {
		return
	}
	if _, part := m.property(e.Atom); len(part) > 0 && len(m.pasting) < pasteLimit {
		m.pasting = append(m.pasting, part...)
	} else {
		m.pasteDone(m.pasting)
	}
}

func (m *linuxPanel) pasteDone(data []byte) {
	done := m.paste
	m.paste, m.pasting, m.kind = nil, nil, ""
	if done != nil {
		done("", data)
	}
}

// property liest eine Eigenschaft ganz und löscht sie, das ist zugleich das Zeichen für das nächste Stück.
func (m *linuxPanel) property(name xproto.Atom) (kind xproto.Atom, data []byte) {
	for at := uint32(0); ; {
		part, err := xproto.GetProperty(m.x.conn, true, m.x.id, name, xproto.GetPropertyTypeAny, at, 50_000).Reply()
		if err != nil {
			return kind, nil
		}
		kind, data = part.Type, append(data, part.Value...)
		if part.BytesAfter == 0 || len(data) > pasteLimit {
			return kind, data
		}
		at += uint32(len(part.Value) / 4)
	}
}

// pickFiles nimmt den Dateidialog des Desktops, das Fenster zeichnet selbst keinen.
func (m *linuxPanel) pickFiles(done func([]string)) {
	for _, call := range [][]string{{"kdialog", "--getopenfilename", "--multiple", "--separate-output", "."}, {"zenity", "--file-selection", "--multiple", "--separator=\n"}, {"qarma", "--file-selection", "--multiple", "--separator=\n"}} {
		path, err := exec.LookPath(call[0])
		if err != nil || call[0] == "kdialog" && !strings.Contains(os.Getenv("XDG_CURRENT_DESKTOP"), "KDE") {
			continue
		}
		go func() {
			cmd := exec.Command(path, call[1:]...)
			cmd.Dir, _ = os.UserHomeDir()
			out, err := cmd.Output()
			if err != nil {
				return // abgebrochen
			}
			paths := slices.DeleteFunc(strings.Split(string(out), "\n"), func(s string) bool { return s == "" })
			m.post(func() { done(paths) })
		}()
		return
	}
	m.say(m.t("Zum Auswählen fehlt ein Programm. Kopieren Sie die Datei und fügen Sie sie hier mit Strg+V ein."))
}

func allowForeground() {}

func startPanel() error {
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	return startForUser([]string{exe, "tray"})
}

func downloadFolder() string {
	home, _ := os.UserHomeDir()
	if out, err := exec.Command("xdg-user-dir", "DOWNLOAD").Output(); err == nil {
		if path := strings.TrimSpace(string(out)); filepath.IsAbs(path) && filepath.Clean(path) != filepath.Clean(home) {
			return path
		}
	}
	return filepath.Join(home, "Downloads")
}

// markDownloaded: Linux kennt kein solches Kennzeichen. Ausführbar ist die Datei ohnehin nicht.
func markDownloaded(string) {}

func (m *linuxPanel) saveLook(english, light bool) {
	m.titleColor()
	m.branded()
	panelLook{english, light}.save()
}

// launch öffnet ein Programm mit den Rechten des Benutzers.
func (m *linuxPanel) launch(tool string) error {
	call := firstTool(tool, exec.LookPath)
	if call == nil {
		return errors.New("Unbekanntes Werkzeug.")
	}
	return startForUser(call)
}

// startForUser gibt das Programm an die Sitzung des Benutzers ab. Als Kind dieses Programms würde es enden, wenn sich der
// Agent aktualisiert.
func startForUser(call []string) error {
	if path, err := exec.LookPath("systemd-run"); err == nil {
		args := []string{"--user", "--collect", "--quiet"}
		for _, v := range os.Environ() {
			if name, _, _ := strings.Cut(v, "="); name != "PATH" && name != "HOME" {
				args = append(args, "--setenv="+v)
			}
		}
		if exec.Command(path, append(append(args, "--"), call...)...).Run() == nil {
			return nil
		}
	}
	cmd := exec.Command(call[0], call[1:]...)
	cmd.SysProcAttr = &syscall.SysProcAttr{Setsid: true}
	if err := cmd.Start(); err != nil {
		return err
	}
	go func() { _ = cmd.Wait() }()
	return nil
}

// ---- Fenster ----

func (m *linuxPanel) branded() {
	m.x.title(m.windowTitle())
	m.x.words("_NET_WM_ICON", "CARDINAL", iconWords(iconImage(m.icon(!m.light), 48))...)
	m.changed()
}

func (m *linuxPanel) titleColor() {
	variant := "dark"
	if m.light {
		variant = "light"
	}
	m.x.text("_GTK_THEME_VARIANT", "UTF8_STRING", variant)
}

// show holt das Fenster auf den Bildschirm mit der Maus. Ist ein VPN offen, geht es wohl darum.
func (m *linuxPanel) show() {
	if !m.offered.Load() {
		return
	}
	if !m.visible.Load() {
		m.scale = screenScale(m.x.conn, m.x.screen)
		area := m.x.workArea()
		width, height := min(int(panelStart*m.scale), area.Dx()), min(int(780*m.scale), area.Dy()-int(40*m.scale)) // oben kommt noch die Titelleiste
		x, y := area.Min.X+(area.Dx()-width)/2, area.Min.Y+(area.Dy()-height)/2
		const position, size, smallest = 1 << 2, 1 << 3, 1 << 4
		hints := make([]uint32, 18)
		hints[0], hints[1], hints[2], hints[3], hints[4] = position|size|smallest, uint32(x), uint32(y), uint32(width), uint32(height)
		hints[5], hints[6] = uint32(min(panelMinW*m.scale, float64(width))), uint32(min(panelMinH*m.scale, float64(height)))
		m.x.words("WM_NORMAL_HINTS", "WM_SIZE_HINTS", hints...)
		xproto.ConfigureWindow(m.x.conn, m.x.id, xproto.ConfigWindowX|xproto.ConfigWindowY|xproto.ConfigWindowWidth|xproto.ConfigWindowHeight,
			[]uint32{uint32(x), uint32(y), uint32(width), uint32(height)})
		m.size = [2]int{width, height}
		m.visible.Store(true)
		m.open(m.firstSection())
		xproto.MapWindow(m.x.conn, m.x.id)
	}
	xproto.ConfigureWindow(m.x.conn, m.x.id, xproto.ConfigWindowStackMode, []uint32{xproto.StackModeAbove})
	m.x.tell("_NET_ACTIVE_WINDOW", 2, 0, 0)
	m.invalidate()
}

func (m *linuxPanel) hide() {
	if m.only { // ohne Symbol gibt es nichts, was bleiben müsste
		os.Exit(0)
	}
	if m.visible.Swap(false) {
		// Auch der Fenstermanager muss es erfahren, wenn das Fenster gerade abgelegt ist.
		xproto.UnmapWindow(m.x.conn, m.x.id)
		event := xproto.UnmapNotifyEvent{Event: m.x.screen.Root, Window: m.x.id}
		xproto.SendEvent(m.x.conn, false, m.x.screen.Root, xproto.EventMaskSubstructureNotify|xproto.EventMaskSubstructureRedirect, string(event.Bytes()))
	}
}

func (m *linuxPanel) paint() {
	m.dirty = false
	if m.visible.Load() && m.size[0] > 0 && m.size[1] > 0 {
		m.x.picture(m.render(m.size[0], m.size[1], m.scale))
		m.x.paint()
	}
}

func (m *linuxPanel) handle(event xgb.Event) {
	switch e := event.(type) {
	case xproto.ExposeEvent:
		if e.Count == 0 {
			m.x.paint()
		}
	case xproto.ConfigureNotifyEvent:
		if size := [2]int{int(e.Width), int(e.Height)}; size != m.size {
			m.size = size
			m.invalidate()
		}
	case xproto.FocusInEvent:
		m.front.Store(true)
	case xproto.FocusOutEvent:
		m.front.Store(false)
	case xproto.MotionNotifyEvent:
		m.point(int(e.EventX), int(e.EventY))
	case xproto.LeaveNotifyEvent:
		if e.State&xproto.ButtonMask1 == 0 {
			m.point(-1, -1)
		}
	case xproto.ButtonPressEvent:
		switch e.Detail {
		case 1:
			m.press(int(e.EventX), int(e.EventY), e.State&xproto.ModMaskShift != 0)
		case 3:
			m.rightPressed(int(e.EventX), int(e.EventY))
		case 4:
			m.wheel(3)
		case 5:
			m.wheel(-3)
		}
	case xproto.ButtonReleaseEvent:
		if e.Detail == 1 {
			m.released(int(e.EventX), int(e.EventY))
		}
	case xproto.KeyPressEvent:
		m.keyDown(e.Detail, e.State)
	case xproto.MappingNotifyEvent:
		m.readKeys()
	case xproto.ClientMessageEvent:
		if e.Format == 32 && xproto.Atom(e.Data.Data32[0]) == m.x.atom("WM_DELETE_WINDOW") {
			m.hide() // das Symbol bleibt, das Fenster kommt wieder
		}
	case xproto.SelectionRequestEvent:
		m.x.answerPaste(e)
	case xproto.SelectionNotifyEvent:
		m.pasted(e)
	case xproto.PropertyNotifyEvent:
		m.pastedPart(e)
	case xproto.SelectionClearEvent:
		m.x.copied = ""
	}
}

func (m *linuxPanel) point(x, y int) {
	shape := m.plain
	if m.moved(x, y) {
		shape = m.finger
	} else if m.beam {
		shape = m.beamed
	}
	if shape != m.shape {
		m.shape = shape
		xproto.ChangeWindowAttributes(m.x.conn, m.x.id, xproto.CwCursor, []uint32{uint32(shape)})
	}
}

// keyDown: Tastennummern des Kernels plus 8, bei jeder Belegung gleich.
func (m *linuxPanel) keyDown(code xproto.Keycode, state uint16) {
	control, shift := state&xproto.ModMaskControl != 0, state&xproto.ModMaskShift != 0
	switch code {
	case 9: // Esc
		if !m.escape() {
			m.hide()
		}
		return
	case 23:
		if shift {
			m.next(-1)
		} else {
			m.next(1)
		}
		return
	case 36, 104:
		m.enter()
		return
	case 65:
		if !m.typing {
			m.enter()
			return
		}
	case 22:
		m.edit("back", false, control)
		return
	case 113:
		m.edit("left", shift, control)
		return
	case 114:
		m.edit("right", shift, control)
		return
	case 110:
		m.edit("home", shift, false)
		return
	case 115:
		m.edit("end", shift, false)
		return
	case 119:
		if shift {
			m.edit("cut", false, false)
		} else {
			m.edit("delete", false, control)
		}
		return
	case 118: // Einfg
		if control {
			m.edit("copy", false, false)
		} else if shift {
			m.edit("paste", false, false)
		}
		return
	case 135:
		m.menuKey()
		return
	case 111:
		m.wheel(2)
		return
	case 116:
		m.wheel(-2)
		return
	case 112:
		m.wheel(m.Panel.view / 20)
		return
	case 117:
		m.wheel(-m.Panel.view / 20)
		return
	}
	r := m.letter(code, state)
	switch {
	case control && r == 'f':
		m.focusSearch()
	case control && r == 'w':
		m.hide()
	case control:
		m.shortcut(r, shift)
	case r != 0:
		m.typed(r)
	}
}

func (m *linuxPanel) readKeys() {
	setup := xproto.Setup(m.x.conn)
	m.first = setup.MinKeycode
	m.keys, _ = xproto.GetKeyboardMapping(m.x.conn, setup.MinKeycode, byte(setup.MaxKeycode-setup.MinKeycode+1)).Reply()
}

func (m *linuxPanel) letter(code xproto.Keycode, state uint16) rune {
	if m.keys == nil || code < m.first {
		return 0
	}
	n := int(m.keys.KeysymsPerKeycode)
	at := int(code-m.first) * n
	if n == 0 || at+n > len(m.keys.Keysyms) {
		return 0
	}
	return letterOf(m.keys.Keysyms[at:at+n], state)
}

// letterOf wählt das Zeichen einer Taste: zwei Belegungen mit je zwei Ebenen, danach die Ebenen mit AltGr.
func letterOf(syms []xproto.Keysym, state uint16) rune {
	level := 0
	if state&xproto.ModMaskShift != 0 {
		level = 1
	}
	if state&(1<<13) != 0 && len(syms) >= 4 && syms[2] != 0 { // zweite Belegung
		level += 2
	} else if state&xproto.ModMask5 != 0 && len(syms) >= 6 {
		level += 4
	}
	if level >= len(syms) {
		return 0
	}
	if syms[level] == 0 && level&1 == 1 {
		level--
	}
	r := keysymRune(syms[level])
	if state&xproto.ModMaskLock != 0 && level&1 == 0 {
		if upper := []rune(strings.ToUpper(string(r))); len(upper) == 1 {
			r = upper[0]
		}
	}
	return r
}

func keysymRune(sym xproto.Keysym) rune {
	switch {
	case sym >= 0x20 && sym <= 0x7e, sym >= 0xa0 && sym <= 0xff:
		return rune(sym)
	case sym >= 0xffaa && sym <= 0xffb9: // Ziffernblock
		return rune(sym - 0xff80)
	case sym == 0x20ac:
		return '€'
	case sym > 0x01000000 && sym <= 0x0110ffff:
		return rune(sym - 0x01000000)
	}
	return 0
}
