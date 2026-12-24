package main

import (
	"image"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/godbus/dbus/v5"
	"github.com/godbus/dbus/v5/prop"
)

// Symbol nach dem Standard StatusNotifierItem: KDE, XFCE, Cinnamon, MATE, LXQt, Budgie und Ubuntu zeigen es, GNOME unter
// Debian erst mit der Erweiterung „AppIndicator“. Ohne Symbol führen die Meldung zum neuen VPN und der Eintrag „Bastion
// Connect“ im Startmenü zur selben Liste.

const (
	sniName, sniPath   = "org.kde.StatusNotifierItem", dbus.ObjectPath("/StatusNotifierItem")
	menuName, menuPath = "com.canonical.dbusmenu", dbus.ObjectPath("/MenuBar")
	watcherName        = "org.kde.StatusNotifierWatcher"
	notifyName         = "org.freedesktop.Notifications"
	notifyPath         = dbus.ObjectPath("/org/freedesktop/Notifications")
)

type pixmap struct {
	Width, Height int32
	Data          []byte
}

type toolTip struct {
	Icon        string
	Pixmaps     []pixmap
	Title, Text string
}

type menuNode struct {
	ID         int32
	Properties map[string]dbus.Variant
	Children   []dbus.Variant
}

type menuProperties struct {
	ID         int32
	Properties map[string]dbus.Variant
}

type linuxTray struct {
	conn    *dbus.Conn
	watcher *Watcher
	props   *prop.Properties
	window  sync.Mutex // höchstens ein Fenster mit der Liste
	clip    *x11Surface
	panel   *linuxPanel // nil ohne Bildschirm
	icon    image.Image // gezeigtes Symbol der Firma, nil = Bastion

	mu       sync.Mutex
	menu     []MenuItem
	tip      [2]string
	revision uint32
	known    map[int]time.Time
	notes    map[uint32]bool
}

func startTray() {
	exe, err := os.Executable()
	if err != nil {
		return
	}
	cmd := exec.Command(exe, "tray")
	cmd.SysProcAttr = &syscall.SysProcAttr{Setsid: true} // bleibt, wenn der Browser oder das Terminal endet
	if cmd.Start() == nil {
		_ = cmd.Process.Release()
	}
}

// onlyOne: je Sitzung ein Symbol. Vielleicht endet das andere gerade, weil sein letztes VPN weg ist.
func onlyOne() bool {
	dir := os.Getenv("XDG_RUNTIME_DIR")
	if dir == "" {
		dir = os.TempDir()
	}
	f, err := os.OpenFile(filepath.Join(dir, "bastion-connect-tray.lock"), os.O_CREATE|os.O_RDWR|syscall.O_NOFOLLOW, 0o600)
	if err != nil {
		return true
	}
	for range 25 {
		if syscall.Flock(int(f.Fd()), syscall.LOCK_EX|syscall.LOCK_NB) == nil {
			trayLock = f
			return true
		}
		time.Sleep(200 * time.Millisecond)
	}
	return false
}

var trayLock *os.File // bis zum Ende des Programms

// trayName findet das laufende Programm, damit der Eintrag im Startmenü dessen Fenster öffnet.
const trayName = "org.bastion.AgentWindow"

// runTray zeigt das Symbol, solange ein VPN offen ist oder der Agent sein Fenster anbietet.
func runTray() int { return tray(false) }

// runPanel kommt aus dem Startmenü und zeigt das Fenster gleich.
func runPanel() int { return tray(true) }

