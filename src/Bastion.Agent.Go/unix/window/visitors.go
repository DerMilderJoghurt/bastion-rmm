//go:build unix

package window

import (
	"context"
	"fmt"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/desk"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/tools"
)

// Fragt den Benutzer am Gerät, ob er eine Fernwartung erlaubt, und zeigt ihm, wer verbunden ist. Ob gefragt wird, gibt der Server vor.
// Durchgesetzt wird es hier: Vor der Zustimmung läuft keine Übertragung an.

const (
	accepted         = "accepted"
	declined         = "declined"
	timeoutConnected = "timeout.connected"
	timeoutDeclined  = "timeout.declined"
	nobodyConnected  = "nobody.connected"
	nobodyDeclined   = "nobody.declined"
	askFailed        = "failed"
	inputLocked      = "input.locked"
	inputFree        = "input.free"
	recordStarted    = "record.started"
	recordStopped    = "record.stopped"

	// grace: Lädt der Techniker die Seite neu oder öffnet einen weiteren Monitor, wird nicht noch einmal gefragt.
	grace = time.Minute
)

type (
	// VisitRules ist, was der Benutzer von einer Fernwartung mitbekommt (RemoteUserDto).
	VisitRules struct {
		Ask          bool    `json:"ask"`
		Seconds      int     `json:"seconds"`
		ConnectAfter bool    `json:"connectAfter"`
		Nobody       bool    `json:"nobody"`
		Notice       bool    `json:"notice"`
		Company      string  `json:"company"`
		Color        string  `json:"color"`
		Logo         *string `json:"logo"`
		LockAfter    bool    `json:"lockAfter"`
		ShowDuration bool    `json:"showDuration"`
	}
	// Visit ist eine laufende Fernwartung.
	Visit struct {
		Id, User string
		Since    time.Time
		ViewOnly bool
		Rules    *VisitRules
		// End beendet sie auf Wunsch des Benutzers.
		End func()

		// Code ist der Sicherheitscode der Verschlüsselung, leer = unverschlüsselt.
		Code string

		shown, endedByUser bool
		// recording, locked: Der Techniker nimmt auf oder hat Maus und Tastatur gesperrt. Das steht immer in der Meldung, auch wenn sie sonst aus ist.
		recording, locked bool
	}
	pending struct {
		visit  *Visit
		who    desk.User
		until  time.Time
		seen   bool
		answer chan bool
	}
	visitorDesk struct {
		sync.Mutex
		visits  []*Visit
		asking  map[string]*pending
		allowed map[string]time.Time
		windows map[uint32]time.Time
		// wait: So lange darf das eigene Fenster brauchen, bis es sich meldet. Danach fragt das System selbst.
		wait time.Duration
		// change weckt die Frage, sobald das Fenster sie zeigt.
		change pulse
	}
	question struct {
		Id       string `json:"id"`
		User     string `json:"user"`
		ViewOnly bool   `json:"viewOnly"`
		Left     int64  `json:"left"`
		Total    int    `json:"total"`
		Connect  bool   `json:"connect"`
	}
	visitInfo struct {
		Id       string    `json:"id"`
		User     string    `json:"user"`
		Since    time.Time `json:"since"`
		ViewOnly bool      `json:"viewOnly"`
		// Seit Bastion Connect 1.23.0.
		Recording bool   `json:"recording"`
		Locked    bool   `json:"locked"`
		Code      string `json:"code"`
	}
	visitorState struct {
		Ask          *question   `json:"ask"`
		Visits       []visitInfo `json:"visits"`
		Company      string      `json:"company"`
		Color        string      `json:"color"`
		LogoId       string      `json:"logoId"`
		ShowDuration bool        `json:"showDuration"`
	}
)

func (r *VisitRules) time() time.Duration {
	return time.Duration(min(max(r.Seconds, 5), 600)) * time.Second
}

func newVisitors() *visitorDesk {
	return &visitorDesk{asking: map[string]*pending{}, allowed: map[string]time.Time{}, windows: map[uint32]time.Time{}, wait: 8 * time.Second}
}

