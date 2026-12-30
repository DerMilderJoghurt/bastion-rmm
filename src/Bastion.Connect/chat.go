package main

import (
	"crypto/rand"
	"fmt"
	"image"
	"math"
	"os"
	"slices"
	"strings"
	"sync"
	"time"
)

// Chat mit der betreuenden Firma (ab 1.11.0): der Bereich „Chat“ im Agent-Fenster, dasselbe als eigenes Fenster und die Meldung
// neben der Uhr. Die Nachrichten kommen vom Agent und bleiben im Arbeitsspeicher. Wer fragt, sagt ihm das Betriebssystem.

type chatBubble struct {
	ID     int64     `json:"id"`
	Mine   bool      `json:"mine"`
	Auto   bool      `json:"auto"`
	Author string    `json:"author"`
	Text   string    `json:"text"`
	At     time.Time `json:"at"`
	File   *chatFile `json:"file"`
}

type chatView struct {
	Provider string       `json:"provider"`
	CanWrite bool         `json:"canWrite"`
	Online   bool         `json:"online"`
	Loading  bool         `json:"loading"`
	Read     int64        `json:"read"`
	Front    bool         `json:"front"`  // Der Benutzer will antworten, das Fenster soll nach vorn
	Typing   []string     `json:"typing"` // wer auf der anderen Seite gerade schreibt
	FileMB   int          `json:"fileMb"` // größte erlaubte Datei, 0 = keine
	Messages []chatBubble `json:"messages"`
	Start    int64        `json:"start"` // Mit dieser Nachricht beginnt die Unterhaltung, Früheres ist gelöscht (ab 1.22.0). 0 = nicht bekannt.
	Draft    *chatBubble  `json:"draft"` // Darauf will der Benutzer antworten. In der Unterhaltung steht es erst mit seiner Antwort.
}

const (
	chatLimit             = 2000
	chatPartner, chatFoot = 63.0, 112.0 // Kopf mit dem Gegenüber, Hinweis und Eingabe
)

type chatPane struct {
	view    *chatView // nil, solange nichts da ist
	list    []chatBubble
	away    bool // hochgescrollt, Neues schiebt dann nichts weg
	read    int64
	sending bool
	draft   string // Kennung des Textes, der gerade unterwegs ist: Kommt er doppelt an, zählt er einmal
	tried   string
	lines   map[int64][]string
	width   float64
	told    time.Time // zuletzt gemeldet, dass hier jemand schreibt

	attached []*attachment
	pictures map[string]*chatPicture
	clock    int
	loading  map[string]bool   // Dateien, die gerade gespeichert werden
	saved    map[string]string // und wo sie liegen
}

func (p *Panel) chatFoot() float64 {
	if len(p.chat.attached) > 0 && p.chat.view != nil && p.chat.view.CanWrite {
		return chatFoot + attachRow
	}
	return chatFoot
}

// followChat wartet beim Agent auf Neues, damit eine Nachricht sofort dasteht. Dazu gehört auch der Klick auf „Antworten“ in der
// Meldung. Ein älterer Agent kennt die Frage nicht, dann bleibt es beim regelmäßigen Nachsehen.
func (p *Panel) followChat() {
	c, how, stamp := &agentClient{dial: p.client.dial, patience: 45 * time.Second}, "", ""
	if p.mode == "" {
		how = "panel"
	}
	for {
		var w struct {
			Stamp string `json:"stamp"`
			Open  bool   `json:"open"`
		}
		if err := c.send("chatwait", stamp, how, &w); err != nil || w.Stamp == "" {
			time.Sleep(map[bool]time.Duration{true: 3 * time.Second, false: 30 * time.Second}[err != nil])
			continue
		}
		if w.Open {
			p.answerNotice()
		}
		if w.Stamp != stamp {
			stamp = w.Stamp
			p.refresh() // dazu gehören auch der Chat selbst und die Zahl der ungelesenen Nachrichten
		}
	}
}

