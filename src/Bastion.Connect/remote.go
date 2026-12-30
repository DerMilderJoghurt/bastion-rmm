package main

import (
	"fmt"
	"image"
	"image/color"
	"math"
	"slices"
	"strings"
	"sync"
	"time"
)

// Was der Benutzer am Gerät von einer Fernwartung sieht: die Frage, ob er sie erlaubt, und solange jemand verbunden ist, eine
// Meldung unten rechts. Der Agent startet dieses Programm in der Sitzung des Benutzers und entscheidet, was gilt. Hier wird
// nur angezeigt und geantwortet. Das hängt nicht davon ab, ob das Agent-Fenster eingeschaltet ist.

// remoteState ist die Antwort des Agents auf „remote“.
type remoteState struct {
	Ask     *remoteQuestion `json:"ask"`
	Visits  []remoteVisit   `json:"visits"`
	Company string          `json:"company"`
	Color   string          `json:"color"`
	LogoID  string          `json:"logoId"`
	// ShowDuration: am Ende zeigen, wie lange es gedauert hat.
	ShowDuration bool `json:"showDuration"`
}

type remoteQuestion struct {
	ID       string `json:"id"`
	User     string `json:"user"`
	ViewOnly bool   `json:"viewOnly"`
	Left     int    `json:"left"`  // Millisekunden
	Total    int    `json:"total"` // Millisekunden
	Connect  bool   `json:"connect"`
}

type remoteVisit struct {
	ID       string    `json:"id"`
	User     string    `json:"user"`
	Since    time.Time `json:"since"`
	ViewOnly bool      `json:"viewOnly"`
	// Ab Agent 0.107.0: Der Techniker nimmt auf oder hat Maus und Tastatur gesperrt. Code: Sicherheitscode der Verschlüsselung, sechs Ziffern.
	Recording bool   `json:"recording"`
	Locked    bool   `json:"locked"`
	Code      string `json:"code"`
}

type remoteUser struct {
	client  *agentClient
	english bool
	light   bool
	logoID  string
	logo    image.Image
}

func (u *remoteUser) t(german, english string) string {
	if u.english {
		return english
	}
	return german
}

func (u *remoteUser) look() (state remoteState, err error) {
	if err = u.client.call("remote", "", &state); err != nil {
		return
	}
	if state.LogoID != u.logoID {
		u.logoID, u.logo = state.LogoID, nil
		var answer struct {
			Data string `json:"data"`
		}
		if state.LogoID != "" && u.client.call("remotelogo", "", &answer) == nil {
			u.logo = decodeLogo(answer.Data)
		}
	}
	return
}

func runRemote() int {
	look := deviceLook()
	u := &remoteUser{client: &agentClient{dial: dialAgent}, english: look.English, light: look.Light}
	for {
		state, err := u.look()
		switch {
		case err != nil:
			return 1
		case state.Ask != nil:
			if !u.ask(state) {
				return 1
			}
		case len(state.Visits) > 0:
			if !u.notice(state) {
				return 1
			}
		default:
			return 0
		}
	}
}

// ---- Die Frage ----

func (u *remoteUser) question(state remoteState, left time.Duration) View {
	q := state.Ask
	l := look(u.light, state.Color)
	seconds := max(1, int(math.Ceil(left.Seconds())))
	step := fmt.Sprintf(u.t("Wird in %d Sekunden automatisch abgelehnt", "Will be declined automatically in %d seconds"), seconds)
	if q.Connect {
		step = fmt.Sprintf(u.t("Wird in %d Sekunden automatisch verbunden", "Will connect automatically in %d seconds"), seconds)
	}
	if seconds == 1 {
		step = strings.NewReplacer("Sekunden", "Sekunde", "seconds", "second").Replace(step)
	}
	what := u.t("Nach dem Annehmen kann %s Ihren Bildschirm sehen und Maus und Tastatur bedienen. Sie können die Verbindung jederzeit beenden.",
		"Once you accept, %s can see your screen and use the mouse and keyboard. You can end the connection at any time.")
	if q.ViewOnly {
		what = u.t("Nach dem Annehmen kann %s Ihren Bildschirm sehen, aber nichts bedienen. Sie können die Verbindung jederzeit beenden.",
			"Once you accept, %s can see your screen but not control anything. You can end the connection at any time.")
	}
	return View{Icon: "ask", Heading: u.t("Fernwartung erlauben?", "Allow remote support?"), Title: state.Company, Logo: u.logo, Look: &l, Small: true,
		Text:     fmt.Sprintf(u.t("%s möchte sich mit diesem Computer verbinden.", "%s would like to connect to this computer."), q.User),
		Note:     fmt.Sprintf(what, q.User),
		Progress: min(1, max(0, left.Seconds()*1000/float64(max(1, q.Total)))), Step: step,
		Buttons: []Button{{u.t("Ablehnen", "Decline"), false}, {u.t("Annehmen", "Accept"), true}}}
}

