package main

import (
	"encoding/json"
	"errors"
	"image/color"
	"strconv"
	"strings"
	"time"
	"unicode"
)

// Knöpfe aus Workflows (ab 1.22.0): Was die IT freigegeben hat, startet der Benutzer hier selbst, zum Beispiel „Drucker reparieren“. Welche es gibt
// und ob die Antworten passen, entscheidet der Server.

type UserQuestion struct {
	Key      string   `json:"key"`
	Label    string   `json:"label"`
	Type     string   `json:"type"` // text, number, choice, switch oder date
	Choices  []string `json:"choices"`
	Usual    string   `json:"usual"`
	Required bool     `json:"required"`
}

type UserAction struct {
	ID        string         `json:"id"`
	Label     string         `json:"label"`
	Hint      string         `json:"hint"`
	State     string         `json:"state"` // ready, running, approval, done, failed oder pause
	At        *time.Time     `json:"at"`
	Questions []UserQuestion `json:"questions"`
}

type actionPane struct {
	list    []UserAction
	loaded  bool
	problem string
	open    string            // Knopf, dessen Fragen offen sind
	answers map[string]string // Auswahl und Schalter, Texte stehen in p.search
	field   string            // Feld, in dem geschrieben wird
	wrong   string            // warum es noch nicht losgeht
}

const actionPrefix = "actions:"

var actionEnglish = map[string]string{
	"Aktionen": "Actions", "Starten": "Start", "Wird gestartet …": "Starting …", "Wird ausgeführt …": "Running …", "Wartet auf die Zustimmung Ihrer IT": "Waiting for approval by your IT",
	"Zuletzt erledigt": "Last completed", "Zuletzt erledigt, wieder möglich ab": "Last completed, available again from", "Ja": "Yes", "Nein": "No", "Datum, zum Beispiel 31.12.2026": "Date, for example 31.12.2026",
	"Diese Aktionen hat Ihre IT freigegeben. Administrator-Rechte brauchen Sie dafür nicht.": "Your IT has approved these actions. You do not need administrator rights for them.",
	"Gerade gibt es hier nichts zu starten.":                                                 "There is nothing to start here right now.",
	"Das hat nicht geklappt. Versuchen Sie es noch einmal oder wenden Sie sich an Ihre IT.":  "That did not work. Try again or contact your IT.",
	"Bitte prüfen Sie Ihre Angaben.":                                                         "Please check what you entered.",
	"Das wurde gerade erst ausgeführt. Bitte warten Sie etwas.":                              "This has just been run. Please wait a little.",
	"Bitte füllen Sie alle Felder mit * aus.":                                                "Please fill in all fields marked with *.",
	"In Textfeldern gehen nur Buchstaben, Ziffern, Leerzeichen, Punkt, Komma, _ und -.":      "Text fields only allow letters, digits, spaces, full stops, commas, _ and -.",
	"Bitte geben Sie eine Zahl ein.":                                                         "Please enter a number.",
	"Bitte geben Sie das Datum so ein: 31.12.2026":                                           "Please enter the date like this: 31.12.2026",
}

// field ist der Schlüssel des Eingabefelds: Die meisten Bereiche haben eins, die Fragen zu einem Knopf mehrere.
func (p *Panel) field() string {
	if p.section == "actions" && p.actions.field != "" {
		return actionPrefix + p.actions.field
	}
	if p.section == "home" {
		return homeField
	}
	return p.section
}

func (p *Panel) loadActions() {
	var answer struct {
		OK      bool         `json:"ok"`
		Actions []UserAction `json:"actions"`
		Error   string       `json:"error"`
	}
	err := p.client.call("actions", "", &answer)
	p.host.post(func() {
		a := &p.actions
		if a.problem = ""; err != nil || !answer.OK {
			if a.problem = answer.Error; a.problem == "" {
				a.problem = "offline"
			}
		} else {
			a.list, a.loaded = answer.Actions, true
		}
		p.host.invalidate()
	})
}

func (p *Panel) openAction(x UserAction) {
	a := &p.actions
	a.open, a.field, a.wrong, a.answers = x.ID, "", "", map[string]string{}
	for _, q := range x.Questions {
		usual := q.Usual
		switch q.Type {
		case "choice":
			if usual == "" && q.Required && len(q.Choices) > 0 {
				usual = q.Choices[0]
			}
		case "date":
			if d, err := time.Parse("2006-01-02", usual); err == nil {
				usual = d.Format("02.01.2006")
			}
		}
		a.answers[q.Key], p.search[actionPrefix+q.Key] = usual, usual
	}
}

func (p *Panel) closeAction() {
	a := &p.actions
	for k := range a.answers {
		delete(p.search, actionPrefix+k)
		delete(p.inputs, actionPrefix+k)
	}
	a.open, a.field, a.wrong, a.answers, p.typing = "", "", "", nil, false
}

