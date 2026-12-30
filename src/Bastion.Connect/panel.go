package main

import (
	"bytes"
	"encoding/base64"
	"fmt"
	"image"
	"image/color"
	"image/draw"
	_ "image/jpeg"
	_ "image/png"
	"math"
	"os/exec"
	"runtime"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	xdraw "golang.org/x/image/draw"
)

// Das Fenster des Bastion-Agents. Alles hier ist ohne Betriebssystem: Es zeichnet in ein Bild und merkt sich dabei, welche
// Fläche was bewirkt. Fenster, Symbol und Zwischenablage stellt panelHost.

type panelHost interface {
	invalidate()
	post(func()) // auf dem Fensterthread ausführen
	copyText(string) bool
	pasteText(func(string)) // Inhalt der Zwischenablage, auf dem Fensterthread
	launch(tool string) error
	reveal(path string) error // im Dateimanager zeigen
	pickFiles(func(paths []string))
	pasteFiles(func(paths []string, picture []byte)) // Dateien oder ein Bild (PNG) aus der Zwischenablage
	saveLook(english, light bool)
	active() (shown, front bool) // zu sehen und im Vordergrund
	raise()                      // nach vorn holen
	hide()                       // ausblenden, für ein Bildschirmfoto
	branded()                    // Titel oder Symbol sind neu
	notify(title, text string)   // Meldung am Symbol
}

type palette struct {
	app, bar, card, hover, line, ink, muted, brand, brandText, onBrand, bad, ok, warn color.RGBA
}

var (
	darkLook = palette{app: colApp, bar: color.RGBA{0x0f, 0x13, 0x16, 0xff}, card: colCard, hover: colHover, line: colLine, ink: colInk, muted: colMuted,
		brand: colBrand, bad: colBad, ok: color.RGBA{0x4a, 0xde, 0x80, 0xff}, warn: color.RGBA{0xf5, 0xb9, 0x42, 0xff}}
	lightLook = palette{app: color.RGBA{0xf4, 0xf6, 0xf7, 0xff}, bar: color.RGBA{0xff, 0xff, 0xff, 0xff}, card: color.RGBA{0xff, 0xff, 0xff, 0xff},
		hover: color.RGBA{0xe6, 0xeb, 0xed, 0xff}, line: color.RGBA{0xdd, 0xe3, 0xe6, 0xff}, ink: color.RGBA{0x12, 0x1a, 0x1d, 0xff}, muted: color.RGBA{0x56, 0x65, 0x6b, 0xff},
		brand: colLogo, bad: color.RGBA{0xdc, 0x26, 0x26, 0xff}, ok: color.RGBA{0x16, 0xa3, 0x4a, 0xff}, warn: color.RGBA{0xb7, 0x79, 0x1f, 0xff}}
)

func luminance(c color.RGBA) float64 {
	f := func(v uint8) float64 {
		x := float64(v) / 255
		if x <= .03928 {
			return x / 12.92
		}
		return math.Pow((x+.055)/1.055, 2.4)
	}
	return .2126*f(c.R) + .7152*f(c.G) + .0722*f(c.B)
}

func contrast(a, b color.RGBA) float64 {
	x, y := luminance(a), luminance(b)
	return (max(x, y) + .05) / (min(x, y) + .05)
}

// look setzt die Firmenfarbe ein. Als Schrift wird sie so weit aufgehellt oder abgedunkelt, dass sie lesbar bleibt.
func look(light bool, company string) palette {
	l := darkLook
	toward := color.RGBA{0xff, 0xff, 0xff, 0xff}
	if light {
		l, toward = lightLook, color.RGBA{0, 0, 0, 0xff}
	}
	if n, err := strconv.ParseUint(strings.TrimPrefix(company, "#"), 16, 32); err == nil && len(company) == 7 {
		l.brand = color.RGBA{uint8(n >> 16), uint8(n >> 8), uint8(n), 0xff}
	}
	l.brandText = l.brand
	for i := 1; i <= 20 && contrast(l.brandText, l.card) < 4.5; i++ {
		l.brandText = mix(l.brand, toward, float64(i)/20)
	}
	l.onBrand = color.RGBA{0xff, 0xff, 0xff, 0xff}
	if dark := (color.RGBA{0x06, 0x1a, 0x18, 0xff}); contrast(dark, l.brand) > contrast(l.onBrand, l.brand) {
		l.onBrand = dark
	}
	return l
}

type hit struct {
	id  string
	r   image.Rectangle
	act func()
}

const (
	panelBar, panelHead, panelPad = 104.0, 62.0, 24.0
	panelMinW, panelMinH          = 820.0, 580.0
	panelStart                    = 1060.0 // Breite beim Öffnen, auf kleinen Bildschirmen höchstens der ganze Bildschirm
)

type Panel struct {
	host   panelHost
	client *agentClient
	watch  *Watcher

	state   *AgentState // nil, solange der Agent noch nicht geantwortet hat
	alive   bool
	device  *DeviceInfo
	apps    []Program
	updates *UpdateLists
	logo    image.Image
	vpns    []OpenVPN

	section          string
	english, light   bool
	mac, linux       bool
	tools            []toolGroup
	look             palette
	brand            brand
	asked            *inventoryAsk     // aus dem Menü am Symbol gestartet
	search           map[string]string // je Bereich
	inputs           map[string]*textInput
	menu             []menuItem // offenes Rechtsklickmenü
	menuX, menuY     float64
	order            searchOrder
	typing           bool
	files            fileSearch
	chat             chatPane
	kiosk            kioskPane
	actions          actionPane
	home             homePane
	web              func(url string) error // öffnet einen Link
	shoot            func() ([]byte, error) // Bildschirmfoto als JPEG
	blink            time.Duration          // so lange braucht das Fenster zum Verschwinden
	chatGate         sync.Mutex             // eine Abfrage nach der anderen
	viewer           *pictureView
	wish             string        // Bereich, mit dem sich das Fenster als Nächstes zeigen soll
	downloads        func() string // Ordner für Dateien aus dem Chat
	mode             string        // „chat“: nur der Chat in einem eigenen Fenster
	places           func() (roots []string, skip func(path string) bool)
	history          string // Filter im Verlauf: "", ok, failed
	confirm          bool
	toast            string
	toastID          int
	scroll           map[string]float64
	hover, down, tab string
	drag             float64
	beam             bool // Maus über einem Eingabefeld
	clicks, lastX    int
	lastPress        time.Time

	// vom letzten Zeichnen
	hits          []hit
	view, content float64 // sichtbare und ganze Höhe des Inhalts
	thumb         image.Rectangle
	fieldX        float64 // wo der Text des Eingabefelds beginnt
	fieldY        int
	width, height float64
	scale         float64
	c             *canvas
	image         *image.RGBA
}

func newPanel(host panelHost, client *agentClient) *Panel {
	return &Panel{web: openURL, shoot: screenPhoto, blink: 500 * time.Millisecond, places: searchRoots, downloads: downloadFolder, mac: runtime.GOOS == "darwin", linux: runtime.GOOS == "linux", tools: platformTools(), host: host, client: client, section: "device", search: map[string]string{}, inputs: map[string]*textInput{}, order: savedOrder(), scroll: map[string]float64{}, look: look(false, "")}
}

