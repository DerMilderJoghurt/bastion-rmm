package main

import (
	"bytes"
	"fmt"
	"image"
	"image/png"
	"os"
	"os/exec"
	"runtime"
	"strings"
	"sync"
	"time"

	"github.com/ebitengine/purego"
	"github.com/ebitengine/purego/objc"
)

// Programm in der Menüleiste von macOS. AppKit wird ohne cgo angesprochen, damit das Programm auf jedem Rechner für beide
// Prozessoren gebaut werden kann. macOS öffnet es mit den Links und lässt nur eins davon laufen.

func init() { runtime.LockOSThread() } // AppKit verlangt den ersten Thread

type macApp struct {
	watcher  *Watcher
	target   objc.ID // Objekt, das Klicks und Links entgegennimmt
	item     objc.ID // Symbol in der Menüleiste
	mu       sync.Mutex
	last     time.Time
	known    map[int]time.Time
	shown    string // Stand von Menü und Hinweis
	children sync.WaitGroup

	panel        *macPanel
	panelOffered bool // geschützt durch mu
	program      os.FileInfo
	only         bool // eigenes Fenster nur mit dem Chat, ohne Symbol in der Menüleiste
	darkBar      bool // Menüleiste, zu der das Symbol passt
	branded      bool // zeigt das Symbol der Firma, falls es eins gibt
}

var app *macApp

func sel(name string) objc.SEL { return objc.RegisterName(name) }

func class(name string) objc.ID { return objc.ID(objc.GetClass(name)) }

func nsString(text string) objc.ID {
	return class("NSString").Send(sel("stringWithUTF8String:"), strings.ReplaceAll(text, "\x00", "")+"\x00")
}

func goString(s objc.ID) string {
	if s == 0 {
		return ""
	}
	return objc.Send[string](s, sel("UTF8String"))
}

func loadAppKit() bool {
	for _, name := range []string{"Foundation", "AppKit"} {
		if _, err := purego.Dlopen("/System/Library/Frameworks/"+name+".framework/"+name, purego.RTLD_GLOBAL|purego.RTLD_LAZY); err != nil {
			return false
		}
	}
	return true
}

func runApp() { runMac(false) }

// runChatWindow zeigt nur den Chat. Er gehört dem Benutzer und braucht kein eingeschaltetes Agent-Fenster.
func runChatWindow() int {
	runMac(true)
	return 0
}

