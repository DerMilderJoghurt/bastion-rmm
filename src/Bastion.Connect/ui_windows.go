package main

import (
	"cmp"
	"image"
	"runtime"
	"time"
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
	pFindWindowEx    = user32.NewProc("FindWindowExW")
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
// passive bekommt nie die Tastatur.
// class ist sonst BastionConnect.
type windowStyle struct {
	tool, topmost, passive bool
	class                  string
}

type winSurface struct {
	*Window
	hwnd     windows.HWND
	pixels   []byte
	tracking bool
	work     rect
	edge     func() bool
	avoid    string                                               // Fensterklasse der Meldung, der diese ausweicht
	message  func(message uint32, wp, lp uintptr) (uintptr, bool) // zusätzliche Nachrichten
}

var current *winSurface // je Prozess gibt es nur ein Fenster

func showQuestion(first View, flow func(w *Window)) { showWindow(first, true, flow) }

// showNotice zeigt die Meldung über allen Fenstern, ohne der laufenden Arbeit die Tastatur wegzunehmen.
func showNotice(n noticeWindow, flow func(w *Window)) {
	own, avoid := n.name()
	s := newWindow(View{Progress: -1}, windowStyle{tool: true, topmost: true, passive: true, class: own})
	defer runtime.UnlockOSThread()
	if s == nil {
		time.Sleep(2 * time.Second)
		return
	}
	s.corner, s.edge, s.avoid = true, n.atEdge, avoid
	s.draw, s.act = n.draw, func(button int) { n.act(s.Window, button) }
	s.redraw()
	s.place(true)
	pShowWindow.Call(uintptr(s.hwnd), 4) // zeigen, ohne es zu aktivieren
	go func() {
		flow(s.Window)
		s.post(wmQuit)
	}()
	s.loop()
}

// showWindow öffnet das Fenster und führt daneben flow aus. Kehrt flow zurück, schließt es sich.
func showWindow(first View, topmost bool, flow func(w *Window)) {
	s := newWindow(first, windowStyle{topmost: topmost})
	defer runtime.UnlockOSThread()
	if s == nil {
		flowWithoutWindow(startWindow(first), flow)
		return
	}
	pShowWindow.Call(uintptr(s.hwnd), 5)
	s.front()
	go func() {
		flow(s.Window)
		s.post(wmQuit)
	}()
	s.loop()
}

// newWindow legt das Fenster an, noch unsichtbar. Der Aufrufer bleibt danach auf diesem Thread. nil: kein Bildschirm.
func newWindow(first View, style windowStyle) *winSurface {
	runtime.LockOSThread()
	s := &winSurface{Window: startWindow(first)}
	s.border = windows.RtlGetVersion().BuildNumber < 22000
	current = s

	instance, _, _ := pGetModuleHandle.Call(0)
	cursor, _, _ := pLoadCursor.Call(0, 32512)
	icon, _, _ := pLoadIcon.Call(instance, appIcon)
	name, _ := windows.UTF16PtrFromString(cmp.Or(style.class, "BastionConnect"))
	title, _ := windows.UTF16PtrFromString(appName)
	class := wndClass{WndProc: windows.NewCallback(windowProc), Instance: windows.Handle(instance), Cursor: windows.Handle(cursor),
		Icon: windows.Handle(icon), IconSm: windows.Handle(icon), ClassName: name}
	if s.border {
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
	if style.passive {
		ex |= 0x8000000
	}
	// Erst auf den Bildschirm mit der Maus, dann ist die Vergrößerung bekannt.
	var mouse point
	pGetCursorPos.Call(uintptr(unsafe.Pointer(&mouse)))
	monitor, _, _ := pMonitorFromPt.Call(uintptr(uint32(mouse.X))|uintptr(uint32(mouse.Y))<<32, 2)
	info := monitorInfo{Size: uint32(unsafe.Sizeof(monitorInfo{}))}
	pGetMonitorInfo.Call(monitor, uintptr(unsafe.Pointer(&info)))
	s.work = info.Work
	h, _, _ := pCreateWindow.Call(ex, uintptr(unsafe.Pointer(name)), uintptr(unsafe.Pointer(title)), popup|sysMenu|minimizeBox,
		uintptr(s.work.Left), uintptr(s.work.Top), 100, 100, 0, 0, instance, 0)
	if h == 0 {
		return nil
	}
	s.hwnd = windows.HWND(h)
	round, dark, line := int32(2), int32(1), uint32(colLine.B)<<16|uint32(colLine.G)<<8|uint32(colLine.R)
	pDwmSetAttribute.Call(h, 33, uintptr(unsafe.Pointer(&round)), 4) // runde Ecken und Rand (Windows 11), sonst ohne Wirkung
	pDwmSetAttribute.Call(h, 34, uintptr(unsafe.Pointer(&line)), 4)
	pDwmSetAttribute.Call(h, 20, uintptr(unsafe.Pointer(&dark)), 4)
	if pGetDpiForWindow.Find() == nil {
		if dpi, _, _ := pGetDpiForWindow.Call(h); dpi != 0 {
			s.scale = float64(dpi) / 96
		}
	}
	s.surface = s
	s.redraw()
	s.place(true)
	return s
}

func (s *winSurface) loop() {
	var m winMsg
	for {
		if r, _, _ := pGetMessage.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0); int32(r) <= 0 {
			return
		}
		pTranslate.Call(uintptr(unsafe.Pointer(&m)))
		pDispatch.Call(uintptr(unsafe.Pointer(&m)))
	}
}

func (s *winSurface) post(message uintptr) { pPostMessage.Call(uintptr(s.hwnd), message, 0, 0) }
func (s *winSurface) wake()                { s.post(wmUpdate) }
func (s *winSurface) front()               { pSetForeground.Call(uintptr(s.hwnd)) }
func (s *winSurface) animate()             { pSetTimer.Call(uintptr(s.hwnd), 1, 16, 0) }

func (s *winSurface) invalidate() {
	src := s.pic.Image.Pix
	if len(s.pixels) != len(src) {
		s.pixels = make([]byte, len(src))
	}
	toBGRA(s.pixels, src)
	pInvalidate.Call(uintptr(s.hwnd), 0, 0)
}

// place passt die Größe an. Die Mitte bleibt, wo sie ist, am Anfang ist es die des Bildschirms.
func (s *winSurface) place(center bool) {
	b := s.pic.Image.Bounds()
	if s.corner {
		gap := int32(16 * s.scale)
		x, y := s.work.Right-int32(b.Dx())-gap, s.work.Bottom-int32(b.Dy())-gap
		if s.edge() {
			x = s.work.Right - int32(b.Dx())
		}
		if s.avoid != "" {
			spot := image.Rect(int(x), int(y), int(x)+b.Dx(), int(y)+b.Dy())
			at := makeRoom(spot, windowsOf(s.avoid), s.work.image(), int(noticeSpace*s.scale), true)
			x, y = int32(at.Min.X), int32(at.Min.Y)
			var r rect
			pGetWindowRect.Call(uintptr(s.hwnd), uintptr(unsafe.Pointer(&r)))
			if r.image() == at {
				return
			}
		}
		const topmost = ^uintptr(0) // -1
		pSetWindowPos.Call(uintptr(s.hwnd), topmost, uintptr(x), uintptr(y), uintptr(b.Dx()), uintptr(b.Dy()), 0x10)
		return
	}
	r := s.work
	if !center {
		pGetWindowRect.Call(uintptr(s.hwnd), uintptr(unsafe.Pointer(&r)))
	}
	width, height := int32(b.Dx()), int32(b.Dy())
	if !center && r.Right-r.Left == width && r.Bottom-r.Top == height {
		return
	}
	x, y := (r.Left+r.Right-width)/2, (r.Top+r.Bottom-height)/2
	pSetWindowPos.Call(uintptr(s.hwnd), 0, uintptr(x), uintptr(y), uintptr(width), uintptr(height), 0x4|0x10)
}

func (r rect) image() image.Rectangle {
	return image.Rect(int(r.Left), int(r.Top), int(r.Right), int(r.Bottom))
}

// windowsOf sucht die sichtbaren Fenster einer Klasse, auch die anderer Prozesse.
func windowsOf(class string) (found []image.Rectangle) {
	name, _ := windows.UTF16PtrFromString(class)
	for h := uintptr(0); len(found) < 8; {
		if h, _, _ = pFindWindowEx.Call(0, h, uintptr(unsafe.Pointer(name)), 0); h == 0 {
			return
		}
		var r rect
		if visible, _, _ := pIsVisible.Call(h); visible == 0 {
			continue
		}
		if ok, _, _ := pGetWindowRect.Call(h, uintptr(unsafe.Pointer(&r))); ok != 0 {
			found = append(found, r.image())
		}
	}
	return
}

func (s *winSurface) paint() {
	var ps paintStruct
	dc, _, _ := pBeginPaint.Call(uintptr(s.hwnd), uintptr(unsafe.Pointer(&ps)))
	b := s.pic.Image.Bounds()
	info := bitmapInfo{Size: 40, Width: int32(b.Dx()), Height: -int32(b.Dy()), Planes: 1, BitCount: 32}
	pSetDIBits.Call(dc, 0, 0, uintptr(b.Dx()), uintptr(b.Dy()), 0, 0, 0, uintptr(b.Dy()), uintptr(unsafe.Pointer(&s.pixels[0])), uintptr(unsafe.Pointer(&info)), 0)
	pEndPaint.Call(uintptr(s.hwnd), uintptr(unsafe.Pointer(&ps)))
}

func (s *winSurface) track() {
	if s.tracking {
		return
	}
	track := struct {
		Size, Flags uint32
		Hwnd        windows.HWND
		HoverTime   uint32
	}{Flags: 2, Hwnd: s.hwnd}
	track.Size = uint32(unsafe.Sizeof(track))
	pTrackMouse.Call(uintptr(unsafe.Pointer(&track)))
	s.tracking = true
}

func windowProc(hwnd windows.HWND, message uint32, wp, lp uintptr) uintptr {
	s := current
	if s == nil || s.hwnd != hwnd || s.surface == nil {
		r, _, _ := pDefWindowProc.Call(uintptr(hwnd), uintptr(message), wp, lp)
		return r
	}
	if s.message != nil {
		if r, done := s.message(message, wp, lp); done {
			return r
		}
	}
	x, y := int(int16(lp)), int(int16(lp>>16))
	switch message {
	case wmPaint:
		s.paint()
		return 0
	case wmEraseBkgnd:
		return 1
	case wmNcHitTest:
		p := point{int32(x), int32(y)}
		pScreenToClient.Call(uintptr(hwnd), uintptr(unsafe.Pointer(&p)))
		if int(p.Y) < s.pic.Bar && s.pic.hit(int(p.X), int(p.Y)) == hitNone {
			return 2 // Titelleiste: verschieben
		}
		return 1
	case wmMouseMove:
		s.track()
		s.moved(x, y)
		return 0
	case wmMouseLeave:
		s.tracking = false
		s.hover(hitNone)
		return 0
	case wmLButtonDown:
		pSetCapture.Call(uintptr(hwnd))
		s.down(x, y)
		return 0
	case wmLButtonUp:
		pReleaseCapture.Call()
		s.up(x, y)
		return 0
	case wmKeyDown:
		if k, ok := map[uintptr]key{0x1b: keyEscape, 0x0d: keyEnter, 0x20: keyEnter, 0x09: keyNext, 0x27: keyNext, 0x28: keyDown, 0x25: keyPrevious, 0x26: keyUp}[wp]; ok {
			s.key(k)
		}
		return 0
	case wmMouseWheel:
		s.wheel(float64(int16(wp>>16)) / 120 * 3)
		return 0
	case wmTimer:
		if !s.tick() {
			pKillTimer.Call(uintptr(hwnd), 1)
		}
		return 0
	case wmClose:
		s.close()
		return 0
	case wmDpiChanged:
		s.rescale(float64(uint16(wp)) / 96)
		return 0
	case wmUpdate:
		s.update()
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