// ---- Bedienung ----

func (p *Panel) at(x, y int) *hit {
	for i := len(p.hits) - 1; i >= 0; i-- {
		if image.Pt(x, y).In(p.hits[i].r) && (p.menu == nil || strings.HasPrefix(p.hits[i].id, "menu-")) {
			return &p.hits[i]
		}
	}
	return nil
}

func (p *Panel) moved(x, y int) (hand bool) {
	if p.down == "thumb" {
		if track := p.view - float64(p.thumb.Dy())/p.scale; track > 0 {
			p.scroll[p.section] += (float64(y)/p.scale - p.drag) / track * (p.content - p.view)
			p.drag = float64(y) / p.scale
			p.scrolled()
			p.host.invalidate()
		}
		return false
	}
	if p.down == "search" {
		p.input().caret = p.letterAt(x) // markieren
		p.host.invalidate()
		return false
	}
	id := ""
	if h := p.at(x, y); h != nil {
		id = h.id
	}
	p.beam = id == "search"
	if id != p.hover {
		p.hover = id
		p.host.invalidate()
	}
	return id != "" && !p.beam
}

func (p *Panel) pressed(x, y int) { p.press(x, y, false) }

// press: Mit der Umschalttaste reicht die Markierung bis hierher.
func (p *Panel) press(x, y int, shift bool) {
	h := p.at(x, y)
	if p.menu != nil {
		if p.host.invalidate(); h == nil {
			p.menu = nil
		} else {
			p.down = h.id
		}
		return
	}
	if h != nil && h.id == "search" {
		p.tab = ""
		p.pressField(x, y, shift && p.typing)
		p.host.invalidate()
		return
	}
	p.tab, p.typing = "", p.typing && p.section == "chat" // im Chat schreibt man nach jedem Klick einfach weiter
	if image.Pt(x, y).In(p.thumb) {
		p.down, p.drag = "thumb", float64(y)/p.scale
	} else if h != nil {
		p.down = h.id
	}
	p.host.invalidate()
}

func (p *Panel) released(x, y int) {
	down := p.down
	p.down = ""
	if h := p.at(x, y); h != nil && h.id == down && down != "search" {
		h.act()
	}
	p.host.invalidate()
}

func (p *Panel) wheel(lines float64) {
	if p.viewer != nil {
		return
	}
	p.menu = nil
	p.scroll[p.section] -= lines * 20
	p.scrolled()
	p.host.invalidate()
}

// scrolled: Wer im Chat hochscrollt, bleibt dort, auch wenn etwas Neues kommt.
func (p *Panel) scrolled() {
	if p.section == "chat" {
		p.chat.away = p.scroll["chat"] < p.content-p.view-4
	}
}

func (p *Panel) searching() bool {
	return p.section == "actions" && p.actions.field != "" || p.section == "home" && p.home.writing || p.section == "chat" || p.section == "kiosk" || p.section == "software" || p.section == "updates" || p.section == "search"
}

func (p *Panel) focusSearch() {
	if p.searching() {
		in := p.input()
		in.anchor, in.caret = 0, len(in.text)
		p.typing, p.tab = true, ""
		p.host.invalidate()
	}
}

// next geht mit der Tabulatortaste durch alles, was sich anklicken lässt.
func (p *Panel) next(step int) {
	if len(p.hits) == 0 {
		return
	}
	i := slices.IndexFunc(p.hits, func(h hit) bool { return h.id == p.tab })
	if i < 0 && step < 0 {
		i = 0
	}
	p.typing, p.menu = false, nil
	p.tab = p.hits[(i+step+len(p.hits))%len(p.hits)].id
	p.host.invalidate()
}

func (p *Panel) enter() {
	if p.typing && p.section == "chat" {
		p.sendChat()
		return
	}
	for _, h := range p.hits {
		if h.id == p.tab {
			h.act()
			p.host.invalidate()
			return
		}
	}
}

func (p *Panel) open(section string) {
	p.section, p.confirm, p.kiosk.confirm, p.typing, p.menu = section, false, "", section == "search" || section == "chat", nil
	p.scroll[section], p.chat.away = 0, false
	p.closeAction()
	p.typing = section == "search" || section == "chat"
	p.host.invalidate()
	go p.load(section, false)
}

func (p *Panel) say(text string) {
	p.toast = text
	p.toastID++
	id := p.toastID
	p.host.invalidate()
	time.AfterFunc(4*time.Second, func() {
		p.host.post(func() {
			if p.toastID == id {
				p.toast = ""
				p.host.invalidate()
			}
		})
	})
}

// ask schickt eine Aktion an den Agent und zeigt, was daraus wurde.
func (p *Panel) ask(op, id, done string) {
	go func() {
		err := p.client.act(op, id)
		p.host.post(func() {
			if err != nil {
				p.say(p.actionError(err))
			} else {
				p.say(p.t(done))
			}
		})
		p.refresh()
	}()
}

func differs(a, b *time.Time) bool { return (a == nil) != (b == nil) || (a != nil && !a.Equal(*b)) }

// ---- Daten, außerhalb des Fensterthreads ----

// refresh holt den Stand. false: Der Agent antwortet nicht.
func (p *Panel) refresh() (state AgentState, ok bool) {
	if err := p.client.call("state", p.mode, &state); err != nil {
		p.host.post(func() {
			if p.alive {
				p.alive = false
				p.host.invalidate()
			}
		})
		return state, false
	}
	p.host.post(func() {
		old := p.state
		p.state, p.alive = &state, true
		p.look = look(p.light, state.Color)
		sections := p.sections()
		if !slices.Contains(sections, p.section) && len(sections) > 0 {
			p.section = sections[0]
		}
		if shown, _ := p.host.active(); old == nil && !shown && p.mode == "" && p.wish == "" {
			p.section = p.firstSection()
		}
		p.watchHome()
		if old == nil || old.LogoID != state.LogoID {
			go p.loadLogo(state.LogoID)
		}
		p.rebrand()
		p.inventoryDone()
		stale := old == nil || differs(old.Inventory, state.Inventory) || (old.Updates == nil) != (state.Updates == nil) ||
			(old.Updates != nil && (differs(old.Updates.Scanned, state.Updates.Scanned) || old.Updates.Job != state.Updates.Job))
		if stale {
			go p.load(p.section, true)
		}
		if (p.section == "kiosk" || p.section == "actions") && !stale {
			if shown, _ := p.host.active(); shown {
				go p.load(p.section, true)
			}
		}
		if p.section == "chat" {
			if shown, front := p.host.active(); shown {
				go p.loadChat(front)
			}
		}
		p.host.invalidate()
	})
	return state, true
}

func (p *Panel) loadLogo(id string) {
	var answer struct{ Data string }
	var logo image.Image
	if id != "" && p.client.call("logo", p.mode, &answer) == nil {
		logo = decodeLogo(answer.Data)
	}
	p.host.post(func() { p.logo = logo; p.host.invalidate() })
}

func decodeLogo(text string) image.Image {
	data, err := base64.StdEncoding.DecodeString(text)
	if err != nil {
		return nil
	}
	size, _, err := image.DecodeConfig(bytes.NewReader(data))
	if err != nil || size.Width < 1 || size.Height < 1 || size.Width > 4096 || size.Height > 4096 {
		return nil
	}
	img, _, err := image.Decode(bytes.NewReader(data))
	if err != nil {
		return nil
	}
	return img
}

