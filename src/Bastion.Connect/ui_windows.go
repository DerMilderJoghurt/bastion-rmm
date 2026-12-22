package main

import (
	"math"
	"runtime"
	"sync"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	user32   = windows.NewLazySystemDLL("user32.dll")
	gdi32    = windows.NewLazySystemDLL("gdi32.dll")
	dwmapi   = windows.NewLazySystemDLL("dwmapi.dll")
	kernel32 = windows.NewLazySystemDLL("kernel32.dll")

	pRegisterClass   = user32.NewProc("RegisterClassExW")
	pCreateWindow    = user32.NewProc("CreateWindowExW")
	pDefWindowProc   = user32.NewProc("DefWindowProcW")
	pDestroyWindow   = user32.NewProc("DestroyWindow")
	pShowWindow      = user32.NewProc("ShowWindow")
	pSetForeground   = user32.NewProc("SetForegroundWindow")
	pSetWindowPos    = user32.NewProc("SetWindowPos")
	pGetMessage      = user32.NewProc("GetMessageW")
	pTranslate       = user32.NewProc("TranslateMessage")
	pDispatch        = user32.NewProc("DispatchMessageW")
	pPostMessage     = user32.NewProc("PostMessageW")
	pPostQuit        = user32.NewProc("PostQuitMessage")
	pInvalidate      = user32.NewProc("InvalidateRect")
	pBeginPaint      = user32.NewProc("BeginPaint")
	pEndPaint        = user32.NewProc("EndPaint")
	pSetTimer        = user32.NewProc("SetTimer")
	pKillTimer       = user32.NewProc("KillTimer")
	pTrackMouse      = user32.NewProc("TrackMouseEvent")
	pSetCapture      = user32.NewProc("SetCapture")
	pReleaseCapture  = user32.NewProc("ReleaseCapture")
	pScreenToClient  = user32.NewProc("ScreenToClient")
	pLoadCursor      = user32.NewProc("LoadCursorW")
	pLoadIcon        = user32.NewProc("LoadIconW")
	pGetDpiForWindow = user32.NewProc("GetDpiForWindow")
	pMonitorFrom     = user32.NewProc("MonitorFromWindow")
	pMonitorFromPt   = user32.NewProc("MonitorFromPoint")
	pGetMonitorInfo  = user32.NewProc("GetMonitorInfoW")
	pGetCursorPos    = user32.NewProc("GetCursorPos")
	pGetWindowRect   = user32.NewProc("GetWindowRect")
	pSetDIBits       = gdi32.NewProc("SetDIBitsToDevice")
	pDwmSetAttribute = dwmapi.NewProc("DwmSetWindowAttribute")
	pGetModuleHandle = kernel32.NewProc("GetModuleHandleW")
)

const (
	wmDestroy, wmPaint, wmClose, wmEraseBkgnd, wmNcHitTest, wmKeyDown, wmTimer = 0x02, 0x0f, 0x10, 0x14, 0x84, 0x100, 0x113
	wmMouseMove, wmLButtonDown, wmLButtonUp, wmMouseLeave, wmDpiChanged        = 0x200, 0x201, 0x202, 0x2a3, 0x2e0
	wmUpdate, wmQuit                                                           = 0x8001, 0x8002 // eigene Nachrichten
	appIcon                                                                    = 1
)

type point struct{ X, Y int32 }
type rect struct{ Left, Top, Right, Bottom int32 }

type wndClass struct {
	Size, Style                        uint32
	WndProc                            uintptr
	ClsExtra, WndExtra                 int32
	Instance, Icon, Cursor, Background windows.Handle
	MenuName, ClassName                *uint16
	IconSm                             windows.Handle
}

type winMsg struct {
	Hwnd    windows.HWND
	Message uint32
	WParam  uintptr
	LParam  uintptr
	Time    uint32
	Pt      point
	Private uint32
}

type paintStruct struct {
	Hdc         windows.Handle
	Erase       int32
	Paint       rect
	Restore     int32
	IncUpdate   int32
	RgbReserved [32]byte
}

type bitmapInfo struct {
	Size                         uint32
	Width, Height                int32
	Planes, BitCount             uint16
	Compression, SizeImage       uint32
	XPels, YPels                 int32
	ClrUsed, ClrImportant, Color uint32
}

