//go:build unix

package window

import (
	"bufio"
	"context"
	"encoding/base64"
	"encoding/json"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"bastion-agent/unix/desk"
	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
)

var (
	erika = caller{1001, "erika"}
	max_  = caller{1002, "max"}
)

// fake ist ein Server, der Aufrufe beantwortet.
type fake struct {
	sync.Mutex
	on     bool
	calls  []string
	answer func(method string, args ...any) any
}

func (f *fake) Connected() bool { return f.on }
func (f *fake) Invoke(result any, method string, args ...any) error {
	f.Lock()
	f.calls = append(f.calls, method+" "+sys.JSON(args))
	answer := f.answer
	f.Unlock()
	if answer != nil && result != nil {
		return sys.Unmarshal([]byte(sys.JSON(answer(method, args...))), result)
	}
	return nil
}
func (f *fake) called(text string) bool {
	f.Lock()
	defer f.Unlock()
	return slices.ContainsFunc(f.calls, func(c string) bool { return strings.Contains(c, text) })
}

func swap[T any](t *testing.T, at *T, v T) {
	old := *at
	*at = v
	t.Cleanup(func() { *at = old })
}

var folder = sys.DataDir()

// at richtet Uhr, Server und den Benutzer am Bildschirm ein.
func at(t *testing.T, user *desk.User) (*fake, func(time.Duration)) {
	f := &fake{on: true}
	var gate sync.Mutex
	now := time.Date(2026, 12, 23, 20, 0, 0, 0, time.UTC)
	swap(t, &clock, func() time.Time { gate.Lock(); defer gate.Unlock(); return now })
	swap(t, &online, func() server { return f })
	swap(t, &who, func(context.Context) *desk.User { return user })
	swap(t, &name, func(context.Context, string) string { return "Erika Beispiel" })
	swap(t, &chat, newChat())
	swap(t, &board, &noticeBoard{windows: map[uint32]time.Time{}, starts: map[uint32]*attempt{}})
	clean := func() {
		rules.Store(nil)
		for _, name := range []string{"notices.json", "interface.json", "own-computer.json"} {
			os.Remove(filepath.Join(folder, name))
		}
	}
	clean()
	t.Cleanup(clean)
	return f, func(d time.Duration) { gate.Lock(); now = now.Add(d); gate.Unlock() }
}

func TestMain(m *testing.M) {
	dir, _ := os.MkdirTemp("", "bastion-window")
	folder = dir
	sys.DataDir = func() string { return dir }
	code := m.Run()
	os.RemoveAll(dir)
	os.Exit(code)
}

func until(t *testing.T, done func() bool) {
	t.Helper()
	for range 300 {
		if done() {
			return
		}
		time.Sleep(10 * time.Millisecond)
	}
	t.Fatal("zu lange gewartet")
}

// ---- Chat ----

// conversation ist eine Unterhaltung am Server.
func conversation(f *fake, self bool) func(c caller, id int64, text string) {
	stored := map[string][]chatMessage{}
	last := func(account string) room {
		list := stored[account]
		return room{Account: account, LastId: list[len(list)-1].Id, LastStaffId: list[len(list)-1].Id, CanAnswer: true}
	}
	f.answer = func(method string, args ...any) any {
		if method != "ChatMessages" {
			return nil
		}
		page := chatPage{Room: last(args[0].(string))}
		for _, m := range stored[args[0].(string)] {
			if m.Id > args[1].(int64) {
				page.Messages = append(page.Messages, m)
			}
		}
		return page
	}
	chat.configure(chatConfig{Enabled: true, SelfWrite: self, Provider: "Beispiel IT-Service", Company: "Muster GmbH", Color: "#0d9488", FileMb: 1})
	return func(c caller, id int64, text string) {
		f.Lock()
		stored[c.account] = append(stored[c.account], chatMessage{Id: id, Kind: fromStaff, Author: "Tina Technik", Text: text, AtUtc: clock()})
		r := last(c.account)
		f.Unlock()
		chat.changed(r)
	}
}

func TestJederSiehtNurSeineUnterhaltung(t *testing.T) {
	f, _ := at(t, nil)
	staff := conversation(f, true)
	staff(erika, 5, "Nur für Erika")
	until(t, func() bool { return len(chat.view(erika, 0, true, true).Messages) == 1 })
	if v := chat.view(max_, 0, true, true); len(v.Messages) != 0 {
		t.Fatal(v)
	}
	if chat.unread("Erika") != 1 || chat.unread("max") != 0 || len(chat.view(erika, 5, true, true).Messages) != 0 {
		t.Fatal("ungelesen falsch")
	}
	chat.seen(erika, 5, true)
	if chat.unread("erika") != 0 {
		t.Fatal("noch ungelesen")
	}
	until(t, func() bool { return f.called(`ChatSeen ["erika",5,true]`) })
}