func tray(open bool) int {
	conn, err := dbus.ConnectSessionBus()
	if err != nil {
		return 1
	}
	defer conn.Close()
	if open && conn.Object(trayName, sniPath).Call(sniName+".Activate", dbus.FlagNoAutoStart, int32(0), int32(0)).Err == nil {
		return 0
	}
	if !onlyOne() {
		return 0
	}
	t := &linuxTray{conn: conn, known: map[int]time.Time{}, notes: map[uint32]bool{}, revision: 1}
	if t.clip = newWindow(View{Progress: -1, Cancel: -1}, false); t.clip != nil { // unsichtbar, nur für die Zwischenablage
		go t.clip.loop()
	}
	t.watcher = newWatcher(dialStatus, t.change)
	t.menu = trayMenu(nil)
	t.panel = newLinuxPanel(t.watcher, open, t.redraw)
	if t.panel != nil {
		t.panel.tell = func(title, text string) { t.tell(title, text, tr("Agent-Fenster öffnen")) }
	}
	if t.export() != nil {
		return 1
	}
	_, _ = conn.RequestName(trayName, dbus.NameFlagDoNotQueue)
	gone := make(chan struct{})
	if t.panel != nil {
		gone = t.panel.gone
		go t.panel.loop()
		go t.panel.follow()
		go t.panel.followChat()
	}
	signals := make(chan *dbus.Signal, 16)
	conn.Signal(signals)
	_ = conn.AddMatchSignal(dbus.WithMatchInterface("org.freedesktop.DBus"), dbus.WithMatchMember("NameOwnerChanged"), dbus.WithMatchArg(0, watcherName))
	_ = conn.AddMatchSignal(dbus.WithMatchInterface(notifyName), dbus.WithMatchMember("ActionInvoked"))

	last, registered := time.Now().Add(80*time.Second), false
	look := time.NewTicker(700 * time.Millisecond)
	defer look.Stop()
	for {
		t.watcher.look()
		if len(t.watcher.list()) > 0 || t.offered() {
			last = time.Now().Add(2 * time.Second)
			if !registered {
				registered = true
				t.register()
			}
		} else if time.Now().After(last) {
			return 0
		}
		select {
		case <-look.C:
		case <-gone:
			return 0 // Bildschirm weg
		case s, ok := <-signals:
			if !ok {
				return 0 // abgemeldet
			}
			t.signal(s, registered)
		}
	}
}

func (t *linuxTray) signal(s *dbus.Signal, registered bool) {
	switch s.Name {
	case "org.freedesktop.DBus.NameOwnerChanged":
		if len(s.Body) == 3 && s.Body[0] == watcherName && s.Body[2] != "" && registered {
			t.register() // Leiste neu gestartet
		}
	case notifyName + ".ActionInvoked":
		if len(s.Body) == 2 {
			id, _ := s.Body[0].(uint32)
			t.mu.Lock()
			ours := t.notes[id]
			t.mu.Unlock()
			if ours {
				go t.show()
			}
		}
	}
}

func (t *linuxTray) register() {
	t.conn.Object(watcherName, "/StatusNotifierWatcher").Go(watcherName+".RegisterStatusNotifierItem", dbus.FlagNoAutoStart, nil, t.conn.Names()[0])
}

func (t *linuxTray) export() error {
	fixed := func(v any) *prop.Prop { return &prop.Prop{Value: v, Emit: prop.EmitConst} }
	var err error
	t.props, err = prop.Export(t.conn, sniPath, prop.Map{sniName: {
		"Category": fixed("Communications"), "Id": fixed("bastion-connect"), "Title": {Value: "Bastion VPN", Emit: prop.EmitTrue}, "Status": fixed("Active"),
		"WindowId": fixed(int32(0)), "IconName": fixed(""), "IconThemePath": fixed(""), "IconPixmap": {Value: sniPixmaps(nil), Emit: prop.EmitTrue}, "OverlayIconName": fixed(""),
		"OverlayIconPixmap": fixed([]pixmap{}), "AttentionIconName": fixed(""), "AttentionIconPixmap": fixed([]pixmap{}), "AttentionMovieName": fixed(""),
		"ToolTip": {Value: toolTip{Title: "Bastion VPN"}, Emit: prop.EmitTrue}, "ItemIsMenu": fixed(false), "Menu": fixed(menuPath),
	}})
	if err != nil {
		return err
	}
	if _, err = prop.Export(t.conn, menuPath, prop.Map{menuName: {
		"Version": fixed(uint32(3)), "TextDirection": fixed("ltr"), "Status": fixed("normal"), "IconThemePath": fixed([]string{}),
	}}); err != nil {
		return err
	}
	if err = t.conn.Export(sniMethods{t}, sniPath, sniName); err != nil {
		return err
	}
	return t.conn.Export(menuMethods{t}, menuPath, menuName)
}