type monitorInfo struct {
	Size          uint32
	Monitor, Work rect
	Flags         uint32
}

// windowStyle: tool ist die Liste am Symbol neben der Uhr, sie steht nicht in der Taskleiste und bleibt erst unsichtbar.
type windowStyle struct{ tool, topmost bool }

// Window zeigt nacheinander mehrere Views. Show und Wait gehören zum Ablauf, alles andere zum Fensterthread.
type Window struct {
	hwnd   windows.HWND
	clicks chan int

	mu   sync.Mutex
	next *View

	// Nur für die Liste am Symbol: anderer Inhalt, andere Knöpfe, zusätzliche Nachrichten.
	draw    func(p Pointer, scale float64, border bool) Picture
	act     func(button int)
	message func(message uint32, wp, lp uintptr) (uintptr, bool)

	view     View
	pointer  Pointer
	pic      Picture
	pixels   []byte
	scale    float64
	tracking bool
	pressed  int
	border   bool
}

var current *Window // je Prozess gibt es nur ein Fenster

// showWindow öffnet das Fenster und führt daneben flow aus. Kehrt flow zurück, schließt es sich.
func showWindow(first View, topmost bool, flow func(w *Window)) {
	w := newWindow(first, windowStyle{topmost: topmost})
	defer runtime.UnlockOSThread()
	if w.hwnd == 0 {
		flowWithoutWindow(w, flow)
		return
	}
	h := uintptr(w.hwnd)
	pShowWindow.Call(h, 5)
	pSetForeground.Call(h)
	go func() {
		flow(w)
		pPostMessage.Call(h, wmQuit, 0, 0)
	}()
	w.loop()
}

// newWindow legt das Fenster an, noch unsichtbar. Der Aufrufer bleibt danach auf diesem Thread.
func newWindow(first View, style windowStyle) *Window {
	runtime.LockOSThread()
	w := &Window{clicks: make(chan int, 1), view: first, pressed: hitNone, scale: 1, border: windows.RtlGetVersion().BuildNumber < 22000}
	w.pointer = Pointer{Hover: hitNone, Focus: first.Focus, Progress: max(0, first.Progress)}
	current = w

	instance, _, _ := pGetModuleHandle.Call(0)
	cursor, _, _ := pLoadCursor.Call(0, 32512)
	icon, _, _ := pLoadIcon.Call(instance, appIcon)
	name, _ := windows.UTF16PtrFromString("BastionConnect")
	title, _ := windows.UTF16PtrFromString(appName)
	class := wndClass{WndProc: windows.NewCallback(windowProc), Instance: windows.Handle(instance), Cursor: windows.Handle(cursor),
		Icon: windows.Handle(icon), IconSm: windows.Handle(icon), ClassName: name}
	if w.border {
		class.Style = 0x20000 // Schatten, den Windows 11 von selbst zeichnet
	}
	class.Size = uint32(unsafe.Sizeof(class))
	pRegisterClass.Call(uintptr(unsafe.Pointer(&class)))

	const popup, sysMenu, minimizeBox, appWindow = 0x80000000, 0x80000, 0x20000, 0x40000
	ex := uintptr(appWindow)
	if style.tool {
		ex = 0x80
	}
	if style.topmost {
		ex |= 0x8
	}
	// Erst auf den Bildschirm mit der Maus, dann ist die Vergrößerung bekannt.
	var mouse point
	pGetCursorPos.Call(uintptr(unsafe.Pointer(&mouse)))
	monitor, _, _ := pMonitorFromPt.Call(uintptr(uint32(mouse.X))|uintptr(uint32(mouse.Y))<<32, 2)
	info := monitorInfo{Size: uint32(unsafe.Sizeof(monitorInfo{}))}
	pGetMonitorInfo.Call(monitor, uintptr(unsafe.Pointer(&info)))
	h, _, _ := pCreateWindow.Call(ex, uintptr(unsafe.Pointer(name)), uintptr(unsafe.Pointer(title)), popup|sysMenu|minimizeBox,
		uintptr(info.Work.Left), uintptr(info.Work.Top), 100, 100, 0, 0, instance, 0)
	if h == 0 {
		return w
	}
	w.hwnd = windows.HWND(h)
	round, dark, line := int32(2), int32(1), uint32(colLine.B)<<16|uint32(colLine.G)<<8|uint32(colLine.R)
	pDwmSetAttribute.Call(h, 33, uintptr(unsafe.Pointer(&round)), 4) // runde Ecken und Rand (Windows 11), sonst ohne Wirkung
	pDwmSetAttribute.Call(h, 34, uintptr(unsafe.Pointer(&line)), 4)
	pDwmSetAttribute.Call(h, 20, uintptr(unsafe.Pointer(&dark)), 4)
	if pGetDpiForWindow.Find() == nil {
		if dpi, _, _ := pGetDpiForWindow.Call(h); dpi != 0 {
			w.scale = float64(dpi) / 96
		}
	}
	w.redraw()
	w.place(info.Work, true)
	return w
}