func TestMeldungZumChat(t *testing.T) {
	f, later := at(t, nil)
	staff := conversation(f, true)
	if !chat.notice(erika).Quit {
		t.Fatal("ohne Nachricht keine Meldung")
	}
	staff(erika, 5, "Passt es Ihnen gerade?")
	if !chat.needsNotice("erika", 1001) || chat.needsNotice("max", 1002) {
		t.Fatal("Meldung für den Falschen")
	}
	var n chatNotice
	until(t, func() bool { n = chat.notice(erika); return n.Id > 0 })
	if n.Author != "Tina Technik" || n.Text != "Passt es Ihnen gerade?" || n.Count != 1 || chat.needsNotice("erika", 1001) {
		t.Fatal(n)
	}
	chat.later(erika, 5)
	if !chat.notice(erika).Quit || chat.unread("erika") != 1 { // „Später“ heißt nicht gelesen
		t.Fatal("später")
	}
	later(31 * time.Minute)
	if chat.notice(erika).Id != 5 { // … und nicht nie
		t.Fatal("kommt nicht wieder")
	}
	chat.later(erika, 5)
	later(10 * time.Second)
	staff(erika, 6, "Noch etwas")
	if !chat.needsNotice("erika", 1001) || chat.open(erika, false).Ok { // kein Fenster offen, die Meldung öffnet eins
		t.Fatal("neue Nachricht")
	}
	chat.view(erika, 0, true, false)
	if chat.notice(erika).Quit || !chat.open(erika, false).Ok { // offen, aber hinter anderen Fenstern
		t.Fatal("offenes Fenster")
	}
	if !chat.view(erika, 0, false, true).Front || chat.view(erika, 0, false, true).Front { // nur einmal
		t.Fatal("nach vorn")
	}
	if !chat.notice(erika).Quit {
		t.Fatal("das Fenster ist vorn")
	}
	later(10 * time.Second)
	if chat.notice(erika).Quit {
		t.Fatal("wieder im Hintergrund")
	}
}

func TestChatSofort(t *testing.T) {
	f, later := at(t, nil)
	staff := conversation(f, true)
	ctx := context.Background()
	ask := func(c caller, stamp string, panel bool, longest time.Duration) chatWake {
		w, err := chat.wait(ctx, c, stamp, panel, longest)
		if err != nil {
			t.Fatal(err)
		}
		return w
	}
	known := ask(erika, "", true, longestWait).Stamp
	later(10 * time.Second)
	if got := chat.open(erika, true); sys.Val(got.Error) != "panel" {
		t.Fatal(got)
	}
	if ask(erika, known, false, 0).Open || !ask(erika, known, true, longestWait).Open || ask(erika, known, true, 0).Open {
		t.Fatal("nur das Fenster aus dem Tray, nur einmal")
	}
	chat.open(erika, true)
	later(5 * time.Minute)
	if ask(erika, known, true, 0).Open {
		t.Fatal("längst vergessen")
	}
	woken, other := make(chan chatWake, 1), make(chan chatWake, 1)
	go func() { woken <- ask(erika, known, true, 5*time.Minute) }()
	go func() { other <- ask(max_, known, true, 5*time.Minute) }()
	until(t, func() bool { return chat.open(max_, true).Ok })
	if !(<-other).Open || len(woken) != 0 {
		t.Fatal("falsches Fenster geweckt")
	}
	staff(erika, 5, "Hallo")
	if (<-woken).Stamp == known {
		t.Fatal("gleicher Stand")
	}
	until(t, func() bool { return len(chat.view(erika, 0, true, true).Messages) == 1 })
	chat.typing(typing{"erika", []string{"Tina Technik"}})
	if len(chat.view(erika, 5, true, true).Typing) != 1 {
		t.Fatal("schreibt gerade")
	}
	later(2 * time.Minute) // das Ende ging verloren
	if len(chat.view(erika, 5, true, true).Typing) != 0 {
		t.Fatal("schreibt immer noch")
	}
}

func TestSchreibenDuerfen(t *testing.T) {
	for _, c := range []struct{ self, window, room, want bool }{{true, true, false, true}, {true, false, false, false}, {false, true, false, false}, {false, false, true, true}} {
		at(t, nil)
		config := chatConfig{Enabled: true, SelfWrite: c.self}
		if c.room {
			config.Rooms = []room{{Account: "erika", CanAnswer: true}}
		}
		chat.configure(config)
		if chat.shows("erika", c.window) != c.want || chat.view(erika, 0, c.window, true).CanWrite != c.want {
			t.Error(c)
		}
	}
	f, _ := at(t, nil)
	chat.configure(chatConfig{Enabled: true})
	send := func(id, text string) string {
		return sys.Val(chat.send(context.Background(), erika, id, text, true).Error)
	}
	const id = "0b0b0b0b-1111-2222-3333-444444444444"
	if got := send(id, "Hallo"); got != "denied" {
		t.Error(got)
	}
	chat.changed(room{Account: "erika", CanAnswer: true})
	f.on = false
	for _, c := range [][3]string{{"keine-kennung", "Hallo", "denied"}, {id, " \n ", "denied"}, {id, "Hallo", "offline"}} {
		if got := send(c[0], c[1]); got != c[2] {
			t.Error(c, got)
		}
	}
	f.on, f.answer = true, func(string, ...any) any {
		return chatWritten{true, nil, &chatPage{room{Account: "erika", LastId: 7, CanAnswer: true}, []chatMessage{{Id: 7, Kind: fromUser, Text: "Hallo"}}}}
	}
	if got := send(id, " Hallo\r\n"); got != "" || !f.called(`ChatWrite ["erika","Erika Beispiel","`+id+`","Hallo"]`) || len(chat.view(erika, 0, true, true).Messages) != 1 {
		t.Error(got, f.calls)
	}
	chat.configure(chatConfig{})
	if chat.view(erika, 0, true, true) != nil || chat.shows("erika", true) {
		t.Error("ausgeschaltet vergisst alles")
	}
}