func (p *Panel) load(section string, again bool) {
	switch section {
	case "device", "hardware":
		var d DeviceInfo
		if p.client.call("device", "", &d) == nil {
			p.host.post(func() { p.device = &d; p.host.invalidate() })
		}
	case "software":
		apps := []Program{}
		if p.client.call("software", "", &apps) == nil {
			slices.SortFunc(apps, func(a, b Program) int { return strings.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)) })
			p.host.post(func() { p.apps = apps; p.host.invalidate() })
		}
	case "kiosk":
		p.loadKiosk()
	case "actions":
		p.loadActions()
	case "home":
		p.loadHome()
	case "chat":
		p.host.post(func() {
			if shown, front := p.host.active(); shown {
				go p.loadChat(front)
			}
		})
	case "updates":
		var u UpdateLists
		if p.client.call("updates", "", &u) == nil {
			p.host.post(func() { p.updates = &u; p.host.invalidate() })
		}
	}
}

// sections sind die Bereiche der Leiste. Ein offenes VPN zeigt sich immer, auch wenn der Bereich ausgeschaltet ist.
func (p *Panel) sections() (out []string) {
	if p.state != nil {
		out = slices.Clone(p.state.Sections)
	}
	if p.mode == "" && len(p.vpns) > 0 && !slices.Contains(out, "vpn") {
		out = append(out, "vpn")
	}
	return out
}

func (p *Panel) tip() string {
	tip := p.name()
	if p.state != nil && len(p.state.Remote) > 0 {
		tip += "\n" + p.t("Fernwartung") + ": " + p.state.Remote[0].User
	}
	if len(p.vpns) > 0 {
		tip += "\n" + trayTip(p.vpns)
	} else if p.state != nil && !p.state.Online {
		tip += "\n" + p.t("Getrennt")
	}
	return tip
}

// ---- Zeichnen ----

func (p *Panel) area(x, y, w, h float64) image.Rectangle {
	return image.Rect(int(x*p.scale), int(y*p.scale), int(math.Ceil((x+w)*p.scale)), int(math.Ceil((y+h)*p.scale)))
}

// click macht eine Fläche anklickbar. Was gerade weggescrollt ist, zählt nicht.
func (p *Panel) click(id string, x, y, w, h float64, act func()) (hover bool) {
	r := p.area(x, y, w, h).Intersect(p.c.img.Bounds())
	if !r.Empty() {
		p.hits = append(p.hits, hit{id, r, act})
	}
	if p.tab == id {
		p.c.framed(p.look.app, p.look.brandText, x-3, y-3, w+6, h+6, 10, 1.5)
	}
	return p.hover == id && (p.down == "" || p.down == id)
}

func (p *Panel) button(id, label string, x, y float64, primary, enabled bool, act func()) (width float64) {
	width = p.c.width(label, true, 13) + 32
	if !enabled {
		p.c.framed(p.look.app, p.look.line, x, y, width, 34, 8, 1)
		p.c.text(x+16, y+21.7, label, true, 13, p.look.muted)
		return width
	}
	hover := p.click(id, x, y, width, 34, act)
	if primary {
		col := p.look.brand
		if hover {
			col = mix(col, p.look.ink, .15)
		}
		p.c.box(col, x, y, width, 34, 8)
		p.c.text(x+16, y+21.7, label, true, 13, p.look.onBrand)
		return width
	}
	col := p.look.card
	if hover {
		col = p.look.hover
	}
	p.c.framed(col, p.look.line, x, y, width, 34, 8, 1)
	p.c.text(x+16, y+21.7, label, true, 13, p.look.ink)
	return width
}

// render zeichnet das ganze Fenster in Bildpunkten.
func (p *Panel) render(width, height int, scale float64) *image.RGBA {
	if p.image == nil || p.image.Rect.Dx() != width || p.image.Rect.Dy() != height {
		p.image = image.NewRGBA(image.Rect(0, 0, max(1, width), max(1, height)))
	}
	p.scale, p.width, p.height = scale, float64(width)/scale, float64(height)/scale
	p.hits, p.thumb = p.hits[:0], image.Rectangle{}
	whole := &canvas{p.image, scale}
	p.c = whole
	draw.Draw(p.image, p.image.Rect, image.NewUniform(p.look.app), image.Point{}, draw.Src)

	if p.width < 300 || p.height < 200 {
		return p.image // in die Taskleiste verkleinert
	}

	sections := p.sections()
	top := panelHead
	if p.state != nil && !p.alive {
		p.c.box(mix(p.look.app, p.look.warn, .16), panelBar, top, p.width-panelBar, 34, 0)
		p.c.text(panelBar+panelPad, top+21.7, p.t("Der Agent antwortet gerade nicht."), true, 12.5, p.look.warn)
		top += 34
	}

	// Der Inhalt zeichnet in einen Ausschnitt, dadurch bleibt Weggescrolltes unsichtbar.
	frame := top
	p.view = p.height - top
	if p.section == "chat" && p.state != nil && slices.Contains(sections, "chat") {
		top += chatPartner
		p.view = max(40, p.height-top-p.chatFoot())
	}
	clip := p.area(panelBar, top, p.width-panelBar, p.view).Intersect(p.image.Rect)
	p.c = &canvas{sub(p.image, clip), scale}
	p.scroll[p.section] = max(0, min(p.scroll[p.section], p.content-p.view))
	start := top - p.scroll[p.section]
	before := p.content
	end := start
	if p.state == nil {
		p.c.text(panelBar+panelPad, top+30, p.t("Daten werden geladen …"), false, 13, p.look.muted)
	} else if slices.Contains(sections, p.section) {
		end = p.body(panelBar+panelPad, start+20, p.width-panelBar-2*panelPad)
	}
	p.content = end - start + 24
	if bottom := max(0, p.content-p.view); p.section == "chat" && !p.chat.away && math.Abs(p.scroll["chat"]-bottom) > .5 {
		p.scroll["chat"] = bottom
		return p.render(width, height, scale)
	}
	if p.content != before && p.scroll[p.section] > max(0, p.content-p.view) {
		return p.render(width, height, scale) // kürzer als beim letzten Mal, etwa nach einer Suche
	}
	if p.content > p.view+1 {
		length := max(36, p.view*p.view/p.content)
		y := top + (p.view-length)*p.scroll[p.section]/(p.content-p.view)
		p.thumb = p.area(p.width-13, y, 13, length)
		p.c.box(mix(p.look.app, p.look.muted, .5), p.width-9, y+2, 5, length-4, 2.5)
	}
	p.c = whole
	if top > frame {
		p.chatFrame(frame)
	}
	p.header()
	p.sidebar(sections)
	if p.toast != "" {
		text := p.c.cut(p.toast, true, 13, p.width-panelBar-120)
		w := p.c.width(text, true, 13) + 36
		x := panelBar + (p.width-panelBar-w)/2
		p.c.box(p.look.ink, x, p.height-58, w, 38, 10)
		p.c.text(x+18, p.height-34.4, text, true, 13, p.look.app)
	}
	p.drawMenu()
	if p.viewer != nil {
		p.drawViewer()
	}
	return p.image
}