// sniPixmaps: 32 Bit je Bildpunkt, Deckkraft zuerst.
func sniPixmaps(icon image.Image) []pixmap {
	return []pixmap{sniPixmap(iconImage(icon, 22)), sniPixmap(iconImage(icon, 32)), sniPixmap(iconImage(icon, 64))}
}

func sniPixmap(img *image.RGBA) pixmap {
	size := img.Bounds().Dx()
	data := make([]byte, len(img.Pix))
	for i := 0; i < len(data); i += 4 {
		data[i], data[i+1], data[i+2], data[i+3] = img.Pix[i+3], img.Pix[i], img.Pix[i+1], img.Pix[i+2]
	}
	return pixmap{int32(size), int32(size), data}
}

func (t *linuxTray) offered() bool { return t.panel != nil && t.panel.offered.Load() }

// change: Bei den VPNs hat sich etwas getan.
func (t *linuxTray) change() {
	list := t.watcher.list()
	if t.panel != nil {
		t.panel.post(func() {
			t.panel.vpns = list
			t.redraw()
			t.panel.invalidate()
		})
	} else {
		t.present(list, trayMenu(list), "Bastion VPN", trayTip(list))
	}
	t.mu.Lock()
	var fresh []OpenVPN
	now := map[int]time.Time{}
	for _, s := range list {
		if since, ok := t.known[s.Slot]; !ok || !since.Equal(s.Since) {
			fresh = append(fresh, s)
		}
		now[s.Slot] = s.Since
	}
	t.known = now
	t.mu.Unlock()
	for _, s := range fresh {
		t.notify(s)
	}
}

// redraw läuft auf dem Fensterthread des Agent-Fensters.
func (t *linuxTray) redraw() {
	p := t.panel
	if p.offered.Load() {
		title, text, _ := strings.Cut(p.tip(), "\n")
		t.present(p.vpns, agentMenu(p.Panel, p.vpns), title, text)
		t.setIcon(p.icon(true)) // die Farbe der Leiste verrät Linux nicht, meist ist sie dunkel
	} else {
		t.setIcon(nil)
		t.present(p.vpns, trayMenu(p.vpns), "Bastion VPN", trayTip(p.vpns))
	}
}

func (t *linuxTray) setIcon(icon image.Image) {
	if icon == t.icon {
		return
	}
	t.icon = icon
	t.props.SetMust(sniName, "IconPixmap", sniPixmaps(icon))
	_ = t.conn.Emit(sniPath, sniName+".NewIcon")
}

func (t *linuxTray) present(list []OpenVPN, menu []MenuItem, title, text string) {
	if len(list) > 0 && !t.offered() {
		menu = append(menu, MenuItem{}, MenuItem{ID: menuShow, Label: tr("Verbindungen anzeigen")})
	}
	tip := toolTip{Title: title, Text: text}
	t.mu.Lock()
	sameMenu, sameTip := reflect.DeepEqual(menu, t.menu), tip.Title == t.tip[0] && tip.Text == t.tip[1]
	t.menu, t.tip = menu, [2]string{title, text}
	if !sameMenu {
		t.revision++
	}
	revision := t.revision
	t.mu.Unlock()
	if !sameMenu {
		_ = t.conn.Emit(menuPath, menuName+".LayoutUpdated", revision, int32(0))
	}
	if !sameTip {
		t.props.SetMust(sniName, "Title", title)
		t.props.SetMust(sniName, "ToolTip", tip)
		_ = t.conn.Emit(sniPath, sniName+".NewTitle")
		_ = t.conn.Emit(sniPath, sniName+".NewToolTip")
	}
}