func (u *remoteUser) ask(state remoteState) (ok bool) {
	id := state.Ask.ID
	ok = true
	until := time.Now().Add(time.Duration(state.Ask.Left) * time.Millisecond)
	showQuestion(u.question(state, time.Until(until)), func(w *Window) {
		tick := time.NewTicker(250 * time.Millisecond)
		defer tick.Stop()
		for n := 1; ; n++ {
			select {
			case button := <-w.clicks:
				answer := ":no"
				if button == 1 {
					answer = ":yes"
				}
				ok = u.client.act("answer", id+answer) == nil
				return
			case <-tick.C:
			}
			if n%4 == 0 { // Zieht der Techniker zurück oder ist die Zeit um, sagt es der Agent.
				now, err := u.look()
				if err != nil {
					ok = false
					return
				}
				if now.Ask == nil || now.Ask.ID != id {
					return
				}
			}
			w.Show(u.question(state, time.Until(until)))
		}
	})
	return
}

// ---- Die Meldung ----

type notice struct {
	u *remoteUser

	mu     sync.Mutex
	state  remoteState
	ended  bool
	folded bool
	lasted string // „Die Fernwartung dauerte …“, leer = nicht zeigen
}

const (
	noticeWidth                = 316.0
	noticeRow                  = 40.0
	noticeLine                 = 18.0
	noticeTabWidth, noticeTabH = 30.0, 72.0
)

type visitLine struct {
	text string
	bad  bool
}

// lines ist, was zu einer Verbindung zusätzlich in der Meldung steht.
func (u *remoteUser) lines(v remoteVisit) (lines []visitLine) {
	if v.Recording {
		lines = append(lines, visitLine{u.t("Ihr Bildschirm wird aufgenommen", "Your screen is being recorded"), true})
	}
	if v.Locked {
		lines = append(lines, visitLine{u.t("Maus und Tastatur sind gesperrt", "Mouse and keyboard are locked"), true},
			visitLine{u.t("Strg+Alt+Entf gibt sie wieder frei", "Ctrl+Alt+Del unlocks them"), false})
	}
	if len(v.Code) == 6 {
		lines = append(lines, visitLine{fmt.Sprintf(u.t("Sicherheitscode %s %s", "Security code %s %s"), v.Code[:3], v.Code[3:]), false})
	}
	return
}

