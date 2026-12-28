package main

import (
	"errors"
	"image/color"
	"strconv"
	"strings"
)

// Der Kiosk (ab 1.19.0): Programme, die die IT freigegeben hat, zum Selbstinstallieren. Was dort steht und was erlaubt ist,
// entscheidet der Server. Administratorrechte braucht der Benutzer nicht, die Arbeit macht der Agent.

type KioskItem struct {
	ID        string `json:"id"`
	Name      string `json:"name"`
	Source    string `json:"source"`
	Installed string `json:"installed"` // leer = nicht installiert
	Version   string `json:"version"`   // die der Kiosk installiert, leer = nicht bekannt
	State     string `json:"state"`     // none, current, update, waiting, running, reboot oder blocked
	Message   string `json:"message"`   // was zuletzt schiefging
}

type KioskGroup struct {
	ID     string      `json:"id"`
	Name   string      `json:"name"`
	Remove bool        `json:"remove"`
	Items  []KioskItem `json:"items"`
}

type kioskPane struct {
	groups  []KioskGroup
	loaded  bool
	problem string          // warum die Liste fehlt
	closed  map[string]bool // zugeklappte Gruppen
	filter  map[string]bool // current, update, none; nichts gewählt = alles
	asked   map[string]string
	confirm string // Rückfrage vor dem Deinstallieren
}

const kioskRow = 72.0

func (p *Panel) loadKiosk() {
	var answer struct {
		OK     bool         `json:"ok"`
		Groups []KioskGroup `json:"groups"`
		Error  string       `json:"error"`
	}
	err := p.client.call("kiosk", "", &answer)
	p.host.post(func() {
		k := &p.kiosk
		if k.problem = ""; err != nil || !answer.OK {
			if k.problem = answer.Error; k.problem == "" {
				k.problem = "offline"
			}
		} else {
			k.groups, k.loaded = answer.Groups, true
		}
		p.host.invalidate()
	})
}

// startKiosk gibt den Wunsch weiter. Bis die nächste Liste kommt, steht das Programm schon als wartend da.
func (p *Panel) startKiosk(g KioskGroup, item KioskItem, action string) {
	k := &p.kiosk
	if k.asked == nil {
		k.asked = map[string]string{}
	}
	k.asked[item.ID], k.confirm = action, ""
	for _, group := range k.groups {
		for i := range group.Items {
			if group.Items[i].ID == item.ID {
				group.Items[i].State, group.Items[i].Message = "waiting", ""
			}
		}
	}
	go func() {
		var r actionResult
		err := p.client.send("kioskstart", g.ID, action+" "+item.ID, &r)
		if err != nil {
			err = errors.New("offline")
		} else if !r.OK {
			err = errors.New(r.Error)
		}
		if err != nil {
			p.host.post(func() { p.say(p.actionError(err)) })
		}
		p.loadKiosk()
	}()
}

// kioskKind ordnet ein Programm einem Filter zu. Was gerade läuft, bleibt in jedem Filter zu sehen.
func kioskKind(i KioskItem) string {
	switch {
	case i.State == "waiting" || i.State == "running":
		return ""
	case i.State == "update":
		return "update"
	case i.Installed != "":
		return "current"
	}
	return "none"
}

var (
	kioskGreen  = color.RGBA{0x22, 0xa3, 0x5a, 0xff}
	kioskOrange = color.RGBA{0xd9, 0x9a, 0x2b, 0xff}
	kioskGray   = color.RGBA{0x8b, 0x97, 0x9c, 0xff}
	white       = color.RGBA{0xff, 0xff, 0xff, 0xff}
)

