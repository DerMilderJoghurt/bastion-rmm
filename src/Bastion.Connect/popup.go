package main

import (
	"image"
	"image/draw"
	"math"
	"slices"
	"strings"
	"time"
	"unicode"
	"unicode/utf8"
)

// Das Menü am Symbol, wie das Agent-Fenster gezeichnet (ab 1.16.0). Nur unter Windows: Mac und Linux zeigen Menüs in der Leiste selbst.

const (
	popPad, popHead, popRowH, popRule = 6.0, 54.0, 34.0, 11.0
	popMinW, popMaxW                  = 252.0, 360.0
	popSmallest                       = 25.0 // so flach werden die Zeilen auf kleinen Bildschirmen, danach wird gescrollt
)

type popRow struct {
	item  MenuItem
	y, h  float64
	child bool
}

func (r popRow) usable() bool { return r.item.ID != 0 && !r.item.Disabled }

// popup ist ein offenes Menü. items liefert den jeweils aktuellen Stand, etwa „läuft …“ statt „Jetzt inventarisieren“.
type popup struct {
	panel  *Panel
	items  func() []MenuItem
	look   palette
	light  bool
	border bool // Windows 10 zeichnet selbst keinen Rand

	current int // gewählte Zeile als Nummer des Menüpunkts, 0 = keine
	open    int // aufgeklapptes VPN
	scroll  float64
	keys    bool // zuletzt mit der Tastatur bedient

	rows           []popRow
	height, hidden float64 // ganze Höhe, davon nicht zu sehen
	scale          float64
}

func newPopup(p *Panel, light bool, items func() []MenuItem) *popup {
	return &popup{panel: p, items: items, light: light, look: look(light, p.color())}
}

// lay ordnet die Zeilen an. room ist die Höhe, die der Bildschirm hergibt.
func (m *popup) lay(room float64) {
	m.rows = m.rows[:0]
	add := func(i MenuItem, child bool) { m.rows = append(m.rows, popRow{item: i, child: child}) }
	for _, i := range m.items() {
		if i.ID == menuTitle {
			continue // steht im Kopf
		}
		add(i, false)
		if i.ID != 0 && i.ID == m.open {
			for _, c := range i.Children {
				if c.ID != 0 {
					add(c, true)
				}
			}
		}
	}
	fixed, count := popHead+2*popPad, 0
	for _, r := range m.rows {
		if r.item.ID == 0 {
			fixed += popRule
		} else {
			count++
		}
	}
	h := popRowH
	if count > 0 {
		h = max(popSmallest, min(popRowH, (room-fixed)/float64(count)))
	}
	y := popHead + popPad
	for i := range m.rows {
		r := &m.rows[i]
		r.y, r.h = y, h
		if r.item.ID == 0 {
			r.h = popRule
		}
		y += r.h
	}
	m.height = y + popPad
	m.hidden = max(0, m.height-room)
	m.scroll = max(0, min(m.scroll, m.hidden))
}

func (m *popup) width(c *canvas) float64 {
	w := popMinW
	for _, r := range m.rows {
		row := c.width(r.item.Label, false, 13) + 72
		if r.item.Badge != "" {
			row += c.width(r.item.Badge, true, 10.5) + 24
		}
		w = max(w, row)
	}
	return math.Ceil(min(w, popMaxW))
}