// answerNotice zeigt das Fenster mit dem Chat. Beim Start weiß es vielleicht noch nicht, dass der Agent es anbietet.
func (p *Panel) answerNotice() {
	p.host.post(func() { p.wish = "chat" })
	p.refresh()
	for range 40 {
		done := make(chan bool, 1)
		p.host.post(func() {
			if p.wish != "" && slices.Contains(p.sections(), p.wish) {
				if shown, _ := p.host.active(); shown && p.section != p.wish {
					p.open(p.wish)
				}
				p.host.raise()
				if shown, _ := p.host.active(); shown {
					p.wish = ""
				}
			}
			done <- p.wish == ""
		})
		select {
		case ok := <-done:
			if ok {
				return
			}
		case <-time.After(5 * time.Second):
		}
		time.Sleep(250 * time.Millisecond)
	}
	p.host.post(func() { p.wish = "" })
}

// firstSection ist der Bereich, mit dem sich das Fenster nach dem Schließen wieder zeigt (ab 1.13.0): immer „Übersicht“ oder „Ihr
// Gerät“, egal, wo der Benutzer zuletzt war. Ist der Bereich ausgeschaltet, der erste vorhandene. Eine Meldung bringt ihren eigenen Bereich mit.
func (p *Panel) firstSection() string {
	if p.wish != "" {
		return p.wish
	}
	if p.mode != "" { // eigenes Fenster nur mit dem Chat
		return p.section
	}
	sections := p.sections()
	if slices.Contains(sections, "home") {
		return "home"
	}
	if len(sections) > 0 && !slices.Contains(sections, "device") {
		return sections[0]
	}
	return "device"
}

// tellTyping meldet dem Gegenüber, dass hier jemand schreibt. Nur das, nie den Text.
func (p *Panel) tellTyping() {
	c := &p.chat
	if c.view == nil || !c.view.CanWrite || strings.TrimSpace(p.search["chat"]) == "" || time.Since(c.told) < 3*time.Second {
		return
	}
	c.told = time.Now()
	go func() { _ = p.client.act("chattyping", "") }()
}

func (p *Panel) loadChat(active bool) {
	p.chatGate.Lock()
	defer p.chatGate.Unlock()
	var last int64
	done := make(chan struct{})
	p.host.post(func() {
		if n := len(p.chat.list); n > 0 {
			last = p.chat.list[n-1].ID
		}
		close(done)
	})
	select {
	case <-done:
	case <-time.After(5 * time.Second):
		return
	}
	var v chatView
	how := ""
	if active {
		how = "active"
	}
	if p.client.send("chat", fmt.Sprint(last), how, &v) != nil {
		return
	}
	p.host.post(func() { p.showChat(v, active) })
}

func (p *Panel) showChat(v chatView, active bool) {
	c := &p.chat
	if old := len(c.list); old > 0 && c.list[0].ID < v.Start {
		if c.list = slices.DeleteFunc(c.list, func(m chatBubble) bool { return m.ID < v.Start }); len(c.list) == 0 {
			c.away, c.read = false, 0
		}
		clear(c.lines)
	}
	for _, m := range v.Messages {
		if len(c.list) == 0 || m.ID > c.list[len(c.list)-1].ID {
			c.list = append(c.list, m)
		}
	}
	if len(c.list) > 400 {
		c.list = slices.Clone(c.list[len(c.list)-400:])
	}
	first := c.view == nil
	v.Messages = nil
	delete(c.lines, math.MaxInt64) // der Entwurf kann ein anderer sein
	c.view = &v
	if first && v.CanWrite {
		p.typing = p.section == "chat"
	}
	if v.Front {
		p.host.raise()
	}
	// Gelesen ist, was in einem Fenster im Vordergrund unten zu sehen war.
	if n := len(c.list); n > 0 && active && !c.away && p.section == "chat" && c.list[n-1].ID > c.read {
		c.read = c.list[n-1].ID
		id := c.read
		go func() {
			if p.client.act("chatread", fmt.Sprint(id)) != nil {
				p.host.post(func() { p.chat.read = 0 })
			}
		}()
	}
	p.host.invalidate()
}

func newID() string {
	var b [16]byte
	_, _ = rand.Read(b[:])
	b[6], b[8] = b[6]&0x0f|0x40, b[8]&0x3f|0x80
	return fmt.Sprintf("%x-%x-%x-%x-%x", b[:4], b[4:6], b[6:8], b[8:10], b[10:])
}