func sub(img *image.RGBA, clip image.Rectangle) *image.RGBA { return img.SubImage(clip).(*image.RGBA) }

func (p *Panel) header() {
	p.c.text(panelBar+panelPad, 38, p.t(p.sectionTitle(p.section)), true, 19, p.look.ink)
	p.c.box(p.look.line, panelBar, panelHead-1, p.width-panelBar, 1, 0)

	x := p.width - panelPad - 76
	for i, name := range []string{"DE", "EN"} {
		english, bx := i == 1, x+38*float64(i)
		if p.click("lang"+name, bx, 16, 38, 30, func() { p.english = english; p.host.saveLook(p.english, p.light) }) && english != p.english {
			p.c.box(p.look.hover, bx, 16, 38, 30, 8)
		}
		col := p.look.muted
		if english == p.english {
			p.c.box(mix(p.look.app, p.look.brand, .18), bx, 16, 38, 30, 8)
			col = p.look.brandText
		}
		p.c.text(bx+(38-p.c.width(name, true, 12.5))/2, 35.4, name, true, 12.5, col)
	}
	x -= 44
	if p.click("theme", x, 16, 34, 30, func() {
		p.light = !p.light
		p.look = look(p.light, p.color())
		p.host.saveLook(p.english, p.light)
	}) {
		p.c.box(p.look.hover, x, 16, 34, 30, 8)
	}
	icon := "sun"
	if p.light {
		icon = "moon"
	}
	p.c.glyph(icon, x+8, 22, 18, p.look.muted)

	if p.state != nil {
		status, col := p.t("Verbunden"), p.look.ok
		if !p.state.Online || !p.alive {
			status, col = p.t("Getrennt"), p.look.muted
		}
		left := panelBar + panelPad + p.c.width(p.t(p.sectionTitle(p.section)), true, 19) + 24
		text := p.c.cut(p.state.Host+" · "+status, false, 13, x-left-44)
		w := p.c.width(text, false, 13)
		p.c.box(col, x-w-34, 27, 8, 8, 4)
		p.c.text(x-w-20, 35.6, text, false, 13, p.look.muted)
	}
}

func (p *Panel) color() string {
	if p.state == nil {
		return ""
	}
	return p.state.Color
}

func (p *Panel) sectionTitle(section string) string {
	if p.linux && section == "updates" {
		return "Updates"
	}
	if p.mac && section == "updates" {
		return "macOS-Updates"
	}
	return map[string]string{"home": "Übersicht", "device": "Ihr Gerät", "hardware": "Hardware", "software": "Software", "kiosk": "Kiosk", "actions": "Aktionen", "search": "Dateisuche", "tools": "Tools", "updates": "Windows Updates", "remote": "Fernwartung", "chat": "Chat", "vpn": "VPN"}[section]
}

func (p *Panel) sidebar(sections []string) {
	p.c.box(p.look.bar, 0, 0, panelBar, p.height, 0)
	p.c.box(p.look.line, panelBar-1, 0, 1, p.height, 0)
	if p.logo != nil {
		p.drawLogo(12, 14, panelBar-24, 46)
	} else {
		p.c.logo((panelBar-40)/2, 16, 40)
	}
	y := 74.0
	step := min(66, (p.height-y-48)/float64(max(1, len(sections))))
	for _, s := range sections {
		active := s == p.section
		col := p.look.muted
		if p.click("nav-"+s, 8, y, panelBar-16, step-4, func() { p.open(s) }) && !active {
			p.c.box(p.look.hover, 8, y, panelBar-16, step-4, 9)
			col = p.look.ink
		}
		if active {
			p.c.box(mix(p.look.bar, p.look.brand, .16), 8, y, panelBar-16, step-4, 9)
			p.c.box(p.look.brand, 0, y+8, 3, step-20, 1.5)
			col = p.look.brandText
		}
		middle := y + (step-4)/2
		p.c.glyph(s, (panelBar-22)/2, middle-21, 22, col)
		label := p.t(p.sectionTitle(s))
		if s == "updates" {
			label = "Updates"
		}
		label = p.c.cut(label, active, 11, panelBar-18)
		p.c.text((panelBar-p.c.width(label, active, 11))/2, middle+17, label, active, 11, col)
		if n := p.badge(s); n != "" {
			w := max(16, p.c.width(n, true, 10)+8)
			p.c.box(p.look.brand, panelBar/2+7, middle-25, w, 15, 7.5)
			p.c.text(panelBar/2+7+(w-p.c.width(n, true, 10))/2, middle-14, n, true, 10, p.look.onBrand)
		}
		y += step
	}
	if p.state != nil {
		if p.state.Company != "" {
			name := p.c.cut(p.state.Company, false, 10.5, panelBar-14)
			p.c.text((panelBar-p.c.width(name, false, 10.5))/2, p.height-26, name, false, 10.5, p.look.muted)
		}
		v := "Agent " + p.state.Version
		p.c.text((panelBar-p.c.width(v, false, 10.5))/2, p.height-11, v, false, 10.5, p.look.muted)
	}
}

func (p *Panel) badge(section string) string {
	n := 0
	switch {
	case section == "updates" && p.state.Updates != nil:
		n = p.state.Updates.Pending
	case section == "remote":
		n = len(p.state.Remote)
	case section == "vpn":
		n = len(p.vpns)
	case section == "home" && p.section != "home":
		n = p.home.unread()
	case section == "chat" && p.section != "chat":
		n = p.state.Unread
	}
	if n == 0 {
		return ""
	}
	return strconv.Itoa(n)
}

// drawLogo passt das Firmenlogo ein. Dunkle Logos auf dunklem Grund wären unsichtbar, deshalb liegt es auf Weiß.
func (p *Panel) drawLogo(x, y, w, h float64) {
	b := p.logo.Bounds()
	if !p.light {
		p.c.box(color.RGBA{0xff, 0xff, 0xff, 0xff}, x-4, y-4, w+8, h+8, 8)
	}
	f := min(w/float64(b.Dx()), h/float64(b.Dy()))
	lw, lh := f*float64(b.Dx()), f*float64(b.Dy())
	xdraw.CatmullRom.Scale(p.c.img, p.area(x+(w-lw)/2, y+(h-lh)/2, lw, lh), p.logo, b, xdraw.Over, nil)
}

// ---- Bereiche ----

func (p *Panel) body(x, y, w float64) (end float64) {
	switch p.section {
	case "device":
		return p.deviceBody(x, y, w)
	case "hardware":
		return p.hardwareBody(x, y, w)
	case "software":
		return p.softwareBody(x, y, w)
	case "kiosk":
		return p.kioskBody(x, y, w)
	case "actions":
		return p.actionsBody(x, y, w)
	case "home":
		return p.homeBody(x, y, w)
	case "search":
		return p.searchBody(x, y, w)
	case "tools":
		return p.toolsBody(x, y, w)
	case "updates":
		return p.updatesBody(x, y, w)
	case "remote":
		return p.remoteBody(x, y, w)
	case "vpn":
		return p.vpnBody(x, y, w)
	case "chat":
		return p.chatBody(x, y, w)
	}
	return y
}

