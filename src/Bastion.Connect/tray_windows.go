package main

import (
	"net"
	"os"
	"os/exec"
	"strconv"
	"sync"
	"time"
	"unsafe"

	"github.com/Microsoft/go-winio"
	"golang.org/x/sys/windows"
)

const (
	statusPipe = `\\.\pipe\BastionVPN-`

	wmActivate           = 0x06
	wmTray, wmTrayChange = 0x8003, 0x8004
	ninSelect            = 0x400
	ninKeySelect         = 0x401
	wmContextMenu        = 0x7b
	trayID               = 1
)

var (
	shell32          = windows.NewLazySystemDLL("shell32.dll")
	pNotifyIcon      = shell32.NewProc("Shell_NotifyIconW")
	pNotifyIconRect  = shell32.NewProc("Shell_NotifyIconGetRect")
	pRegisterMessage = user32.NewProc("RegisterWindowMessageW")
	pMonitorFromRect = user32.NewProc("MonitorFromRect")
	pOpenClipboard   = user32.NewProc("OpenClipboard")
	pEmptyClipboard  = user32.NewProc("EmptyClipboard")
	pSetClipboard    = user32.NewProc("SetClipboardData")
	pCloseClipboard  = user32.NewProc("CloseClipboard")
	pGlobalAlloc     = kernel32.NewProc("GlobalAlloc")
	pGlobalLock      = kernel32.NewProc("GlobalLock")
	pGlobalUnlock    = kernel32.NewProc("GlobalUnlock")
	pGlobalFree      = kernel32.NewProc("GlobalFree")
)

type notifyIcon struct {
	Size            uint32
	Hwnd            windows.HWND
	ID              uint32
	Flags           uint32
	CallbackMessage uint32
	Icon            windows.Handle
	Tip             [128]uint16
	State           uint32
	StateMask       uint32
	Info            [256]uint16
	Version         uint32
	InfoTitle       [64]uint16
	InfoFlags       uint32
	GUID            windows.GUID
	BalloonIcon     windows.Handle
}

func listenStatus(slot int) (net.Listener, error) {
	return winio.ListenPipe(statusPipe+strconv.Itoa(slot), &winio.PipeConfig{SecurityDescriptor: pipeSecurity})
}

func dialStatus(slot int) (net.Conn, error) {
	timeout := 200 * time.Millisecond
	return winio.DialPipe(statusPipe+strconv.Itoa(slot), &timeout)
}

// startTray öffnet das Symbol in der Sitzung des Benutzers. Läuft dort schon eins, beendet sich das neue von selbst.
func startTray() {
	exe, err := os.Executable()
	if err != nil {
		return
	}
	if cmd := exec.Command(exe, "tray"); cmd.Start() == nil {
		_ = cmd.Process.Release()
	}
}

// trayIcon ist das Symbol neben der Uhr.
type trayIcon struct {
	hwnd  windows.HWND
	icon  windows.Handle
	added bool
}

func newTrayIcon(hwnd windows.HWND) trayIcon {
	instance, _, _ := pGetModuleHandle.Call(0)
	icon, _, _ := pLoadIcon.Call(instance, appIcon)
	if icon == 0 {
		icon, _, _ = pLoadIcon.Call(0, 32512)
	}
	return trayIcon{hwnd: hwnd, icon: windows.Handle(icon)}
}

// show zeigt das Symbol mit seinem Hinweis. Mit title kommt dazu eine Meldung.
func (t *trayIcon) show(tip, title, text string) {
	if !t.added {
		t.added = t.send(0, tip, "", "")
		t.send(4, tip, "", "") // Verhalten ab Windows Vista
	}
	t.send(1, tip, title, text)
}

func (t *trayIcon) remove() {
	t.send(2, "", "", "")
	t.added = false
}

func (t *trayIcon) send(action uintptr, tip, title, text string) bool {
	n := notifyIcon{Hwnd: t.hwnd, ID: trayID, Flags: 0x1 | 0x2 | 0x4 | 0x80, CallbackMessage: wmTray, Icon: t.icon, Version: 4}
	n.Size = uint32(unsafe.Sizeof(n))
	put(n.Tip[:], tip)
	if title != "" {
		n.Flags |= 0x10
		n.InfoFlags = 0x4 | 0x20 | 0x10 // eigenes Symbol, groß, ohne Ton
		n.BalloonIcon = t.icon
		put(n.InfoTitle[:], title)
		put(n.Info[:], text)
	}
	ok, _, _ := pNotifyIcon.Call(action, uintptr(unsafe.Pointer(&n)))
	return ok != 0
}