func runMac(only bool) {
	if !loadAppKit() {
		return
	}
	app = &macApp{only: only, known: map[int]time.Time{}, last: time.Now().Add(80 * time.Second)}
	cls, err := objc.RegisterClass("BastionConnectApp", objc.GetClass("NSObject"), nil, nil, []objc.MethodDef{
		{Cmd: sel("application:openURLs:"), Fn: func(self objc.ID, _ objc.SEL, application, urls objc.ID) { app.openURLs(urls) }},
		{Cmd: sel("bastionClick:"), Fn: func(self objc.ID, _ objc.SEL, sender objc.ID) { app.click(objc.Send[int](sender, sel("tag"))) }},
		{Cmd: sel("bastionRefresh:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) { app.refresh() }},
		{Cmd: sel("bastionPaint:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) { app.panel.paint() }},
		{Cmd: sel("bastionPosted:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) { app.panel.posted() }},
		{Cmd: sel("windowDidResize:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) { app.panel.invalidate() }},
		{Cmd: sel("windowDidChangeBackingProperties:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) { app.panel.invalidate() }},
		{Cmd: sel("windowWillClose:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) {
			if app.only {
				app.later("bastionQuit:")
			}
		}},
		{Cmd: sel("bastionQuit:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) {
			class("NSApplication").Send(sel("sharedApplication")).Send(sel("terminate:"), objc.ID(0))
		}},
	})
	if err != nil || registerPanelView() != nil {
		return
	}
	app.program = programFile()
	pool := class("NSAutoreleasePool").Send(sel("new"))
	application := class("NSApplication").Send(sel("sharedApplication"))
	objc.Send[bool](application, sel("setActivationPolicy:"), 1) // nur in der Menüleiste, nicht im Dock
	app.target = objc.ID(cls).Send(sel("new"))
	application.Send(sel("setDelegate:"), app.target)
	if !only {
		app.addItem()
	}
	app.watcher = newWatcher(dialStatus, func() { app.later("bastionRefresh:") })
	app.panel = newMacPanel(app)
	app.panel.watch = app.watcher
	if only {
		app.panel.mode, app.panel.section = "chat", "chat"
	} else {
		app.refresh()
		go app.watch()
	}
	go app.panel.follow()
	go app.panel.followChat()
	pool.Send(sel("drain"))
	application.Send(sel("run"))
}

// later ruft eine Methode auf dem ersten Thread auf.
func (a *macApp) later(method string) {
	a.target.Send(sel("performSelectorOnMainThread:withObject:waitUntilDone:"), sel(method), objc.ID(0), false)
}

// programFile ist die eigene Programmdatei, wie sie gerade auf der Platte liegt.
func programFile() os.FileInfo {
	exe, err := os.Executable()
	if err != nil {
		return nil
	}
	info, _ := os.Stat(exe)
	return info
}

func (a *macApp) watch() {
	checked, replaced := time.Now(), false
	for {
		a.watcher.look()
		a.mu.Lock()
		if a.panelOffered && time.Since(checked) > 5*time.Second {
			checked = time.Now()
			replaced = !os.SameFile(a.program, programFile()) // Der Agent hat eine neue Version hingelegt und startet sie gleich.
		}
		if len(a.watcher.list()) > 0 || a.panelOffered && !replaced {
			a.last = time.Now().Add(2 * time.Second)
		}
		over := time.Now().After(a.last)
		a.mu.Unlock()
		if over {
			a.children.Wait() // SSH und RDP laufen in Kindprozessen, ihre Fehlermeldungen auch
			a.mu.Lock()
			over = time.Now().After(a.last)
			a.mu.Unlock()
			if over {
				a.later("bastionQuit:")
				return
			}
		}
		time.Sleep(700 * time.Millisecond)
	}
}

// openURLs bekommt die Links aus dem Browser. Jeder läuft in einem eigenen Prozess, ein Fehler reißt nichts anderes mit.
func (a *macApp) openURLs(urls objc.ID) {
	exe, err := os.Executable()
	if err != nil {
		return
	}
	command := "agent-link"
	if hasOwnService() {
		command = "open"
	}
	for i := range objc.Send[int](urls, sel("count")) {
		link := goString(urls.Send(sel("objectAtIndex:"), i).Send(sel("absoluteString")))
		if _, err := parseLink(link); err != nil {
			continue
		}
		a.mu.Lock()
		a.last = time.Now().Add(80 * time.Second)
		a.mu.Unlock()
		cmd := exec.Command(exe, command, link)
		if cmd.Start() == nil {
			a.children.Go(func() { _ = cmd.Wait() })
		}
	}
}

type nsSize struct{ Width, Height float64 }

func (a *macApp) addItem() {
	a.item = objc.Send[objc.ID](class("NSStatusBar").Send(sel("systemStatusBar")), sel("statusItemWithLength:"), float64(-1)).Send(sel("retain"))
	a.setIcon(nil)
}

// showIcon zeigt das Symbol der Firma, passend zur Menüleiste. Die färbt sich nach dem Hintergrundbild, nicht nach den Fenstern.
func (a *macApp) showIcon(changed bool) {
	if a.only || a.item == 0 {
		return
	}
	look := goString(a.item.Send(sel("button")).Send(sel("effectiveAppearance")).Send(sel("name")))
	if dark := strings.Contains(look, "Dark"); changed || dark != a.darkBar || a.branded != a.panel.offered {
		a.darkBar, a.branded = dark, a.panel.offered
		if a.panel.offered {
			a.setIcon(a.panel.icon(dark))
		} else {
			a.setIcon(nil) // nur noch VPNs vom PC des Technikers
		}
	}
}

// setIcon: nil = das Logo von Bastion.
func (a *macApp) setIcon(picture image.Image) {
	var data bytes.Buffer
	_ = png.Encode(&data, iconImage(picture, 36))
	raw := data.Bytes()
	bytesObject := class("NSData").Send(sel("dataWithBytes:length:"), &raw[0], len(raw))
	icon := class("NSImage").Send(sel("alloc")).Send(sel("initWithData:"), bytesObject).Send(sel("autorelease"))
	objc.Send[objc.ID](icon, sel("setSize:"), nsSize{18, 18})
	a.item.Send(sel("button")).Send(sel("setImage:"), icon)
}

func macNotify(title, text string) {
	go func() {
		_ = exec.Command("/usr/bin/osascript", "-e", "on run argv\ndisplay notification (item 2 of argv) with title (item 1 of argv)\nend run", title, text).Run()
	}()
}

func (a *macApp) refresh() {
	list := a.watcher.list()
	a.panel.vpns = list
	a.panel.invalidate()
	a.showMenu()
	now := map[int]time.Time{}
	for _, s := range list {
		if since, ok := a.known[s.Slot]; !ok || !since.Equal(s.Since) {
			macNotify(tr("VPN verbunden"), connectedText(s))
		}
		now[s.Slot] = s.Since
	}
	a.known = now
}

func (a *macApp) showMenu() {
	if a.only {
		return
	}
	list := a.watcher.list()
	items, tip := trayMenu(list), trayTip(list)
	if a.panel.offered {
		items, tip = agentMenu(a.panel.Panel, list), a.panel.tip()
	}
	if shown := fmt.Sprint(items, tip); shown != a.shown { // sonst schlösse sich ein offenes Menü alle paar Sekunden
		a.shown = shown
		a.item.Send(sel("setMenu:"), a.menu(items))
		a.item.Send(sel("button")).Send(sel("setToolTip:"), nsString(tip))
	}
}

func (a *macApp) menu(items []MenuItem) objc.ID {
	menu := class("NSMenu").Send(sel("alloc")).Send(sel("init")).Send(sel("autorelease"))
	menu.Send(sel("setAutoenablesItems:"), false)
	for _, i := range items {
		if i.ID == 0 {
			menu.Send(sel("addItem:"), class("NSMenuItem").Send(sel("separatorItem")))
			continue
		}
		item := class("NSMenuItem").Send(sel("alloc")).Send(sel("initWithTitle:action:keyEquivalent:"), nsString(i.text()), sel("bastionClick:"), nsString("")).Send(sel("autorelease"))
		item.Send(sel("setTarget:"), a.target)
		item.Send(sel("setTag:"), i.ID)
		item.Send(sel("setEnabled:"), !i.Disabled)
		if len(i.Children) > 0 {
			item.Send(sel("setSubmenu:"), a.menu(i.Children))
		}
		menu.Send(sel("addItem:"), item)
	}
	return menu
}

func (a *macApp) click(id int) {
	if id == menuInventory {
		a.panel.takeInventory()
		a.showMenu()
		return
	}
	if section := sectionOf(id); id == menuShow || section != "" {
		a.panel.jump(section)
		return
	}
	go menuClick(id, a.watcher, func(string) {}, func(text string) { _ = pasteboard(text) })
}