// group ist eine Überschrift mit Quadrat und Linie wie in Bastion.
func (p *Panel) group(title string, x, y, w float64) float64 {
	text := strings.ToUpper(p.t(title))
	p.c.box(p.look.brand, x, y+4, 8, 8, 2)
	p.c.text(x+16, y+12.6, text, true, 11.5, p.look.brandText)
	tw := p.c.width(text, true, 11.5)
	p.c.box(p.look.line, x+16+tw+12, y+8, max(0, w-tw-28), 1, 0)
	return y + 26
}

// rows zeigt Paare aus Bezeichnung und Wert. Ein Klick auf den Wert kopiert ihn.
func (p *Panel) rows(id string, rows []Row, x, y, w float64) float64 {
	const label = 180.0
	for i, r := range rows {
		value := r.Value
		if strings.TrimSpace(value) == "" {
			value = "–"
		}
		lines := p.c.wrap(value, true, 13, w-label-24)
		height := 14 + 18*float64(len(lines))
		if value != "–" && p.click(fmt.Sprintf("%s-%d", id, i), x, y, w, height, func() {
			if p.host.copyText(value) {
				p.say(p.t("Kopiert"))
			}
		}) {
			p.c.box(p.look.hover, x, y, w, height, 6)
		}
		p.c.text(x+10, y+20, p.t(r.Label), false, 13, p.look.muted)
		for j, l := range lines {
			p.c.text(x+label, y+20+18*float64(j), l, true, 13, p.look.ink)
		}
		y += height
	}
	return y + 18
}

func joined(parts ...string) string {
	return strings.Join(slices.DeleteFunc(parts, func(s string) bool { return strings.TrimSpace(s) == "" }), " ")
}

func (p *Panel) deviceBody(x, y, w float64) float64 {
	y = p.brandCard(x, y, w)
	d := p.device
	if d == nil || d.OS == "" {
		d = &DeviceInfo{}
	}
	if p.state.InventoryRunning {
		p.button("inventory", p.t("Inventarisierung läuft …"), x, y, false, false, nil)
	} else {
		p.button("inventory", p.t("Jetzt inventarisieren"), x, y, true, p.state.Online && p.alive, func() { p.ask("inventory", "", "Inventarisierung gestartet.") })
	}
	if at := p.time(p.state.Inventory); at != "" {
		label := p.t("Letzte Inventarisierung") + ": " + at
		p.c.text(x+w-p.c.width(label, false, 12), y+21, label, false, 12, p.look.muted)
	}
	y = p.group("System", x, y+50, w)
	version := d.Details.OsDisplayVersion
	if d.Details.OsBuild != "" {
		version = joined(version, "(Build "+d.Details.OsBuild+")")
	}
	y = p.rows("system", []Row{{"Computername", p.state.Host}, {"Betriebssystem", d.OS}, {"Version", version}, {"Angemeldet als", d.Account}, {"Domäne", d.Details.Domain},
		{"Hersteller", d.Details.Manufacturer}, {"Modell", d.Details.Model}, {"Seriennummer", d.Details.SerialNumber}, {"Letzter Start", p.time(d.Details.BootTimeUtc)}}, x, y, w)

	var addresses, macs, gateways, dns []string
	for _, a := range d.Hardware.Adapters {
		if a.Primary || (a.Up && len(a.Gateways) > 0) {
			for _, ip := range a.Addresses {
				if !strings.Contains(ip, ":") {
					addresses = append(addresses, ip)
				}
			}
			macs, gateways, dns = append(macs, a.Mac), append(gateways, a.Gateways...), append(dns, a.DNS...)
		}
	}
	list := func(values []string) string { return strings.Join(slices.Compact(values), ", ") }
	y = p.group("Netzwerk", x, y, w)
	y = p.rows("net", []Row{{"IP-Adresse", list(addresses)}, {"Öffentliche IP", d.PublicIP}, {"MAC-Adresse", list(macs)}, {"Gateway", list(gateways)}, {"DNS-Server", list(dns)}}, x, y, w)

	status := p.t("Getrennt")
	if p.state.Online && p.alive {
		status = p.t("Verbunden")
	}
	y = p.group("Agent", x, y, w)
	y = p.rows("agent", []Row{{"Version", p.state.Version}, {"Verbindung", status}}, x, y, w)
	return y
}

func (p *Panel) hardwareBody(x, y, w float64) float64 {
	d := p.device
	if d == nil || d.OS == "" {
		p.c.text(x, y+14, p.t("Daten werden geladen …"), false, 13, p.look.muted)
		return y + 20
	}
	f := d.Hardware.Firmware
	if !p.mac { // Der Mac hat kein eigenes Mainboard zum Benennen, Modell und Seriennummer stehen bei „Ihr Gerät“.
		y = p.group("Mainboard", x, y, w)
		y = p.rows("board", []Row{{"Hersteller", f.BoardVendor}, {"Modell", f.BoardModel}, {"Seriennummer", f.BoardSerial}, {"BIOS", joined(f.BiosVendor, f.BiosVersion, f.BiosDate)}}, x, y, w)
	}
	cores := ""
	if f.PhysicalCores > 0 {
		cores = fmt.Sprintf("%d (%d Threads)", f.PhysicalCores, f.LogicalCores)
	}
	y = p.group("Prozessor", x, y, w)
	y = p.rows("cpu", []Row{{"Bezeichnung", d.CPU}, {"Kerne", cores}, {"Architektur", d.Arch}}, x, y, w)

	y = p.group("Arbeitsspeicher", x, y, w)
	memory := []Row{{"Gesamt", p.bytes(d.Memory)}}
	for _, m := range d.Hardware.Memory {
		speed := ""
		if m.SpeedMhz > 0 {
			speed = strconv.Itoa(m.SpeedMhz) + " MHz"
		}
		memory = append(memory, Row{m.Slot, joined(p.bytes(m.CapacityBytes), m.Type, speed, m.Manufacturer)})
	}
	y = p.rows("memory", memory, x, y, w)

	if len(d.Hardware.Gpus) > 0 {
		y = p.group("Grafikkarte", x, y, w)
		var rows []Row
		for _, g := range d.Hardware.Gpus {
			name := g.Name
			if g.MemoryBytes > 0 {
				name += " · " + p.bytes(g.MemoryBytes)
			}
			rows = append(rows, Row{"Bezeichnung", name})
		}
		y = p.rows("gpu", rows, x, y, w)
	}
	if len(d.Hardware.Adapters) > 0 {
		y = p.group("Netzwerkkarten", x, y, w)
		var rows []Row
		for _, a := range d.Hardware.Adapters {
			if a.Type == "loopback" {
				continue
			}
			status := "Nicht verbunden"
			if a.Up {
				status = "Aktiv"
			}
			label := p.c.cut(a.Name, false, 13, 164)
			rows = append(rows, Row{label, joined(a.Description, "·", p.t(status))})
		}
		y = p.rows("nic", rows, x, y, w)
	}

	y = p.group("Laufwerke", x, y, w)
	for _, v := range d.Drives {
		if v.TotalBytes <= 0 || (v.Name == "" && v.Kind != "") {
			continue
		}
		used := 1 - float64(v.FreeBytes)/float64(v.TotalBytes)
		p.c.text(x+10, y+16, p.c.cut(joined(v.Name, v.Label), true, 13, w*.5), true, 13, p.look.ink)
		text := fmt.Sprintf("%s %s %s · %d%%", p.bytes(v.FreeBytes), p.t("frei von"), p.bytes(v.TotalBytes), int(math.Round(used*100)))
		p.c.text(x+w-10-p.c.width(text, false, 12.5), y+16, text, false, 12.5, p.look.muted)
		col := p.look.brand
		if used >= .95 {
			col = p.look.bad
		} else if used >= .85 {
			col = p.look.warn
		}
		p.c.box(p.look.line, x+10, y+25, w-20, 7, 3.5)
		p.c.box(col, x+10, y+25, max(7, (w-20)*min(1, used)), 7, 3.5)
		y += 48
	}
	return y
}