func (p *Panel) sendChat() {
	c := &p.chat
	text := strings.TrimSpace(p.search["chat"])
	if text == "" && len(c.attached) == 0 || c.sending || c.view == nil || !c.view.CanWrite {
		return
	}
	if text == "" {
		p.sendFiles()
		return
	}
	if c.tried != text {
		c.tried, c.draft = text, newID()
	}
	c.sending = true
	id := c.draft
	p.host.invalidate()
	go func() {
		var r actionResult
		err := p.client.send("chatsend", id, text, &r)
		p.host.post(func() {
			c.sending = false
			switch {
			case err != nil:
				p.say(p.t("Dazu fehlt die Verbindung zum Server."))
			case !r.OK:
				p.say(p.actionError(fmt.Errorf("%s", r.Error)))
			default:
				c.tried, c.away, c.told = "", false, time.Time{}
				if strings.TrimSpace(p.search["chat"]) == text {
					p.search["chat"] = ""
					delete(p.inputs, "chat")
				}
				p.sendFiles()
			}
			p.host.invalidate()
		})
		if err == nil && r.OK {
			p.loadChat(true)
		}
	}()
}

// ---- Zeichnen ----

func (p *Panel) partner() (name, provider string) {
	if p.chat.view == nil {
		return "", ""
	}
	provider = p.chat.view.Provider
	if d := p.chat.view.Draft; d != nil && d.Author != "" {
		return d.Author, provider
	}
	for _, m := range slices.Backward(p.chat.list) {
		if !m.Mine && !m.Auto && m.Author != "" {
			return m.Author, provider
		}
	}
	return provider, ""
}

func initials(name string) string {
	out := ""
	for _, word := range strings.Fields(name) {
		if r := []rune(word); len([]rune(out)) < 2 && wordChar(r[0]) {
			out += strings.ToUpper(string(r[0]))
		}
	}
	return out
}

func (c *canvas) avatar(l palette, name string, x, y, size float64) {
	c.box(mix(l.card, l.brand, .2), x, y, size, size, size/2)
	text := initials(name)
	c.text(x+(size-c.width(text, true, size*.36))/2, y+size*.63, text, true, size*.36, l.brandText)
}

// chatFrame zeichnet, was beim Scrollen stehen bleibt.
func (p *Panel) chatFrame(top float64) {
	c, x, w := &p.chat, panelBar+panelPad, p.width-panelBar-2*panelPad
	if name, provider := p.partner(); name != "" {
		p.c.avatar(p.look, name, x, top+15, 32)
		if name = p.c.cut(name, true, 14, w-60); provider == "" || provider == name {
			p.c.text(x+44, top+36, name, true, 14, p.look.ink)
		} else {
			p.c.text(x+44, top+27, name, true, 14, p.look.ink)
			p.c.text(x+44, top+46, p.c.cut(provider, false, 12, w-60), false, 12, p.look.muted)
		}
	}
	p.c.box(p.look.line, panelBar, top+chatPartner-1, p.width-panelBar, 1, 0)

	y := p.height - p.chatFoot()
	p.c.glyph("shield", x, y+6, 16, p.look.muted)
	p.c.text(x+24, y+18.5, p.c.cut(p.t("Wir fragen hier nie nach Ihrem Kennwort. Schreiben Sie es bitte auch nicht von sich aus."), false, 12, w-24), false, 12, p.look.muted)
	p.c.box(p.look.line, panelBar, y+32, p.width-panelBar, 1, 0)
	y += 46
	if c.view == nil || !c.view.CanWrite {
		if c.view != nil {
			p.c.text(x, y+27, p.t("Diese Unterhaltung ist beendet. Zum Antworten muss Ihnen zuerst jemand schreiben."), false, 13, p.look.muted)
		}
		return
	}
	if len(c.attached) > 0 {
		p.attachments(x, y, w)
		y += attachRow
	}
	label := p.t("Senden")
	button := p.c.width(label, true, 13) + 56
	if c.view.FileMB > 0 {
		if !c.sending && p.click("chat-attach", x, y, 40, 44, func() { p.host.pickFiles(p.attachPaths) }) {
			p.c.box(p.look.hover, x, y, 40, 44, 8)
		}
		p.c.glyph("clip", x+10, y+12, 20, p.look.muted)
		x, w = x+48, w-48
	}
	p.textField("Nachricht schreiben …", "", x, y, w-button-10, 44)
	bx, col, ink := x+w-button, p.look.brand, p.look.onBrand
	if ready := (strings.TrimSpace(p.search["chat"]) != "" || len(c.attached) > 0) && !c.sending; !ready {
		col, ink = mix(p.look.app, p.look.brand, .35), mix(p.look.app, p.look.onBrand, .75)
		if contrast(ink, col) < 3 {
			ink = p.look.muted
		}
	} else if p.click("chat-send", bx, y, button, 44, p.sendChat) {
		col = mix(col, p.look.ink, .15)
	}
	p.c.box(col, bx, y, button, 44, 8)
	p.c.glyph("send", bx+16, y+14, 16, ink)
	p.c.text(bx+40, y+26.7, label, true, 13, ink)
}