// actionAnswers sammelt die Antworten ein. Geprüft wird hier nur, damit der Benutzer gleich sieht, was fehlt, der Server prüft selbst.
func (p *Panel) actionAnswers(x UserAction) (map[string]string, string) {
	out := map[string]string{}
	for _, q := range x.Questions {
		value := p.actions.answers[q.Key]
		if q.Type != "choice" && q.Type != "switch" {
			value = strings.TrimSpace(p.search[actionPrefix+q.Key])
		}
		if value == "" && q.Type != "switch" {
			if q.Required {
				return nil, "Bitte füllen Sie alle Felder mit * aus."
			}
			continue
		}
		switch q.Type {
		case "text":
			for _, r := range value {
				if !unicode.IsLetter(r) && !unicode.IsDigit(r) && !strings.ContainsRune(" .,_-", r) {
					return nil, "In Textfeldern gehen nur Buchstaben, Ziffern, Leerzeichen, Punkt, Komma, _ und -."
				}
			}
		case "number":
			if _, err := strconv.ParseFloat(strings.Replace(value, ",", ".", 1), 64); err != nil {
				return nil, "Bitte geben Sie eine Zahl ein."
			}
		case "date":
			d, err := time.Parse("2.1.2006", value)
			if err != nil {
				return nil, "Bitte geben Sie das Datum so ein: 31.12.2026"
			}
			value = d.Format("2006-01-02")
		}
		out[q.Key] = value
	}
	return out, ""
}

func (p *Panel) startAction(x UserAction) {
	answers, wrong := p.actionAnswers(x)
	if wrong != "" {
		p.actions.wrong = wrong
		return
	}
	p.closeAction()
	for i := range p.actions.list {
		if p.actions.list[i].ID == x.ID {
			p.actions.list[i].State = "starting"
		}
	}
	text, _ := json.Marshal(answers)
	go func() {
		var r actionResult
		err := p.client.send("actionstart", x.ID, string(text), &r)
		if err != nil {
			err = errors.New("offline")
		} else if !r.OK {
			err = errors.New(r.Error)
		}
		if err != nil {
			p.host.post(func() { p.say(p.actionError(err)) })
		}
		p.loadActions()
	}()
}

func (p *Panel) actionsBody(x, y, w float64) float64 {
	a := &p.actions
	if !a.loaded {
		text, col := p.t("Daten werden geladen …"), p.look.muted
		if a.problem != "" {
			text, col = p.actionError(errors.New(a.problem)), p.look.warn
		}
		p.c.text(x, y+14, text, false, 13, col)
		return y + 20
	}
	for _, i := range a.list {
		y = p.actionCard(i, x, y, w) + 12
	}
	note := "Diese Aktionen hat Ihre IT freigegeben. Administrator-Rechte brauchen Sie dafür nicht."
	if len(a.list) == 0 {
		note = "Gerade gibt es hier nichts zu starten."
	}
	for _, l := range p.c.wrap(p.t(note), false, 12.5, w) {
		p.c.text(x, y+12, l, false, 12.5, p.look.muted)
		y += 18
	}
	return y + 6
}

// actionStatus: was unter dem Knopf steht und ob er sich drücken lässt.
func (p *Panel) actionStatus(i UserAction) (text string, col color.RGBA, ready bool) {
	switch i.State {
	case "starting":
		return p.t("Wird gestartet …"), p.look.muted, false
	case "running":
		return p.t("Wird ausgeführt …"), p.look.muted, false
	case "approval":
		return p.t("Wartet auf die Zustimmung Ihrer IT"), p.look.warn, false
	case "pause":
		return p.t("Zuletzt erledigt, wieder möglich ab") + " " + p.time(i.At), p.look.ok, false
	case "done":
		return p.t("Zuletzt erledigt") + ": " + p.time(i.At), p.look.ok, true
	case "failed":
		return p.t("Das hat nicht geklappt. Versuchen Sie es noch einmal oder wenden Sie sich an Ihre IT."), p.look.bad, true
	}
	return "", p.look.muted, true
}

