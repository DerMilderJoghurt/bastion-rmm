package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"image"
	"image/color"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"time"

	xdraw "golang.org/x/image/draw"
)

// Bereich „Übersicht“ (ab 1.24.0): Ampel, Hinweise und Links der IT, Problem melden, Neustart planen, Bitte nicht stören. Was davon
// zu sehen ist, entscheidet die IT. Ein Bildschirmfoto entsteht nur auf Klick, und der Benutzer sieht es, bevor es hinausgeht.

type (
	homeLight struct {
		Key   string     `json:"key"`
		State string     `json:"state"` // ok, warn, bad oder none
		Code  string     `json:"code"`
		Value string     `json:"value"`
		At    *time.Time `json:"at"`
	}
	homeNote struct {
		ID    string     `json:"id"`
		Title string     `json:"title"`
		Text  string     `json:"text"`
		Level string     `json:"level"`
		From  *time.Time `json:"fromUtc"`
	}
	homeLink struct {
		ID    string `json:"id"`
		Label string `json:"label"`
		URL   string `json:"url"`
	}
	homeRestart struct {
		Planned *time.Time `json:"planned"`
		Mine    bool       `json:"mine"`
		Needed  bool       `json:"needed"`
	}
	// homeView: Was fehlt, hat die IT ausgeschaltet.
	homeView struct {
		Lights  []homeLight  `json:"lights"`
		Notes   []homeNote   `json:"notes"`
		Links   []homeLink   `json:"links"`
		Report  bool         `json:"report"`
		Photo   bool         `json:"photo"`
		Restart *homeRestart `json:"restart"`
		Quiet   bool         `json:"quiet"`
	}
	homePane struct {
		view    *homeView
		quiet   *time.Time
		problem string
		asked   time.Time // letzte Frage an den Agent
		known   map[string]bool
		writing bool // „Problem melden“ ist offen
		sending bool
		taking  bool
		photo   []byte
		small   image.Image
	}
)

const (
	homeField = "home:problem"
	homeLimit = 1000
	homeEvery = 5 * time.Minute // so oft fragt das Fenster nach neuen Hinweisen, auch wenn es zu ist
)