func (t *linuxTray) notify(s OpenVPN) {
	t.tell(tr("VPN verbunden"), connectedText(s), tr("Verbindungen anzeigen"))
}

func (t *linuxTray) tell(title, text, button string) {
	var id uint32
	img := logoImage(64)
	image := struct {
		Width, Height, Stride int32
		Alpha                 bool
		Bits, Channels        int32
		Data                  []byte
	}{64, 64, 64 * 4, true, 8, 4, img.Pix}
	hints := map[string]dbus.Variant{"image-data": dbus.MakeVariant(image), "desktop-entry": dbus.MakeVariant("bastion-connect")}
	call := t.conn.Object(notifyName, notifyPath).Call(notifyName+".Notify", 0, appName, uint32(0), "", title, text,
		[]string{"default", button}, hints, int32(-1))
	if call.Store(&id) == nil {
		t.mu.Lock()
		t.notes[id] = true
		t.mu.Unlock()
	}
}

func (t *linuxTray) show() {
	if t.offered() {
		t.panel.post(t.panel.show)
		return
	}
	if t.window.TryLock() {
		defer t.window.Unlock()
		showList(t.watcher, t.copy)
	}
}

// jump ist show mit einem gewählten Bereich.
func (t *linuxTray) jump(section string) {
	if t.offered() {
		t.panel.post(func() { t.panel.jump(section) })
		return
	}
	t.show()
}

func (t *linuxTray) copy(text string) {
	if t.clip != nil {
		t.clip.run(func() { t.clip.copyText(text) })
	}
}

// showList ist die Liste als Fenster. copyText nil: Das Fenster hält die Zwischenablage selbst.
func showList(watcher *Watcher, copyText func(string)) {
	s := newWindow(View{Progress: -1}, false)
	if s == nil {
		return
	}
	if copyText == nil {
		copyText = s.copyText
	}
	copied := -1
	count := len(watcher.list())
	s.draw = func(p Pointer, scale float64, border bool) Picture {
		return renderTray(watcher.list(), copied, p, scale, border, true)
	}
	s.act = func(button int) {
		list := watcher.list()
		switch {
		case button == hitClose:
			s.closed = true
		case len(list) > 1 && button == trayStopAll(len(list)):
			for _, v := range list {
				watcher.stop(v.Slot)
			}
		case button < 0 || button >= trayStopAll(len(list)):
		case button%2 == 1:
			watcher.stop(list[button/2].Slot)
		default:
			copyText(list[button/2].Address)
			copied = button / 2
			s.redraw()
		}
	}
	s.redraw()
	s.place(true)
	s.show()
	go func() {
		seen := count
		for {
			select {
			case <-s.done:
				return
			case <-time.After(400 * time.Millisecond):
			}
			watcher.look()
			if n := len(watcher.list()); n != seen {
				seen = n
				s.run(func() {
					copied = -1
					s.pointer.Focus, s.pressed = 0, hitNone
					s.redraw()
					s.place(false)
				})
			}
		}
	}()
	s.loop()
}

// ---- Aufrufe der Leiste ----
type sniMethods struct{ t *linuxTray }

func (m sniMethods) Activate(x, y int32) *dbus.Error {
	go m.t.show()
	return nil
}
func (m sniMethods) SecondaryActivate(x, y int32) *dbus.Error         { return m.Activate(x, y) }
func (m sniMethods) ContextMenu(x, y int32) *dbus.Error               { return m.Activate(x, y) }
func (m sniMethods) Scroll(delta int32, direction string) *dbus.Error { return nil }

type menuMethods struct{ t *linuxTray }

func (m menuMethods) snapshot() ([]MenuItem, uint32) {
	m.t.mu.Lock()
	defer m.t.mu.Unlock()
	return m.t.menu, m.t.revision
}

