//go:build unix

package window

import (
	"context"
	"errors"
	"os"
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

// Nachrichten an die Benutzer dieses Geräts und was aus ihnen wird. Sie liegen auf der Festplatte, bis jeder Empfänger fertig ist und der Server
// es weiß: So überstehen sie einen Neustart des Agents und eine Unterbrechung.

const (
	waiting   = "waiting"
	shown     = "shown"
	confirmed = "confirmed"
	closed    = "closed"
	missed    = "missed"
	sent      = "sent"

	maxNotices = 50
	// longest: So lange wartet eine Nachricht auf jemanden, der gesperrt hat oder getrennt ist.
	longest = 7 * 24 * time.Hour
	// absent: Beim Wechsel des Benutzers ist kurz niemand angemeldet.
	absent = 30 * time.Second
	// alive: So lange gilt ein Fenster als offen, das sich nicht mehr meldet.
	alive = 4 * time.Second
	// fetching: So lange darf das Programm noch herunterladen, wenn es auf dem Gerät fehlt.
	fetching = 30 * time.Second
)

func rank(state string) int {
	switch state {
	case waiting:
		return 0
	case shown:
		return 1
	case confirmed, closed, missed, sent, "failed":
		return 2
	}
	return -1
}

type (
	notice struct {
		Id       string    `json:"id"`
		Title    string    `json:"title"`
		Text     string    `json:"text"`
		Timeout  int       `json:"timeout"`
		Reply    bool      `json:"reply"`
		Accounts []string  `json:"accounts"`
		Author   string    `json:"author"`
		Company  string    `json:"company"`
		Color    string    `json:"color"`
		Logo     *string   `json:"logo"`
		AtUtc    time.Time `json:"atUtc"`
		// Urgent geht auch bei „Bitte nicht stören“ auf.
		Urgent bool `json:"urgent"`
	}
	noticeState struct {
		Id       string     `json:"id"`
		Account  string     `json:"account"`
		Name     string     `json:"name"`
		State    string     `json:"state"`
		AtUtc    time.Time  `json:"atUtc"`
		ShownUtc *time.Time `json:"shownUtc"`
	}
	receiver struct {
		Account string     `json:"account"`
		Name    string     `json:"name"`
		State   string     `json:"state"`
		At      time.Time  `json:"at"`
		Shown   *time.Time `json:"shown"`
		// Told: Der Server kennt diesen Stand.
		Told bool `json:"told"`

		gone  time.Time
		plain bool
	}
	entry struct {
		Notice notice      `json:"notice"`
		People []*receiver `json:"people"`
	}
	noticeView struct {
		Quit    bool      `json:"quit"`
		Id      string    `json:"id"`
		Title   string    `json:"title"`
		Text    string    `json:"text"`
		Author  string    `json:"author"`
		Reply   bool      `json:"reply"`
		At      time.Time `json:"at"`
		Left    int64     `json:"left"`
		Total   int       `json:"total"`
		Company string    `json:"company"`
		Color   string    `json:"color"`
		LogoId  string    `json:"logoId"`
	}
)

func (r *receiver) open() bool { return rank(r.State) < 2 }

type noticeBoard struct {
	sync.Mutex
	loaded   bool
	entries  []*entry
	windows  map[uint32]time.Time
	news     pulse
	telling  bool
	nextTell time.Time
	starts   map[uint32]*attempt
}

type attempt struct {
	tries int
	last  time.Time
}

var board = &noticeBoard{windows: map[uint32]time.Time{}, starts: map[uint32]*attempt{}}

func (b *noticeBoard) load() {
	if !b.loaded {
		b.loaded = true
		sys.Load(file("notices.json"), &b.entries)
	}
}

func (b *noticeBoard) save() {
	b.entries = slices.DeleteFunc(b.entries, func(e *entry) bool {
		return !slices.ContainsFunc(e.People, func(p *receiver) bool { return p.open() || !p.Told })
	})
	if n := len(b.entries); n > maxNotices {
		b.entries = b.entries[n-maxNotices:]
	}
	if len(b.entries) == 0 {
		_ = os.Remove(file("notices.json"))
		return
	}
	if err := sys.Save(file("notices.json"), b.entries); err != nil {
		logs.Warn(source, "Nachrichten an Benutzer nicht gespeichert: %v", err)
	}
}

// add nimmt eine Nachricht an. Zurück kommen die Empfänger, wie es ihnen ergeht, meldet der Agent danach von selbst.
func (b *noticeBoard) add(ctx context.Context, text string) sys.Result {
	var n notice
	if sys.Unmarshal([]byte(text), &n) != nil || !isId(n.Id) {
		return sys.Fail("Die Nachricht ist leer.")
	}
	if n.Text = sys.UserText(strings.ReplaceAll(n.Text, "\r\n", "\n"), 1000); n.Text == "" {
		return sys.Fail("Die Nachricht ist leer.")
	}
	if n.Title = strings.ReplaceAll(sys.UserText(n.Title, 100), "\n", " "); n.Title == "" {
		n.Title = "Nachricht vom IT-Support"
	}
	n.Timeout = min(max(n.Timeout, 0), 86400)
	now := clock().UTC()
	var people []*receiver
	user := who(ctx)
	if user != nil && (len(n.Accounts) == 0 || slices.ContainsFunc(n.Accounts, func(a string) bool { return same(a, user.Account) })) {
		people = append(people, &receiver{Account: user.Account, Name: name(ctx, user.Account), State: waiting, At: now})
	}
	for _, account := range n.Accounts {
		if user == nil || !same(account, user.Account) {
			people = append(people, &receiver{Account: account, State: missed, At: now})
		}
	}
	if len(people) == 0 {
		if sys.Mac {
			return sys.Fail("Niemand angemeldet, die Nachricht wurde nicht angezeigt.")
		}
		if err := wall(ctx, n); err != nil {
			return sys.Fail("Fehlgeschlagen: " + err.Error())
		}
		people = append(people, &receiver{State: sent, At: now})
	}
	b.Lock()
	defer b.Unlock()
	b.load()
	if slices.ContainsFunc(b.entries, func(e *entry) bool { return e.Notice.Id == n.Id }) {
		return sys.Fail("Diese Nachricht ist schon da.")
	}
	states := []noticeState{}
	for _, p := range people {
		p.Told = true // mit dieser Antwort
		states = append(states, stateOf(n.Id, p))
	}
	b.entries = append(b.entries, &entry{n, people})
	b.save()
	b.news.beat()
	logs.Info(source, "Nachricht an Benutzer: %d Empfänger", len(people))
	return sys.Data("", states)
}

func stateOf(id string, p *receiver) noticeState {
	return noticeState{id, p.Account, p.Name, p.State, p.At, p.Shown}
}

// wall schreibt auf alle Terminals. Für Tests austauschbar.
var wall = func(ctx context.Context, n notice) error {
	if !sys.Which("wall") {
		return errors.New("wall fehlt auf dem Gerät.")
	}
	if code, out := (sys.Command{File: "wall", Stdin: n.Title + "\n\n" + n.Text + "\n", Timeout: 30 * time.Second}).Run(ctx); code != 0 {
		return errors.New(strings.TrimSpace(out))
	}
	return nil
}

func (b *noticeBoard) set(p *receiver, state string) {
	if rank(state) <= rank(p.State) {
		return
	}
	now := clock().UTC()
	p.State, p.At, p.Told, b.nextTell = state, now, false, time.Time{}
	if state == shown {
		p.Shown = &now
	}
	b.save()
	b.news.beat()
}

// ---- Für das Fenster ----

func (b *noticeBoard) find(account string) (*entry, *receiver) {
	b.load()
	silent := quiet.until(account) != nil
	for _, e := range b.entries {
		if silent && !e.Notice.Urgent {
			continue
		}
		for _, p := range e.People {
			if p.open() && !p.plain && same(p.Account, account) {
				return e, p
			}
		}
	}
	return nil, nil
}

func (b *noticeBoard) view(c caller) noticeView {
	b.Lock()
	defer b.Unlock()
	b.windows[c.key] = clock()
	if b.expire() {
		b.save()
	}
	e, p := b.find(c.account)
	if e == nil {
		delete(b.windows, c.key)
		return noticeView{Quit: true}
	}
	// Ab jetzt ist sie zu sehen, und erst ab jetzt läuft die Zeit.
	b.set(p, shown)
	n := e.Notice
	v := noticeView{Id: n.Id, Title: n.Title, Text: n.Text, Author: n.Author, Reply: n.Reply && chat.enabled(), At: n.AtUtc, Total: n.Timeout * 1000, Company: n.Company, Color: n.Color, LogoId: idOf(n.Logo)}
	if n.Timeout > 0 {
		v.Left = max(0, p.Shown.Add(time.Duration(n.Timeout)*time.Second).Sub(clock()).Milliseconds())
	}
	return v
}

func (b *noticeBoard) match(c caller, id string) (*entry, *receiver) {
	if e, p := b.find(c.account); e != nil && e.Notice.Id == id {
		return e, p
	}
	return nil, nil
}

func (b *noticeBoard) logo(c caller, id string) *string {
	b.Lock()
	defer b.Unlock()
	if e, _ := b.match(c, id); e != nil {
		return e.Notice.Logo
	}
	return nil
}

func (b *noticeBoard) confirm(c caller, id string) result {
	b.Lock()
	defer b.Unlock()
	if _, p := b.match(c, id); p != nil { // sonst schon erledigt
		b.set(p, confirmed)
	}
	return yes
}

// reply: Wer antworten will, hat sie gelesen.
func (b *noticeBoard) reply(c caller, id string, window bool) result {
	b.Lock()
	e, p := b.match(c, id)
	if p == nil {
		b.Unlock()
		return no("none")
	}
	n := e.Notice
	b.set(p, confirmed)
	b.Unlock()
	if !n.Reply {
		return no("denied")
	}
	return chat.reply(c, n, window)
}

// ---- Für den Dienst ----

func (b *noticeBoard) expire() (changed bool) {
	now := clock().UTC()
	for _, e := range b.entries {
		for _, p := range e.People {
			if !p.open() || p.plain {
				continue
			}
			state, limit := "", time.Duration(e.Notice.Timeout)*time.Second
			switch {
			case p.Shown != nil:
				if limit > 0 && !now.Before(p.Shown.Add(limit)) {
					state = closed
				}
			// Eine Nachricht für ein paar Minuten soll nicht Tage später erscheinen.
			case limit == 0 && now.Sub(e.Notice.AtUtc) > longest, limit > 0 && now.Sub(e.Notice.AtUtc) > max(time.Hour, limit):
				state = missed
			}
			if state != "" {
				p.State, p.At, p.Told, changed = state, now, false, true
			}
		}
	}
	return changed
}

// check schließt abgelaufene und verpasste Nachrichten ab und sagt, ob jetzt ein Fenster aufgehen soll.
func (b *noticeBoard) check(user *desk.User) (missing bool) {
	b.Lock()
	defer b.Unlock()
	b.load()
	now := clock().UTC()
	changed := b.expire()
	for _, e := range b.entries {
		for _, p := range e.People {
			switch {
			case !p.open():
			case user != nil && same(p.Account, user.Account):
				p.gone = time.Time{}
			case p.gone.IsZero():
				p.gone = now
			case now.Sub(p.gone) >= absent:
				p.State, p.At, p.Told, changed = missed, now, false, true
			}
		}
	}
	if changed {
		b.save()
		b.news.beat()
	}
	if user == nil {
		return false
	}
	e, _ := b.find(user.Account)
	seen, known := b.windows[user.Key]
	return e != nil && !(known && now.Sub(seen) < alive)
}

func (b *noticeBoard) serve(ctx context.Context) {
	for {
		b.Lock()
		b.load()
		next, any := b.news.next(), len(b.entries) > 0
		b.Unlock()
		if any {
			user := who(ctx)
			if b.check(user) {
				b.show(ctx, *user)
			} else {
				clear(b.starts)
			}
			go b.tell()
		}
		select {
		case <-ctx.Done():
			return
		case <-next:
		case <-time.After(time.Second):
		}
	}
}

// show öffnet das Fenster von Bastion Connect. Fehlt das Programm oder meldet sich das Fenster nicht, zeigt das Betriebssystem die Nachricht:
// Verloren gehen soll keine.
func (b *noticeBoard) show(ctx context.Context, user desk.User) {
	now := clock()
	a := b.starts[user.Key]
	if a == nil {
		a = &attempt{last: now}
		b.starts[user.Key] = a
	}
	if tool := tools.ConnectAt(1, 12, 0); tool == "" {
		a.tries = 0
		if now.Sub(a.last) < fetching {
			return
		}
	} else if a.tries < 3 {
		if a.tries > 0 && now.Sub(a.last) < 7*time.Second {
			return
		}
		a.tries, a.last = a.tries+1, now
		if err := start(user, tool, "message"); err != nil {
			logs.Info(source, "Fenster für die Nachricht nicht gestartet: %v", err)
		}
		return
	} else if now.Sub(a.last) < 7*time.Second {
		return
	}
	b.Lock()
	defer b.Unlock()
	silent := quiet.until(user.Account) != nil
	for _, e := range b.entries {
		for _, p := range e.People {
			if p.open() && !p.plain && same(p.Account, user.Account) && (!silent || e.Notice.Urgent) {
				p.plain = true // Jede Nachricht nur einmal.
				logs.Info(source, "Nachricht an %s zeigt das Betriebssystem, das eigene Fenster ging nicht auf", user.Account)
				go b.showPlain(ctx, user, e.Notice, p)
			}
		}
	}
}

// Alle Texte gehen als Angaben an das Skript, nie in das Skript.
const macAlert = "on run argv\nset wait to (item 3 of argv) as integer\nif wait is 0 then\nset answer to display alert (item 1 of argv) message (item 2 of argv) buttons {\"OK\"} default button 1\nelse\nset answer to display alert (item 1 of argv) message (item 2 of argv) buttons {\"OK\"} default button 1 giving up after wait\nif gave up of answer then return \"\"\nend if\nreturn button returned of answer\nend run"

func (b *noticeBoard) showPlain(ctx context.Context, user desk.User, n notice, p *receiver) {
	set := func(state string) { b.Lock(); b.set(p, state); b.Unlock() }
	if !sys.Mac {
		if err := wall(ctx, n); err != nil {
			logs.Warn(source, "Nachricht an Benutzer nicht angezeigt: %v", err)
			set(missed)
			return
		}
		set(sent)
		return
	}
	set(shown)
	code, out := desk.Run(ctx, user, longest, "/usr/bin/osascript", "-e", macAlert, n.Title, n.Text, strconv.Itoa(n.Timeout))
	switch {
	case code != 0:
		set(missed)
	case strings.TrimSpace(out) == "OK":
		set(confirmed)
	default:
		set(closed)
	}
}

// tell meldet dem Server alles, was er noch nicht weiß.
func (b *noticeBoard) tell() {
	server := online()
	b.Lock()
	if b.telling || !server.Connected() || clock().Before(b.nextTell) {
		b.Unlock()
		return
	}
	var open []*receiver
	var states []noticeState
	for _, e := range b.entries {
		for _, p := range e.People {
			if !p.Told {
				open, states = append(open, p), append(states, stateOf(e.Notice.Id, p))
			}
		}
	}
	if len(open) == 0 {
		b.Unlock()
		return
	}
	b.telling, b.nextTell = true, clock().Add(30*time.Second) // nach einem Fehler nicht gleich wieder
	b.Unlock()
	err := server.Invoke(nil, "ReportNotices", states)
	b.Lock()
	defer b.Unlock()
	b.telling = false
	if err != nil {
		logs.Debug(source, "Rückmeldung zu Nachrichten nicht gesendet: %v", err)
		return
	}
	for i, p := range open {
		if p.State == states[i].State {
			p.Told = true
		}
	}
	b.nextTell = time.Time{}
	b.save()
}