func (p *Panel) kioskBody(x, y, w float64) float64 {
	k := &p.kiosk
	if !k.loaded {
		text, col := p.t("Daten werden geladen …"), p.look.muted
		if k.problem != "" {
			text, col = p.actionError(errors.New(k.problem)), p.look.warn
		}
		p.c.text(x, y+14, text, false, 13, col)
		return y + 20
	}

	// Filter rechts, das Suchfeld bekommt den Rest.
	right := x + w
	chips := []struct {
		id, label string
		dot       color.RGBA
	}{{"none", "Nicht installiert", kioskGray}, {"update", "Update verfügbar", kioskOrange}, {"current", "Aktuell", kioskGreen}}
	for _, c := range chips {
		label := p.t(c.label)
		width := p.c.width(label, false, 13) + 37
		right -= width
		fill, border := p.look.card, p.look.line
		if k.filter[c.id] {
			fill, border = mix(p.look.card, p.look.brand, .18), p.look.brand
		}
		if p.click("kiosk-filter-"+c.id, right, y+1, width, 32, func() {
			if k.filter == nil {
				k.filter = map[string]bool{}
			}
			k.filter[c.id] = !k.filter[c.id]
			p.scroll["kiosk"] = 0
		}) && !k.filter[c.id] {
			fill = p.look.hover
		}
		p.c.framed(fill, border, right, y+1, width, 32, 8, 1)
		p.c.box(c.dot, right+12, y+13, 8, 8, 4)
		p.c.text(right+26, y+21.7, label, false, 13, p.look.ink)
		right -= 8
	}
	p.searchBox("Programm suchen", x, y, min(320, right-x-8))
	y += 44

	any := k.filter["none"] || k.filter["update"] || k.filter["current"]
	shown := 0
	for _, g := range k.groups {
		var items []KioskItem
		for _, i := range g.Items {
			if kind := kioskKind(i); (!any || kind == "" || k.filter[kind]) && matches(p.search["kiosk"], i.Name, i.ID, i.Source, g.Name) {
				items = append(items, i)
			}
		}
		if len(items) == 0 {
			continue
		}
		shown += len(items)
		y = p.kioskGroup(g, len(items), x, y+8, w)
		if k.closed[g.ID] {
			continue
		}
		for _, i := range items {
			y = p.kioskItem(g, i, x, y, w)
		}
	}
	if shown == 0 {
		p.c.text(x, y+22, p.t("Nichts gefunden."), false, 13, p.look.muted)
		y += 34
	}
	y += 14
	for _, l := range p.c.wrap(p.t("Diese Programme hat Ihre IT freigegeben. Administrator-Rechte brauchen Sie dafür nicht."), false, 12.5, w) {
		p.c.text(x, y+10, l, false, 12.5, p.look.muted)
		y += 18
	}
	return y
}

// kioskGroup ist die Überschrift: der Name der Konfiguration, wie ihn die IT vergeben hat. Ein Klick klappt sie zu.
func (p *Panel) kioskGroup(g KioskGroup, count int, x, y, w float64) float64 {
	k := &p.kiosk
	if p.click("kiosk-group-"+g.ID, x, y, w, 30, func() {
		if k.closed == nil {
			k.closed = map[string]bool{}
		}
		k.closed[g.ID] = !k.closed[g.ID]
	}) {
		p.c.box(p.look.hover, x, y, w, 30, 6)
	}
	arrow := "down"
	if k.closed[g.ID] {
		arrow = "right"
	}
	p.c.glyph(arrow, x+4, y+8, 14, p.look.brandText)
	number := strconv.Itoa(count)
	nw := p.c.width(number, false, 12.5)
	name := p.c.cut(g.Name, true, 14, w-80-nw)
	p.c.text(x+26, y+20, name, true, 14, p.look.brandText)
	from := x + 26 + p.c.width(name, true, 14) + 12
	p.c.box(p.look.line, from, y+15, max(0, x+w-nw-22-from), 1, 0)
	p.c.text(x+w-nw-8, y+19.6, number, false, 12.5, p.look.muted)
	return y + 34
}