func (p *Panel) day(at time.Time) string {
	date := func(t time.Time) string { return t.Local().Format("2006-01-02") }
	switch now := time.Now(); date(at) {
	case date(now):
		return p.t("Heute")
	case date(now.AddDate(0, 0, -1)):
		return p.t("Gestern")
	}
	if p.english {
		return at.Local().Format("2006-01-02")
	}
	return at.Local().Format("02.01.2006")
}

// bubbleLines bricht um und merkt sich das Ergebnis, sonst rechnete jedes Bild alle Nachrichten neu.
func (p *Panel) bubbleLines(m chatBubble, room float64) []string {
	c := &p.chat
	if c.lines == nil || c.width != room*p.scale {
		c.lines, c.width = map[int64][]string{}, room*p.scale
	}
	lines, ok := c.lines[m.ID]
	if !ok {
		lines = p.c.wrap(m.Text, false, 13.5, room)
		c.lines[m.ID] = lines
	}
	return lines
}

func (p *Panel) chatBody(x, y, w float64) float64 {
	c := &p.chat
	center := func(text string) {
		for _, line := range p.c.wrap(text, false, 12, w*.8) {
			p.c.text(x+(w-p.c.width(line, false, 12))/2, y+13, line, false, 12, p.look.muted)
			y += 18
		}
	}
	typing := func() {
		if c.view == nil || len(c.view.Typing) == 0 {
			return
		}
		text := strings.Join(c.view.Typing, ", ") + " " + p.t(map[bool]string{true: "schreibt gerade …", false: "schreiben gerade …"}[len(c.view.Typing) == 1])
		p.c.text(x, y+13, p.c.cut(text, false, 12.5, w), false, 12.5, p.look.brandText)
		y += 34
	}
	list := c.list
	if c.view != nil && c.view.Draft != nil {
		draft := *c.view.Draft
		draft.ID = math.MaxInt64
		list = append(slices.Clip(list), draft)
	}
	if len(list) == 0 {
		switch {
		case c.view == nil || c.view.Loading:
			center(p.t("Daten werden geladen …"))
		case !c.view.Online:
			center(p.t("Gerade besteht keine Verbindung zum Server. Ihre Nachrichten erscheinen, sobald sie wieder da ist."))
		default:
			center(p.t("Hier erreichen Sie Ihre IT-Betreuung. Schreiben Sie einfach, worum es geht."))
		}
		y += 16
		typing()
		return y
	}
	const line, pad = 20.0, 13.0
	clip := p.c.img.Bounds()
	low, high := float64(clip.Min.Y)/p.scale, float64(clip.Max.Y)/p.scale
	day := ""
	for _, m := range list {
		if d := p.day(m.At); d != day {
			day = d
			center(d)
			y += 10
		}
		if m.Auto {
			center(p.t("Automatische Antwort") + ": " + m.Text)
			y += 10
			continue
		}
		var lines []string
		height := 0.0
		if m.File != nil {
			height = p.fileHeight(*m.File)
		} else {
			lines = p.bubbleLines(m, w*.76-2*pad)
			height = line*float64(len(lines)) + 18
		}
		if y+height+24 >= low && y <= high { // nur, was zu sehen ist
			width := 0.0
			for _, l := range lines {
				width = max(width, p.c.width(l, false, 13.5))
			}
			width += 2 * pad
			left, back := x, p.look.card
			if !p.light {
				back = p.look.hover
			}
			note := m.At.Local().Format("15:04")
			if m.Mine {
				left, back = x+w-width, mix(p.look.app, p.look.brand, .3)
				state := "gesendet"
				if m.ID <= c.view.Read {
					state = "gelesen"
				}
				note += " · " + p.t(state)
			} else if m.Author != "" {
				note += " · " + m.Author
			}
			if m.File != nil {
				room := min(w*.76, pictureWidth)
				if left = x; m.Mine {
					left = x + w - room
				}
				p.fileBubble(m, left, y, room, height, back)
			} else {
				if p.click(fmt.Sprintf("chat-%d", m.ID), left, y, width, height, func() { p.copy(m.Text) }) {
					back = mix(back, p.look.ink, .06)
				}
				p.c.box(back, left, y, width, height, 12)
				if m.Mine { // die Ecke zum Schreibenden hin
					p.c.box(back, left+width-12, y+height-12, 12, 12, 3)
				} else {
					p.c.box(back, left, y+height-12, 12, 12, 3)
				}
				for i, l := range lines {
					p.c.text(left+pad, y+23+line*float64(i), l, false, 13.5, p.look.ink)
				}
			}
			if m.Mine {
				left = x + w - p.c.width(note, false, 11)
			}
			p.c.text(left, y+height+15, note, false, 11, p.look.muted)
		}
		y += height + 34
	}
	typing()
	return y - 16
}