type tray struct {
	w       *winSurface
	watcher *Watcher
	icon    trayIcon
	restart uint32 // Nachricht, wenn die Taskleiste neu entsteht

	mu   sync.Mutex
	list []OpenVPN

	known  map[int]time.Time
	shown  bool
	hidden time.Time
	copied int
	anchor rect
}

// runTray zeigt das Symbol, solange auf diesem PC ein VPN offen ist.
func runTray() int {
	name, _ := windows.UTF16PtrFromString(`Local\BastionVPNTray`)
	mutex, _ := windows.CreateMutex(nil, false, name)
	if mutex == 0 {
		return 1
	}
	w := newWindow(View{Progress: -1, Cancel: -1}, windowStyle{tool: true, topmost: true})
	if w == nil {
		return 1
	}
	// Vielleicht schließt sich das andere Symbol gerade, weil sein letztes VPN endete.
	if s, _ := windows.WaitForSingleObject(mutex, 5000); s != windows.WAIT_OBJECT_0 && s != windows.WAIT_ABANDONED {
		return 0
	}
	// Das Fenster des Agents zeigt die VPNs mit. Beendet es sich gerade, übernimmt dieses Symbol.
	for range 16 {
		if !panelRuns() {
			break
		}
		time.Sleep(500 * time.Millisecond)
	}
	if panelRuns() {
		return 0
	}
	t := &tray{w: w, known: map[int]time.Time{}, copied: -1}
	created, _ := windows.UTF16PtrFromString("TaskbarCreated")
	id, _, _ := pRegisterMessage.Call(uintptr(unsafe.Pointer(created)))
	t.restart = uint32(id)
	t.icon = newTrayIcon(w.hwnd)
	w.draw = func(p Pointer, scale float64, border bool) Picture {
		return renderTray(t.entries(), t.copied, p, scale, border, false)
	}
	w.act = t.act
	w.message = t.message
	w.redraw()

	t.watcher = newWatcher(dialStatus, func() { w.post(wmTrayChange) })
	go func() {
		last := time.Now().Add(80 * time.Second) // so lange darf der Aufbau dauern
		for {
			t.watcher.look()
			if len(t.watcher.list()) > 0 {
				last = time.Now().Add(2 * time.Second)
			}
			if time.Now().After(last) || panelRuns() {
				w.post(wmQuit)
				return
			}
			time.Sleep(700 * time.Millisecond)
		}
	}()
	w.loop()
	t.icon.remove()
	return 0
}

func (t *tray) entries() []OpenVPN {
	t.mu.Lock()
	defer t.mu.Unlock()
	return t.list
}

func (t *tray) message(message uint32, wp, lp uintptr) (uintptr, bool) {
	switch message {
	case wmTray:
		switch uint32(lp) & 0xffff {
		case ninSelect, ninKeySelect, wmContextMenu:
			if !t.shown && time.Since(t.hidden) > 300*time.Millisecond { // sonst hat derselbe Klick die Liste gerade geschlossen
				t.show()
			}
		}
		return 0, true
	case wmTrayChange:
		t.change()
		return 0, true
	case wmActivate:
		if wp&0xffff == 0 {
			t.hide()
		}
		return 0, false
	case t.restart:
		if t.icon.added {
			t.icon.added = false
			t.change()
		}
		return 0, true
	}
	return 0, false
}

func (t *tray) change() {
	list := t.watcher.list()
	t.mu.Lock()
	t.list = list
	t.mu.Unlock()
	t.copied = -1
	if len(list) == 0 {
		t.hide()
		t.icon.remove()
		clear(t.known)
		return
	}
	var fresh *OpenVPN
	now := map[int]time.Time{}
	for i, s := range list {
		if since, ok := t.known[s.Slot]; !ok || !since.Equal(s.Since) {
			fresh = &list[i]
		}
		now[s.Slot] = s.Since
	}
	t.known = now
	if fresh != nil {
		t.icon.show(trayTip(list), tr("VPN verbunden"), vpnMessage(*fresh))
	} else {
		t.icon.show(trayTip(list), "", "")
	}
	t.w.pointer.Focus = min(t.w.pointer.Focus, 2*len(list)-1)
	t.w.redraw()
	if t.shown {
		t.place()
	}
}