var homeEnglish = map[string]string{
	"Alles in Ordnung": "Everything is fine", "Bitte beachten": "Please note", "Hier stimmt etwas nicht": "Something is not right", "Noch nichts bekannt": "Nothing known yet",
	"Datensicherung": "Backup", "Virenschutz": "Antivirus", "Freier Speicher": "Free space", "Letzte Sicherung": "Last backup", "Es gibt noch keine Sicherung.": "There is no backup yet.",
	"Die letzte Sicherung hatte Warnungen.":    "The last backup had warnings.",
	"Die letzte Sicherung ist fehlgeschlagen.": "The last backup failed.", "Die letzte Sicherung ist zu alt.": "The last backup is too old.", "Zuletzt gut": "Last successful",
	"%s ist aktiv.": "%s is active.", "%s ist veraltet.": "%s is out of date.", "Kein Virenschutz ist aktiv.": "No antivirus is active.", "Auf dem neuesten Stand.": "Up to date.",
	"%s Updates stehen aus.": "%s updates are pending.", "Ein Update steht aus.": "One update is pending.", "Ein Neustart schließt die Updates ab.": "A restart will finish the updates.",
	"%s frei.": "%s free.", "Nur noch %s frei.": "Only %s left.", "Ihre IT kümmert sich darum. Fragen? Melden Sie sich.": "Your IT is taking care of it. Questions? Get in touch.",
	"Hinweise Ihrer IT": "Notes from your IT", "Links": "Links", "Problem melden": "Report a problem", "Neuer Hinweis Ihrer IT": "New note from your IT",
	"Ihre IT bekommt Ihre Nachricht im Chat und dazu den Stand dieses Computers: offene Warnungen und die letzten Fehler.": "Your IT gets your message in the chat, together with the state of this computer: open warnings and recent errors.",
	"Was funktioniert nicht?":   "What is not working?",
	"Bildschirmfoto hinzufügen": "Add a screenshot",
	"Foto weglassen":            "Remove screenshot",
	"Dieses Foto geht mit. Sehen Sie nach, ob darauf etwas ist, das niemand sehen soll.": "This screenshot will be sent. Check that it does not show anything private.",
	"Bildschirmfoto":  "Screenshot",
	"Absenden":        "Send",
	"Wird gesendet …": "Sending …",
	"Ihre Meldung ist angekommen. Die Antwort kommt im Chat.":                             "Your report has arrived. The answer will come in the chat.",
	"Ihre Meldung ist angekommen, nur das Foto nicht. Die Antwort kommt im Chat.":         "Your report has arrived, but the screenshot has not. The answer will come in the chat.",
	"Das Bildschirmfoto ging nicht. Machen Sie selbst eines und schicken Sie es im Chat.": "The screenshot did not work. Take one yourself and send it in the chat.",
	"Ich habe ein Problem mit meinem Computer.":                                           "I have a problem with my computer.",
	"Neustart": "Restart", "Der Computer startet neu am": "The computer restarts on", "Neustart absagen": "Cancel restart", "Geplant von Ihrer IT.": "Planned by your IT.",
	"Wann soll der Computer neu starten? Speichern Sie vorher Ihre Arbeit.":               "When should the computer restart? Save your work first.",
	"Updates warten auf einen Neustart. Wann passt es? Speichern Sie vorher Ihre Arbeit.": "Updates are waiting for a restart. When does it suit you? Save your work first.",
	"Heute": "Today", "Morgen": "Tomorrow", "Neustart geplant.": "Restart planned.", "Neustart abgesagt.": "Restart cancelled.",
	"Bitte nicht stören": "Do not disturb", "Eine Stunde": "One hour", "%d Stunden": "%d hours", "Läuft bis": "Active until", "Jetzt beenden": "End now",
	"Solange öffnet sich keine Meldung zum Chat, kein Hinweis und keine Nachricht. Dringendes und Fernwartung sehen Sie trotzdem.": "During this time no chat notice, note or message opens. You will still see urgent messages and remote support.",
	"Der Zeitpunkt muss in der Zukunft liegen.": "The time must be in the future.", "Höchstens 7 Tage im Voraus.": "At most 7 days ahead.", "Ihre IT hat schon einen Neustart geplant.": "Your IT has already planned a restart.",
	"Bitte warten Sie einen Moment.": "Please wait a moment.", "Der Link ließ sich nicht öffnen.": "The link could not be opened.",
}

func init() {
	for k, v := range homeEnglish {
		english[k] = v
	}
}

// ---- Daten ----

// watchHome fragt im Hintergrund nach neuen Hinweisen, bei offenem Bereich öfter. Läuft auf dem Fensterthread.
func (p *Panel) watchHome() {
	if p.mode != "" || !slices.Contains(p.sections(), "home") {
		return
	}
	pause := homeEvery
	if shown, _ := p.host.active(); shown && p.section == "home" {
		pause = 15 * time.Second
	}
	if time.Since(p.home.asked) >= pause {
		p.home.asked = time.Now()
		go p.loadHome()
	}
}

func (p *Panel) loadHome() {
	var answer struct {
		OK    bool       `json:"ok"`
		Home  *homeView  `json:"home"`
		Quiet *time.Time `json:"quiet"`
		Error string     `json:"error"`
	}
	err := p.client.call("home", "", &answer)
	p.host.post(func() {
		h := &p.home
		h.asked = time.Now()
		if h.problem = answer.Error; err != nil {
			h.problem = "offline"
		}
		if err == nil && answer.OK && answer.Home != nil {
			h.view, h.quiet = answer.Home, answer.Quiet
			p.newNotes()
		}
		p.host.invalidate()
	})
}