func itemProperties(i MenuItem) map[string]dbus.Variant {
	if i.ID == 0 {
		return map[string]dbus.Variant{"type": dbus.MakeVariant("separator")}
	}
	p := map[string]dbus.Variant{"label": dbus.MakeVariant(menuLabel(i.text())), "enabled": dbus.MakeVariant(!i.Disabled), "visible": dbus.MakeVariant(true)}
	if len(i.Children) > 0 {
		p["children-display"] = dbus.MakeVariant("submenu")
	}
	return p
}

// menuLabel: Ein einzelner Unterstrich markierte sonst eine Taste.
func menuLabel(text string) string {
	out := ""
	for _, r := range text {
		if r == '_' {
			out += "_"
		}
		out += string(r)
	}
	return out
}

// layout nummeriert Trennlinien selbst, jede Zeile braucht eine eigene Nummer.
func layout(items []MenuItem, depth int32, separator *int32) []dbus.Variant {
	out := []dbus.Variant{}
	for _, i := range items {
		id := int32(i.ID)
		if id == 0 {
			*separator++
			id = 100_000 + *separator
		}
		node := menuNode{id, itemProperties(i), []dbus.Variant{}}
		if children := layout(i.Children, depth-1, separator); depth != 1 {
			node.Children = children
		}
		out = append(out, dbus.MakeVariant(node))
	}
	return out
}

func findItem(items []MenuItem, id int32) (MenuItem, bool) {
	for _, i := range items {
		if int32(i.ID) == id {
			return i, true
		}
		if found, ok := findItem(i.Children, id); ok {
			return found, true
		}
	}
	return MenuItem{}, false
}

func (m menuMethods) GetLayout(parent, depth int32, names []string) (uint32, menuNode, *dbus.Error) {
	items, revision := m.snapshot()
	root := map[string]dbus.Variant{"children-display": dbus.MakeVariant("submenu")}
	if parent != 0 {
		i, ok := findItem(items, parent)
		if !ok {
			return revision, menuNode{parent, map[string]dbus.Variant{}, []dbus.Variant{}}, nil
		}
		items, root = i.Children, itemProperties(i)
	}
	separator := int32(0)
	if parent != 0 {
		separator = parent * 100
	}
	node := menuNode{parent, root, []dbus.Variant{}}
	if depth != 0 {
		node.Children = layout(items, depth, &separator)
	}
	return revision, node, nil
}

func (m menuMethods) GetGroupProperties(ids []int32, names []string) ([]menuProperties, *dbus.Error) {
	items, _ := m.snapshot()
	out := []menuProperties{}
	for _, id := range ids {
		if i, ok := findItem(items, id); ok && id != 0 {
			out = append(out, menuProperties{id, itemProperties(i)})
		}
	}
	return out, nil
}

func (m menuMethods) GetProperty(id int32, name string) (dbus.Variant, *dbus.Error) {
	items, _ := m.snapshot()
	if i, ok := findItem(items, id); ok {
		if v, ok := itemProperties(i)[name]; ok {
			return v, nil
		}
	}
	return dbus.MakeVariant(""), nil
}

func (m menuMethods) Event(id int32, event string, data dbus.Variant, timestamp uint32) *dbus.Error {
	if event == "clicked" && id == menuInventory && m.t.offered() {
		m.t.panel.post(func() {
			m.t.panel.takeInventory()
			m.t.redraw()
		})
		return nil
	}
	if event == "clicked" {
		go menuClick(int(id), m.t.watcher, m.t.jump, m.t.copy)
	}
	return nil
}

type menuEvent struct {
	ID        int32
	Event     string
	Data      dbus.Variant
	Timestamp uint32
}

func (m menuMethods) EventGroup(events []menuEvent) ([]int32, *dbus.Error) {
	for _, e := range events {
		_ = m.Event(e.ID, e.Event, e.Data, e.Timestamp)
	}
	return []int32{}, nil
}

func (m menuMethods) AboutToShow(id int32) (bool, *dbus.Error) { return false, nil }
func (m menuMethods) AboutToShowGroup(ids []int32) ([]int32, []int32, *dbus.Error) {
	return []int32{}, []int32{}, nil
}
