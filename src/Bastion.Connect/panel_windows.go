package main

import (
	"errors"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"time"
	"unicode/utf16"
	"unsafe"

	"github.com/Microsoft/go-winio"
	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/registry"
)

const (
	agentPipe  = `\\.\pipe\bastion-agent-ui`
	panelMutex = `Local\BastionAgentPanel`

	wmSize, wmSetCursor, wmGetMinMax, wmChar, wmMouseWheel = 0x05, 0x20, 0x24, 0x102, 0x20a
	wmRButtonUp, wmPosted                                  = 0x205, 0x8005
)

var (
	pUILanguage    = kernel32.NewProc("GetUserDefaultUILanguage")
	pServerSession = kernel32.NewProc("GetNamedPipeServerSessionId")
	pSetCursor     = user32.NewProc("SetCursor")
	pGetKeyState   = user32.NewProc("GetKeyState")
	pGetClientRect = user32.NewProc("GetClientRect")
	pIsVisible     = user32.NewProc("IsWindowVisible")
	pGetClipData   = user32.NewProc("GetClipboardData")
	pGlobalSize    = kernel32.NewProc("GlobalSize")
	pIsIconic      = user32.NewProc("IsIconic")
	pAdjustRectDpi = user32.NewProc("AdjustWindowRectExForDpi")
	pFindWindow    = user32.NewProc("FindWindowW")
)

// panelRuns: In dieser Sitzung läuft das Fenster des Agents, dann gibt es kein zweites Symbol.
func panelRuns() bool {
	name, _ := windows.UTF16PtrFromString(panelMutex)
	h, err := windows.OpenMutex(windows.SYNCHRONIZE, false, name)
	if err != nil {
		return false
	}
	_ = windows.CloseHandle(h)
	return true
}

// dialAgent verbindet sich mit dem Dienst. In Sitzung 0 laufen nur Dienste: Ein Programm eines anderen Benutzers, das sich
// unter dem Namen anmeldet, bekommt keine Antwort.
func dialAgent() (net.Conn, error) {
	timeout := 2 * time.Second
	conn, err := winio.DialPipe(agentPipe, &timeout)
	if err != nil {
		return nil, err
	}
	var session uint32
	pipe, ok := conn.(interface{ Fd() uintptr })
	if ok {
		r, _, _ := pServerSession.Call(pipe.Fd(), uintptr(unsafe.Pointer(&session)))
		ok = r != 0 && session == 0
	}
	if !ok {
		conn.Close()
		return nil, errors.New("Das ist nicht der Bastion-Agent.")
	}
	return conn, nil
}

// deviceLook richtet sich nach Windows, bis der Benutzer selbst umschaltet.
func deviceLook() (l panelLook) {
	if l, ok := savedLook(); ok {
		return l
	}
	language, _, _ := pUILanguage.Call()
	l.English = language&0x3ff != 7
	if key, err := registry.OpenKey(registry.CURRENT_USER, `Software\Microsoft\Windows\CurrentVersion\Themes\Personalize`, registry.QUERY_VALUE); err == nil {
		light, _, err := key.GetIntegerValue("AppsUseLightTheme")
		l.Light = err == nil && light == 1
		key.Close()
	}
	return l
}

type panelWindow struct {
	*Panel
	hwnd     windows.HWND
	icon     trayIcon
	restart  uint32
	wanted   uint32 // von der Verknüpfung
	posts    chan func()
	pixels   []byte
	dirty    bool
	hand     bool
	tracking bool
	high     uint16 // erste Hälfte eines Zeichens aus zwei Teilen
	known    map[int]time.Time
	watcher  *Watcher
	only     bool // eigenes Fenster nur mit dem Chat, ohne Symbol
	popup    *popupWindow

	bastion  windows.Handle    // das eigene Symbol des Programms
	drawn    [3]windows.Handle // Symbole aus dem Branding: Taskleiste, Fenster klein und groß
	lightBar bool              // Farbe der Taskleiste, zu der das Symbol passt
}

var panelCurrent *panelWindow

// runPanel zeigt das Symbol des Agents, solange er es will. Das Fenster dazu öffnet sich auf Klick.
func runPanel() int { return panel(panelMutex, false) }

// openPanel öffnet das Fenster des Agents, von der Verknüpfung auf dem Desktop oder im Startmenü (ab 1.14.0). Läuft das
// Programm schon, holt es sein Fenster selbst nach vorn. Sonst startet es hier, auch wenn der Dienst es gerade erst tut.
func openPanel() int {
	for range 2 {
		if !panelRuns() {
			openAtStart = true
			if panel(panelMutex, false) == 0 && openAtStart {
				continue // ein anderer Start war schneller
			}
			return 0
		}
		for range 20 { // gleich nach dem Start hat das Programm noch kein Fenster
			allowForeground()
			if showPanel() {
				return 0
			}
			time.Sleep(100 * time.Millisecond)
		}
	}
	return 1
}