func (p *Panel) kioskItem(g KioskGroup, i KioskItem, x, y, w float64) float64 {
	k := &p.kiosk
	asking := k.confirm == g.ID+i.ID
	message, tone := "", p.look.bad
	switch {
	case asking:
		message = p.t("Wirklich deinstallieren? Speichern Sie vorher, was in dem Programm offen ist.")
	case i.State != "waiting" && i.State != "running":
		message = p.t(i.Message)
	}
	var lines []string
	if message != "" {
		if lines = p.c.wrap(message, false, 12.5, w-58); len(lines) > 3 {
			lines = lines[:3]
		}
	}
	height := kioskRow + 17*float64(len(lines))
	clip := p.c.img.Bounds()
	if top, bottom := float64(clip.Min.Y)/p.scale, float64(clip.Max.Y)/p.scale; y+height < top || y > bottom {
		return y + height
	}

	id := g.ID + "-" + i.ID
	busy := i.State == "waiting" || i.State == "running"
	if i.State == "update" {
		p.c.box(kioskOrange, x, y+9, 3, height-18, 1.5)
	} else if i.Installed != "" {
		p.c.box(kioskGreen, x, y+9, 3, height-18, 1.5)
	}
	p.c.glyph("software", x+14, y+24, 24, p.look.brandText)

	// Knöpfe von rechts nach links.
	right := x + w - 4
	place := func(name, label string, style kioskStyle, act func()) {
		label = p.t(label)
		width := max(118, p.c.width(label, true, 13)+28)
		right -= width
		p.kioskButton(name+"-"+id, label, right, y+20, width, style, p.state.Online && p.alive, act)
		right -= 8
	}
	switch {
	case asking:
		place("kiosk-yes", "Deinstallieren", kioskRed, func() { p.startKiosk(g, i, "uninstall") })
		place("kiosk-no", "Abbrechen", kioskPlain, func() { k.confirm = "" })
	case busy:
		right -= 140
		p.kioskBusy(i, right, y+22, 136)
	case i.State == "reboot":
		right = p.kioskNote("Fertig nach einem Neustart", right, y+39)
	case i.State == "blocked":
		right = p.kioskNote("Von Ihrer IT gesperrt", right, y+39)
	case i.State == "none":
		place("kiosk-install", "Installieren", kioskPrimary, func() { p.startKiosk(g, i, "install") })
	default:
		if i.State == "update" {
			place("kiosk-update", "Update", kioskYellow, func() { p.startKiosk(g, i, "upgrade") })
		}
		if g.Remove {
			place("kiosk-remove", "Deinstallieren", kioskDanger, func() { k.confirm = g.ID + i.ID })
		}
	}

	// Name und Kennzeichen, darunter Paket und Version.
	left := x + 52
	badges := []struct {
		text string
		col  color.RGBA
	}{{i.Source, color.RGBA{0x25, 0x63, 0xc9, 0xff}}}
	if i.Installed != "" {
		badges = append(badges, struct {
			text string
			col  color.RGBA
		}{p.t("Installiert"), color.RGBA{0x1c, 0x8a, 0x4b, 0xff}})
	}
	if i.State == "update" {
		badges = append(badges, struct {
			text string
			col  color.RGBA
		}{"Update", color.RGBA{0xa8, 0x6b, 0x0c, 0xff}})
	}
	room := right - left - 12
	for _, b := range badges {
		room -= p.c.width(b.text, true, 11) + 20
	}
	name := p.c.cut(i.Name, true, 14.5, max(60, room))
	p.c.text(left, y+23, name, true, 14.5, p.look.ink)
	at := left + p.c.width(name, true, 14.5) + 9
	for _, b := range badges {
		bw := p.c.width(b.text, true, 11) + 14
		p.c.box(b.col, at, y+10, bw, 18, 5)
		p.c.text(at+7, y+22.8, b.text, true, 11, white)
		at += bw + 6
	}
	_, pack, _ := strings.Cut(i.ID, ":")
	p.c.text(left, y+41.5, p.c.cut(pack, false, 12.5, right-left-12), false, 12.5, p.look.muted)
	p.kioskVersion(i, left, y+59.5)
	for n, l := range lines {
		p.c.text(left, y+77+17*float64(n), l, false, 12.5, tone)
	}
	p.c.box(p.look.line, x, y+height-1, w, 1, 0)
	return y + height
}