// render zeichnet das Menü in Bildpunkten, höchstens room hoch.
func (m *popup) render(scale, room float64) *image.RGBA {
	m.scale = scale
	m.lay(room)
	l := m.look
	w := m.width(&canvas{scale: scale})
	c := &canvas{image.NewRGBA(image.Rect(0, 0, int(math.Round(w*scale)), int(math.Round((m.height-m.hidden)*scale)))), scale}
	inset := 0
	if m.border {
		inset = max(1, int(scale))
		draw.Draw(c.img, c.img.Bounds(), image.NewUniform(l.line), image.Point{}, draw.Src)
	}
	draw.Draw(c.img, c.img.Bounds().Inset(inset), image.NewUniform(l.card), image.Point{}, draw.Src)

	for _, r := range m.rows {
		y := r.y - m.scroll
		if y+r.h <= popHead || y >= m.height-m.hidden {
			continue
		}
		if r.item.ID == 0 {
			c.box(l.line, 14, y+popRule/2, w-28, 1, 0)
			continue
		}
		ink, icon := l.ink, l.muted
		if r.item.ID == m.current && r.usable() {
			c.box(l.hover, popPad, y+1, w-2*popPad, r.h-2, 7)
			icon = l.brandText
			if m.keys {
				c.framed(l.hover, l.brandText, popPad, y+1, w-2*popPad, r.h-2, 7, 1.5)
			}
		}
		if r.item.Disabled {
			ink = l.muted
		}
		middle := y + r.h/2
		if r.item.Icon != "" {
			c.glyph(r.item.Icon, popPad+11, middle-8.5, 17, icon)
		}
		right := w - popPad - 12
		if n := r.item.Badge; n != "" {
			bw := max(19, c.width(n, true, 10.5)+11)
			right -= bw
			c.box(l.brand, right, middle-9, bw, 18, 9)
			c.text(right+(bw-c.width(n, true, 10.5))/2, middle+3.8, n, true, 10.5, l.onBrand)
			right -= 8
		}
		if len(r.item.Children) > 0 {
			right -= 10
			if r.item.ID == m.open {
				c.stroke(l.muted, 1.5, [2]float64{right, middle - 2}, [2]float64{right + 4.5, middle + 2.5}, [2]float64{right + 9, middle - 2})
			} else {
				c.stroke(l.muted, 1.5, [2]float64{right + 2.5, middle - 4.5}, [2]float64{right + 7, middle}, [2]float64{right + 2.5, middle + 4.5})
			}
			right -= 8
		}
		size := 13.0
		if r.child {
			size = 12.5
		}
		c.text(popPad+40, middle+4.6, c.cut(r.item.Label, false, size, right-popPad-40), false, size, ink)
	}

	// Kopf zuletzt, er bleibt beim Scrollen stehen.
	edge := float64(inset) / scale
	c.box(l.card, edge, edge, w-2*edge, popHead-edge, 0)
	if icon := m.panel.icon(!m.light); icon != nil {
		r := image.Rect(int(16*scale), int(13*scale), int(44*scale), int(41*scale))
		draw.Draw(c.img, r, iconImage(icon, r.Dx()), image.Point{}, draw.Over)
	} else {
		c.logo(16, 13, 28)
	}
	c.text(54, 25.5, c.cut(m.panel.name(), true, 13.5, w-54-16), true, 13.5, l.ink)
	status, dot := m.panel.t("Getrennt"), l.muted
	if s := m.panel.state; s != nil && s.Online && m.panel.alive {
		status, dot = m.panel.t("Verbunden"), l.ok
	}
	c.box(dot, 54, 34.5, 7, 7, 3.5)
	c.text(66, 42, status, false, 11.5, l.muted)
	c.box(l.line, edge, popHead-1, w-2*edge, 1, 0)
	if m.hidden > 0 {
		view := m.height - m.hidden - popHead
		bar := max(20, view*view/(view+m.hidden))
		c.box(l.line, w-5, popHead+(view-bar)*m.scroll/m.hidden, 3, bar, 1.5)
	}
	return c.img
}

// ---- Bedienung ----

func (m *popup) row(id int) int {
	return slices.IndexFunc(m.rows, func(r popRow) bool { return id != 0 && r.item.ID == id })
}

// at ist die Zeile unter einem Bildpunkt.
func (m *popup) at(y int) int {
	at := float64(y) / m.scale
	if at < popHead {
		return -1
	}
	at += m.scroll
	return slices.IndexFunc(m.rows, func(r popRow) bool { return at >= r.y && at < r.y+r.h })
}

// moved meldet, ob neu gezeichnet werden muss.
func (m *popup) moved(y int) bool {
	before, keys := m.current, m.keys
	m.current, m.keys = 0, false
	if i := m.at(y); i >= 0 && m.rows[i].usable() {
		m.current = m.rows[i].item.ID
	}
	return m.current != before || m.keys != keys
}

