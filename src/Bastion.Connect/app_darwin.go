package main

import (
	"bytes"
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
	children sync.WaitGroup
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

func runApp() {
	for _, name := range []string{"Foundation", "AppKit"} {
		if _, err := purego.Dlopen("/System/Library/Frameworks/"+name+".framework/"+name, purego.RTLD_GLOBAL|purego.RTLD_LAZY); err != nil {
			return
		}
	}
	app = &macApp{known: map[int]time.Time{}, last: time.Now().Add(80 * time.Second)}
	cls, err := objc.RegisterClass("BastionConnectApp", objc.GetClass("NSObject"), nil, nil, []objc.MethodDef{
		{Cmd: sel("application:openURLs:"), Fn: func(self objc.ID, _ objc.SEL, application, urls objc.ID) { app.openURLs(urls) }},
		{Cmd: sel("bastionClick:"), Fn: func(self objc.ID, _ objc.SEL, sender objc.ID) { app.click(objc.Send[int](sender, sel("tag"))) }},
		{Cmd: sel("bastionRefresh:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) { app.refresh() }},
		{Cmd: sel("bastionQuit:"), Fn: func(self objc.ID, _ objc.SEL, _ objc.ID) {
			class("NSApplication").Send(sel("sharedApplication")).Send(sel("terminate:"), objc.ID(0))
		}},
	})
	if err != nil {
		return
	}
	pool := class("NSAutoreleasePool").Send(sel("new"))
	application := class("NSApplication").Send(sel("sharedApplication"))
	objc.Send[bool](application, sel("setActivationPolicy:"), 1) // nur in der Menüleiste, nicht im Dock
	app.target = objc.ID(cls).Send(sel("new"))
	application.Send(sel("setDelegate:"), app.target)
	app.addItem()
	app.watcher = newWatcher(dialStatus, func() { app.later("bastionRefresh:") })
	app.refresh()
	go app.watch()
	pool.Send(sel("drain"))
	application.Send(sel("run"))
}

// later ruft eine Methode auf dem ersten Thread auf.
func (a *macApp) later(method string) {
	a.target.Send(sel("performSelectorOnMainThread:withObject:waitUntilDone:"), sel(method), objc.ID(0), false)
}

func (a *macApp) watch() {
	for {
		a.watcher.look()
		a.mu.Lock()
		if len(a.watcher.list()) > 0 {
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
	var data bytes.Buffer
	_ = png.Encode(&data, logoImage(36))
	raw := data.Bytes()
	bytesObject := class("NSData").Send(sel("dataWithBytes:length:"), &raw[0], len(raw))
	icon := class("NSImage").Send(sel("alloc")).Send(sel("initWithData:"), bytesObject)
	objc.Send[objc.ID](icon, sel("setSize:"), nsSize{18, 18})
	a.item.Send(sel("button")).Send(sel("setImage:"), icon)
}

func (a *macApp) refresh() {
	list := a.watcher.list()
	a.item.Send(sel("setMenu:"), a.menu(trayMenu(list)))
	a.item.Send(sel("button")).Send(sel("setToolTip:"), nsString(trayTip(list)))
	now := map[int]time.Time{}
	for _, s := range list {
		if since, ok := a.known[s.Slot]; !ok || !since.Equal(s.Since) {
			go func() {
				_ = exec.Command("/usr/bin/osascript", "-e", "on run argv\ndisplay notification (item 1 of argv) with title \"VPN verbunden\"\nend run", connectedText(s)).Run()
			}()
		}
		now[s.Slot] = s.Since
	}
	a.known = now
}

func (a *macApp) menu(items []MenuItem) objc.ID {
	menu := class("NSMenu").Send(sel("alloc")).Send(sel("init")).Send(sel("autorelease"))
	menu.Send(sel("setAutoenablesItems:"), false)
	for _, i := range items {
		if i.ID == 0 {
			menu.Send(sel("addItem:"), class("NSMenuItem").Send(sel("separatorItem")))
			continue
		}
		item := class("NSMenuItem").Send(sel("alloc")).Send(sel("initWithTitle:action:keyEquivalent:"), nsString(i.Label), sel("bastionClick:"), nsString("")).Send(sel("autorelease"))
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
	go menuClick(id, a.watcher, func() {}, func(text string) {
		cmd := exec.Command("/usr/bin/pbcopy")
		cmd.Stdin = strings.NewReader(text)
		_ = cmd.Run()
	})
}