func (w *Window) loop() {
	var m winMsg
	for {
		if r, _, _ := pGetMessage.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0); int32(r) <= 0 {
			return
		}
		pTranslate.Call(uintptr(unsafe.Pointer(&m)))
		pDispatch.Call(uintptr(unsafe.Pointer(&m)))
	}
}

// flowWithoutWindow: Ohne Bildschirm gilt überall der vorsichtige Knopf.
func flowWithoutWindow(w *Window, flow func(w *Window)) {
	w.clicks = make(chan int, 16)
	for range cap(w.clicks) {
		w.clicks <- 0
	}
	flow(w)
}

// Show wechselt den Inhalt.
func (w *Window) Show(v View) {
	w.mu.Lock()
	w.next = &v
	w.mu.Unlock()
	if w.hwnd != 0 {
		pPostMessage.Call(uintptr(w.hwnd), wmUpdate, 0, 0)
	}
}

// Front holt das Fenster nach vorn, etwa nach der Abfrage der Administratorrechte.
func (w *Window) Front() { pSetForeground.Call(uintptr(w.hwnd)) }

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

func (w *Window) redraw() {
	if w.draw != nil {
		w.pic = w.draw(w.pointer, w.scale, w.border)
	} else {
		w.pic = render(w.view, w.pointer, w.scale, w.border)
	}
	src := w.pic.Image.Pix
	if len(w.pixels) != len(src) {
		w.pixels = make([]byte, len(src))
	}
	for i := 0; i < len(src); i += 4 { // Windows erwartet Blau zuerst
		w.pixels[i], w.pixels[i+1], w.pixels[i+2], w.pixels[i+3] = src[i+2], src[i+1], src[i], 0xff
	}
	pInvalidate.Call(uintptr(w.hwnd), 0, 0)
}

// place passt die Größe an. Die Mitte bleibt, wo sie ist, am Anfang ist es die des Bildschirms.
func (w *Window) place(work rect, center bool) {
	b := w.pic.Image.Bounds()
	var r rect
	if center {
		r = work
	} else {
		pGetWindowRect.Call(uintptr(w.hwnd), uintptr(unsafe.Pointer(&r)))
	}
	width, height := int32(b.Dx()), int32(b.Dy())
	if !center && r.Right-r.Left == width && r.Bottom-r.Top == height {
		return
	}
	x, y := (r.Left+r.Right-width)/2, (r.Top+r.Bottom-height)/2
	pSetWindowPos.Call(uintptr(w.hwnd), 0, uintptr(x), uintptr(y), uintptr(width), uintptr(height), 0x4|0x10)
}

func (w *Window) paint() {
	var ps paintStruct
	dc, _, _ := pBeginPaint.Call(uintptr(w.hwnd), uintptr(unsafe.Pointer(&ps)))
	b := w.pic.Image.Bounds()
	info := bitmapInfo{Size: 40, Width: int32(b.Dx()), Height: -int32(b.Dy()), Planes: 1, BitCount: 32}
	pSetDIBits.Call(dc, 0, 0, uintptr(b.Dx()), uintptr(b.Dy()), 0, 0, 0, uintptr(b.Dy()), uintptr(unsafe.Pointer(&w.pixels[0])), uintptr(unsafe.Pointer(&info)), 0)
	pEndPaint.Call(uintptr(w.hwnd), uintptr(unsafe.Pointer(&ps)))
}