// step geht zur nächsten Zeile, die sich wählen lässt, und fängt am Ende von vorn an.
func (m *popup) step(by int) {
	i := m.row(m.current)
	if i < 0 && by < 0 {
		i = 0
	}
	for range m.rows {
		i = (i + by + len(m.rows)) % len(m.rows)
		if m.rows[i].usable() {
			m.choose(i)
			return
		}
	}
}

func (m *popup) choose(i int) {
	r := m.rows[i]
	m.current, m.keys = r.item.ID, true
	bottom := m.height - m.hidden
	m.scroll = max(min(m.scroll, r.y-popHead-popPad), r.y+r.h+popPad-bottom)
	m.scroll = max(0, min(m.scroll, m.hidden))
}

func (m *popup) wheel(lines float64) { m.scroll = max(0, min(m.scroll-lines*popRowH/2, m.hidden)) }

// letter springt wie im Menü von Windows zum nächsten Punkt mit diesem Anfangsbuchstaben.
func (m *popup) letter(r rune) {
	start := m.row(m.current)
	for n := range m.rows {
		i := (start + 1 + n) % len(m.rows)
		first, _ := utf8.DecodeRuneInString(m.rows[i].item.Label)
		if m.rows[i].usable() && unicode.ToLower(first) == unicode.ToLower(r) {
			m.choose(i)
			return
		}
	}
}

// expand klappt das gewählte VPN auf oder zu.
func (m *popup) expand(on bool) {
	i := m.row(m.current)
	if i < 0 {
		return
	}
	if m.rows[i].child { // links geht zurück zum VPN
		if !on {
			m.current, m.open = m.open, 0
		}
		return
	}
	if len(m.rows[i].item.Children) > 0 {
		if m.open = 0; on {
			m.open = m.current
		}
	}
}

// pick ist die Wahl der aktuellen Zeile: die Nummer des Menüpunkts und ob das Menü danach zugeht. 0: nur auf- oder zugeklappt.
func (m *popup) pick() (id int, end bool) {
	i := m.row(m.current)
	if i < 0 || !m.rows[i].usable() {
		return 0, false
	}
	if r := m.rows[i].item; len(r.Children) > 0 {
		m.expand(m.open != r.ID)
		return 0, false
	}
	return m.current, m.current != menuInventory // dort ist gleich „läuft …“ zu sehen
}

// popupPlace setzt das Menü an den Zeiger: darüber, solange dort Platz ist, und immer ganz auf den Bildschirm.
func popupPlace(x, y, width, height, left, top, right, bottom int) (int, int) {
	px, py := x, y-height
	if px+width > right {
		px = x - width
	}
	if py < top {
		py = y
	}
	return max(left, min(px, right-width)), max(top, min(py, bottom-height))
}

// ---- Inventar aus dem Menü ----

// takeInventory startet das Inventar vom Menü aus. Das Fenster ist dabei meist zu, deshalb sagt eine Meldung am Symbol, wie es ausging.
func (p *Panel) takeInventory() {
	if p.state == nil || p.state.InventoryRunning {
		return
	}
	before := p.state.Inventory
	p.state.InventoryRunning = true // sofort zu sehen, der Agent bestätigt es gleich
	p.host.invalidate()
	go func() {
		err := p.client.act("inventory", "")
		p.host.post(func() {
			if err != nil {
				p.host.notify(p.name(), strings.TrimSpace(p.actionError(err)))
			} else {
				p.asked = &inventoryAsk{before: before}
			}
		})
		p.refresh()
	}()
}

type inventoryAsk struct {
	before *time.Time
	seen   bool // lief schon
	looks  int
}

// inventoryDone prüft bei jedem neuen Stand, ob das aus dem Menü gestartete Inventar fertig ist.
func (p *Panel) inventoryDone() {
	a := p.asked
	if a == nil {
		return
	}
	a.looks++
	switch changed := differs(a.before, p.state.Inventory); {
	case p.state.InventoryRunning:
		a.seen = true
		return
	case changed:
		p.host.notify(p.name(), p.t("Die Inventarisierung ist fertig."))
	case a.seen:
		p.host.notify(p.name(), p.t("Die Inventarisierung hat nicht geklappt."))
	case a.looks < 10:
		return
	}
	p.asked = nil
}