func TestTexte(t *testing.T) {
	for in, want := range map[string]string{" Hallo\r\nWelt\t! ": "Hallo\nWelt !", "a\x00b\ac": "abc", "   ": "", strings.Repeat("x", 2001): "", strings.Repeat("😀", 1000): strings.Repeat("😀", 1000), strings.Repeat("😀", 1001): ""} {
		if got := cleanChat(in); got != want {
			t.Errorf("%.20q: %.20q", in, got)
		}
	}
	for in, want := range map[string]string{"Bericht.pdf": "Bericht.pdf", `..\..\Windows\win.ini`: "win.ini", "/etc/passwd": "passwd", "a<b>:c?.txt": "a_b__c_.txt", "Rechnung\u202Egpj.exe": "Rechnunggpj.exe",
		"nul.txt": "_nul.txt", "a\x00b\r\n.txt": "ab.txt", " .. ": "Datei", "": "Datei", "Größe 😀.png": "Größe 😀.png"} {
		if got := cleanName(in); got != want {
			t.Errorf("%q: %q", in, got)
		}
	}
	long := cleanName(strings.Repeat("ä", 300) + ".pdf")
	if utf16Len(long) > maxFileName || !strings.HasSuffix(long, "ä.pdf") || cleanName(long) != long {
		t.Error(long)
	}
}

// ---- Nachrichten ----

const noticeId = "0b0b0b0b-1111-2222-3333-555555555555"

func say(t *testing.T, change func(*notice)) sys.Result {
	n := notice{Id: noticeId, Text: "Um 18 Uhr wird neu gestartet.", Author: "Tina Technik", AtUtc: clock()}
	if change != nil {
		change(&n)
	}
	return board.add(context.Background(), sys.JSON(n))
}

func only(t *testing.T) string {
	t.Helper()
	board.Lock()
	defer board.Unlock()
	if len(board.entries) != 1 {
		t.Fatal(len(board.entries), "Nachrichten")
	}
	return board.entries[0].People[0].State
}

func TestNachricht(t *testing.T) {
	f, later := at(t, &desk.User{Key: 1001, Account: "erika"})
	got := say(t, func(n *notice) { n.Timeout, n.Accounts = 60, []string{"ERIKA", "max"} })
	var states []noticeState
	if sys.Unmarshal([]byte(sys.Val(got.Output)), &states) != nil || len(states) != 2 || states[0].State != waiting || states[0].Name != "Erika Beispiel" || states[1].State != missed {
		t.Fatal(got)
	}
	if say(t, nil).Ok {
		t.Error("zweimal dieselbe")
	}
	user := who(context.Background())
	if !board.check(user) || !board.view(max_).Quit {
		t.Fatal("das Fenster fehlt")
	}
	v := board.view(erika)
	if v.Id != noticeId || v.Title != "Nachricht vom IT-Support" || v.Left != 60000 || board.check(user) || only(t) != shown {
		t.Fatal(v)
	}
	board.tell()
	if !f.called(`"state":"shown"`) {
		t.Fatal(f.calls)
	}
	// Ein Neustart des Agents ändert nichts.
	board = &noticeBoard{windows: map[uint32]time.Time{}, starts: map[uint32]*attempt{}}
	later(20 * time.Second)
	if v = board.view(erika); v.Left != 40000 {
		t.Fatal(v)
	}
	if !board.confirm(erika, noticeId).Ok || only(t) != confirmed || !board.view(erika).Quit {
		t.Fatal("nicht bestätigt")
	}
	board.tell()
	if len(board.entries) != 0 || sys.IsFile(file("notices.json")) {
		t.Fatal("bleibt liegen")
	}
}