func notesPath() string {
	if path := lookPath(); path != "" {
		return filepath.Join(filepath.Dir(path), "agent-window-notes.json")
	}
	return ""
}

// newNotes meldet Hinweise, die es noch nicht gab, einmal am Symbol. Gelesen sind sie, sobald der Bereich zu sehen war. Bei „Bitte nicht
// stören“ meldet sich das Fenster danach.
func (p *Panel) newNotes() {
	h := &p.home
	if h.known == nil {
		h.known = map[string]bool{}
		if data, err := os.ReadFile(notesPath()); err == nil {
			_ = json.Unmarshal(data, &h.known)
		}
		if h.known == nil {
			h.known = map[string]bool{}
		}
	}
	shown, _ := p.host.active()
	seen := shown && p.section == "home"
	next, title, changed := map[string]bool{}, "", false
	for _, n := range h.view.Notes {
		read, told := h.known[n.ID]
		if !told && !seen && h.quietNow() {
			continue
		}
		if next[n.ID] = read || seen; !told && !seen && title == "" {
			title = n.Title
		}
		changed = changed || !told || next[n.ID] != read
	}
	if changed = changed || len(next) != len(h.known); changed {
		h.known = next
		saveSetting(notesPath(), next)
	}
	if title != "" {
		p.host.notify(p.t("Neuer Hinweis Ihrer IT"), title)
	}
}

func (h *homePane) quietNow() bool { return h.quiet != nil && h.quiet.After(time.Now()) }

func (h *homePane) unread() (n int) {
	if h.view != nil {
		for _, note := range h.view.Notes {
			if !h.known[note.ID] {
				n++
			}
		}
	}
	return n
}

func (p *Panel) askHome(op, id, done string) {
	go func() {
		err := p.client.act(op, id)
		p.host.post(func() {
			if err != nil {
				p.say(p.actionError(err))
			} else if done != "" {
				p.say(p.t(done))
			}
		})
		p.loadHome()
	}()
}

// openLink öffnet nur, was auch der Server zulässt.
func (p *Panel) openLink(url string) {
	scheme, _, ok := strings.Cut(strings.ToLower(url), ":")
	if !ok || !slices.Contains([]string{"http", "https", "mailto", "tel"}, scheme) || strings.ContainsAny(url, "\x00\r\n\"") || p.web(url) != nil {
		p.say(p.t("Der Link ließ sich nicht öffnen."))
	}
}

// ---- Problem melden ----

func (p *Panel) closeReport() {
	h := &p.home
	h.writing, h.photo, h.small, p.typing = false, nil, nil, false
	delete(p.search, homeField)
	delete(p.inputs, homeField)
}

// takePhoto blendet das Fenster aus, damit nicht nur das Fenster auf dem Foto ist.
func (p *Panel) takePhoto() {
	h := &p.home
	if h.taking {
		return
	}
	h.taking, p.typing = true, false
	at := p.scroll["home"]
	p.host.hide()
	go func() {
		time.Sleep(p.blink)
		data, err := p.shoot()
		var small image.Image
		if err == nil {
			if small = decodePicture(data, 1200, 800); small == nil {
				err = errors.New("picture")
			}
		}
		p.host.post(func() {
			h.taking = false
			p.wish = "home"
			p.host.raise()
			p.wish, p.scroll["home"] = "", at
			if err != nil {
				p.say(p.t("Das Bildschirmfoto ging nicht. Machen Sie selbst eines und schicken Sie es im Chat."))
			} else {
				h.photo, h.small = data, small
			}
			p.host.invalidate()
		})
	}()
}