// openAtStart: Das Fenster gleich zeigen, nicht nur das Symbol.
var openAtStart bool

// Am Namen der Fensterklasse findet openPanel das laufende Programm. Das Fenster nur mit dem Chat heißt darum anders.
const panelClass, chatClass = "BastionAgentWindow", "BastionAgentChatWindow"

func showPanel() bool {
	class, _ := windows.UTF16PtrFromString(panelClass)
	hwnd, _, _ := pFindWindow.Call(uintptr(unsafe.Pointer(class)), 0)
	if hwnd == 0 {
		return false
	}
	r, _, _ := pPostMessage.Call(hwnd, uintptr(showMessage()), 0, 0)
	return r != 0
}

func showMessage() uint32 {
	name, _ := windows.UTF16PtrFromString("BastionAgentShow")
	id, _, _ := pRegisterMessage.Call(uintptr(unsafe.Pointer(name)))
	return uint32(id)
}

// runChatWindow zeigt nur den Chat. Er gehört dem Benutzer und braucht kein eingeschaltetes Agent-Fenster.
func runChatWindow() int { return panel(`Local\BastionAgentChat`, true) }

func startForUser(call []string) error { return exec.Command(call[0], call[1:]...).Start() }

func panel(mutexName string, only bool) int {
	name, _ := windows.UTF16PtrFromString(mutexName)
	mutex, err := windows.CreateMutex(nil, false, name)
	if mutex == 0 || errors.Is(err, windows.ERROR_ALREADY_EXISTS) {
		return 0
	}
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	_ = windows.CoInitializeEx(0, windows.COINIT_APARTMENTTHREADED) // für die Einstellungen von Windows
	w := &panelWindow{posts: make(chan func(), 256), known: map[int]time.Time{}, only: only}
	w.Panel = newPanel(w, &agentClient{dial: dialAgent})
	l := deviceLook()
	w.english, w.light, w.look = l.English, l.Light, look(l.Light, "")
	if !w.create() {
		return 1
	}
	if only {
		w.mode, w.section = "chat", "chat"
	} else {
		w.icon = newTrayIcon(w.hwnd)
	}
	w.watcher = newWatcher(dialStatus, func() { w.post(w.vpnChanged) })
	w.watch = w.watcher
	if only || openAtStart {
		openAtStart = false
		w.show()
	}
	go w.follow()
	go w.followChat()
	var m winMsg
	for {
		if r, _, _ := pGetMessage.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0); int32(r) <= 0 {
			break
		}
		pTranslate.Call(uintptr(unsafe.Pointer(&m)))
		pDispatch.Call(uintptr(unsafe.Pointer(&m)))
	}
	if !only {
		w.icon.remove()
	}
	_ = windows.CloseHandle(mutex)
	if len(w.vpns) > 0 {
		startTray() // offene VPNs behalten ihr Symbol
	}
	return 0
}

// follow fragt den Agent regelmäßig. Ist die Oberfläche ausgeschaltet, eine neue Version da oder der Agent länger weg, endet
// das Programm. Der Agent startet es bei Bedarf wieder.
func (w *panelWindow) follow() {
	exe, _ := os.Executable()
	last := time.Now()
	shared := true // bis der Agent etwas anderes sagt
	for {
		state, ok := w.refresh()
		if ok {
			last = time.Now()
			shared = state.Shared
			if state.Quit || (state.Program != "" && !strings.EqualFold(filepath.Clean(state.Program), filepath.Clean(exe))) {
				break
			}
			if !w.only {
				w.post(func() {
					if lightTaskbar() != w.lightBar {
						w.branded()
					}
					w.icon.show(w.tip(), "", "")
				})
				pinIcon(exe, state.Pinned)
			}
		} else if away := time.Since(last); away > 5*time.Minute || away > 30*time.Second && !w.only { // ein offener Chat übersteht ein Agent-Update
			break
		}
		if !shared && !w.only {
			w.watcher.look()
		}
		pause := 4 * time.Second
		if visible, _, _ := pIsVisible.Call(uintptr(w.hwnd)); visible != 0 {
			pause = 1500 * time.Millisecond
		}
		time.Sleep(pause)
	}
	pPostMessage.Call(uintptr(w.hwnd), wmQuit, 0, 0)
}

const (
	trayIcons = `Control Panel\NotifyIconSettings`
	trayMemo  = `Software\Bastion RMM\Tray`
)

