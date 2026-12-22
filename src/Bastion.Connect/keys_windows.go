package main

import (
	"runtime"
	"strings"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	pSetHook        = user32.NewProc("SetWindowsHookExW")
	pUnhook         = user32.NewProc("UnhookWindowsHookEx")
	pCallNextHook   = user32.NewProc("CallNextHookEx")
	pForeground     = user32.NewProc("GetForegroundWindow")
	pGetWindowText  = user32.NewProc("GetWindowTextW")
	pWindowProcess  = user32.NewProc("GetWindowThreadProcessId")
	pAsyncKeyState  = user32.NewProc("GetAsyncKeyState")
	pSendInput      = user32.NewProc("SendInput")
	pMoveMemory     = kernel32.NewProc("RtlMoveMemory")
	keysCheck       = 100 * time.Millisecond
	keysFirstWait   = 3 * time.Minute // so lange darf die Rückfrage des Browsers offen bleiben
	keysIdle        = 12 * time.Hour  // danach öffnet die Webseite das Programm neu
	keysReleaseWait = 3 * time.Second
)

const (
	keysMagic                   = 0x4b425354 // daran erkennt das Programm die eigenen Tasten
	hookExtended, hookAltDown   = 0x01, 0x20
	inputExtended, inputUp      = 0x01, 0x02
	scanF24                     = 0x76
	wmSysKeyDown, vkCtrl, vkAlt = 0x104, 0x11, 0x12
)

type hookKey struct {
	VK, Scan, Flags, Time uint32
	Extra                 uintptr
}

type keyInput struct {
	Type  uint32
	_     uint32
	VK    uint16
	Scan  uint16
	Flags uint32
	Time  uint32
	_     uint32
	Extra uintptr
	_     [8]byte
}

type keyGrabber struct {
	marker string
	hook   uintptr
	proc   uintptr
	held   map[uint32]uint16 // umbenannte Tasten, die noch gedrückt sind
}

// runKeys läuft im Hintergrund, solange der Browser offen ist. Die Tastatur berührt es nur, während die Fernwartung sie hat.
func runKeys(code string) error {
	if err := validKeysCode(code); err != nil {
		return err
	}
	name, _ := windows.UTF16PtrFromString(`Local\BastionKeys-` + code)
	mutex, err := windows.CreateMutex(nil, false, name)
	if mutex == 0 || err == windows.ERROR_ALREADY_EXISTS {
		return nil // läuft schon
	}
	defer windows.CloseHandle(mutex)
	runtime.LockOSThread() // Windows meldet die Tasten an den Thread, der sie angefordert hat
	defer runtime.UnlockOSThread()
	g := &keyGrabber{marker: keysMarker(code), held: map[uint32]uint16{}}
	g.proc = windows.NewCallback(g.key)
	defer g.release()

	var browser windows.Handle
	defer func() { _ = windows.CloseHandle(browser) }()
	until := time.Now().Add(keysFirstWait)
	lost := time.Time{}
	pSetTimer.Call(0, 0, uintptr(keysCheck.Milliseconds()), 0)
	var m winMsg
	for {
		if r, _, _ := pGetMessage.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0); int32(r) <= 0 {
			return nil
		}
		if m.Message != wmTimer {
			continue
		}
		if window := g.window(); window != 0 {
			until, lost = time.Now().Add(keysIdle), time.Time{}
			if g.hook == 0 {
				if browser == 0 {
					var pid uint32
					pWindowProcess.Call(window, uintptr(unsafe.Pointer(&pid)))
					browser, _ = windows.OpenProcess(windows.SYNCHRONIZE, false, pid)
				}
				g.hook, _, _ = pSetHook.Call(13, g.proc, 0, 0)
				if g.hook != 0 { // so sieht die Webseite, dass es klappt
					send(vkHello, scanF24, 0)
					send(vkHello, scanF24, inputUp)
				}
			}
			continue
		}
		if g.hook != 0 {
			if lost.IsZero() {
				lost = time.Now()
			}
			// Was hier gedrückt wurde, wird auch hier losgelassen, sonst sähe Windows nur das Loslassen.
			if len(g.held) == 0 || time.Since(lost) > keysReleaseWait {
				g.release()
			}
		}
		if browser != 0 {
			if s, _ := windows.WaitForSingleObject(browser, 0); s == windows.WAIT_OBJECT_0 {
				return nil
			}
		}
		if time.Now().After(until) {
			return nil
		}
	}
}

func (g *keyGrabber) release() {
	if g.hook != 0 {
		pUnhook.Call(g.hook)
		g.hook = 0
	}
	clear(g.held)
}

// window ist das Fenster im Vordergrund, wenn darin die Fernwartung die Tastatur hat, sonst 0.
func (g *keyGrabber) window() uintptr {
	h, _, _ := pForeground.Call()
	if h == 0 {
		return 0
	}
	var title [512]uint16
	n, _, _ := pGetWindowText.Call(h, uintptr(unsafe.Pointer(&title[0])), uintptr(len(title)))
	if n == 0 || !strings.Contains(windows.UTF16ToString(title[:n]), g.marker) {
		return 0
	}
	return h
}

func (g *keyGrabber) key(code int32, message, data uintptr) uintptr {
	next := func() uintptr {
		r, _, _ := pCallNextHook.Call(0, uintptr(code), message, data)
		return r
	}
	if code < 0 {
		return next()
	}
	var k hookKey
	pMoveMemory.Call(uintptr(unsafe.Pointer(&k)), data, unsafe.Sizeof(k))
	if k.Extra == keysMagic {
		return next()
	}
	flags := k.Flags & hookExtended // dieselbe Bedeutung in beide Richtungen
	alias, held := g.held[k.VK]
	if message == wmKeyDown || message == wmSysKeyDown {
		if !held {
			ctrl, _, _ := pAsyncKeyState.Call(vkCtrl)
			alt, _, _ := pAsyncKeyState.Call(vkAlt)
			var ok bool
			if alias, ok = keyAlias(k.VK, ctrl&0x8000 != 0, k.Flags&hookAltDown != 0 || alt&0x8000 != 0); !ok || g.window() == 0 {
				return next()
			}
			g.held[k.VK] = alias
		}
	} else {
		if !held {
			return next()
		}
		delete(g.held, k.VK)
		flags |= inputUp
	}
	if g.window() != 0 {
		send(alias, uint16(k.Scan), flags)
	}
	return 1
}

func send(vk, scan uint16, flags uint32) {
	in := keyInput{Type: 1, VK: vk, Scan: scan, Flags: flags, Extra: keysMagic}
	pSendInput.Call(1, uintptr(unsafe.Pointer(&in)), unsafe.Sizeof(in))
}