// sendReport schickt den Text in den Chat, dann das Foto und bittet den Server um den Stand des Geräts.
func (p *Panel) sendReport() {
	h := &p.home
	if h.sending {
		return
	}
	text := strings.TrimSpace(p.search[homeField])
	if text == "" {
		text = p.t("Ich habe ein Problem mit meinem Computer.")
	}
	photo := h.photo
	h.sending, p.typing = true, false
	p.host.invalidate()
	go func() {
		var r actionResult
		err := p.client.send("chatsend", newID(), text, &r)
		if err != nil {
			err = errors.New("offline")
		} else if !r.OK {
			err = errors.New(r.Error)
		}
		done := "Ihre Meldung ist angekommen. Die Antwort kommt im Chat."
		if err == nil {
			if photo != nil && p.client.upload(newID(), p.t("Bildschirmfoto")+".jpg", int64(len(photo)), strings.NewReader(string(photo)), func(int64) {}) != nil {
				done = "Ihre Meldung ist angekommen, nur das Foto nicht. Die Antwort kommt im Chat."
			}
			_ = p.client.act("report", "") // Der Stand ist eine Zugabe, die Meldung selbst ist schon da.
		}
		p.host.post(func() {
			if h.sending = false; err != nil {
				p.say(p.actionError(err))
				return
			}
			p.closeReport()
			p.say(p.t(done))
		})
	}()
}

// ---- Zeichnen ----

func (p *Panel) homeBody(x, y, w float64) float64 {
	h := &p.home
	if h.view == nil {
		text, col := p.t("Daten werden geladen …"), p.look.muted
		if h.problem != "" {
			text, col = p.actionError(errors.New(h.problem)), p.look.warn
		}
		p.c.text(x, y+14, text, false, 13, col)
		return y + 20
	}
	v := h.view
	if v.Lights != nil {
		y = p.lightsCard(v.Lights, x, y, w) + 22
	}
	if len(v.Notes) > 0 {
		y = p.group("Hinweise Ihrer IT", x, y, w)
		for _, n := range v.Notes {
			y = p.noteCard(n, x, y, w) + 10
		}
		y += 12
	}
	if v.Report {
		y = p.group("Problem melden", x, y, w)
		y = p.framedBody(x, y, w, p.reportBody) + 22
	}
	if len(v.Links) > 0 {
		y = p.group("Links", x, y, w)
		y = p.linkRow(v.Links, x, y, w) + 22
	}
	if v.Restart != nil {
		y = p.group("Neustart", x, y, w)
		y = p.framedBody(x, y, w, p.restartBody) + 22
	}
	if v.Quiet {
		y = p.group("Bitte nicht stören", x, y, w)
		y = p.framedBody(x, y, w, p.quietBody) + 22
	}
	return y
}

// framedBody misst den Inhalt zuerst und zeichnet ihn dann in einen Rahmen.
func (p *Panel) framedBody(x, y, w float64, body func(x, y, w float64, draw bool) float64) float64 {
	height := body(x+18, y+16, w-36, false) - y + 16
	p.c.framed(p.look.card, p.look.line, x, y, w, height, 10, 1)
	body(x+18, y+16, w-36, true)
	return y + height
}

func (p *Panel) lines(text string, x, y, w, size float64, col color.RGBA, draw bool) float64 {
	for _, l := range p.c.wrap(text, false, size, w) {
		if draw {
			p.c.text(x, y+size, l, false, size, col)
		}
		y += size + 5.5
	}
	return y
}

func (p *Panel) stateColor(state string) color.RGBA {
	switch state {
	case "ok":
		return p.look.ok
	case "warn":
		return p.look.warn
	case "bad":
		return p.look.bad
	}
	return p.look.muted
}