func TestNachrichtLaeuftAb(t *testing.T) {
	_, later := at(t, &desk.User{Key: 1001, Account: "erika"})
	say(t, func(n *notice) { n.Timeout = 60 })
	board.view(erika)
	later(61 * time.Second)
	if !board.view(erika).Quit || only(t) != closed {
		t.Error("nicht abgelaufen")
	}
	at2 := func(change func(*notice), wait time.Duration, user *desk.User, want string) {
		t.Helper()
		_, later := at(t, &desk.User{Key: 1001, Account: "erika"})
		say(t, change)
		board.check(user)
		later(wait)
		board.check(user)
		if got := only(t); got != want {
			t.Error(got, "statt", want)
		}
	}
	erika := &desk.User{Key: 1001, Account: "erika"}
	at2(nil, 6*24*time.Hour, erika, waiting)
	at2(nil, 8*24*time.Hour, erika, missed)
	at2(func(n *notice) { n.Timeout = 60 }, 2*time.Hour, erika, missed)
	at2(nil, 10*time.Second, nil, waiting) // Beim Wechsel des Benutzers ist kurz niemand da.
	at2(nil, time.Minute, nil, missed)
}

func TestNachrichtOhneFenster(t *testing.T) {
	user := desk.User{Key: 1001, Account: "erika"}
	_, later := at(t, &user)
	told := make(chan string, 2)
	swap(t, &wall, func(_ context.Context, n notice) error { told <- n.Text; return nil })
	say(t, nil)
	board.check(&user)
	board.show(context.Background(), user) // Das Programm darf erst noch herunterladen.
	if len(told) != 0 {
		t.Fatal("zu früh")
	}
	later(31 * time.Second)
	if !sys.Mac {
		board.show(context.Background(), user)
		if got := <-told; got != "Um 18 Uhr wird neu gestartet." {
			t.Fatal(got)
		}
		until(t, func() bool { return only(t) == sent })
	}
}

func TestAntwortAufNachricht(t *testing.T) {
	f, _ := at(t, &desk.User{Key: 1001, Account: "erika"})
	chat.configure(chatConfig{Enabled: true})
	say(t, func(n *notice) { n.Reply = true })
	if !board.view(erika).Reply {
		t.Fatal("Antwort nicht möglich")
	}
	if got := board.reply(erika, noticeId, true); sys.Val(got.Error) != "panel" || only(t) != confirmed {
		t.Fatal(got)
	}
	v := chat.view(erika, 0, true, true)
	if v.Draft == nil || !v.CanWrite || !strings.Contains(v.Draft.Text, "18 Uhr") {
		t.Fatal(v)
	}
	f.answer = func(method string, _ ...any) any {
		if method == "NoticeReply" {
			return true
		}
		return chatWritten{Ok: true, Page: &chatPage{Room: room{Account: "erika", CanAnswer: true}}}
	}
	if got := chat.send(context.Background(), erika, noticeId, "Danke", true); !got.Ok || !f.called("NoticeReply") || chat.view(erika, 0, true, true).Draft != nil {
		t.Fatal(got)
	}
}

// ---- Rückfrage ----

type door struct {
	sync.Mutex
	*visitorDesk
	reports []string
	said    []string
}

func newDoor(t *testing.T, user *desk.User, wait time.Duration) *door {
	at(t, user)
	swap(t, &clock, time.Now)
	d := &door{visitorDesk: newVisitors()}
	d.wait = wait
	swap(t, &report, func(_, answer, _ string) { d.Lock(); d.reports = append(d.reports, answer); d.Unlock() })
	swap(t, &askPlain, func(context.Context, desk.User, string, time.Duration) *bool { return nil })
	return d
}

func (d *door) visit(user string, change func(*VisitRules)) *Visit {
	r := &VisitRules{Ask: true, Seconds: 5, Nobody: true, Notice: true, Company: "Beispiel GmbH"}
	if change != nil {
		change(r)
	}
	v := &Visit{Id: sys.NewId(), User: user, Since: time.Now(), Rules: r, End: func() {}}
	d.Add(v)
	return v
}

func (d *door) enter(v *Visit) chan string {
	done := make(chan string, 1)
	go func() {
		why, err := d.Allow(context.Background(), v, func(s string) { d.Lock(); d.said = append(d.said, s); d.Unlock() })
		if err != nil {
			why = err.Error()
		}
		done <- why
	}()
	return done
}

func (d *door) question(t *testing.T) (q question) {
	until(t, func() bool {
		if s := d.stateFor(context.Background(), erika); s.Ask != nil {
			q = *s.Ask
			return true
		}
		return false
	})
	return q
}

func (d *door) check(t *testing.T, want ...string) {
	t.Helper()
	d.Lock()
	defer d.Unlock()
	if !slices.Equal(d.reports, want) {
		t.Error(d.reports, "statt", want)
	}
}

var here = &desk.User{Key: 1001, Account: "erika"}