// table zeichnet nur die sichtbaren Zeilen, Programmlisten sind lang.
func (p *Panel) table(heads []string, widths []float64, count int, cell func(row, column int) (string, color.RGBA), x, y, w float64) float64 {
	const row = 34.0
	at := x + 10
	for i, h := range heads {
		p.c.text(at, y+15, p.c.cut(strings.ToUpper(p.t(h)), true, 10.5, widths[i]*(w-20)-12), true, 10.5, p.look.muted)
		at += widths[i] * (w - 20)
	}
	y += 24
	p.c.box(p.look.line, x, y, w, 1, 0)
	if count == 0 {
		p.c.text(x+10, y+24, p.t("Nichts gefunden."), false, 13, p.look.muted)
		return y + 36
	}
	clip := p.c.img.Bounds()
	first := max(0, int((float64(clip.Min.Y)/p.scale-y)/row))
	last := min(count, int((float64(clip.Max.Y)/p.scale-y)/row)+1)
	for r := first; r < last; r++ {
		top := y + row*float64(r)
		at := x + 10
		for i := range heads {
			text, col := cell(r, i)
			p.c.text(at, top+21.6, p.c.cut(text, i == 0, 12.5, widths[i]*(w-20)-14), i == 0, 12.5, col)
			at += widths[i] * (w - 20)
		}
		p.c.box(p.look.line, x, top+row, w, 1, 0)
	}
	return y + row*float64(count) + 8
}

func matches(query string, fields ...string) bool {
	text := strings.ToLower(strings.Join(fields, "\n"))
	for _, word := range strings.Fields(strings.ToLower(query)) {
		if !strings.Contains(text, word) {
			return false
		}
	}
	return true
}

func (p *Panel) softwareBody(x, y, w float64) float64 {
	if p.apps == nil {
		p.c.text(x, y+14, p.t("Daten werden geladen …"), false, 13, p.look.muted)
		return y + 20
	}
	var list []Program
	for _, a := range p.apps {
		if matches(p.search["software"], a.Name, a.Publisher, a.Version) {
			list = append(list, a)
		}
	}
	p.searchBox("Software suchen", x, y, min(320, w*.45))
	count := fmt.Sprintf("%d %s · %s %s", len(list), p.t("Programme"), p.t("Stand"), p.time(p.state.Inventory))
	p.c.text(x+w-p.c.width(count, false, 12.5), y+21.7, count, false, 12.5, p.look.muted)
	return p.table([]string{"Name", "Version", "Hersteller", "Quelle"}, []float64{.42, .2, .27, .11}, len(list), func(r, c int) (string, color.RGBA) {
		a := list[r]
		return []string{a.Name, a.Version, a.Publisher, sourceLabel(a.Source)}[c], []color.RGBA{p.look.ink, p.look.muted, p.look.muted, p.look.muted}[c]
	}, x, y+50, w)
}

type toolGroup struct {
	title string
	tools []string
}

var toolGroups = []toolGroup{
	{"Übersicht", []string{"Systeminformationen", "Computerverwaltung", "Taskmanager", "Ressourcenmonitor", "Ereignisanzeige"}},
	{"Software", []string{"Programme und Features", "Windows Update"}},
	{"Hardware", []string{"Geräte-Manager", "Drucker und Scanner", "Energieoptionen", "Datenträgerbereinigung"}},
	{"System", []string{"Systemsteuerung", "Dienste", "Registrierungs-Editor", "Eingabeaufforderung", "PowerShell"}},
}

// macTools sind die Dienstprogramme von macOS mit ihrer Kennung oder der Seite in den Systemeinstellungen.
var macTools = map[string]string{
	"Systeminformationen": "com.apple.SystemProfiler", "Aktivitätsanzeige": "com.apple.ActivityMonitor", "Konsole": "com.apple.Console",
	"Softwareupdate": "x-apple.systempreferences:com.apple.Software-Update-Settings.extension", "App Store": "com.apple.AppStore",
	"Festplattendienstprogramm": "com.apple.DiskUtility", "Drucker und Scanner": "x-apple.systempreferences:com.apple.Print-Scan-Settings.extension",
	"Systemeinstellungen": "com.apple.systempreferences", "Terminal": "com.apple.Terminal",
}

var macToolGroups = []toolGroup{
	{"Übersicht", []string{"Systeminformationen", "Aktivitätsanzeige", "Konsole"}},
	{"Software", []string{"Softwareupdate", "App Store"}},
	{"Hardware", []string{"Festplattendienstprogramm", "Drucker und Scanner"}},
	{"System", []string{"Systemeinstellungen", "Terminal"}},
}

// linuxTools nennt zu jedem Werkzeug die Programme der verschiedenen Desktops. Gezeigt wird nur, was da ist.
var linuxTools = map[string][][]string{
	"Systeminformationen": {{"kinfocenter"}, {"gnome-control-center", "info-overview"}, {"gnome-control-center", "system"}, {"cinnamon-settings", "info"}, {"hardinfo2"}, {"hardinfo"}, {"mate-system-monitor", "-s"}},
	"Systemüberwachung":   {{"gnome-system-monitor"}, {"resources"}, {"plasma-systemmonitor"}, {"ksysguard"}, {"xfce4-taskmanager"}, {"mate-system-monitor"}, {"lxtask"}, {"qps"}},
	"Protokolle":          {{"gnome-logs"}, {"ksystemlog"}},
	"Softwareverwaltung":  {{"mintinstall"}, {"plasma-discover"}, {"gnome-software"}, {"snap-store"}, {"synaptic-pkexec"}},
	"Aktualisierungen":    {{"mintupdate"}, {"update-manager"}, {"plasma-discover", "--mode", "update"}, {"gnome-software", "--mode=updates"}},
	"Laufwerke verwalten": {{"gnome-disks"}, {"partitionmanager"}, {"gparted"}},
	"Festplattenbelegung": {{"baobab"}, {"filelight"}, {"mate-disk-usage-analyzer"}},
	"Drucker":             {{"system-config-printer"}, {"gnome-control-center", "printers"}, {"systemsettings", "kcm_printer_manager"}},
	"Systemeinstellungen": {{"cinnamon-settings"}, {"systemsettings"}, {"systemsettings5"}, {"xfce4-settings-manager"}, {"mate-control-center"}, {"budgie-control-center"}, {"gnome-control-center"}, {"lxqt-config"}},
	"Dateien":             {{"nautilus"}, {"dolphin"}, {"nemo"}, {"thunar"}, {"caja"}, {"pcmanfm-qt"}, {"pcmanfm"}},
	"Terminal":            {{"xdg-terminal-exec"}, {"ptyxis", "--new-window"}, {"gnome-terminal"}, {"kgx"}, {"konsole"}, {"xfce4-terminal"}, {"mate-terminal"}, {"lxterminal"}, {"qterminal"}, {"xterm"}},
}

