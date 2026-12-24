package main

import (
	"unsafe"

	"golang.org/x/sys/windows"
)

// popupWindow ist das Fenster zum Menü am Symbol. Es lebt auf demselben Thread wie das Agent-Fenster und geht zu, sobald etwas
// anderes nach vorn kommt: Klick daneben, Alt+Tab, Startmenü.
type popupWindow struct {
	*popup
	owner    *panelWindow
	hwnd     windows.HWND
	at       point // hier wurde geklickt
	work     rect
	zoom     float64
	size     [2]int
	pixels   []byte
	tracking bool
	mouse    uintptr // letzter Platz: Windows meldet die Maus auch, wenn sich nur das Fenster unter ihr bewegt hat
	closed   bool
}

const popupClass = "BastionAgentMenu"

var (
	popupRegistered bool
	popupProcedure  = windows.NewCallback(popupProc)
	pSystemInfo     = user32.NewProc("SystemParametersInfoW")
)

// screenReader: Ein Vorleseprogramm kann nur das Menü von Windows vorlesen, das gezeichnete nicht.
func screenReader() bool {
	var on int32
	r, _, _ := pSystemInfo.Call(0x46, 0, uintptr(unsafe.Pointer(&on)), 0)
	return r != 0 && on != 0
}

func (w *panelWindow) openPopup(at point) bool {
	if w.popup != nil {
		w.popup.close()
	}
	windows10 := windows.RtlGetVersion().BuildNumber < 22000
	instance, _, _ := pGetModuleHandle.Call(0)
	name, _ := windows.UTF16PtrFromString(popupClass)
	if !popupRegistered {
		cursor, _, _ := pLoadCursor.Call(0, 32512)
		class := wndClass{WndProc: popupProcedure, Instance: windows.Handle(instance), Cursor: windows.Handle(cursor), ClassName: name}
		if windows10 {
			class.Style = 0x20000 // Schatten, den Windows 11 von selbst zeichnet
		}
		class.Size = uint32(unsafe.Sizeof(class))
		if r, _, _ := pRegisterClass.Call(uintptr(unsafe.Pointer(&class))); r == 0 {
			return false
		}
		popupRegistered = true
	}
	monitor, _, _ := pMonitorFromPt.Call(uintptr(uint32(at.X))|uintptr(uint32(at.Y))<<32, 2)
	info := monitorInfo{Size: uint32(unsafe.Sizeof(monitorInfo{}))}
	pGetMonitorInfo.Call(monitor, uintptr(unsafe.Pointer(&info)))

	const popupStyle, toolWindow, topmost = 0x80000000, 0x80, 0x8
	// Erst auf den richtigen Bildschirm, dann ist seine Vergrößerung bekannt.
	h, _, _ := pCreateWindow.Call(toolWindow|topmost, uintptr(unsafe.Pointer(name)), 0, popupStyle, uintptr(info.Work.Left), uintptr(info.Work.Top), 10, 10, 0, 0, instance, 0)
	if h == 0 {
		return false
	}
	light := deviceLook().Light
	m := &popupWindow{popup: newPopup(w.Panel, light, func() []MenuItem { return agentMenu(w.Panel, w.vpns) }), owner: w, hwnd: windows.HWND(h), at: at, work: info.Work, zoom: 1}
	m.border = windows10
	round, dark, line := int32(2), int32(1), uint32(m.look.line.B)<<16|uint32(m.look.line.G)<<8|uint32(m.look.line.R)
	if light {
		dark = 0
	}
	pDwmSetAttribute.Call(h, 33, uintptr(unsafe.Pointer(&round)), 4)
	pDwmSetAttribute.Call(h, 34, uintptr(unsafe.Pointer(&line)), 4)
	pDwmSetAttribute.Call(h, 20, uintptr(unsafe.Pointer(&dark)), 4)
	if pGetDpiForWindow.Find() == nil {
		if dpi, _, _ := pGetDpiForWindow.Call(h); dpi != 0 {
			m.zoom = float64(dpi) / 96
		}
	}
	var mouse point
	pGetCursorPos.Call(uintptr(unsafe.Pointer(&mouse)))
	pScreenToClient.Call(h, uintptr(unsafe.Pointer(&mouse)))
	w.popup = m
	m.redraw()
	pShowWindow.Call(h, 5)
	pSetForeground.Call(h)
	return true
}