// Visitors sind alle, die gerade verbunden sind oder es werden wollen.
var Visitors = newVisitors()

// Add meldet eine Fernwartung an. In der Liste steht sie erst, wenn sie erlaubt ist.
func (d *visitorDesk) Add(v *Visit) {
	d.Lock()
	defer d.Unlock()
	d.visits = append(d.visits, v)
}

// Remove meldet sie ab. Beendet sie der Benutzer selbst, gilt seine Zustimmung nicht weiter.
func (d *visitorDesk) Remove(v *Visit) {
	d.Lock()
	defer d.Unlock()
	d.visits = slices.DeleteFunc(d.visits, func(x *Visit) bool { return x == v })
	again := slices.ContainsFunc(d.visits, func(x *Visit) bool { return x.shown && x.User == v.User })
	for k := range d.allowed {
		if !strings.HasSuffix(k, "|"+v.User) {
			continue
		}
		if v.endedByUser {
			delete(d.allowed, k)
		} else if !again {
			d.allowed[k] = clock().Add(grace)
		}
	}
}

// Shown zeigt die Fernwartung ab jetzt in der Liste.
func (d *visitorDesk) Shown(v *Visit) { d.Lock(); v.shown = true; d.Unlock() }

// Any sagt, ob gerade eine Fernwartung läuft oder auf die Erlaubnis wartet.
func (d *visitorDesk) Any() bool {
	d.Lock()
	defer d.Unlock()
	return len(d.visits) > 0
}

// Others sagt, ob außer dieser noch eine Fernwartung läuft, die mehr darf als zusehen.
func (d *visitorDesk) Others(v *Visit) bool {
	d.Lock()
	defer d.Unlock()
	return slices.ContainsFunc(d.visits, func(x *Visit) bool { return x != v && x.shown && !x.ViewOnly })
}

func (v *Visit) noticed() bool {
	return v.shown && (v.recording || v.locked || v.Rules != nil && v.Rules.Notice)
}

// Recording und Locked halten fest, was der Techniker macht: für die Meldung am Gerät und für das Protokoll am Server.
func (d *visitorDesk) Recording(v *Visit, on bool) {
	if d.flag(&v.recording, on) {
		logs.Info("Fernwartung", "%s: Aufnahme %s", v.Id, pick(on, "gestartet", "beendet"))
		report(v.Id, pick(on, recordStarted, recordStopped), "")
	}
}

func (d *visitorDesk) Locked(v *Visit, on bool, reason string) {
	if d.flag(&v.locked, on) {
		logs.Info("Fernwartung", "%s: Eingabe am Gerät %s. %s", v.Id, pick(on, "gesperrt", "wieder frei"), reason)
		report(v.Id, pick(on, inputLocked, inputFree), reason)
	}
}

func (d *visitorDesk) flag(flag *bool, on bool) bool {
	d.Lock()
	defer d.Unlock()
	changed := *flag != on
	*flag = on
	return changed
}

func pick(first bool, a, b string) string {
	if first {
		return a
	}
	return b
}

func allowedKey(user string, who uint32) string {
	return strconv.FormatUint(uint64(who), 10) + "|" + user
}