func TestRueckfrage(t *testing.T) {
	d := newDoor(t, here, 5*time.Second)
	if got := <-d.enter(d.visit("techniker", func(r *VisitRules) { r.Ask = false })); got != "" {
		t.Fatal(got)
	}
	if got := <-d.enter(&Visit{Id: "alt", User: "techniker"}); got != "" {
		t.Fatal(got)
	}
	d.check(t)
	first := d.visit("techniker", nil)
	waiting := d.enter(first)
	q := d.question(t)
	if q.User != "techniker" || q.Total != 5000 || len(d.missing(context.Background())) != 0 {
		t.Fatal(q)
	}
	if d.answer(q.Id+":yes", max_).Ok || d.answer(q.Id+":vielleicht", erika).Ok || !d.answer(q.Id+":yes", erika).Ok {
		t.Fatal("Antwort")
	}
	if got := <-waiting; got != "" {
		t.Fatal(got)
	}
	if got := <-d.enter(d.visit("techniker", nil)); got != "" { // Seite neu geladen
		t.Fatal(got)
	}
	d.check(t, accepted)
	other := d.enter(d.visit("azubi", nil))
	d.answer(d.question(t).Id+":no", erika)
	if got := <-other; !strings.Contains(got, "abgelehnt") {
		t.Fatal(got)
	}
	// Beendet der Benutzer sie selbst, wird wieder gefragt.
	d.Shown(first)
	ended := false
	first.End = func() { ended = true }
	if got := d.end(context.Background(), first.Id, erika, false); !got.Ok || !ended {
		t.Fatal(got)
	}
	d.Remove(first)
	again := d.enter(d.visit("techniker", nil))
	d.answer(d.question(t).Id+":no", erika)
	if <-again == "" {
		t.Fatal("ohne Frage verbunden")
	}
}

func TestRueckfrageOhneAntwort(t *testing.T) {
	for _, c := range []struct {
		connect bool
		want    string
	}{{true, nobodyConnected}, {false, nobodyDeclined}} {
		d := newDoor(t, nil, time.Second)
		if got := <-d.enter(d.visit("techniker", func(r *VisitRules) { r.Nobody = c.connect })); (got == "") != c.connect {
			t.Error(got)
		}
		d.check(t, c.want)
	}
	// Niemand konnte die Frage sehen: nie verbinden.
	d := newDoor(t, here, 50*time.Millisecond)
	if got := <-d.enter(d.visit("techniker", func(r *VisitRules) { r.ConnectAfter = true })); !strings.Contains(got, "nicht anzeigen") {
		t.Error(got)
	}
	d.check(t, askFailed)
	for _, said := range []bool{true, false} {
		d := newDoor(t, here, 50*time.Millisecond)
		askPlain = func(context.Context, desk.User, string, time.Duration) *bool { return &said }
		if got := <-d.enter(d.visit("techniker", nil)); (got == "") != said {
			t.Error(got)
		}
	}
	d = newDoor(t, here, 5*time.Second)
	waiting := d.enter(d.visit("techniker", func(r *VisitRules) { r.ConnectAfter = true }))
	d.question(t)
	if got := <-waiting; got != "" {
		t.Error(got)
	}
	d.check(t, timeoutConnected)
}

func TestMeldungZurFernwartung(t *testing.T) {
	d := newDoor(t, here, time.Second)
	quiet := func(r *VisitRules) { r.Ask = false }
	for _, v := range []*Visit{d.visit("techniker", quiet), d.visit("azubi", quiet), d.visit("still", func(r *VisitRules) { r.Ask, r.Notice = false, false })} {
		d.Shown(v)
	}
	if missing := d.missing(context.Background()); len(missing) != 1 || missing[0] != *here {
		t.Fatal(missing)
	}
	s := d.stateFor(context.Background(), erika)
	if len(s.Visits) != 2 || s.Company != "Beispiel GmbH" || len(d.stateFor(context.Background(), max_).Visits) != 0 {
		t.Fatal(s)
	}
	if d.end(context.Background(), s.Visits[0].Id, max_, true).Ok || len(d.running(context.Background(), erika)) != 3 {
		t.Fatal("fremder Bildschirm")
	}
}

// ---- Fenster ----

type packages struct {
	state pkgs.State
	asked []sys.Args
}

func (p *packages) Peek() pkgs.State { return p.state }
func (p *packages) Action(_ context.Context, r sys.Request) sys.Result {
	p.asked = append(p.asked, r.Args)
	return sys.Result{Ok: true, Output: sys.Ptr(sys.JobPrefix + "a1")}
}