func vpnMessage(s OpenVPN) string {
	if s.Address == "" {
		return s.Device
	}
	return s.Device + "\n" + s.Address
}

func put(field []uint16, text string) {
	u, err := windows.UTF16FromString(text)
	if err != nil {
		return
	}
	copy(field[:len(field)-1], u)
}

func (t *tray) show() {
	if len(t.entries()) == 0 {
		return
	}
	t.shown, t.copied = true, -1
	t.w.pointer = Pointer{Hover: hitNone}
	t.w.redraw()
	t.anchor = t.iconRect()
	t.place()
	pShowWindow.Call(uintptr(t.w.hwnd), 5)
	pSetForeground.Call(uintptr(t.w.hwnd))
}

func (t *tray) hide() {
	if t.shown {
		t.shown, t.hidden = false, time.Now()
		pShowWindow.Call(uintptr(t.w.hwnd), 0)
	}
}

// iconRect ist der Platz des Symbols, ersatzweise der Mauszeiger, der gerade darauf geklickt hat.
func (t *tray) iconRect() (icon rect) {
	id := struct {
		Size uint32
		Hwnd windows.HWND
		ID   uint32
		GUID windows.GUID
	}{Hwnd: t.w.hwnd, ID: trayID}
	id.Size = uint32(unsafe.Sizeof(id))
	if r, _, _ := pNotifyIconRect.Call(uintptr(unsafe.Pointer(&id)), uintptr(unsafe.Pointer(&icon))); r != 0 {
		var mouse point
		pGetCursorPos.Call(uintptr(unsafe.Pointer(&mouse)))
		icon = rect{mouse.X, mouse.Y, mouse.X, mouse.Y}
	}
	return icon
}

// place setzt die Liste an das Symbol, egal an welchem Bildschirmrand die Taskleiste liegt.
func (t *tray) place() {
	icon := t.anchor
	monitor, _, _ := pMonitorFromRect.Call(uintptr(unsafe.Pointer(&icon)), 2)
	info := monitorInfo{Size: uint32(unsafe.Sizeof(monitorInfo{}))}
	pGetMonitorInfo.Call(monitor, uintptr(unsafe.Pointer(&info)))
	b := t.w.pic.Image.Bounds()
	width, height, gap := int32(b.Dx()), int32(b.Dy()), int32(10*t.w.scale)
	x := (icon.Left + icon.Right - width) / 2
	y := icon.Top - height - gap
	if y < info.Work.Top {
		y = icon.Bottom + gap
	}
	x = max(info.Work.Left+gap, min(x, info.Work.Right-width-gap))
	y = max(info.Work.Top+gap, min(y, info.Work.Bottom-height-gap))
	pSetWindowPos.Call(uintptr(t.w.hwnd), ^uintptr(0), uintptr(x), uintptr(y), uintptr(width), uintptr(height), 0x10)
}

func (t *tray) act(button int) {
	list := t.entries()
	switch {
	case button == hitClose:
		t.hide()
	case button == trayStopAll(len(list)):
		for _, s := range list {
			t.watcher.stop(s.Slot)
		}
	case button < 0 || button > trayStopAll(len(list)):
	case button%2 == 1:
		t.watcher.stop(list[button/2].Slot)
	case copyText(t.w.hwnd, list[button/2].Address):
		t.copied = button / 2
		t.w.redraw()
	}
}

func copyText(hwnd windows.HWND, text string) bool {
	u, err := windows.UTF16FromString(text)
	if err != nil || text == "" {
		return false
	}
	if ok, _, _ := pOpenClipboard.Call(uintptr(hwnd)); ok == 0 {
		return false
	}
	defer pCloseClipboard.Call()
	pEmptyClipboard.Call()
	h, _, _ := pGlobalAlloc.Call(0x2, uintptr(len(u)*2))
	if h == 0 {
		return false
	}
	p, _, _ := pGlobalLock.Call(h)
	if p == 0 {
		pGlobalFree.Call(h)
		return false
	}
	_ = windows.WriteProcessMemory(windows.CurrentProcess(), p, (*byte)(unsafe.Pointer(&u[0])), uintptr(len(u)*2), nil)
	pGlobalUnlock.Call(h)
	if ok, _, _ := pSetClipboard.Call(13, h); ok == 0 { // danach gehört der Speicher Windows
		pGlobalFree.Call(h)
		return false
	}
	return true
}