// ---- Die Meldung ----

type chatNotice struct {
	Quit     bool   `json:"quit"`
	ID       int64  `json:"id"`
	Author   string `json:"author"`
	Provider string `json:"provider"`
	Text     string `json:"text"`
	Count    int    `json:"count"`
	Company  string `json:"company"`
	Color    string `json:"color"`
}

// noticeWindow ist eine kleine Meldung am Rand des Bildschirms.
type noticeWindow interface {
	draw(p Pointer, scale float64, border bool) Picture
	act(w *Window, button int)
	atEdge() bool
	name() (own, avoid string) // Name des Fensters und der Meldung, der es ausweicht
}

type chatToast struct {
	client         *agentClient
	english, light bool
	lock           bool // auf dem Sperrbildschirm: ohne Text und ohne Knöpfe

	mu    sync.Mutex
	state chatNotice
	done  bool
}

func (n *chatToast) atEdge() bool { return false }

func (n *chatToast) name() (own, avoid string) { return chatNoticeName, remoteNoticeName }

// t richtet sich nach der Nachricht: Text und Knöpfe haben immer dieselbe Sprache.
func (n *chatToast) t(german, english string) string {
	if n.lock && n.english || !n.lock && englishText(n.state.Text, n.english) {
		return english
	}
	return german
}

const toastWidth, toastPad = 372.0, 16.0