func TestFenster(t *testing.T) {
	f, later := at(t, here)
	recent.scan = time.Time{}
	collecting.Store(true)
	p := &packages{state: pkgs.State{RebootPending: true, Available: []pkgs.Update{{Id: "apt:curl", Title: "curl"}, {Id: "snap:x", Title: "x", Source: sys.Ptr("snap")}}}}
	swap(t, &updates, interface {
		Peek() pkgs.State
		Action(context.Context, sys.Request) sys.Result
	}(p))
	swap(t, &rebootPending, func() (bool, []string) { return true, []string{"kernel"} })
	run := func(op, id string) string {
		return sys.JSON(handle(context.Background(), request{Op: op, Id: id}, erika))
	}
	// Ausgeschaltet beendet sich das Fenster, und nichts ist erlaubt.
	if !strings.Contains(run("state", ""), `"quit":true`) || run("device", "") != `{"ok":false,"error":"denied"}` || run("unbekannt", "") != run("install", "") {
		t.Fatal(run("state", ""))
	}
	configure(&Rules{Enabled: true, Sections: []string{"updates", "remote", "vpn"}, UserUpdates: true, Company: "Beispiel IT", QuietReboots: []string{"kernel"}})
	rules.Store(nil)
	loadRules() // die Regel übersteht einen Neustart
	var s windowState
	if sys.Unmarshal([]byte(run("state", "")), &s) != nil || s.Quit || !slices.Equal(s.Sections, []string{"updates", "remote"}) || s.Updates.Pending != 1 || s.Updates.Reboot || s.Company != "Beispiel IT" {
		t.Fatalf("%+v", s)
	}
	for _, op := range []string{"device", "software", "inventory"} {
		if run(op, "") != `{"ok":false,"error":"denied"}` {
			t.Error(op)
		}
	}
	if !sys.Mac {
		if got := run("install", ""); got != `{"ok":true,"error":null}` || p.asked[0]["ids"] != "apt:curl" {
			t.Error(got, p.asked)
		}
		until(t, func() bool { return f.called(`ReportInterfaceAction ["updates.install","erika","1 Updates","a1"]`) })
	}
	if run("scan", "") != `{"ok":true,"error":null}` || run("scan", "") != `{"ok":false,"error":"wait"}` {
		t.Error("Suche")
	}
	later(2 * time.Minute)
	if run("scan", "") != `{"ok":true,"error":null}` {
		t.Error("Suche nach der Pause")
	}
	swap(t, &Uninstalling, func() bool { return true })
	if !strings.Contains(run("state", ""), `"quit":true`) {
		t.Error("der Agent wird entfernt")
	}
}

func TestZeilen(t *testing.T) {
	f, _ := at(t, here)
	chat.configure(chatConfig{Enabled: true, SelfWrite: true, FileMb: 1})
	configure(&Rules{Enabled: true})
	var got []byte
	web := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method == http.MethodPost {
			got, _ = io.ReadAll(r.Body)
			if r.URL.Query().Get("file") != "b.txt" || r.Header.Get("X-Test") != "1" {
				w.WriteHeader(400)
				return
			}
			io.WriteString(w, `{"ok":true,"page":{"room":{"account":"erika","canAnswer":true},"messages":[]}}`)
			return
		}
		io.WriteString(w, "Inhalt\nmit Zeilen")
	}))
	defer web.Close()
	swap(t, &access, func() (*http.Client, string, http.Header, error) {
		return web.Client(), web.URL, http.Header{"X-Test": {"1"}}, nil
	})
	f.answer = func(string, ...any) any { return true }
	window, service := net.Pipe()
	done := make(chan struct{})
	go func() { talkTo(context.Background(), service, erika); service.Close(); close(done) }()
	reader := bufio.NewReader(window)
	line := func() string { text, _ := reader.ReadString('\n'); return strings.TrimSpace(text) }
	// Datei und nächste Zeile kommen in einem Stück.
	go io.WriteString(window, `{"op":"chatfile","id":"`+noticeId+`","text":"a/b.txt","size":5}`+"\n")
	if s := line(); s != `{"ok":true,"error":null}` {
		t.Fatal(s)
	}
	go io.WriteString(window, "a\nb\nc"+`{"op":"chatget","id":"`+noticeId+`"}`+"\n")
	if s := line(); s != `{"ok":true,"error":null}` || string(got) != "a\nb\nc" {
		t.Fatal(s, string(got))
	}
	if s := line(); s != `{"error":null,"ok":true,"size":17}` {
		t.Fatal(s)
	}
	content := make([]byte, 17)
	if _, err := io.ReadFull(reader, content); err != nil || string(content) != "Inhalt\nmit Zeilen" {
		t.Fatal(string(content), err)
	}
	go io.WriteString(window, `{"op":"state"}`+"\n")
	if s := line(); !strings.Contains(s, `"quit":false`) || !panelHere(1001) {
		t.Fatal(s)
	}
	// Eine zu lange Zeile beendet die Verbindung.
	go io.WriteString(window, strings.Repeat("x", maxRequest+10))
	<-done
	if panelHere(1001) {
		t.Error("zählt noch als offen")
	}
}

func TestSocket(t *testing.T) {
	at(t, here)
	swap(t, &socketFolder, t.TempDir())
	ctx, stop := context.WithCancel(context.Background())
	served := make(chan caller, 1)
	ended := make(chan struct{})
	go func() {
		listen(ctx, "ui.sock", func(_ context.Context, _ *net.UnixConn, c caller) { served <- c })
		close(ended)
	}()
	var conn net.Conn
	until(t, func() (ok bool) {
		var err error
		conn, err = net.Dial("unix", socketFolder+"/ui.sock")
		return err == nil
	})
	defer conn.Close()
	if uid := uint32(os.Getuid()); uid == 0 || uid >= 1000 {
		if c := <-served; c.key != uid || c.account == "" {
			t.Error(c)
		}
	}
	stop()
	<-ended
}