// pinIcon holt das Symbol hinter dem Pfeil hervor, so wie es der Benutzer in den Einstellungen der Taskleiste könnte (ab 1.13.0),
// und legt es nach dem Ausschalten wieder dorthin, wo es vorher war (ab 1.16.0, siehe pinStep).
// Windows legt den Eintrag beim ersten Anzeigen an, je Benutzer und Programmpfad. Vor Windows 11 22H2 gibt es ihn nicht.
func pinIcon(exe string, pinned bool) {
	if windows.RtlGetVersion().BuildNumber < 22621 {
		return
	}
	list, err := registry.OpenKey(registry.CURRENT_USER, trayIcons, registry.ENUMERATE_SUB_KEYS)
	if err != nil {
		return
	}
	defer list.Close()
	memo, _, err := registry.CreateKey(registry.CURRENT_USER, trayMemo, registry.QUERY_VALUE|registry.SET_VALUE)
	if err != nil {
		return
	}
	defer memo.Close()
	number := func(k registry.Key, name string) int {
		if n, _, err := k.GetIntegerValue(name); err == nil {
			return int(n)
		}
		return -1
	}
	names, _ := list.ReadSubKeyNames(-1)
	for _, name := range names {
		key, err := registry.OpenKey(registry.CURRENT_USER, trayIcons+`\`+name, registry.QUERY_VALUE|registry.SET_VALUE)
		if err != nil {
			continue
		}
		if path, _, _ := key.GetStringValue("ExecutablePath"); samePath(path, exe) {
			set, keep := pinStep(pinned, number(key, "IsPromoted"), number(memo, name), number(memo, "Seen") == 1)
			// Erst merken, dann ändern: Bricht es dazwischen ab, ist nichts verloren.
			if keep >= 0 {
				_ = memo.SetDWordValue(name, uint32(keep))
			}
			if set < 0 || key.SetDWordValue("IsPromoted", uint32(set)) == nil {
				if keep == pinForget {
					_ = memo.DeleteValue(name)
				}
			}
		}
		key.Close()
	}
	if !pinned && number(memo, "Seen") != 1 {
		_ = memo.SetDWordValue("Seen", 1)
	}
}

func (w *panelWindow) vpnChanged() {
	w.vpns = w.watcher.list()
	now := map[int]time.Time{}
	for _, s := range w.vpns {
		if since, ok := w.known[s.Slot]; !ok || !since.Equal(s.Since) {
			w.icon.show(w.tip(), w.t("VPN verbunden"), vpnMessage(s))
		}
		now[s.Slot] = s.Since
	}
	w.known = now
	w.icon.show(w.tip(), "", "")
	w.invalidate()
}

// ---- panelHost ----

func (w *panelWindow) invalidate() {
	w.dirty = true
	pInvalidate.Call(uintptr(w.hwnd), 0, 0)
	if w.popup != nil {
		w.popup.redraw()
	}
}

func (w *panelWindow) post(f func()) {
	w.posts <- f
	pPostMessage.Call(uintptr(w.hwnd), wmPosted, 0, 0)
}

func (w *panelWindow) active() (shown, front bool) {
	visible, _, _ := pIsVisible.Call(uintptr(w.hwnd))
	iconic, _, _ := pIsIconic.Call(uintptr(w.hwnd))
	foreground, _, _ := pForeground.Call()
	return visible != 0 && iconic == 0, foreground == uintptr(w.hwnd)
}

func (w *panelWindow) raise() { w.show() }

func (w *panelWindow) notify(title, text string) {
	if w.only {
		w.say(text)
		return
	}
	w.icon.show(w.tip(), title, text)
}

// hide: Mit Symbol bleibt das Programm da, der Chat allein ist dann zu.
func (w *panelWindow) hide() {
	if w.only {
		pPostMessage.Call(uintptr(w.hwnd), wmQuit, 0, 0)
		return
	}
	pShowWindow.Call(uintptr(w.hwnd), 0)
}

func (w *panelWindow) copyText(text string) bool { return copyText(w.hwnd, text) }

func (w *panelWindow) pasteText(done func(string)) {
	if ok, _, _ := pOpenClipboard.Call(uintptr(w.hwnd)); ok == 0 {
		return
	}
	text := ""
	if h, _, _ := pGetClipData.Call(13); h != 0 { // Unicode-Text
		size, _, _ := pGlobalSize.Call(h)
		if at, _, _ := pGlobalLock.Call(h); at != 0 && size >= 2 {
			u := make([]uint16, min(size/2, 4096))
			_ = windows.ReadProcessMemory(windows.CurrentProcess(), at, (*byte)(unsafe.Pointer(&u[0])), uintptr(len(u)*2), nil)
			text = windows.UTF16ToString(u)
			pGlobalUnlock.Call(h)
		}
	}
	pCloseClipboard.Call()
	done(text)
}

// ---- Dateien ----

var (
	comdlg32         = windows.NewLazySystemDLL("comdlg32.dll")
	pGetOpenFileName = comdlg32.NewProc("GetOpenFileNameW")
	pDragQueryFile   = shell32.NewProc("DragQueryFileW")
	pDragAccept      = shell32.NewProc("DragAcceptFiles")
	pDragFinish      = shell32.NewProc("DragFinish")
	pAllowForeground = user32.NewProc("AllowSetForegroundWindow")
)

const wmDropFiles = 0x233

// allowForeground: Nur wer gerade bedient wird, darf ein anderes Fenster nach vorn lassen.
func allowForeground() { pAllowForeground.Call(^uintptr(0)) }

func startPanel() error {
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	return startForUser([]string{exe, "panel"})
}

type openFileName struct {
	Size                   uint32
	Owner                  windows.HWND
	Instance               uintptr
	Filter, CustomFilter   *uint16
	MaxCustom, FilterIndex uint32
	File                   *uint16
	MaxFile                uint32
	FileTitle              *uint16
	MaxFileTitle           uint32
	InitialDir, Title      *uint16
	Flags                  uint32
	FileOffset, FileExt    uint16
	DefExt                 *uint16
	CustData, Hook         uintptr
	Template               *uint16
	Reserved               uintptr
	Reserved2, FlagsEx     uint32
}

func (w *panelWindow) pickFiles(done func([]string)) {
	buffer := make([]uint16, 64<<10)
	const several, explorer, exists, keepDir, hideReadOnly = 0x200, 0x80000, 0x1000 | 0x800, 0x8, 0x4
	o := openFileName{Owner: w.hwnd, File: &buffer[0], MaxFile: uint32(len(buffer)), Flags: several | explorer | exists | keepDir | hideReadOnly}
	o.Size = uint32(unsafe.Sizeof(o))
	if ok, _, _ := pGetOpenFileName.Call(uintptr(unsafe.Pointer(&o))); ok != 0 {
		done(pickedFiles(buffer))
	}
}

func (w *panelWindow) dropped(drop uintptr) {
	paths := dropPaths(drop)
	pDragFinish.Call(drop)
	w.attachPaths(paths)
}

func dropPaths(drop uintptr) (out []string) {
	count, _, _ := pDragQueryFile.Call(drop, 0xffffffff, 0, 0)
	for i := range min(count, 50) {
		length, _, _ := pDragQueryFile.Call(drop, i, 0, 0)
		name := make([]uint16, length+1)
		pDragQueryFile.Call(drop, i, uintptr(unsafe.Pointer(&name[0])), length+1)
		out = append(out, windows.UTF16ToString(name))
	}
	return out
}

func (w *panelWindow) pasteFiles(done func([]string, []byte)) {
	if ok, _, _ := pOpenClipboard.Call(uintptr(w.hwnd)); ok == 0 {
		done(nil, nil)
		return
	}
	var paths []string
	var dib []byte
	if h, _, _ := pGetClipData.Call(15); h != 0 {
		paths = dropPaths(h)
	} else if text, _, _ := pGetClipData.Call(13); text == 0 { // Tabellen legen zum Text ein Bild davon ab, gemeint ist der Text
		if h, _, _ := pGetClipData.Call(8); h != 0 {
			size, _, _ := pGlobalSize.Call(h)
			if at, _, _ := pGlobalLock.Call(h); at != 0 && size > 40 && size < 1<<30 {
				dib = make([]byte, size)
				_ = windows.ReadProcessMemory(windows.CurrentProcess(), at, &dib[0], size, nil)
				pGlobalUnlock.Call(h)
			}
		}
	}
	pCloseClipboard.Call()
	if dib == nil {
		done(paths, nil)
		return
	}
	go func() {
		picture := encodePNG(decodeDIB(dib))
		w.post(func() { done(nil, picture) })
	}()
}

func downloadFolder() string {
	if path, err := windows.KnownFolderPath(windows.FOLDERID_Downloads, 0); err == nil {
		return path
	}
	home, _ := os.UserHomeDir()
	return filepath.Join(home, "Downloads")
}

// markDownloaded kennzeichnet die Datei wie ein Browser als aus dem Internet geladen, damit Windows vor dem Start warnt.
func markDownloaded(path string) {
	_ = os.WriteFile(path+":Zone.Identifier", []byte("[ZoneTransfer]\r\nZoneId=3\r\n"), 0o600)
}

func (w *panelWindow) saveLook(english, light bool) {
	w.titleColor()
	w.branded()
	panelLook{english, light}.save()
}

// launch öffnet ein Werkzeug von Windows. Dieses Programm läuft mit den Rechten des Benutzers, das Werkzeug also auch. Braucht
// es mehr, fragt Windows selbst nach.
func (w *panelWindow) launch(tool string) error {
	system, err := windows.GetSystemDirectory()
	if err != nil {
		return err
	}
	in := func(name string) string { return filepath.Join(system, name) }
	target, ok := map[string][2]string{
		"Systeminformationen": {in("msinfo32.exe")}, "Computerverwaltung": {in("compmgmt.msc")}, "Taskmanager": {in("taskmgr.exe")},
		"Ressourcenmonitor": {in("resmon.exe")}, "Ereignisanzeige": {in("eventvwr.msc")},
		"Programme und Features": {in("control.exe"), "appwiz.cpl"}, "Windows Update": {"ms-settings:windowsupdate"},
		"Geräte-Manager": {in("devmgmt.msc")}, "Drucker und Scanner": {"ms-settings:printers"}, "Energieoptionen": {in("control.exe"), "powercfg.cpl"},
		"Datenträgerbereinigung": {in("cleanmgr.exe")}, "Systemsteuerung": {in("control.exe")}, "Dienste": {in("services.msc")},
		"Registrierungs-Editor": {filepath.Join(filepath.Dir(system), "regedit.exe")}, "Eingabeaufforderung": {in("cmd.exe")},
		"PowerShell": {in(`WindowsPowerShell\v1.0\powershell.exe`)},
	}[tool]
	if !ok {
		return errors.New("Unbekanntes Werkzeug.")
	}
	file, _ := windows.UTF16PtrFromString(target[0])
	var args, dir *uint16
	if target[1] != "" {
		args, _ = windows.UTF16PtrFromString(target[1])
	}
	if home, err := os.UserHomeDir(); err == nil {
		dir, _ = windows.UTF16PtrFromString(home)
	}
	return windows.ShellExecute(windows.Handle(w.hwnd), nil, file, args, dir, windows.SW_SHOWNORMAL)
}

// ---- Fenster ----

func (w *panelWindow) create() bool {
	panelCurrent = w
	instance, _, _ := pGetModuleHandle.Call(0)
	icon, _, _ := pLoadIcon.Call(instance, appIcon)
	class := panelClass
	if w.only {
		class = chatClass
	}
	name, _ := windows.UTF16PtrFromString(class)
	title, _ := windows.UTF16PtrFromString("Bastion Agent")
	kind := wndClass{WndProc: windows.NewCallback(panelProc), Instance: windows.Handle(instance), Icon: windows.Handle(icon), IconSm: windows.Handle(icon), ClassName: name}
	kind.Size = uint32(unsafe.Sizeof(kind))
	pRegisterClass.Call(uintptr(unsafe.Pointer(&kind)))
	const overlapped = 0xcf0000
	h, _, _ := pCreateWindow.Call(0, uintptr(unsafe.Pointer(name)), uintptr(unsafe.Pointer(title)), overlapped, 0, 0, 100, 100, 0, 0, instance, 0)
	if h == 0 {
		return false
	}
	w.hwnd, w.bastion = windows.HWND(h), windows.Handle(icon)
	created, _ := windows.UTF16PtrFromString("TaskbarCreated")
	id, _, _ := pRegisterMessage.Call(uintptr(unsafe.Pointer(created)))
	w.restart = uint32(id)
	w.wanted = showMessage()
	w.titleColor()
	pDragAccept.Call(h, 1)
	return true
}

var (
	pSendMessage   = user32.NewProc("SendMessageW")
	pSetWindowText = user32.NewProc("SetWindowTextW")
	pIconFromBits  = user32.NewProc("CreateIconFromResourceEx")
	pDestroyIcon   = user32.NewProc("DestroyIcon")
	pMetrics       = user32.NewProc("GetSystemMetrics")
)

// lightTaskbar: Die Taskleiste hat in Windows eine eigene Farbe, unabhängig von den Fenstern.
func lightTaskbar() bool {
	key, err := registry.OpenKey(registry.CURRENT_USER, `Software\Microsoft\Windows\CurrentVersion\Themes\Personalize`, registry.QUERY_VALUE)
	if err != nil {
		return false
	}
	defer key.Close()
	light, _, err := key.GetIntegerValue("SystemUsesLightTheme")
	return err == nil && light == 1
}

// branded setzt Titel und Symbole neu, auch wenn die Taskleiste ihre Farbe gewechselt hat.
func (w *panelWindow) branded() {
	if title, err := windows.UTF16PtrFromString(w.windowTitle()); err == nil {
		pSetWindowText.Call(uintptr(w.hwnd), uintptr(unsafe.Pointer(title)))
	}
	w.lightBar = lightTaskbar()
	small, _, _ := pMetrics.Call(49) // so groß zeigt Windows Symbole neben der Uhr und in der Titelleiste
	large, _, _ := pMetrics.Call(11)
	before := w.drawn
	w.drawn = [3]windows.Handle{w.drawIcon(!w.lightBar, small), w.drawIcon(!w.light, small), w.drawIcon(!w.lightBar, large)}
	or := func(h windows.Handle) windows.Handle {
		if h == 0 {
			return w.bastion
		}
		return h
	}
	const setIcon = 0x80
	pSendMessage.Call(uintptr(w.hwnd), setIcon, 0, uintptr(or(w.drawn[1])))
	pSendMessage.Call(uintptr(w.hwnd), setIcon, 1, uintptr(or(w.drawn[2])))
	if !w.only {
		w.icon.icon = or(w.drawn[0])
		w.icon.show(w.tip(), "", "")
	}
	for _, h := range before {
		if h != 0 {
			pDestroyIcon.Call(uintptr(h))
		}
	}
}

// drawIcon ist 0, wenn es kein eigenes Symbol gibt.
func (w *panelWindow) drawIcon(dark bool, size uintptr) windows.Handle {
	icon := w.Panel.icon(dark)
	if icon == nil || size < 8 || size > 256 {
		return 0
	}
	bits := iconBits(iconImage(icon, int(size)))
	h, _, _ := pIconFromBits.Call(uintptr(unsafe.Pointer(&bits[0])), uintptr(len(bits)), 1, 0x30000, size, size, 0)
	return windows.Handle(h)
}

func (w *panelWindow) titleColor() {
	dark := int32(1)
	if w.light {
		dark = 0
	}
	pDwmSetAttribute.Call(uintptr(w.hwnd), 20, uintptr(unsafe.Pointer(&dark)), 4)
}

func (w *panelWindow) dpi() float64 {
	if pGetDpiForWindow.Find() == nil {
		if dpi, _, _ := pGetDpiForWindow.Call(uintptr(w.hwnd)); dpi != 0 {
			return float64(dpi) / 96
		}
	}
	return 1
}

// frame ist die Größe des ganzen Fensters zu einer Größe des Inhalts.
func (w *panelWindow) frame(width, height float64) (int32, int32) {
	scale := w.dpi()
	r := rect{0, 0, int32(width * scale), int32(height * scale)}
	if pAdjustRectDpi.Find() == nil {
		pAdjustRectDpi.Call(uintptr(unsafe.Pointer(&r)), 0xcf0000, 0, 0, uintptr(scale*96))
	}
	return r.Right - r.Left, r.Bottom - r.Top
}

// show holt das Fenster auf den Bildschirm mit der Maus. Ist ein VPN offen, geht es wohl darum.
func (w *panelWindow) show() {
	if visible, _, _ := pIsVisible.Call(uintptr(w.hwnd)); visible == 0 {
		var mouse point
		pGetCursorPos.Call(uintptr(unsafe.Pointer(&mouse)))
		monitor, _, _ := pMonitorFromPt.Call(uintptr(uint32(mouse.X))|uintptr(uint32(mouse.Y))<<32, 2)
		info := monitorInfo{Size: uint32(unsafe.Sizeof(monitorInfo{}))}
		pGetMonitorInfo.Call(monitor, uintptr(unsafe.Pointer(&info)))
		work := info.Work
		pSetWindowPos.Call(uintptr(w.hwnd), 0, uintptr(work.Left), uintptr(work.Top), 100, 100, 0x4|0x10) // erst dorthin, dann gilt seine Vergrößerung
		width, height := w.frame(panelStart, 810)
		width, height = min(width, work.Right-work.Left), min(height, work.Bottom-work.Top)
		pSetWindowPos.Call(uintptr(w.hwnd), 0, uintptr((work.Left+work.Right-width)/2), uintptr((work.Top+work.Bottom-height)/2), uintptr(width), uintptr(height), 0x4|0x10)
		w.open(w.firstSection())
	}
	show := uintptr(5)
	if iconic, _, _ := pIsIconic.Call(uintptr(w.hwnd)); iconic != 0 {
		show = 9
	}
	pShowWindow.Call(uintptr(w.hwnd), show)
	pSetForeground.Call(uintptr(w.hwnd))
}

var (
	pCreatePopup = user32.NewProc("CreatePopupMenu")
	pAppendMenu  = user32.NewProc("AppendMenuW")
	pTrackPopup  = user32.NewProc("TrackPopupMenu")
	pDestroyMenu = user32.NewProc("DestroyMenu")
)

// iconMenu ist das Menü am Symbol neben der Uhr: die Bereiche des Fensters, darunter offene VPNs. at ist der Platz des Symbols
// oder der Maus darauf.
func (w *panelWindow) iconMenu(at point) {
	if !screenReader() && w.openPopup(at) {
		return
	}
	menu := popupMenu(agentMenu(w.Panel, w.vpns))
	if menu == 0 {
		return
	}
	defer pDestroyMenu.Call(menu)        // samt Untermenüs
	pSetForeground.Call(uintptr(w.hwnd)) // sonst bliebe das Menü bei einem Klick daneben offen
	id, _, _ := pTrackPopup.Call(menu, 0x100|0x80|0x2, uintptr(at.X), uintptr(at.Y), 0, uintptr(w.hwnd), 0)
	pPostMessage.Call(uintptr(w.hwnd), 0, 0, 0)
	w.menuPick(int(id))
}

func (w *panelWindow) menuPick(id int) {
	switch id {
	case 0:
	case menuInventory:
		w.takeInventory()
	default:
		menuClick(id, w.watcher, w.jump, func(text string) { w.copyText(text) })
	}
}

func popupMenu(items []MenuItem) uintptr {
	menu, _, _ := pCreatePopup.Call()
	if menu == 0 {
		return 0
	}
	for _, i := range items {
		flags, id := uintptr(0), uintptr(i.ID)
		if i.ID == 0 {
			flags = 0x800 // Trennlinie
		}
		if i.Disabled {
			flags |= 0x1
		}
		if len(i.Children) > 0 {
			if sub := popupMenu(i.Children); sub != 0 {
				flags, id = flags|0x10, sub
			}
		}
		label, err := windows.UTF16PtrFromString(strings.ReplaceAll(i.text(), "&", "&&")) // ein einzelnes & markiert eine Taste
		if err != nil {
			continue
		}
		pAppendMenu.Call(menu, flags, id, uintptr(unsafe.Pointer(label)))
	}
	return menu
}

func (w *panelWindow) paint() {
	var ps paintStruct
	dc, _, _ := pBeginPaint.Call(uintptr(w.hwnd), uintptr(unsafe.Pointer(&ps)))
	defer pEndPaint.Call(uintptr(w.hwnd), uintptr(unsafe.Pointer(&ps)))
	var r rect
	pGetClientRect.Call(uintptr(w.hwnd), uintptr(unsafe.Pointer(&r)))
	if r.Right <= 0 || r.Bottom <= 0 {
		return
	}
	if w.dirty || w.image == nil || int32(w.image.Rect.Dx()) != r.Right || int32(w.image.Rect.Dy()) != r.Bottom {
		w.dirty = false
		img := w.render(int(r.Right), int(r.Bottom), w.dpi())
		if len(w.pixels) != len(img.Pix) {
			w.pixels = make([]byte, len(img.Pix))
		}
		toBGRA(w.pixels, img.Pix)
	}
	info := bitmapInfo{Size: 40, Width: r.Right, Height: -r.Bottom, Planes: 1, BitCount: 32}
	pSetDIBits.Call(dc, 0, 0, uintptr(r.Right), uintptr(r.Bottom), 0, 0, 0, uintptr(r.Bottom), uintptr(unsafe.Pointer(&w.pixels[0])), uintptr(unsafe.Pointer(&info)), 0)
}

func held(key uintptr) bool {
	s, _, _ := pGetKeyState.Call(key)
	return s&0x8000 != 0
}

func (w *panelWindow) keyDown(key uintptr) {
	shift, control := held(0x10), held(0x11) && !held(0x12) // AltGr ist Strg und Alt zusammen
	switch key {
	case 0x1b: // Esc
		if !w.escape() {
			w.hide()
		}
	case 0x09:
		if shift {
			w.next(-1)
		} else {
			w.next(1)
		}
	case 0x0d, 0x20:
		if !w.typing || key == 0x0d && w.section == "chat" {
			w.enter()
		}
	case 0x08:
		w.edit("back", false, control)
	case 0x25:
		w.edit("left", shift, control)
	case 0x27:
		w.edit("right", shift, control)
	case 0x24:
		w.edit("home", shift, false)
	case 0x23:
		w.edit("end", shift, false)
	case 0x2e:
		if shift {
			w.edit("cut", false, false)
		} else {
			w.edit("delete", false, control)
		}
	case 0x2d: // Einfg
		if control {
			w.edit("copy", false, false)
		} else if shift {
			w.edit("paste", false, false)
		}
	case 0x5d:
		w.menuKey()
	case 0x46: // Strg+F
		if control {
			w.focusSearch()
		}
	case 'A', 'C', 'V', 'X', 'Y', 'Z':
		if control {
			w.shortcut(rune(key), shift)
		}
	case 0x26:
		w.wheel(2)
	case 0x28:
		w.wheel(-2)
	case 0x21:
		w.wheel(w.Panel.view / 20)
	case 0x22:
		w.wheel(-w.Panel.view / 20)
	}
}

func (w *panelWindow) char(unit uint16) {
	if utf16.IsSurrogate(rune(unit)) {
		if w.high != 0 {
			w.typed(utf16.DecodeRune(rune(w.high), rune(unit)))
			w.high = 0
		} else {
			w.high = unit
		}
		return
	}
	w.high = 0
	if !held(0x11) || held(0x12) { // AltGr ist Strg und Alt zusammen
		w.typed(rune(unit))
	}
}

// fromPointer liest eine Struktur, deren Adresse Windows in einer Nachricht mitgibt.
func fromPointer[T any](address uintptr) *T { return *(**T)(unsafe.Pointer(&address)) }

func panelProc(hwnd windows.HWND, message uint32, wp, lp uintptr) uintptr {
	w := panelCurrent
	pass := func() uintptr {
		r, _, _ := pDefWindowProc.Call(uintptr(hwnd), uintptr(message), wp, lp)
		return r
	}
	if w == nil || w.hwnd != hwnd {
		return pass()
	}
	x, y := int(int16(lp)), int(int16(lp>>16))
	switch message {
	case wmPaint:
		w.paint()
	case wmEraseBkgnd:
		return 1
	case wmSize:
		w.invalidate()
	case wmGetMinMax:
		size := fromPointer[[5]point](lp)
		size[3].X, size[3].Y = w.frame(panelMinW, panelMinH)
	case wmDpiChanged:
		r := fromPointer[rect](lp)
		pSetWindowPos.Call(uintptr(hwnd), 0, uintptr(r.Left), uintptr(r.Top), uintptr(r.Right-r.Left), uintptr(r.Bottom-r.Top), 0x4|0x10)
		w.invalidate()
	case wmSetCursor:
		if lp&0xffff != 1 {
			return pass()
		}
		shape := uintptr(32512)
		if w.hand {
			shape = 32649
		} else if w.beam {
			shape = 32513
		}
		cursor, _, _ := pLoadCursor.Call(0, shape)
		pSetCursor.Call(cursor)
		return 1
	case wmMouseMove:
		w.track()
		w.hand = w.moved(x, y)
	case wmMouseLeave:
		w.tracking = false
		if w.down == "" {
			w.moved(-1, -1)
		}
	case wmLButtonDown:
		pSetCapture.Call(uintptr(hwnd))
		w.press(x, y, held(0x10))
	case wmLButtonUp:
		pReleaseCapture.Call()
		w.released(x, y)
	case wmRButtonUp:
		w.rightPressed(x, y)
	case wmMouseWheel:
		w.wheel(float64(int16(wp>>16)) / 120 * 3)
	case wmKeyDown:
		w.keyDown(wp)
	case wmChar:
		w.char(uint16(wp))
	case wmDropFiles:
		w.dropped(wp)
	case wmClose:
		w.hide()
	case wmTray:
		switch uint32(lp) & 0xffff {
		case ninSelect, ninKeySelect:
			w.show()
		case wmContextMenu:
			w.iconMenu(point{int32(int16(wp)), int32(int16(wp >> 16))})
		}
	case w.wanted:
		w.show()
	case w.restart:
		if w.only {
			return 0
		}
		w.icon.added = false
		w.icon.show(w.tip(), "", "")
	case wmPosted:
		for {
			select {
			case f := <-w.posts:
				f()
				continue
			default:
			}
			break
		}
	case wmQuit:
		pDestroyWindow.Call(uintptr(hwnd))
	case wmDestroy:
		pPostQuit.Call(0)
	default:
		return pass()
	}
	return 0
}

func (w *panelWindow) track() {
	if w.tracking {
		return
	}
	track := struct {
		Size, Flags uint32
		Hwnd        windows.HWND
		HoverTime   uint32
	}{Flags: 2, Hwnd: w.hwnd}
	track.Size = uint32(unsafe.Sizeof(track))
	pTrackMouse.Call(uintptr(unsafe.Pointer(&track)))
	w.tracking = true
}