func (w *Window) moved(l uintptr) {
	if !w.tracking {
		track := struct {
			Size, Flags uint32
			Hwnd        windows.HWND
			HoverTime   uint32
		}{Flags: 2, Hwnd: w.hwnd}
		track.Size = uint32(unsafe.Sizeof(track))
		pTrackMouse.Call(uintptr(unsafe.Pointer(&track)))
		w.tracking = true
	}
	w.hover(w.pic.hit(int(int16(l)), int(int16(l>>16))))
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

func (w *Window) key(code uintptr) {
	n := len(w.pic.Buttons)
	switch code {
	case 0x1b:
		if w.act != nil {
			w.act(hitClose)
			return
		}
		w.click(w.view.Cancel)
	case 0x0d, 0x20:
		w.click(w.pointer.Focus)
	case 0x09, 0x25, 0x26, 0x27, 0x28:
		if n > 0 {
			step := 1
			if code == 0x25 || code == 0x26 {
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
		return
	}
	if next.Progress < 0 || w.view.Progress < 0 {
		w.pointer.Progress = 0
	}
	w.view, w.pressed = *next, hitNone
	w.pointer.Focus, w.pointer.Hover, w.pointer.Pressed = next.Focus, hitNone, false
	w.redraw()
	w.place(rect{}, false)
	if next.Progress >= 0 {
		pSetTimer.Call(uintptr(w.hwnd), 1, 16, 0)
	}
}

// tick lässt den Balken gleiten.
func (w *Window) tick() {
	left := w.view.Progress - w.pointer.Progress
	if w.view.Progress < 0 || math.Abs(left) < .002 {
		pKillTimer.Call(uintptr(w.hwnd), 1)
		return
	}
	w.pointer.Progress += left * .18
	w.redraw()
}

func windowProc(hwnd windows.HWND, message uint32, wp, lp uintptr) uintptr {
	w := current
	if w == nil || w.hwnd != hwnd {
		r, _, _ := pDefWindowProc.Call(uintptr(hwnd), uintptr(message), wp, lp)
		return r
	}
	if w.message != nil {
		if r, done := w.message(message, wp, lp); done {
			return r
		}
	}
	switch message {
	case wmPaint:
		w.paint()
		return 0
	case wmEraseBkgnd:
		return 1
	case wmNcHitTest:
		p := point{int32(int16(lp)), int32(int16(lp >> 16))}
		pScreenToClient.Call(uintptr(hwnd), uintptr(unsafe.Pointer(&p)))
		if int(p.Y) < w.pic.Bar && w.pic.hit(int(p.X), int(p.Y)) == hitNone {
			return 2 // Titelleiste: verschieben
		}
		return 1
	case wmMouseMove:
		w.moved(lp)
		return 0
	case wmMouseLeave:
		w.tracking = false
		w.hover(hitNone)
		return 0
	case wmLButtonDown:
		w.pressed = w.pic.hit(int(int16(lp)), int(int16(lp>>16)))
		w.pointer.Pressed, w.pointer.Keyboard = w.pressed != hitNone, false
		pSetCapture.Call(uintptr(hwnd))
		w.redraw()
		return 0
	case wmLButtonUp:
		hit := w.pic.hit(int(int16(lp)), int(int16(lp>>16)))
		same := hit == w.pressed
		w.pressed, w.pointer.Pressed = hitNone, false
		pReleaseCapture.Call()
		w.redraw()
		if same && hit == hitClose {
			w.click(w.view.Cancel)
		} else if same {
			w.click(hit)
		}
		return 0
	case wmKeyDown:
		w.key(wp)
		return 0
	case wmTimer:
		w.tick()
		return 0
	case wmClose:
		w.click(w.view.Cancel)
		return 0
	case wmDpiChanged:
		w.scale = float64(uint16(wp)) / 96
		w.redraw()
		w.place(rect{}, false)
		return 0
	case wmUpdate:
		w.update()
		return 0
	case wmQuit:
		pDestroyWindow.Call(uintptr(hwnd))
		return 0
	case wmDestroy:
		pPostQuit.Call(0)
		return 0
	}
	r, _, _ := pDefWindowProc.Call(uintptr(hwnd), uintptr(message), wp, lp)
	return r
}

// showError zeigt einen Fehler, bis er weggeklickt wird.
func showError(heading string, err error) {
	showWindow(errorView(heading, err), false, func(w *Window) { <-w.clicks })
}