func TestStartpausen(t *testing.T) {
	_, later := at(t, here)
	a := attempts{}
	if startPause(0) != 20*time.Second || startPause(9) != 10*time.Minute || !a.due(1001) || a.due(1001) {
		t.Fatal("erster Versuch")
	}
	later(21 * time.Second)
	if !a.due(1001) {
		t.Fatal("zweiter Versuch")
	}
	later(21 * time.Second)
	if a.due(1001) || !a.due(1002) || len(a) != 1 {
		t.Fatal("wird immer seltener")
	}
}

// ---- Links ----

func TestLinks(t *testing.T) {
	ticket := strings.Repeat("ab", 32)
	for in, want := range map[string]string{
		"bastion-connect://open?server=https%3A%2F%2Frmm.example.com&mode=device&ticket=" + ticket: ticket,
		"bastion-connect://open/?ticket=" + ticket:                                                 ticket,
		"bastion-connect://keys?code=0a1b2c3d":                                                     "",
		"bastion-connect://open?ticket=" + strings.ToUpper(ticket):                                 "",
		"https://open?ticket=" + ticket:                                                            "",
	} {
		if got := ticketOf(in); got != want {
			t.Error(in, got)
		}
	}
}

func TestEigenerPc(t *testing.T) {
	f, _ := at(t, here)
	ticket := strings.Repeat("ab", 32)
	swap(t, &findConnect, func() string { return "/opt/bastion-connect" })
	swap(t, &access, func() (*http.Client, string, http.Header, error) {
		return nil, "https://rmm.example.com/", nil, nil
	})
	f.answer = func(string, ...any) any {
		return linkInfo{UserId: "u1", UserName: "tina", Mode: "ssh", Label: "SSH", Device: "SRV-01"}
	}
	follow := func(answer func(run []string) string) {
		browser, service := net.Pipe()
		go func() {
			reader := bufio.NewReader(browser)
			for {
				line, err := reader.ReadBytes('\n')
				if err != nil {
					return
				}
				var order struct{ Run []string }
				_ = json.Unmarshal(line, &order)
				io.WriteString(browser, answer(order.Run)+"\n")
			}
		}()
		own.follow(context.Background(), "bastion-connect://open?ticket="+ticket, &screen{service, "erika"})
		browser.Close()
	}
	// Ohne das Programm für die Rückfrage gilt sie als abgelehnt.
	askToolWait = 0
	follow(func([]string) string { return `{"code":10}` })
	if !f.called("nicht zugestimmt") || own.linked("erika") {
		t.Fatal(f.calls)
	}
	if err := own.save([]link{{"u1", "tina", "Erika"}}); err != nil {
		t.Fatal(err)
	}
	if text := sys.File(file("own-computer.json")); text != `[{"UserId":"u1","UserName":"tina","Account":"Erika"}]` {
		t.Fatal(text)
	}
	var ran []string
	follow(func(run []string) string { ran = run; return `{"code":0}` })
	if len(ran) != 2 || ran[0] != "direct" || !f.called(`ConnectLinkAnswered ["`+ticket+`","erika",null]`) {
		t.Fatal(ran, f.calls)
	}
	order, _ := base64.StdEncoding.DecodeString(ran[1])
	if string(order) != `{"mode":"ssh","server":"https://rmm.example.com","thumbprint":"","ticket":"`+ticket+`"}` {
		t.Fatal(string(order))
	}
	args := sys.Args{"userId": "u1", "mode": "device", "ticket": ticket}
	if got := own.open(context.Background(), args, nil); got.Ok || !strings.Contains(got.Message, "„Erika“ ist an diesem PC") {
		t.Fatal(got)
	}
	unlink("u1")
	if got := own.open(context.Background(), args, nil); sys.Val(got.Output) != notLinked || own.linked("erika") {
		t.Fatal(got)
	}
}

// ---- Desktop ----

func TestDesktop(t *testing.T) {
	home := t.TempDir()
	if got := desktopFolder(home); got != home+"/Desktop" {
		t.Fatal(got)
	}
	os.MkdirAll(home+"/.config", 0o755)
	for text, want := range map[string]string{"# x\nXDG_DESKTOP_DIR=\"$HOME/Schreibtisch\"\n": home + "/Schreibtisch", "XDG_DESKTOP_DIR=\"$HOME/\"\n": "", "XDG_DESKTOP_DIR=\"relativ\"\n": ""} {
		os.WriteFile(home+"/.config/user-dirs.dirs", []byte(text), 0o644)
		if got := desktopFolder(home); got != want {
			t.Error(text, got)
		}
	}
	if s := panelEntry("/opt/x/bastion-connect", sys.Ptr("Beispiel IT\n")); !strings.Contains(s, "Name=Beispiel IT\n") || !strings.Contains(s, "Icon=/opt/x/icon.png\n") {
		t.Error(s)
	}
	if !strings.Contains(panelEntry("/opt/x/bastion-connect", nil), "Name=Bastion Agent\n") || versionIn("<key>CFBundleShortVersionString</key>\n\t<string>1.17.1</string>") != "1.17.1" {
		t.Error("Name oder Version")
	}
	swap(t, &applications, filepath.Join(home, "apps"))
	if offerPanel("/opt/x/bastion-connect", nil) != nil || !sys.IsFile(panelFile()) || offerPanel("", nil) != nil || sys.IsFile(panelFile()) || offerPanel("", nil) != nil {
		t.Error("Eintrag im Startmenü")
	}
}