// lightText ist der Satz zu einer Zeile der Ampel.
func (p *Panel) lightText(l homeLight) (title, text string) {
	switch l.Key {
	case "backup":
		title = p.t("Datensicherung")
		last := ""
		if l.At != nil {
			last = " " + p.t("Zuletzt gut") + ": " + p.time(l.At)
		}
		switch {
		case l.Code == "good" && l.At != nil:
			text = p.t("Letzte Sicherung") + ": " + p.time(l.At)
		case l.Code == "good":
			text = p.t("Alles in Ordnung")
		case l.Code == "failed":
			text = p.t("Die letzte Sicherung ist fehlgeschlagen.") + last
		case l.Code == "partial":
			text = p.t("Die letzte Sicherung hatte Warnungen.") + last
		case l.At == nil:
			text = p.t("Es gibt noch keine Sicherung.")
		default:
			text = p.t("Die letzte Sicherung ist zu alt.") + last
		}
	case "antivirus":
		title = p.t("Virenschutz")
		switch l.Code {
		case "good":
			text = fmt.Sprintf(p.t("%s ist aktiv."), l.Value)
		case "outdated":
			text = fmt.Sprintf(p.t("%s ist veraltet."), l.Value)
		default:
			text = p.t("Kein Virenschutz ist aktiv.")
		}
	case "updates":
		title = p.t("Updates")
		switch {
		case l.Code == "reboot":
			text = p.t("Ein Neustart schließt die Updates ab.")
		case l.Code == "good":
			text = p.t("Auf dem neuesten Stand.")
		case l.Value == "1":
			text = p.t("Ein Update steht aus.")
		default:
			text = fmt.Sprintf(p.t("%s Updates stehen aus."), l.Value)
		}
	case "disk":
		title = p.t("Freier Speicher")
		free, _ := strconv.ParseInt(l.Value, 10, 64)
		if l.Code == "low" {
			text = fmt.Sprintf(p.t("Nur noch %s frei."), p.bytes(free))
		} else {
			text = fmt.Sprintf(p.t("%s frei."), p.bytes(free))
		}
	}
	if l.State == "none" {
		text = p.t("Noch nichts bekannt")
	}
	return title, text
}

func (p *Panel) lightsCard(lights []homeLight, x, y, w float64) float64 {
	worst, head := "none", "Noch nichts bekannt"
	for _, l := range lights {
		switch {
		case l.State == "bad":
			worst, head = "bad", "Hier stimmt etwas nicht"
		case l.State == "warn" && worst != "bad":
			worst, head = "warn", "Bitte beachten"
		case l.State == "ok" && worst == "none":
			worst, head = "ok", "Alles in Ordnung"
		}
	}
	var rows []homeLight
	for _, l := range lights {
		if title, _ := p.lightText(l); title != "" { // eine Zeile, die erst eine neuere Fassung kennt
			rows = append(rows, l)
		}
	}
	const row = 30.0
	height := 74 + row*float64(len(rows))
	if len(rows) > 0 {
		height += 8
	}
	if worst == "bad" {
		height += 26
	}
	p.c.framed(p.look.card, p.look.line, x, y, w, height, 10, 1)
	col := p.stateColor(worst)
	p.c.box(mix(p.look.card, col, .2), x+18, y+17, 40, 40, 20)
	p.c.box(col, x+29, y+28, 18, 18, 9)
	p.c.text(x+74, y+43, p.t(head), true, 17, p.look.ink)
	at := y + 74
	if len(rows) > 0 {
		p.c.box(p.look.line, x+18, at-3, w-36, 1, 0)
	}
	for _, l := range rows {
		title, text := p.lightText(l)
		p.c.box(p.stateColor(l.State), x+33, at+12, 10, 10, 5)
		p.c.text(x+74, at+21.5, title, true, 13, p.look.ink)
		p.c.text(x+220, at+21.5, p.c.cut(text, false, 13, w-240), false, 13, map[bool]color.RGBA{true: p.look.muted, false: p.look.ink}[l.State == "ok" || l.State == "none"])
		at += row
	}
	if worst == "bad" {
		p.c.text(x+74, at+20, p.t("Ihre IT kümmert sich darum. Fragen? Melden Sie sich."), false, 12.5, p.look.muted)
	}
	return y + height
}