func (n *notice) draw(p Pointer, scale float64, border bool) Picture {
	n.mu.Lock()
	defer n.mu.Unlock()
	l := look(n.u.light, n.state.Color)
	width, height := noticeWidth, 0.0
	names := slices.Clone(n.state.Visits)
	switch {
	case n.folded && !n.ended:
		width, height = noticeTabWidth, noticeTabH
	case n.ended:
		height = 96
		if n.lasted != "" {
			height = 112
		}
	default:
		height = 82 + noticeRow*float64(len(names)) + 58
		for _, v := range names {
			height += noticeLine * float64(len(n.u.lines(v)))
		}
	}
	c := &canvas{image.NewRGBA(image.Rect(0, 0, int(math.Round(width*scale)), int(math.Round(height*scale)))), scale}
	c.box(l.line, 0, 0, width, height, 0)
	back := l.app
	if n.folded && !n.ended && p.Hover == 0 {
		back = l.hover
	}
	c.box(back, 1, 1, width-2, height-2, 0)
	area := func(x, y, w, h float64) image.Rectangle {
		return image.Rect(int(x*scale), int(y*scale), int((x+w)*scale), int((y+h)*scale))
	}
	pic := Picture{Image: c.img}
	if n.folded && !n.ended {
		dot := l.ok
		if slices.ContainsFunc(names, func(v remoteVisit) bool { return v.Recording }) {
			dot = l.bad
		}
		c.box(dot, width/2-4, 14, 8, 8, 4)
		if len(names) > 1 {
			t := fmt.Sprint(len(names))
			c.text((width-c.width(t, true, 12))/2, 40, t, true, 12, l.ink)
		}
		c.stroke(l.muted, 1.8, [2]float64{width/2 + 2.5, 49}, [2]float64{width/2 - 2.5, 54}, [2]float64{width/2 + 2.5, 59})
		pic.Buttons = []image.Rectangle{area(0, 0, width, height)}
		return pic
	}
	const pad = 16.0
	title := n.state.Company
	if title == "" {
		title = appName
	}
	c.companyLogo(n.u.logo, pad, 13, 18)
	c.text(pad+26, 26.5, c.clip(title, width-pad-26-52, false, 12.5), false, 12.5, l.muted)
	dot, heading := l.ok, n.u.t("Fernwartung aktiv", "Remote support active")
	if n.ended {
		dot, heading = l.muted, n.u.t("Fernwartung beendet", "Remote support ended")
	}
	c.box(dot, pad, 53, 8, 8, 4)
	c.text(pad+17, 62, heading, true, 15, l.ink)
	if n.ended {
		if n.lasted != "" {
			c.text(pad+17, 85, c.clip(n.lasted, width-2*pad-17, false, 13), false, 13, l.muted)
		}
		return pic
	}
	const w, h = 30.0, 26.0 // minimieren
	pic.Close = area(width-w-9, 9, w, h)
	col := l.muted
	if p.Hover == hitClose {
		c.box(l.hover, width-w-9, 9, w, h, 7)
		col = l.ink
	}
	c.stroke(col, 1.6, [2]float64{width - 9 - w/2 - 5, 25}, [2]float64{width - 9 - w/2 + 5, 25})

	y := 76.0
	for _, v := range names {
		since := fmt.Sprintf(n.u.t("seit %s", "since %s"), v.Since.Local().Format("15:04"))
		if v.ViewOnly {
			since = n.u.t("sieht nur zu, ", "viewing only, ") + since
		}
		lasts := duration(time.Since(v.Since))
		w := c.width(lasts, true, 13.5)
		c.text(pad, y+16, c.clip(v.User, width-2*pad-w-12, true, 13.5), true, 13.5, l.ink)
		c.text(width-pad-w, y+16, lasts, true, 13.5, l.ink)
		c.text(pad, y+32, since, false, 12, l.muted)
		for _, line := range n.u.lines(v) {
			col := l.muted
			if line.bad {
				col = l.bad
			}
			y += noticeLine
			c.text(pad, y+32, c.clip(line.text, width-2*pad, line.bad, 12), line.bad, 12, col)
		}
		y += noticeRow
	}
	label := n.u.t("Beenden", "End")
	y += 12
	fill, text := l.card, l.bad
	if p.Hover == 0 {
		fill, text = l.bad, color.RGBA{0xff, 0xff, 0xff, 0xff}
	}
	c.framed(fill, l.line, pad, y, width-2*pad, 34, 9, 1)
	c.text((width-c.width(label, true, 13.5))/2, y+22, label, true, 13.5, text)
	pic.Buttons = []image.Rectangle{area(pad, y, width-2*pad, 34)}
	return pic
}