// Allow kehrt mit einem leeren Text zurück, wenn verbunden werden darf, sonst mit dem Grund für den Techniker. tell zeigt ihm, worauf er wartet.
func (d *visitorDesk) Allow(ctx context.Context, v *Visit, tell func(string)) (string, error) {
	if v.Rules == nil || !v.Rules.Ask {
		return "", nil
	}
	user := who(ctx)
	if user == nil {
		if v.Rules.Nobody {
			report(v.Id, nobodyConnected, "")
			return "", nil
		}
		report(v.Id, nobodyDeclined, "")
		return "Am Gerät ist niemand angemeldet, der die Fernwartung erlauben könnte.", nil
	}
	k, total := allowedKey(v.User, user.Key), v.Rules.time()
	d.Lock()
	if until, ok := d.allowed[k]; ok && clock().Before(until) {
		d.Unlock()
		return "", nil
	}
	p := &pending{visit: v, who: *user, until: clock().Add(total), answer: make(chan bool, 1)}
	d.asking[v.Id] = p
	d.Unlock()
	defer func() { d.Lock(); delete(d.asking, v.Id); d.Unlock() }()
	otherwise := "abgelehnt"
	if v.Rules.ConnectAfter {
		otherwise = "aufgebaut"
	}
	tell(fmt.Sprintf("Warte auf Zustimmung am Gerät. Ohne Antwort wird die Verbindung nach %.0f Sekunden %s.", total.Seconds(), otherwise))
	logs.Info("Fernwartung", "%s: frage %s", v.Id, user.Account)
	said, err := d.ask(ctx, p, total)
	if err != nil {
		return "", err
	}
	outcome := askFailed // Wer nichts gesehen hat, hat auch nicht geschwiegen.
	d.Lock()
	seen := p.seen
	d.Unlock()
	switch {
	case said != nil && *said:
		outcome = accepted
	case said != nil:
		outcome = declined
	case seen && v.Rules.ConnectAfter:
		outcome = timeoutConnected
	case seen:
		outcome = timeoutDeclined
	}
	report(v.Id, outcome, user.Account)
	logs.Info("Fernwartung", "%s: %s", v.Id, outcome)
	switch outcome {
	case accepted, timeoutConnected:
		d.Lock()
		d.allowed[k] = clock().AddDate(100, 0, 0)
		d.Unlock()
		return "", nil
	case declined:
		return "Der Benutzer am Gerät hat die Fernwartung abgelehnt.", nil
	case timeoutDeclined:
		return "Am Gerät hat niemand geantwortet, die Fernwartung wurde abgelehnt.", nil
	}
	return "Die Frage ließ sich am Gerät nicht anzeigen, deshalb wurde die Fernwartung abgelehnt.", nil
}

// ask wartet auf die Antwort, nil = keine.
func (d *visitorDesk) ask(ctx context.Context, p *pending, total time.Duration) (*bool, error) {
	d.Lock()
	change := d.change.next()
	d.Unlock()
	patience := time.NewTimer(d.wait)
	defer patience.Stop()
	for waiting := true; waiting; {
		select {
		case <-ctx.Done():
			return nil, ctx.Err()
		case said := <-p.answer:
			return &said, nil
		case <-patience.C:
			waiting = false
		case <-change:
			d.Lock()
			change, waiting = d.change.next(), !p.seen
			d.Unlock()
		}
	}
	d.Lock()
	seen := p.seen
	if !seen {
		p.until = clock().Add(total)
	}
	d.Unlock()
	if !seen {
		inner, stop := context.WithCancel(ctx)
		defer stop()
		plain := make(chan *bool, 1)
		go func() { plain <- askPlain(inner, p.who, p.visit.User, total) }()
		select {
		case <-ctx.Done():
			return nil, ctx.Err()
		case said := <-p.answer:
			return &said, nil
		case <-time.After(total):
			d.Lock()
			p.seen = true
			d.Unlock()
		case said := <-plain:
			if said != nil {
				return said, nil
			}
			// Das Betriebssystem kann nicht fragen. Vielleicht kommt das Fenster noch.
			select {
			case <-ctx.Done():
				return nil, ctx.Err()
			case said := <-p.answer:
				return &said, nil
			case <-time.After(d.wait):
			}
		}
	}
	for {
		d.Lock()
		left := p.until.Sub(clock())
		if !p.seen {
			left = 0
		}
		d.Unlock()
		if left <= 0 {
			select {
			case said := <-p.answer:
				return &said, nil
			default:
				return nil, nil
			}
		}
		select {
		case <-ctx.Done():
			return nil, ctx.Err()
		case said := <-p.answer:
			return &said, nil
		case <-time.After(left):
		}
	}
}

const macQuestion = "on run argv\nset answer to display alert (item 1 of argv) message (item 2 of argv) buttons {\"Ablehnen\", \"Annehmen\"} default button 1 giving up after ((item 3 of argv) as integer)\nif gave up of answer then return \"\"\nreturn button returned of answer\nend run"