func (p *Panel) noteCard(n homeNote, x, y, w float64) float64 {
	col := p.look.brand
	if n.Level == "warn" {
		col = p.look.warn
	}
	titles := p.c.wrap(n.Title, true, 14, w-150)
	var texts []string
	for _, part := range strings.Split(strings.ReplaceAll(n.Text, "\r", ""), "\n") {
		if part = strings.TrimSpace(part); part == "" {
			texts = append(texts, "")
			continue
		}
		texts = append(texts, p.c.wrap(part, false, 13, w-40)...)
	}
	if n.Text == "" {
		texts = nil
	}
	height := 24 + 20*float64(len(titles)) + 18.5*float64(len(texts))
	p.c.framed(p.look.card, p.look.line, x, y, w, height, 10, 1)
	p.c.box(col, x, y+10, 3, height-20, 1.5)
	at := y + 27
	date := p.time(n.From)
	p.c.text(x+w-18-p.c.width(date, false, 11.5), at, date, false, 11.5, p.look.muted)
	for _, l := range titles {
		p.c.text(x+20, at, l, true, 14, p.look.ink)
		at += 20
	}
	for _, l := range texts {
		p.c.text(x+20, at, l, false, 13, p.look.ink)
		at += 18.5
	}
	return y + height
}

func (p *Panel) reportBody(x, y, w float64, draw bool) float64 {
	h := &p.home
	y = p.lines(p.t("Ihre IT bekommt Ihre Nachricht im Chat und dazu den Stand dieses Computers: offene Warnungen und die letzten Fehler."), x, y, w, 13, p.look.muted, draw) + 8
	usable := p.state.Online && p.alive && !h.sending
	if !h.writing {
		if draw {
			label := p.t("Problem melden")
			p.kioskButton("home-report", label, x, y, p.c.width(label, true, 13)+32, kioskPrimary, usable, func() {
				h.writing = true
				p.focusSearch()
			})
		}
		return y + 32
	}
	if draw {
		p.textField("Was funktioniert nicht?", "", x, y, w, 36)
	}
	y += 48
	if h.small != nil {
		b := h.small.Bounds()
		f := min(1, min(w, 420)/float64(b.Dx()), 240/float64(b.Dy()))
		pw, ph := f*float64(b.Dx()), f*float64(b.Dy())
		if draw {
			p.c.framed(p.look.app, p.look.line, x-1, y-1, pw+2, ph+2, 2, 1)
			xdraw.CatmullRom.Scale(p.c.img, p.area(x, y, pw, ph), h.small, b, xdraw.Src, nil)
		}
		y += ph + 10
		y = p.lines(p.t("Dieses Foto geht mit. Sehen Sie nach, ob darauf etwas ist, das niemand sehen soll."), x, y, w, 12.5, p.look.muted, draw) + 6
	}
	if draw {
		label := p.t("Absenden")
		if h.sending {
			label = p.t("Wird gesendet …")
		}
		at := x
		button := func(id, label string, style kioskStyle, act func()) {
			bw := p.c.width(label, true, 13) + 32
			p.kioskButton(id, label, at, y, bw, style, usable, act)
			at += bw + 8
		}
		button("home-send", label, kioskPrimary, p.sendReport)
		if h.view.Photo && h.photo == nil {
			button("home-photo", p.t("Bildschirmfoto hinzufügen"), kioskPlain, p.takePhoto)
		} else if h.photo != nil {
			button("home-photo-off", p.t("Foto weglassen"), kioskPlain, func() { h.photo, h.small = nil, nil })
		}
		button("home-cancel", p.t("Abbrechen"), kioskPlain, p.closeReport)
	}
	return y + 32
}

type homeChoice struct {
	id, label string
	act       func()
}

// choices reiht Knöpfe auf und bricht um, wenn sie nicht passen.
func (p *Panel) choices(list []homeChoice, x, y, w float64, enabled, draw bool) float64 {
	at := x
	for _, c := range list {
		bw := p.c.width(c.label, true, 13) + 32
		if at > x && at+bw > x+w {
			at, y = x, y+40
		}
		if draw {
			p.kioskButton(c.id, c.label, at, y, bw, kioskPlain, enabled, c.act)
		}
		at += bw + 8
	}
	return y + 32
}