// lasted nennt die Dauer in Worten: von der ersten Verbindung, die zu sehen war, bis jetzt.
func (u *remoteUser) lasted(visits []remoteVisit, now time.Time) string {
	if len(visits) == 0 {
		return ""
	}
	since := slices.MinFunc(visits, func(a, b remoteVisit) int { return a.Since.Compare(b.Since) }).Since
	minutes := int(math.Round(max(0, now.Sub(since).Minutes())))
	unit := func(n int, one, many string) string {
		if n == 1 {
			return "1 " + one
		}
		return fmt.Sprintf("%d %s", n, many)
	}
	var span string
	switch hours := minutes / 60; {
	case minutes < 1:
		span = u.t("weniger als eine Minute", "less than a minute")
	case hours == 0:
		span = unit(minutes, u.t("Minute", "minute"), u.t("Minuten", "minutes"))
	case minutes%60 == 0:
		span = unit(hours, u.t("Stunde", "hour"), u.t("Stunden", "hours"))
	default:
		span = fmt.Sprintf(u.t("%d Std. %d Min.", "%d h %d min"), hours, minutes%60)
	}
	return fmt.Sprintf(u.t("Die Fernwartung dauerte %s.", "The remote session lasted %s."), span)
}

// duration zeigt, wie lange es schon dauert: 4:07 min, ab einer Stunde 1:04:07 h.
func duration(d time.Duration) string {
	seconds := max(0, int(d.Seconds())) // Die Uhr am Gerät kann gestellt worden sein.
	if seconds < 3600 {
		return fmt.Sprintf("%d:%02d min", seconds/60, seconds%60)
	}
	return fmt.Sprintf("%d:%02d:%02d h", seconds/3600, seconds/60%60, seconds%60)
}

// clip kürzt mit Auslassungspunkten.
func (c *canvas) clip(text string, width float64, bold bool, size float64) string {
	if c.width(text, bold, size) <= width {
		return text
	}
	r := []rune(text)
	for len(r) > 1 && c.width(string(r)+"…", bold, size) > width {
		r = r[:len(r)-1]
	}
	return strings.TrimSpace(string(r)) + "…"
}

// atEdge: Eingeklappt liegt die Meldung als schmaler Reiter direkt am Bildschirmrand.
func (n *notice) atEdge() bool {
	n.mu.Lock()
	defer n.mu.Unlock()
	return n.folded && !n.ended
}

func (n *notice) name() (own, avoid string) { return remoteNoticeName, "" }

func (n *notice) act(w *Window, button int) {
	n.mu.Lock()
	folded, visits := n.folded, slices.Clone(n.state.Visits)
	if n.ended {
		n.mu.Unlock()
		return
	}
	if button == hitClose {
		n.folded = true
	} else if button == 0 && folded {
		n.folded = false
	}
	n.mu.Unlock()
	if button == 0 && !folded {
		go func() {
			for _, v := range visits {
				_ = n.u.client.act("endremote", v.ID)
			}
		}()
		return
	}
	w.pointer.Hover = hitNone
	w.surface.wake()
}

func (u *remoteUser) notice(state remoteState) (ok bool) {
	n := &notice{u: u, state: state}
	first := slices.Clone(state.Visits) // alle, die während der Meldung verbunden waren
	ok = true
	showNotice(n, func(w *Window) {
		for {
			time.Sleep(time.Second)
			now, err := u.look()
			if err != nil {
				ok = false
				return
			}
			if now.Ask != nil {
				return // Erst die Frage, danach kommt die Meldung wieder.
			}
			n.mu.Lock()
			over := len(now.Visits) == 0
			changed := over || !slices.EqualFunc(now.Visits, n.state.Visits, func(a, b remoteVisit) bool {
				return a.ID == b.ID && a.Recording == b.Recording && a.Locked == b.Locked && a.Code == b.Code
			})
			on := func(v remoteVisit) bool { return v.Recording || v.Locked }
			if len(now.Visits) > len(n.state.Visits) || changed && slices.ContainsFunc(now.Visits, on) {
				n.folded = false // Ein weiterer Techniker, eine Aufnahme oder eine Sperre soll nicht unbemerkt bleiben.
			}
			if over && n.state.ShowDuration {
				n.lasted = u.lasted(first, time.Now())
			}
			first = append(first, now.Visits...)
			first = first[:min(len(first), 32)]
			n.state, n.ended = now, over
			clock := !n.folded // die Dauer läuft mit
			n.mu.Unlock()
			if changed || clock {
				w.surface.wake()
			}
			if over {
				wait := 4 * time.Second
				if n.lasted != "" {
					wait = 10 * time.Second
				}
				time.Sleep(wait)
				return
			}
		}
	})
	return
}