func (p *Panel) actionCard(i UserAction, x, y, w float64) float64 {
	a := &p.actions
	open := a.open == i.ID
	label := p.t("Starten")
	bw := max(110, p.c.width(label, true, 13)+28)
	room := w - 58 - bw - 30
	titles := p.c.wrap(i.Label, true, 14.5, room)
	hints := p.c.wrap(i.Hint, false, 13, room)
	if i.Hint == "" {
		hints = nil
	}
	status, col, ready := p.actionStatus(i)
	var states []string
	if status != "" {
		states = p.c.wrap(status, false, 12.5, room)
	}
	head := max(64, 28+20*float64(len(titles))+18*float64(len(hints))+18*float64(len(states)))
	height := head
	if open {
		height += p.actionForm(i, x+52, y+head, w-52-20, false) + 14
	}
	p.c.framed(p.look.card, p.look.line, x, y, w, height, 10, 1)
	p.c.glyph("actions", x+16, y+20, 22, p.look.brandText)
	at := y + 28
	for _, l := range titles {
		p.c.text(x+52, at, l, true, 14.5, p.look.ink)
		at += 20
	}
	for _, l := range hints {
		p.c.text(x+52, at, l, false, 13, p.look.muted)
		at += 18
	}
	for _, l := range states {
		p.c.text(x+52, at, l, false, 12.5, col)
		at += 18
	}
	if !open {
		p.kioskButton("action-"+i.ID, label, x+w-bw-16, y+16, bw, kioskPrimary, ready && p.state.Online && p.alive, func() {
			if p.closeAction(); len(i.Questions) == 0 {
				p.startAction(i)
			} else {
				p.openAction(i)
			}
		})
	} else {
		p.actionForm(i, x+52, y+head, w-52-20, true)
	}
	return y + height
}

// actionForm zeichnet die Fragen oder misst nur, wie hoch sie sind.
func (p *Panel) actionForm(i UserAction, x, y, w float64, draw bool) float64 {
	a := &p.actions
	from := y
	w = min(w, 460)
	for _, q := range i.Questions {
		label := q.Label
		if q.Required && q.Type != "switch" {
			label += " *"
		}
		for _, l := range p.c.wrap(label, true, 13, w) {
			if draw {
				p.c.text(x, y+12, l, true, 13, p.look.ink)
			}
			y += 18
		}
		y += 4
		switch q.Type {
		case "choice", "switch":
			y = p.actionChoices(q, x, y, w, draw)
		default:
			if draw {
				p.actionField(q, x, y, w)
			}
			y += 34
		}
		y += 14
	}
	if a.wrong != "" {
		for _, l := range p.c.wrap(p.t(a.wrong), false, 12.5, w) {
			if draw {
				p.c.text(x, y+10, l, false, 12.5, p.look.bad)
			}
			y += 18
		}
		y += 6
	}
	if draw {
		start, cancel := p.t("Starten"), p.t("Abbrechen")
		bw := max(110, p.c.width(start, true, 13)+28)
		p.kioskButton("action-go", start, x, y, bw, kioskPrimary, p.state.Online && p.alive, func() { p.startAction(i) })
		p.kioskButton("action-no", cancel, x+bw+8, y, max(110, p.c.width(cancel, true, 13)+28), kioskPlain, true, p.closeAction)
	}
	return y + 32 - from
}

func (p *Panel) actionField(q UserQuestion, x, y, w float64) {
	a := &p.actions
	hint := ""
	if q.Type == "date" {
		hint = "Datum, zum Beispiel 31.12.2026"
	}
	if a.field == q.Key {
		p.textField(hint, "", x, y, w, 34)
		return
	}
	text, col := p.search[actionPrefix+q.Key], p.look.ink
	if text == "" {
		text, col = p.t(hint), p.look.muted
	}
	p.click("action-field-"+q.Key, x, y, w, 34, func() {
		a.field = q.Key
		p.focusSearch()
	})
	p.c.framed(p.look.card, p.look.line, x, y, w, 34, 8, 1)
	p.c.text(x+14, y+21.7, p.c.cut(text, false, 13, w-28), false, 13, col)
}

func (p *Panel) actionChoices(q UserQuestion, x, y, w float64, draw bool) float64 {
	a := &p.actions
	type choice struct{ value, label string }
	var list []choice
	for _, c := range q.Choices {
		list = append(list, choice{c, c})
	}
	chosen := a.answers[q.Key]
	if q.Type == "switch" {
		list = []choice{{"ja", p.t("Ja")}, {"nein", p.t("Nein")}}
		if chosen == "true" || chosen == "1" {
			chosen = "ja"
		} else if chosen != "ja" {
			chosen = "nein"
		}
	}
	at := x
	for n, c := range list {
		label := p.c.cut(c.label, false, 13, w-28)
		width := p.c.width(label, false, 13) + 28
		if at > x && at+width > x+w {
			at, y = x, y+38
		}
		if draw {
			fill, border := p.look.app, p.look.line
			if chosen == c.value {
				fill, border = mix(p.look.card, p.look.brand, .18), p.look.brand
			}
			if p.click("action-choice-"+q.Key+"-"+strconv.Itoa(n), at, y, width, 32, func() {
				if a.answers[q.Key] = c.value; !q.Required && q.Type == "choice" && chosen == c.value {
					a.answers[q.Key] = ""
				}
			}) && chosen != c.value {
				fill = p.look.hover
			}
			p.c.framed(fill, border, at, y, width, 32, 8, 1)
			p.c.text(at+14, y+20.7, label, false, 13, p.look.ink)
		}
		at += width + 8
	}
	return y + 32
}