func (p *Panel) linkRow(links []homeLink, x, y, w float64) float64 {
	var list []homeChoice
	for _, l := range links {
		list = append(list, homeChoice{"home-link-" + l.ID, p.c.cut(l.Label, true, 13, w-40), func() { p.openLink(l.URL) }})
	}
	return p.choices(list, x, y, w, true, true)
}

// restartTimes: heute Abend und morgen, ohne was gleich wäre.
func restartTimes(now time.Time) (out []time.Time) {
	for _, t := range [][2]int{{0, 12}, {0, 18}, {0, 22}, {1, 7}, {1, 12}, {1, 18}} {
		if at := time.Date(now.Year(), now.Month(), now.Day()+t[0], t[1], 0, 0, 0, now.Location()); at.Sub(now) >= 15*time.Minute && len(out) < 5 {
			out = append(out, at)
		}
	}
	return out
}

func (p *Panel) restartBody(x, y, w float64, draw bool) float64 {
	r := p.home.view.Restart
	online := p.state.Online && p.alive
	if r.Planned != nil {
		text := p.t("Der Computer startet neu am") + " " + p.time(r.Planned) + "."
		if !r.Mine {
			return p.lines(text+" "+p.t("Geplant von Ihrer IT."), x, y, w, 13, p.look.ink, draw)
		}
		y = p.lines(text, x, y, w, 13, p.look.ink, draw) + 8
		return p.choices([]homeChoice{{"home-restart-off", p.t("Neustart absagen"), func() { p.askHome("restartplan", "", "Neustart abgesagt.") }}}, x, y, w, online, draw)
	}
	text, col := "Wann soll der Computer neu starten? Speichern Sie vorher Ihre Arbeit.", p.look.muted
	if r.Needed {
		text, col = "Updates warten auf einen Neustart. Wann passt es? Speichern Sie vorher Ihre Arbeit.", p.look.ink
	}
	y = p.lines(p.t(text), x, y, w, 13, col, draw) + 8
	var list []homeChoice
	now := time.Now()
	for _, at := range restartTimes(now) {
		day := "Heute"
		if at.Day() != now.Day() {
			day = "Morgen"
		}
		list = append(list, homeChoice{"home-restart-" + at.Format("02-15"), p.t(day) + " " + at.Format("15:04"), func() {
			p.askHome("restartplan", at.UTC().Format(time.RFC3339), "Neustart geplant.")
		}})
	}
	return p.choices(list, x, y, w, online, draw)
}

func (p *Panel) quietBody(x, y, w float64, draw bool) float64 {
	h := &p.home
	y = p.lines(p.t("Solange öffnet sich keine Meldung zum Chat, kein Hinweis und keine Nachricht. Dringendes und Fernwartung sehen Sie trotzdem."), x, y, w, 13, p.look.muted, draw) + 8
	if h.quietNow() {
		text := p.t("Läuft bis") + " " + h.quiet.Local().Format("15:04")
		tw := p.c.width(text, true, 14)
		if draw {
			p.c.text(x, y+21, text, true, 14, p.look.brandText)
		}
		return p.choices([]homeChoice{{"home-quiet-off", p.t("Jetzt beenden"), func() { p.askHome("quiet", "0", "") }}}, x+tw+18, y, w, p.alive, draw)
	}
	var list []homeChoice
	for _, hours := range []int{1, 2, 4, 8} {
		label := p.t("Eine Stunde")
		if hours > 1 {
			label = fmt.Sprintf(p.t("%d Stunden"), hours)
		}
		list = append(list, homeChoice{"home-quiet-" + strconv.Itoa(hours), label, func() { p.askHome("quiet", strconv.Itoa(hours*60), "") }})
	}
	return p.choices(list, x, y, w, p.alive, draw)
}