// Eigener Computer: Gefragt wird, wer am Bildschirm sitzt, und nur sein Ja zählt.
func TestEigenerComputerAufWunsch(t *testing.T) {
	at(t, here)
	args := sys.Args{"userId": "u1", "userName": "tina", "seconds": "60"}
	code, question := 11, ""
	swap(t, &findConnect, func() string { return "/opt/bastion-connect" })
	swap(t, &ownWindow, func() bool { return true })
	swap(t, &atScreen, func(_ context.Context, _ desk.User, _ time.Duration, run ...string) int {
		data, _ := base64.StdEncoding.DecodeString(run[1])
		question = string(data)
		return code
	})
	if got := own.link(context.Background(), args); got.Ok || !strings.Contains(got.Message, "nicht zugestimmt") || own.linked(here.Account) {
		t.Fatal(got)
	}
	if !strings.Contains(question, `"kind":"own"`) || !strings.Contains(question, `"user":"tina"`) || !strings.Contains(question, `"account":"`+here.Account+`"`) {
		t.Fatal(question)
	}
	code = 1 // Fenster ging nicht auf
	if got := own.link(context.Background(), args); got.Ok || own.linked(here.Account) {
		t.Fatal(got)
	}
	code = 10
	if got := own.link(context.Background(), args); !got.Ok || sys.Val(got.Output) != here.Account || !own.linked(here.Account) {
		t.Fatal(got)
	}
	own.asking.Store(true)
	if got := own.link(context.Background(), args); got.Ok || !strings.Contains(got.Message, "schon eine Rückfrage") {
		t.Fatal(got)
	}
	own.asking.Store(false)
	swap(t, &who, func(context.Context) *desk.User { return nil })
	if got := own.link(context.Background(), args); got.Ok || !strings.Contains(got.Message, "niemand angemeldet") {
		t.Fatal(got)
	}
	if got := own.link(context.Background(), sys.Args{"userName": "tina"}); got.Ok {
		t.Fatal(got)
	}
}

func TestEigenerComputerNachInstallation(t *testing.T) {
	f, _ := at(t, here)
	swap(t, &claimPause, time.Millisecond)
	pending := func(until time.Time) {
		if err := sys.Save(claimFile(), pendingClaim{until}); err != nil {
			t.Fatal(err)
		}
	}
	own.claim(context.Background()) // ohne Vormerkung
	pending(time.Now().Add(-time.Minute))
	own.claim(context.Background())
	pending(time.Now().Add(72 * time.Hour)) // verstellte Uhr
	own.claim(context.Background())
	if len(f.calls) != 0 || sys.IsFile(claimFile()) {
		t.Fatal(f.calls)
	}
	asked := 0
	f.answer = func(string, ...any) any {
		if asked++; asked < 3 {
			return map[string]any{"state": "later"}
		}
		return map[string]any{"state": "linked", "userId": "u1", "userName": "tina"}
	}
	pending(time.Now().Add(time.Hour))
	own.claim(context.Background())
	if asked != 3 || !own.linked(here.Account) || sys.IsFile(claimFile()) {
		t.Fatal(asked, f.calls)
	}
	unlink("u1")
	f.answer = func(string, ...any) any { return map[string]any{"state": "refused", "message": "Nein"} }
	pending(time.Now().Add(time.Hour))
	own.claim(context.Background())
	if own.linked(here.Account) || sys.IsFile(claimFile()) {
		t.Fatal("abgelehnt")
	}
}

func TestBitteNichtStoeren(t *testing.T) {
	f, later := at(t, &desk.User{Key: 1001, Account: "erika"})
	staff := conversation(f, true)
	quiet.set("Erika", 60)
	t.Cleanup(func() { quiet.set("erika", 0) })
	staff(erika, 5, "Passt es Ihnen gerade?")
	say(t, func(n *notice) { n.Accounts = []string{"erika"} })
	user := who(context.Background())
	if chat.needsNotice("erika", 1001) || board.check(user) || !board.view(erika).Quit {
		t.Fatal("gestört")
	}
	if quiet.until("max") != nil {
		t.Fatal("gilt für alle")
	}
	board.Lock()
	board.entries[0].Notice.Urgent = true
	board.Unlock()
	if !board.check(user) {
		t.Fatal("Dringendes kommt nicht durch")
	}
	board.Lock()
	board.entries[0].Notice.Urgent = false
	board.Unlock()
	later(61 * time.Minute) // endet von selbst
	if quiet.until("erika") != nil || !chat.needsNotice("erika", 1001) || !board.check(user) {
		t.Fatal("endet nicht")
	}
}