// askPlain ist die Frage mit Bordmitteln des Betriebssystems, solange „Bastion Connect“ auf dem Gerät fehlt. nil = ging nicht.
var askPlain = func(ctx context.Context, u desk.User, user string, limit time.Duration) *bool {
	const title = "Fernwartung erlauben?"
	text := user + " möchte sich mit diesem Computer verbinden. Nach dem Annehmen kann " + user + " Ihren Bildschirm sehen und Maus und Tastatur bedienen."
	seconds := strconv.Itoa(int(limit.Seconds()))
	if sys.Mac {
		_, out := desk.Run(ctx, u, limit+10*time.Second, "/usr/bin/osascript", "-e", macQuestion, title, text, seconds)
		switch strings.TrimSpace(out) {
		case "Annehmen":
			return sys.Ptr(true)
		case "Ablehnen":
			return sys.Ptr(false)
		}
		return nil
	}
	code := -1
	if sys.IsFile("/usr/bin/zenity") {
		code, _ = desk.Run(ctx, u, limit+10*time.Second, "/usr/bin/zenity", "--question", "--title", title, "--text", text, "--no-markup", "--ok-label", "Annehmen", "--cancel-label", "Ablehnen", "--timeout", seconds)
	} else if sys.IsFile("/usr/bin/kdialog") {
		code, _ = desk.Run(ctx, u, limit+10*time.Second, "/usr/bin/kdialog", "--title", title, "--yesno", text, "--yes-label", "Annehmen", "--no-label", "Ablehnen")
	}
	switch code {
	case 0:
		return sys.Ptr(true)
	case 1:
		return sys.Ptr(false)
	}
	return nil
}

// report sagt dem Server, was der Benutzer geantwortet hat. Für Tests austauschbar.
var report = func(id, answer, account string) {
	if server := online(); server.Connected() {
		go func() {
			if err := server.Invoke(nil, "ReportRemoteAnswer", id, answer, account); err != nil {
				logs.Debug("Fernwartung", "Antwort zur Fernwartung nicht gemeldet: %v", err)
			}
		}()
	}
}

// ---- Fenster des Benutzers ----

// noticed sind die Fernwartungen, die der Benutzer am Bildschirm sehen soll.
func (d *visitorDesk) noticed() (list []*Visit) {
	for _, v := range d.visits {
		if v.noticed() {
			list = append(list, v)
		}
	}
	return list
}

// missing sagt, an wessen Bildschirm gerade eine Frage oder eine Meldung stehen soll, aber noch kein Fenster läuft.
func (d *visitorDesk) missing(ctx context.Context) (list []desk.User) {
	d.Lock()
	keys := map[desk.User]bool{}
	for _, p := range d.asking {
		keys[p.who] = true
	}
	any := len(d.noticed()) > 0
	d.Unlock()
	if any {
		if u := who(ctx); u != nil {
			keys[*u] = true
		}
	}
	d.Lock()
	defer d.Unlock()
	for u := range keys {
		if at, ok := d.windows[u.Key]; !ok || clock().Sub(at) > alive {
			list = append(list, u)
		}
	}
	return list
}

func (d *visitorDesk) stateFor(ctx context.Context, c caller) visitorState {
	here := false
	d.Lock()
	any := len(d.noticed()) > 0
	d.Unlock()
	if any {
		u := who(ctx)
		here = u != nil && u.Key == c.key
	}
	d.Lock()
	defer d.Unlock()
	d.windows[c.key] = clock()
	s := visitorState{Visits: []visitInfo{}}
	var rules *VisitRules
	if here {
		for _, v := range d.noticed() {
			s.Visits = append(s.Visits, visitInfo{v.Id, v.User, v.Since, v.ViewOnly, v.recording, v.locked, v.Code})
			s.ShowDuration = s.ShowDuration || v.Rules != nil && v.Rules.ShowDuration
			rules = v.Rules
		}
	}
	if p := d.askingFor(c); p != nil {
		if !p.seen {
			// Die Zeit läuft erst, wenn die Frage zu sehen ist.
			p.until, p.seen = clock().Add(p.visit.Rules.time()), true
			d.change.beat()
		}
		rules = p.visit.Rules
		s.Ask = &question{p.visit.Id, p.visit.User, p.visit.ViewOnly, max(0, p.until.Sub(clock()).Milliseconds()), int(rules.time().Milliseconds()), rules.ConnectAfter}
	}
	if rules != nil {
		s.Company, s.Color, s.LogoId = rules.Company, rules.Color, idOf(rules.Logo)
	}
	return s
}