// redraw zeichnet neu und passt die Größe an, etwa wenn ein VPN aufklappt.
func (m *popupWindow) redraw() {
	gap := int32(8 * m.zoom)
	img := m.render(m.zoom, float64(m.work.Bottom-m.work.Top-2*gap)/m.zoom)
	if len(m.pixels) != len(img.Pix) {
		m.pixels = make([]byte, len(img.Pix))
	}
	toBGRA(m.pixels, img.Pix)
	if size := [2]int{img.Rect.Dx(), img.Rect.Dy()}; size != m.size {
		m.size = size
		x, y := popupPlace(int(m.at.X), int(m.at.Y), size[0], size[1], int(m.work.Left+gap), int(m.work.Top+gap), int(m.work.Right-gap), int(m.work.Bottom-gap))
		pSetWindowPos.Call(uintptr(m.hwnd), ^uintptr(0), uintptr(x), uintptr(y), uintptr(size[0]), uintptr(size[1]), 0x10)
	}
	pInvalidate.Call(uintptr(m.hwnd), 0, 0)
}

func (m *popupWindow) close() {
	if m.closed {
		return
	}
	m.closed = true
	if m.owner.popup == m {
		m.owner.popup = nil
	}
	pDestroyWindow.Call(uintptr(m.hwnd))
}

func (m *popupWindow) choose() {
	id, end := m.pick()
	if end {
		m.close()
	} else {
		m.redraw()
	}
	m.owner.menuPick(id)
}

func (m *popupWindow) paint() {
	var ps paintStruct
	dc, _, _ := pBeginPaint.Call(uintptr(m.hwnd), uintptr(unsafe.Pointer(&ps)))
	info := bitmapInfo{Size: 40, Width: int32(m.size[0]), Height: -int32(m.size[1]), Planes: 1, BitCount: 32}
	pSetDIBits.Call(dc, 0, 0, uintptr(m.size[0]), uintptr(m.size[1]), 0, 0, 0, uintptr(m.size[1]), uintptr(unsafe.Pointer(&m.pixels[0])), uintptr(unsafe.Pointer(&info)), 0)
	pEndPaint.Call(uintptr(m.hwnd), uintptr(unsafe.Pointer(&ps)))
}

func (m *popupWindow) track() {
	if m.tracking {
		return
	}
	track := struct {
		Size, Flags uint32
		Hwnd        windows.HWND
		HoverTime   uint32
	}{Flags: 2, Hwnd: m.hwnd}
	track.Size = uint32(unsafe.Sizeof(track))
	pTrackMouse.Call(uintptr(unsafe.Pointer(&track)))
	m.tracking = true
}

func (m *popupWindow) key(key uintptr) {
	switch key {
	case 0x1b, 0x12, 0x5d: // Esc, Alt, Menütaste
		m.close()
		return
	case 0x26:
		m.step(-1)
	case 0x28:
		m.step(1)
	case 0x09:
		if held(0x10) {
			m.step(-1)
		} else {
			m.step(1)
		}
	case 0x24:
		m.current = 0
		m.step(1)
	case 0x23:
		m.current = 0
		m.step(-1)
	case 0x25:
		m.expand(false)
	case 0x27:
		m.expand(true)
	case 0x0d, 0x20:
		m.choose()
		return
	default:
		return
	}
	m.redraw()
}

func popupProc(hwnd windows.HWND, message uint32, wp, lp uintptr) uintptr {
	var m *popupWindow
	if panelCurrent != nil {
		m = panelCurrent.popup
	}
	if m == nil || m.hwnd != hwnd {
		r, _, _ := pDefWindowProc.Call(uintptr(hwnd), uintptr(message), wp, lp)
		return r
	}
	const wmSysKeyDown = 0x104
	switch message {
	case wmPaint:
		m.paint()
	case wmEraseBkgnd:
		return 1
	case wmActivate:
		if wp&0xffff == 0 {
			m.close()
		}
	case wmMouseMove:
		m.track()
		if first := m.mouse == 0; m.mouse != lp || first {
			if m.mouse = lp; m.moved(int(int16(lp >> 16))) {
				m.redraw()
			}
		}
	case wmMouseLeave:
		m.tracking = false
		if !m.keys && m.moved(-1) {
			m.redraw()
		}
	case wmLButtonUp, wmRButtonUp:
		if m.moved(int(int16(lp >> 16))); m.current != 0 {
			m.choose()
		}
	case wmMouseWheel:
		m.wheel(float64(int16(wp>>16)) / 120)
		m.redraw()
	case wmKeyDown, wmSysKeyDown:
		m.key(wp)
	case wmChar:
		if wp > 0x20 {
			m.letter(rune(wp))
			m.redraw()
		}
	case wmClose:
		m.close()
	default:
		r, _, _ := pDefWindowProc.Call(uintptr(hwnd), uintptr(message), wp, lp)
		return r
	}
	return 0
}