func (n *chatToast) draw(p Pointer, scale float64, border bool) Picture {
	n.mu.Lock()
	defer n.mu.Unlock()
	l := look(n.light, n.state.Color)
	measure := &canvas{scale: scale}
	name, text := n.state.Author, n.state.Text
	left := toastPad + 44
	if n.lock {
		name, text, left = n.t("Neue Nachricht", "New message"), n.t("Melden Sie sich an, um sie zu lesen.", "Sign in to read it."), toastPad
	}
	lines := measure.wrap(text, false, 13, toastWidth-left-toastPad)
	if len(lines) > 4 {
		lines = append(lines[:3:3], measure.clip(lines[3]+" …", toastWidth-left-toastPad-14, false, 13))
	}
	height := 78 + 20*float64(len(lines)) + 8
	if !n.lock {
		height += 48
	}
	c := &canvas{image.NewRGBA(image.Rect(0, 0, int(math.Round(toastWidth*scale)), int(math.Round(height*scale)))), scale}
	c.box(l.line, 0, 0, toastWidth, height, 0)
	c.box(l.app, 1, 1, toastWidth-2, height-2, 0)
	area := func(x, y, w, h float64) image.Rectangle {
		return image.Rect(int(x*scale), int(y*scale), int((x+w)*scale), int((y+h)*scale))
	}
	pic := Picture{Image: c.img}
	c.logo(toastPad, 13, 18)
	title := n.state.Provider
	if title == "" {
		title = n.state.Company
	}
	if n.state.Count <= 1 && !n.lock && title == name { // ohne Namen des Technikers stünde die Firma zweimal da
		title = n.t("Neue Nachricht", "New message")
	}
	if n.state.Count > 1 {
		title += " · " + fmt.Sprintf(n.t("%d neue Nachrichten", "%d new messages"), n.state.Count)
	}
	c.text(toastPad+26, 26.5, c.clip(title, toastWidth-toastPad-26-52, false, 12.5), false, 12.5, l.muted)
	if !n.lock {
		const w, h = 30.0, 26.0
		pic.Close = area(toastWidth-w-9, 9, w, h)
		c.cross(l, toastWidth-w-9, 9, w, h, p.Hover == hitClose)
		c.avatar(l, name, toastPad, 46, 32)
	}
	c.text(left, 58, c.clip(name, toastWidth-left-toastPad, true, 14), true, 14, l.ink)
	for i, line := range lines {
		c.text(left, 79+20*float64(i), line, false, 13, l.muted)
	}
	if n.lock {
		return pic
	}
	y, half := height-50, (toastWidth-2*toastPad-8)/2
	for i, label := range []string{n.t("Antworten", "Reply"), n.t("Später", "Later")} {
		x := toastPad + float64(i)*(half+8)
		fill, ink := l.brand, l.onBrand
		if i == 1 {
			fill, ink = l.card, l.ink
		}
		if p.Hover == i {
			fill = mix(fill, l.ink, .12)
		}
		if i == 0 {
			c.box(fill, x, y, half, 34, 9)
		} else {
			c.framed(fill, l.line, x, y, half, 34, 9, 1)
		}
		c.text(x+(half-c.width(label, true, 13.5))/2, y+22, label, true, 13.5, ink)
		pic.Buttons = append(pic.Buttons, area(x, y, half, 34))
	}
	return pic
}

func (n *chatToast) act(w *Window, button int) {
	n.mu.Lock()
	id, over := n.state.ID, n.done
	n.done = true
	n.mu.Unlock()
	if over || n.lock {
		return
	}
	go func() {
		// Der Agent öffnet das Fenster aus dem Tray im Bereich „Chat“. Läuft es gerade nicht, startet es hier und erfährt dann vom
		// Wunsch. Ist es für dieses Gerät ausgeschaltet, gibt es nur den Chat als eigenes Fenster.
		if button == 0 {
			openChat(n.client, "chatopen", "")
		}
		_ = n.client.act("chatlater", fmt.Sprint(id))
		w.surface.wake()
		select {
		case w.clicks <- button:
		default:
		}
	}()
}

// openChat holt das Fenster mit dem Chat nach vorn oder startet es.
func openChat(client *agentClient, op, id string) {
	allowForeground()
	if err := client.act(op, id); err != nil && err.Error() == "panel" {
		_ = startPanel()
	} else if err != nil && err.Error() == "closed" {
		_ = startChatWindow()
	}
}

// runChatNotice zeigt die Meldung, bis der Benutzer sie beantwortet oder es nichts mehr zu melden gibt.
func runChatNotice(lock bool) int {
	l := deviceLook()
	n := &chatToast{client: &agentClient{dial: dialAgent}, english: l.English, light: l.Light, lock: lock}
	op := "chatnotice"
	if lock {
		op = "chatlock"
	}
	for tries := 0; ; tries++ { // der Text kommt erst vom Server
		if n.client.call(op, "", &n.state) != nil || tries > 200 {
			return 1
		}
		if n.state.Quit {
			return 0
		}
		if lock || n.state.ID > 0 {
			break
		}
		time.Sleep(150 * time.Millisecond)
	}
	showNotice(n, func(w *Window) {
		for {
			select {
			case <-w.clicks:
				return
			case <-time.After(time.Second):
			}
			var now chatNotice
			if n.client.call(op, "", &now) != nil || now.Quit {
				return
			}
			n.mu.Lock()
			if lock || now.ID > 0 {
				n.state = now
			}
			n.mu.Unlock()
			w.surface.wake() // auch ohne neuen Text: Die Meldung zur Fernwartung kann gekommen, gegangen oder eingeklappt sein.
		}
	})
	return 0
}

// startChatWindow öffnet den Chat als eigenes Fenster, auch wenn das Agent-Fenster ausgeschaltet ist.
func startChatWindow() error {
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	return startForUser([]string{exe, "chat-window"})
}