var linuxToolGroups = []toolGroup{
	{"Übersicht", []string{"Systeminformationen", "Systemüberwachung", "Protokolle"}},
	{"Software", []string{"Softwareverwaltung", "Aktualisierungen"}},
	{"Hardware", []string{"Laufwerke verwalten", "Festplattenbelegung", "Drucker"}},
	{"System", []string{"Systemeinstellungen", "Dateien", "Terminal"}},
}

// firstTool ist das erste vorhandene Programm zu einem Werkzeug.
func firstTool(name string, find func(string) (string, error)) []string {
	for _, call := range linuxTools[name] {
		if path, err := find(call[0]); err == nil {
			return append([]string{path}, call[1:]...)
		}
	}
	return nil
}

func availableTools(find func(string) (string, error)) (out []toolGroup) {
	for _, g := range linuxToolGroups {
		var tools []string
		for _, name := range g.tools {
			if firstTool(name, find) != nil {
				tools = append(tools, name)
			}
		}
		if len(tools) > 0 {
			out = append(out, toolGroup{g.title, tools})
		}
	}
	return out
}

func platformTools() []toolGroup {
	switch runtime.GOOS {
	case "darwin":
		return macToolGroups
	case "linux":
		return availableTools(exec.LookPath)
	}
	return toolGroups
}

func (p *Panel) openTool(name string) {
	if p.host.launch(name) != nil {
		p.say(p.t("Das Werkzeug ließ sich nicht öffnen."))
	}
}

func (p *Panel) toolsBody(x, y, w float64) float64 {
	p.c.text(x, y+11, p.t("Die Werkzeuge öffnen sich mit Ihren eigenen Rechten."), false, 13, p.look.muted)
	y += 30
	const gap, height = 10.0, 50.0
	columns := max(2, math.Floor((w+gap)/230))
	tile := (w - gap*(columns-1)) / columns
	for _, g := range p.tools {
		y = p.group(g.title, x, y, w)
		for i, name := range g.tools {
			column, line := math.Mod(float64(i), columns), math.Floor(float64(i)/columns)
			tx, ty := x+column*(tile+gap), y+line*(height+gap)
			col := p.look.card
			if p.click("tool-"+name, tx, ty, tile, height, func() { p.openTool(name) }) {
				col = p.look.hover
			}
			p.c.framed(col, p.look.line, tx, ty, tile, height, 9, 1)
			p.c.glyph(name, tx+14, ty+15, 20, p.look.brandText)
			p.c.text(tx+44, ty+29.6, p.c.cut(p.t(name), true, 12.5, tile-54), true, 12.5, p.look.ink)
		}
		y += math.Ceil(float64(len(g.tools))/columns)*(height+gap) + 12
	}
	return y
}

func (p *Panel) updatesBody(x, y, w float64) float64 {
	u := p.state.Updates
	if u == nil {
		return y
	}
	if u.Reboot && !p.mac {
		p.c.box(mix(p.look.app, p.look.warn, .16), x, y, w, 36, 8)
		p.c.text(x+14, y+22.6, p.t(p.ours("Windows braucht einen Neustart, um Updates abzuschließen.", "Der Computer braucht einen Neustart, um Updates abzuschließen.")), true, 12.5, p.look.warn)
		y += 48
	}
	if p.mac {
		return p.macUpdatesBody(x, y, w)
	}
	p.searchBox("Updates suchen", x, y, min(280, w*.4))
	right := x + w
	place := func(id, label string, primary, enabled bool, act func()) {
		right -= p.c.width(label, true, 13) + 32
		p.button(id, label, right, y, primary, enabled, act)
		right -= 10
	}
	idle := u.Job == "" && p.alive
	if p.confirm && idle && p.state.CanInstall && u.Pending > 0 {
		place("install-now", p.t("Jetzt installieren"), true, true, func() { p.confirm = false; p.ask("install", "", "Installation gestartet.") })
		place("install-cancel", p.t("Abbrechen"), false, true, func() { p.confirm = false })
		y += 46
		p.c.text(x, y+10, p.t("Offene Dokumente vorher speichern. Der PC startet nicht von selbst neu."), false, 12.5, p.look.muted)
		y -= 16
	} else {
		if p.state.CanInstall && u.Pending > 0 {
			place("install", p.t("Alle installieren"), true, idle, func() { p.confirm = true })
		}
		place("scan", p.t("Nach Updates suchen"), false, idle, func() { p.ask("scan", "", "Suche gestartet.") })
	}
	y += 50
	if u.Job != "" {
		text := map[string]string{"scan": "Suche nach Updates …", "install": "Updates werden installiert …"}[u.Job]
		if text == "" {
			text = "Agent ist beschäftigt …"
		}
		p.c.text(x, y+10, p.t(text), true, 12.5, p.look.ink)
		p.c.box(p.look.line, x, y+20, w, 6, 3)
		p.c.box(p.look.brand, x, y+20, max(6, w*min(1, float64(u.Progress)/100)), 6, 3)
		y += 44
	} else if u.Error != "" {
		for _, l := range p.c.wrap(u.Error, false, 12.5, w) {
			p.c.text(x, y+10, l, false, 12.5, p.look.bad)
			y += 18
		}
		y += 10
	}

	lists := p.updates
	if lists == nil {
		lists = &UpdateLists{}
	}
	y = p.group("Ausstehend", x, y, w)
	pending := p.filterUpdates(lists.Pending, func(Update) bool { return true })
	switch {
	case len(lists.Pending) == 0 && u.Scanned == nil:
		p.c.text(x+10, y+14, p.t("Noch nicht nach Updates gesucht."), false, 13, p.look.muted)
		y += 36
	case len(lists.Pending) == 0:
		p.c.text(x+10, y+14, p.t(p.ours("Es stehen keine Windows-Updates aus.", "Es stehen keine Updates aus."))+" "+p.t("Stand")+": "+p.time(u.Scanned), false, 13, p.look.muted)
		y += 36
	default:
		y = p.table([]string{"Name", "Quelle", "Status"}, []float64{.68, .16, .16}, len(pending), func(r, c int) (string, color.RGBA) {
			status := "Verfügbar"
			if pending[r].Status == "downloaded" {
				status = "Heruntergeladen"
			}
			return []string{strings.ReplaceAll(pending[r].Title, "→", p.t("auf")), lists.Source, p.t(status)}[c], []color.RGBA{p.look.ink, p.look.muted, p.look.muted}[c]
		}, x, y, w) + 10
	}
	return p.historyBody(lists, x, y, w)
}

// macUpdatesBody: Updates von macOS braucht der angemeldete Benutzer selbst zu bestätigen, das geht nur in den Systemeinstellungen.
// ours wählt den Text für Linux, sonst den für Windows.
func (p *Panel) ours(windows, linux string) string {
	if p.linux {
		return linux
	}
	return windows
}