// kioskVersion: „Version: 1.2“ oder „Installiert: 1.2 → 1.3“.
func (p *Panel) kioskVersion(i KioskItem, x, y float64) {
	label, value := p.t("Version")+": ", i.Version
	if i.Installed != "" {
		label, value = p.t("Installiert")+": ", i.Installed
	}
	if value == "" {
		value = p.t("neueste")
	}
	p.c.text(x, y, label, false, 12.5, p.look.muted)
	x += p.c.width(label, false, 12.5)
	value = p.c.cut(value, false, 12.5, 150)
	p.c.text(x, y, value, false, 12.5, p.look.ink)
	if i.State != "update" || i.Version == "" {
		return
	}
	x += p.c.width(value, false, 12.5) + 6
	col := kioskOrange
	if p.light {
		col = color.RGBA{0x8f, 0x5a, 0x06, 0xff}
	}
	p.c.glyph("forward", x, y-10.5, 13, col)
	p.c.text(x+18, y, p.c.cut(i.Version, true, 12.5, 150), true, 12.5, col)
}

func (p *Panel) kioskNote(text string, right, y float64) float64 {
	text = p.t(text)
	right -= p.c.width(text, false, 12.5)
	p.c.text(right, y, text, false, 12.5, p.look.muted)
	return right
}

func (p *Panel) kioskBusy(i KioskItem, x, y, w float64) {
	text := "Wartet …"
	if i.State == "running" {
		text = map[string]string{"uninstall": "Wird deinstalliert …", "upgrade": "Wird aktualisiert …", "install": "Wird installiert …"}[p.kiosk.asked[i.ID]]
		if text == "" {
			if text = "Wird installiert …"; i.Installed != "" {
				text = "Wird bearbeitet …"
			}
		}
	}
	p.c.text(x, y+10, p.t(text), false, 12.5, p.look.muted)
	p.c.box(p.look.line, x, y+19, w, 6, 3)
	if i.State == "running" {
		p.c.box(p.look.brand, x, y+19, w*.55, 6, 3)
	}
}

type kioskStyle int

const (
	kioskPrimary kioskStyle = iota
	kioskPlain
	kioskYellow
	kioskDanger // Rahmen und Schrift rot
	kioskRed    // ganz rot, für das zweite Ja
)

func (p *Panel) kioskButton(id, label string, x, y, w float64, style kioskStyle, enabled bool, act func()) {
	fill, border, ink := p.look.card, p.look.line, p.look.ink
	switch style {
	case kioskPrimary:
		fill, border, ink = p.look.brand, p.look.brand, p.look.onBrand
	case kioskYellow:
		fill, border, ink = kioskOrange, kioskOrange, color.RGBA{0x24, 0x17, 0x00, 0xff}
	case kioskDanger:
		fill, border, ink = p.look.app, p.look.bad, p.look.bad
	case kioskRed:
		fill, border, ink = color.RGBA{0xc6, 0x2f, 0x2f, 0xff}, color.RGBA{0xc6, 0x2f, 0x2f, 0xff}, white
	}
	if !enabled {
		fill, border, ink = p.look.app, p.look.line, p.look.muted
	} else if p.click(id, x, y, w, 32, act) {
		fill = mix(fill, p.look.ink, .12)
	}
	p.c.framed(fill, border, x, y, w, 32, 8, 1)
	p.c.text(x+(w-p.c.width(label, true, 13))/2, y+20.7, label, true, 13, ink)
}