func (d *visitorDesk) askingFor(c caller) (first *pending) {
	for _, p := range d.asking {
		if p.who.Key == c.key && (first == nil || p.until.Before(first.until)) {
			first = p
		}
	}
	return first
}

// windowClosed: Das Fenster hat sich beendet, die nächste Frage braucht sofort ein neues.
func (d *visitorDesk) windowClosed(who uint32) { d.Lock(); delete(d.windows, who); d.Unlock() }

func (d *visitorDesk) logoFor(ctx context.Context, c caller) *string {
	u := who(ctx)
	d.Lock()
	defer d.Unlock()
	if p := d.askingFor(c); p != nil {
		return p.visit.Rules.Logo
	}
	if list := d.noticed(); len(list) > 0 && u != nil && u.Key == c.key && list[len(list)-1].Rules != nil {
		return list[len(list)-1].Rules.Logo
	}
	return nil
}

// answer ist die Nummer der Frage, dann „:yes“ oder „:no“.
func (d *visitorDesk) answer(text string, c caller) result {
	id, said, _ := strings.Cut(text, ":")
	d.Lock()
	defer d.Unlock()
	p := d.asking[id]
	if p == nil || p.who.Key != c.key || said != "yes" && said != "no" {
		return no("none")
	}
	select {
	case p.answer <- said == "yes":
	default:
	}
	return yes
}

// running sind die laufenden Fernwartungen, die der Benutzer im Agent-Fenster sehen und beenden darf.
func (d *visitorDesk) running(ctx context.Context, c caller) (list []*Visit) {
	if !d.Any() {
		return nil
	}
	u := who(ctx)
	d.Lock()
	defer d.Unlock()
	for _, v := range d.visits {
		if v.shown && u != nil && u.Key == c.key {
			list = append(list, v)
		}
	}
	return list
}

// end beendet eine Fernwartung. Aus der Meldung geht das auch dann, wenn das Agent-Fenster ausgeschaltet ist.
func (d *visitorDesk) end(ctx context.Context, id string, c caller, window bool) result {
	for _, v := range d.running(ctx, c) {
		if v.Id != id {
			continue
		}
		d.Lock()
		noticed := v.noticed()
		d.Unlock()
		if !window && !noticed {
			return no("denied")
		}
		logs.Info("Fernwartung", "%s am Gerät beendet von %s", v.Id, c.account)
		d.Lock()
		v.endedByUser, v.shown = true, false
		d.Unlock()
		v.End()
		tellServer("remote.end", c, "Fernwartung von "+v.User, nil)
		return yes
	}
	return no("none")
}

// visitorLoop hält Frage und Meldung am Bildschirm, solange es sie braucht. Das Fenster beendet sich selbst.
func visitorLoop(ctx context.Context) {
	started := map[uint32]time.Time{}
	for pause(ctx, 500*time.Millisecond) {
		if !Visitors.Any() {
			continue
		}
		for _, u := range Visitors.missing(ctx) {
			tool := tools.ConnectAt(1, 6, 0)
			if tool == "" || clock().Sub(started[u.Key]) < 6*time.Second {
				continue
			}
			started[u.Key] = clock()
			if err := start(u, tool, "remote"); err != nil {
				logs.Info("Fernwartung", "Meldung zur Fernwartung nicht gestartet: %v", err)
			}
		}
	}
}