func (p *Panel) macUpdatesBody(x, y, w float64) float64 {
	p.searchBox("Updates suchen", x, y, min(280, w*.4))
	label := p.t("Softwareupdate öffnen")
	p.button("mac-updates", label, x+w-p.c.width(label, true, 13)-32, y, true, true, func() { p.openTool("Softwareupdate") })
	y += 50
	for _, l := range p.c.wrap(p.t("Neue Versionen von macOS zeigt und installiert der Mac in den Systemeinstellungen."), false, 12.5, w) {
		p.c.text(x, y+10, l, false, 12.5, p.look.muted)
		y += 18
	}
	lists := p.updates
	if lists == nil {
		lists = &UpdateLists{}
	}
	return p.historyBody(&UpdateLists{Source: "macOS", History: lists.History}, x, y+14, w)
}

func (p *Panel) filterUpdates(all []Update, keep func(Update) bool) (out []Update) {
	for _, x := range all {
		if keep(x) && matches(p.search["updates"], x.Title, x.Kb, x.Category) {
			out = append(out, x)
		}
	}
	return out
}

func (p *Panel) historyBody(lists *UpdateLists, x, y, w float64) float64 {
	y = p.group("Verlauf", x, y, w)
	tx := x
	for _, f := range [][2]string{{"", "Alle"}, {"ok", "Erfolgreich"}, {"failed", "Fehlgeschlagen"}} {
		label := p.t(f[1])
		tw := p.c.width(label, true, 12) + 24
		hover := p.click("history-"+f[1], tx, y, tw, 28, func() { p.history = f[0] })
		col := p.look.muted
		if p.history == f[0] {
			p.c.box(mix(p.look.app, p.look.brand, .18), tx, y, tw, 28, 8)
			col = p.look.brandText
		} else if hover {
			p.c.box(p.look.hover, tx, y, tw, 28, 8)
		}
		p.c.text(tx+12, y+18.4, label, true, 12, col)
		tx += tw + 6
	}
	history := p.filterUpdates(lists.History, func(x Update) bool {
		return p.history == "" || (p.history == "ok") == (x.Status == "installed") && (p.history != "failed" || x.Status == "failed")
	})
	return p.table([]string{"Name", "Datum", "Quelle", "Ergebnis"}, []float64{.5, .16, .16, .18}, len(history), func(r, c int) (string, color.RGBA) {
		h := history[r]
		result, col := "Wartet auf Neustart", p.look.warn
		if h.Status == "installed" {
			result, col = "Erfolgreich", p.look.ok
		} else if h.Status == "failed" {
			result, col = "Fehlgeschlagen", p.look.bad
		}
		return []string{h.Title, p.time(h.Date), lists.Source, p.t(result)}[c], []color.RGBA{p.look.ink, p.look.muted, p.look.muted, col}[c]
	}, x, y+36, w)
}

// empty ist ein Bereich, in dem es gerade nichts gibt.
func (p *Panel) empty(icon, title, text string, x, y, w float64) float64 {
	y += 50
	p.c.box(p.look.hover, x+w/2-32, y, 64, 64, 32)
	p.c.glyph(icon, x+w/2-15, y+17, 30, p.look.muted)
	title = p.t(title)
	p.c.text(x+(w-p.c.width(title, true, 15))/2, y+94, title, true, 15, p.look.ink)
	for i, l := range p.c.wrap(p.t(text), false, 13, min(w, 460)) {
		p.c.text(x+(w-p.c.width(l, false, 13))/2, y+118+20*float64(i), l, false, 13, p.look.muted)
	}
	return y + 160
}

func (p *Panel) remoteBody(x, y, w float64) float64 {
	if len(p.state.Remote) == 0 {
		return p.empty("remote", "Niemand sieht gerade Ihren Bildschirm.", "Verbindet sich jemand per Fernwartung, steht es hier und lässt sich beenden.", x, y, w)
	}
	for _, r := range p.state.Remote {
		p.c.framed(p.look.card, p.look.line, x, y, w, 68, 10, 1)
		p.c.box(p.look.ok, x+18, y+22, 9, 9, 4.5)
		label := p.t("Beenden")
		bw := p.c.width(label, true, 13) + 32
		p.c.text(x+38, y+31, p.c.cut(r.User+" "+p.t("sieht Ihren Bildschirm"), true, 14, w-bw-70), true, 14, p.look.ink)
		p.c.text(x+38, y+50, p.t("seit")+" "+r.Since.Local().Format("15:04"), false, 12.5, p.look.muted)
		p.button("end-"+r.ID, label, x+w-bw-16, y+17, false, p.alive, func() { p.ask("endremote", r.ID, "Die Fernwartung wurde beendet.") })
		y += 78
	}
	return y
}

func (p *Panel) vpnBody(x, y, w float64) float64 {
	if len(p.vpns) == 0 {
		return p.empty("vpn", "Gerade ist kein VPN offen.", "In Bastion öffnet es sich am Gerät über das Menü „VPN“.", x, y, w)
	}
	for _, s := range p.vpns {
		var routes []string
		if s.Mode == "network" {
			for _, r := range s.Routes {
				if r.Local == r.Remote {
					routes = append(routes, r.Remote)
				} else {
					routes = append(routes, r.Remote+" "+p.t("hier als")+" "+r.Local)
				}
			}
		}
		lines := []string{}
		if len(routes) > 0 {
			lines = p.c.wrap(p.t("Netzwerk")+": "+strings.Join(routes, ", "), false, 12.5, w-200)
		}
		height := 80 + 18*float64(len(lines))
		p.c.framed(p.look.card, p.look.line, x, y, w, height, 10, 1)
		p.c.box(p.look.brand, x+18, y+18, 9, 9, 4.5)
		label := p.t("Trennen")
		bw := p.c.width(label, true, 13) + 32
		p.c.text(x+38, y+27, p.c.cut(s.Device, true, 14, w-bw-70), true, 14, p.look.ink)
		p.c.text(x+38, y+45, p.t(s.label())+", "+p.t("seit")+" "+s.Since.Local().Format("15:04"), false, 12.5, p.look.muted)
		if s.Address != "" {
			aw := p.c.width(s.Address, true, 13)
			if p.click("ip-"+strconv.Itoa(s.Slot), x+32, y+50, aw+12, 21, func() {
				if p.host.copyText(s.Address) {
					p.say(p.t("Kopiert"))
				}
			}) {
				p.c.box(p.look.hover, x+32, y+50, aw+12, 21, 6)
			}
			p.c.text(x+38, y+65, s.Address, true, 13, p.look.brandText)
		}
		for i, l := range lines {
			p.c.text(x+38, y+84+18*float64(i), l, false, 12.5, p.look.muted)
		}
		p.button("stop-"+strconv.Itoa(s.Slot), label, x+w-bw-16, y+18, false, true, func() { p.watch.stop(s.Slot) })
		y += height + 10
	}
	if len(p.vpns) > 1 {
		p.button("stop-all", p.t("Alle trennen"), x, y+4, false, true, func() {
			for _, s := range p.vpns {
				p.watch.stop(s.Slot)
			}
		})
		y += 44
	}
	return y
}
