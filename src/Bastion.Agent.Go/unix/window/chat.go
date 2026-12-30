//go:build unix

package window

import (
	"context"
	"fmt"
	"math"
	"slices"
	"strings"
	"sync"
	"time"
	"unicode"

	"bastion-agent/logs"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/tools"
)

// Chat mit dem Benutzer am Gerät. Die Nachrichten liegen auf dem Server. Hier stehen sie nur im Arbeitsspeicher, solange sie jemand ansehen kann,
// nie auf der Festplatte und nie im Log. Jeder Benutzer bekommt nur seine eigene Unterhaltung, wer fragt, sagt das Betriebssystem.

const (
	keepMessages = 200
	// again: „Später“ heißt nicht nie. Ohne Agent-Fenster käme der Benutzer sonst nicht mehr an die Nachricht heran.
	again       = 30 * time.Minute
	maxChatText = 2000
	fromUser    = "user"
	fromStaff   = "staff"
	fromAuto    = "auto"
)

type (
	room struct {
		Account     string `json:"account"`
		LastId      int64  `json:"lastId"`
		LastStaffId int64  `json:"lastStaffId"`
		ReadId      int64  `json:"readId"`
		StaffReadId int64  `json:"staffReadId"`
		CanAnswer   bool   `json:"canAnswer"`
	}
	chatConfig struct {
		Enabled   bool    `json:"enabled"`
		SelfWrite bool    `json:"selfWrite"`
		Provider  string  `json:"provider"`
		Company   string  `json:"company"`
		Color     string  `json:"color"`
		Logo      *string `json:"logo"`
		Rooms     []room  `json:"rooms"`
		FileMb    int     `json:"fileMb"`
	}
	chatFile struct {
		Id    string `json:"id"`
		Name  string `json:"name"`
		Size  int64  `json:"size"`
		Image bool   `json:"image"`
	}
	chatMessage struct {
		Id     int64     `json:"id"`
		Kind   string    `json:"kind"`
		Author string    `json:"author"`
		Text   string    `json:"text"`
		AtUtc  time.Time `json:"atUtc"`
		File   *chatFile `json:"file"`
	}
	chatPage struct {
		Room     room          `json:"room"`
		Messages []chatMessage `json:"messages"`
	}
	chatWritten struct {
		Ok    bool      `json:"ok"`
		Error *string   `json:"error"`
		Page  *chatPage `json:"page"`
	}
	typing struct {
		Account string   `json:"account"`
		Names   []string `json:"names"`
	}
	bubble struct {
		Id     int64     `json:"id"`
		Mine   bool      `json:"mine"`
		Auto   bool      `json:"auto"`
		Author string    `json:"author"`
		Text   string    `json:"text"`
		At     time.Time `json:"at"`
		File   *chatFile `json:"file"`
	}
	chatView struct {
		Provider string   `json:"provider"`
		CanWrite bool     `json:"canWrite"`
		Online   bool     `json:"online"`
		Loading  bool     `json:"loading"`
		Read     int64    `json:"read"`
		Messages []bubble `json:"messages"`
		Front    bool     `json:"front"`
		Typing   []string `json:"typing"`
		FileMb   int      `json:"fileMb"`
		Start    int64    `json:"start"` // Früheres ist gelöscht, 0 = noch nicht bekannt
		Draft    *bubble  `json:"draft"`
	}
	chatWake struct {
		Stamp string `json:"stamp"`
		Open  bool   `json:"open"`
	}
	chatNotice struct {
		Quit     bool   `json:"quit"`
		Id       int64  `json:"id"`
		Author   string `json:"author"`
		Provider string `json:"provider"`
		Text     string `json:"text"`
		Count    int    `json:"count"`
		Company  string `json:"company"`
		Color    string `json:"color"`
		LogoId   string `json:"logoId"`
	}
)

type talk struct {
	state    room
	messages []chatMessage
	// first: erste Nachricht seit dem ersten Laden, 0 = noch keine da.
	first   int64
	loading bool
	// watched: So lange sieht vermutlich noch ein Fenster zu. Neues wird dann sofort geladen.
	watched     time.Time
	typing      []string
	typingUntil time.Time
	// later: Bis hier hat der Benutzer „Später“ gesagt.
	later      int64
	laterUntil time.Time
	delivered  int64
	// next: Nach einem Fehler nicht gleich wieder fragen.
	next time.Time
}

func (t *talk) last() int64 {
	if n := len(t.messages); n > 0 {
		return t.messages[n-1].Id
	}
	return 0
}

type draft struct {
	notice notice
	until  time.Time
}

type chatRooms struct {
	sync.Mutex
	config *chatConfig
	rooms  map[string]*talk
	// Wann sich ein Fenster zuletzt gemeldet hat, je Benutzer.
	views, active, notices, panels, typed, front map[uint32]time.Time
	// drafts sind Nachrichten, auf die jemand gerade antworten will, je Konto.
	drafts map[string]draft
	news   pulse
}

func newChat() *chatRooms {
	m := func() map[uint32]time.Time { return map[uint32]time.Time{} }
	return &chatRooms{rooms: map[string]*talk{}, views: m(), active: m(), notices: m(), panels: m(), typed: m(), front: m(), drafts: map[string]draft{}}
}

var chat = newChat()

func (c *chatRooms) on() bool { return c.config != nil && c.config.Enabled }

func (c *chatRooms) enabled() bool {
	c.Lock()
	defer c.Unlock()
	return c.on()
}

func (c *chatRooms) configure(config chatConfig) {
	c.Lock()
	defer c.Unlock()
	c.config = &config
	keep := map[string]bool{}
	if config.Enabled {
		for _, r := range config.Rooms {
			keep[key(r.Account)] = true
		}
	}
	for k := range c.rooms {
		if !keep[k] {
			delete(c.rooms, k)
		}
	}
	if config.Enabled {
		for _, r := range config.Rooms {
			c.update(r)
		}
	}
	for _, t := range c.rooms {
		t.typing = nil
	}
	c.news.beat()
}

func (c *chatRooms) changed(r room) {
	c.Lock()
	defer c.Unlock()
	if !c.on() {
		return
	}
	t := c.update(r)
	// Auch die Meldung neben der Uhr braucht gleich den Text.
	if clock().Before(t.watched) || c.wanted(t) {
		c.fetch(r.Account, t)
	}
	c.news.beat()
}

// typing nennt die Techniker, die gerade schreiben. Der Server meldet auch das Ende; geht das verloren, endet die Anzeige von selbst.
func (c *chatRooms) typing(now typing) {
	c.Lock()
	defer c.Unlock()
	t := c.rooms[key(now.Account)]
	if !c.on() || t == nil {
		return
	}
	t.typing, t.typingUntil = now.Names[:min(len(now.Names), 5)], clock().Add(time.Minute)
	c.news.beat()
}

func (c *chatRooms) update(r room) *talk {
	t := c.rooms[key(r.Account)]
	if t == nil {
		t = &talk{}
		c.rooms[key(r.Account)] = t
	}
	// Was hier schon gelesen ist, weiß der Server vielleicht noch nicht.
	r.ReadId, r.LastId, r.LastStaffId = max(r.ReadId, t.state.ReadId), max(r.LastId, t.state.LastId), max(r.LastStaffId, t.state.LastStaffId)
	t.state, t.next = r, time.Time{}
	return t
}

// ---- Bescheid geben, sobald sich etwas tut ----

const longestWait = 25 * time.Second

// wait antwortet erst, wenn sich etwas getan hat, spätestens nach einer halben Minute. stamp ist der Stand, den das Fenster schon kennt, panel
// das Fenster aus dem Tray: Es kann sich auf Wunsch der Meldung zeigen.
func (c *chatRooms) wait(ctx context.Context, who caller, stamp string, panel bool, longest time.Duration) (chatWake, error) {
	until := clock().Add(longest)
	for {
		c.Lock()
		now := clock()
		if panel {
			c.panels[who.key] = until
		}
		t := c.rooms[key(who.account)]
		if t != nil {
			t.watched = now.Add(30 * time.Second)
		}
		at, open := c.stamp(t, who.account), panel && c.wished(who.key)
		left := until.Sub(now)
		if open || at != stamp || left <= 0 {
			if panel {
				c.panels[who.key] = now
			}
			c.Unlock()
			return chatWake{at, open}, nil
		}
		next := c.news.next()
		c.Unlock()
		select {
		case <-ctx.Done():
			return chatWake{}, ctx.Err()
		case <-next:
		case <-time.After(left):
		}
	}
}

// wished: Will der Benutzer das Fenster sehen? Gilt einmal und nicht ewig, falls es sich nie gemeldet hat.
func (c *chatRooms) wished(who uint32) bool {
	at, ok := c.front[who]
	delete(c.front, who)
	return ok && clock().Sub(at) < 2*time.Minute
}

func (c *chatRooms) stamp(t *talk, account string) string {
	text := ""
	if n := c.draftOf(account); n != nil {
		text = n.Id
	}
	if t == nil {
		return fmt.Sprintf("%s%t-%t", text, c.config != nil && c.config.Enabled, c.config != nil && c.config.SelfWrite)
	}
	names := strings.Join(typingIn(t), "\n")
	return fmt.Sprintf("%s%d-%d-%d-%d-%t-%t-%s", text, t.last(), t.state.StaffReadId, t.state.ReadId, t.state.LastId, t.state.CanAnswer, t.loading, idOf(&names))
}

func typingIn(t *talk) []string {
	if t == nil || clock().After(t.typingUntil) {
		return []string{}
	}
	return sys.List(t.typing)
}

// shows: Gehört „Chat“ in das Agent-Fenster dieses Benutzers?
func (c *chatRooms) shows(account string, window bool) bool {
	c.Lock()
	defer c.Unlock()
	return c.on() && (c.config.SelfWrite && window || c.rooms[key(account)] != nil || c.draftOf(account) != nil)
}

func (c *chatRooms) draftOf(account string) *notice {
	if d, ok := c.drafts[key(account)]; ok && clock().Before(d.until) {
		return &d.notice
	}
	return nil
}

func (c *chatRooms) unread(account string) int {
	c.Lock()
	defer c.Unlock()
	t := c.rooms[key(account)]
	if t == nil || t.state.LastStaffId <= t.state.ReadId {
		return 0
	}
	n := 0
	for _, m := range t.messages {
		if m.Kind == fromStaff && m.Id > t.state.ReadId {
			n++
		}
	}
	return max(1, n)
}

// look sind die Angaben zur Firma.
func (c *chatRooms) look() (company, color string, logo *string) {
	c.Lock()
	defer c.Unlock()
	if c.config == nil {
		return "", "", nil
	}
	return c.config.Company, c.config.Color, c.config.Logo
}

func (c *chatRooms) canWrite(account string, window bool) bool {
	t := c.rooms[key(account)]
	return c.on() && (c.config.SelfWrite && window || t != nil && t.state.CanAnswer || c.draftOf(account) != nil)
}

// reply ist „Antworten“ auf eine Nachricht: Der Chat zeigt sie und wartet auf den Text. Schreibt der Benutzer nichts, entsteht auch keine
// Unterhaltung.
func (c *chatRooms) reply(who caller, n notice, window bool) result {
	c.Lock()
	if !c.on() {
		c.Unlock()
		return no("denied")
	}
	c.drafts[key(who.account)] = draft{n, clock().Add(time.Hour)}
	c.news.beat()
	c.Unlock()
	return c.open(who, window)
}

// startReply: Gehört zur nächsten Nachricht eine, auf die sie antwortet, legt der Server sie vorher in die Unterhaltung.
func (c *chatRooms) startReply(server server, who caller, name string) (problem string, err error) {
	c.Lock()
	n := c.draftOf(who.account)
	c.Unlock()
	if n == nil {
		return "", nil
	}
	var ok bool
	if err := server.Invoke(&ok, "NoticeReply", n.Id, who.account, name); err != nil {
		return "", err
	}
	c.Lock()
	defer c.Unlock()
	if d := c.drafts[key(who.account)]; d.notice.Id == n.Id {
		delete(c.drafts, key(who.account))
	}
	if !ok {
		return "denied", nil
	}
	return "", nil
}

// view: Ein offenes Fenster fragt nach Neuem. Solange es dabei im Vordergrund ist, kommt keine Meldung.
func (c *chatRooms) view(who caller, after int64, window, front bool) *chatView {
	c.Lock()
	defer c.Unlock()
	if !c.on() {
		return nil
	}
	c.views[who.key] = clock()
	if front {
		c.active[who.key] = clock()
	}
	v := &chatView{Provider: c.config.Provider, CanWrite: c.canWrite(who.account, window), Online: online().Connected(), Messages: []bubble{}, Typing: []string{}, Start: math.MaxInt64}
	if t := c.rooms[key(who.account)]; t != nil {
		t.watched = clock().Add(5 * time.Second)
		c.fetch(who.account, t)
		v.Loading, v.Read, v.Typing, v.Start = t.loading, t.state.StaffReadId, typingIn(t), t.first
		for _, m := range t.messages {
			if m.Id > after {
				v.Messages = append(v.Messages, bubble{m.Id, m.Kind == fromUser, m.Kind == fromAuto, m.Author, m.Text, m.AtUtc, m.File})
			}
		}
	}
	v.Front = !window && c.wished(who.key)
	if v.CanWrite {
		v.FileMb = c.config.FileMb
	}
	if n := c.draftOf(who.account); n != nil {
		v.Draft = &bubble{Author: n.Author, Text: n.Title + "\n" + n.Text, At: n.AtUtc}
	}
	return v
}

func (c *chatRooms) fetch(account string, t *talk) {
	server := online()
	if t.loading || t.state.LastId <= t.last() || !server.Connected() || clock().Before(t.next) {
		return
	}
	t.loading = true
	after := t.last()
	go func() {
		var page *chatPage
		if err := server.Invoke(&page, "ChatMessages", account, after); err != nil {
			logs.Debug("Chat", "Chat nicht geladen: %v", err)
			page = nil
		}
		c.Lock()
		defer c.Unlock()
		t.loading = false
		if page != nil {
			c.add(t, *page)
		}
		if page == nil || len(page.Messages) == 0 {
			t.next = clock().Add(10 * time.Second)
		}
		c.news.beat()
	}()
}

func (c *chatRooms) add(t *talk, page chatPage) {
	last := t.last()
	for _, m := range page.Messages {
		if m.Id > last {
			t.messages = append(t.messages, m)
		}
	}
	if t.first == 0 && len(t.messages) > 0 {
		t.first = t.messages[0].Id
	}
	if n := len(t.messages); n > keepMessages {
		t.messages = slices.Clone(t.messages[n-keepMessages:])
	}
	if c.rooms[key(page.Room.Account)] == t {
		c.update(page.Room)
	}
}

// written übernimmt die Antwort des Servers auf eine Nachricht des Benutzers.
func (c *chatRooms) written(who caller, r chatWritten) result {
	if r.Page != nil {
		c.Lock()
		t := c.rooms[key(who.account)]
		if t == nil {
			t = &talk{}
			c.rooms[key(who.account)] = t
		}
		c.add(t, *r.Page)
		c.news.beat()
		c.Unlock()
	}
	return result{r.Ok, r.Error}
}

// seen: Das Fenster zeigt alles bis zu dieser Nachricht.
func (c *chatRooms) seen(who caller, id int64, read bool) {
	c.Lock()
	t := c.rooms[key(who.account)]
	if t == nil {
		c.Unlock()
		return
	}
	id = min(id, t.state.LastId)
	if read && id <= t.state.ReadId || !read && id <= max(t.delivered, t.state.ReadId) {
		c.Unlock()
		return
	}
	t.delivered = max(t.delivered, id)
	if read {
		t.state.ReadId = id
	}
	c.Unlock()
	if server := online(); server.Connected() {
		go func() {
			if err := server.Invoke(nil, "ChatSeen", who.account, id, read); err != nil {
				logs.Debug("Chat", "Lesestand nicht gemeldet: %v", err)
			}
		}()
	}
}

// cleanChat ist die Nachricht ohne Steuerzeichen und Leerraum am Rand, leer = nichts übrig oder zu lang.
func cleanChat(text string) string {
	if utf16Len(text) > maxChatText*2 {
		return ""
	}
	text = strings.NewReplacer("\r\n", "\n", "\r", "\n", "\t", " ").Replace(text)
	text = strings.TrimSpace(strings.Map(func(r rune) rune {
		if r != '\n' && unicode.IsControl(r) {
			return -1
		}
		return r
	}, text))
	if utf16Len(text) > maxChatText {
		return ""
	}
	return text
}

// utf16Len zählt wie der Server.
func utf16Len(s string) (n int) {
	for _, r := range s {
		if n++; r > 0xFFFF {
			n++
		}
	}
	return n
}

// send schickt eine Nachricht. id kommt vom Fenster: Geht derselbe Text noch einmal hinaus, weil die Antwort verloren ging, steht er trotzdem
// nur einmal da.
func (c *chatRooms) send(ctx context.Context, who caller, id, text string, window bool) result {
	clean := cleanChat(text)
	if clean == "" || !isId(id) {
		return no("denied")
	}
	c.Lock()
	allowed := c.canWrite(who.account, window)
	c.Unlock()
	if !allowed {
		return no("denied")
	}
	server := online()
	if !server.Connected() {
		return no("offline")
	}
	full := name(ctx, who.account)
	problem, err := c.startReply(server, who, full)
	if problem != "" {
		return no(problem)
	}
	var r chatWritten
	if err == nil {
		err = server.Invoke(&r, "ChatWrite", who.account, full, id, clean)
	}
	if err != nil {
		logs.Debug("Chat", "Nachricht nicht gesendet: %v", err)
		return no("offline")
	}
	return c.written(who, r)
}

// userTypes: Der Benutzer schreibt gerade. Mehr als alle zwei Sekunden braucht das niemand zu wissen.
func (c *chatRooms) userTypes(who caller, window bool) result {
	c.Lock()
	now := clock()
	if last, ok := c.typed[who.key]; !c.canWrite(who.account, window) || ok && now.Sub(last) < 2*time.Second {
		c.Unlock()
		return yes
	}
	c.typed[who.key] = now
	c.Unlock()
	if server := online(); server.Connected() {
		go func() { _ = server.Invoke(nil, "ChatTyping", who.account) }()
	}
	return yes
}

// ---- Meldung neben der Uhr ----

func (c *chatRooms) recent(seen map[uint32]time.Time, who uint32) bool {
	at, ok := seen[who]
	return ok && clock().Sub(at) < alive
}

func (c *chatRooms) notice(who caller) chatNotice {
	c.Lock()
	t := c.rooms[key(who.account)]
	if !c.on() || t == nil || !c.wanted(t) || c.recent(c.active, who.key) {
		delete(c.notices, who.key)
		c.Unlock()
		return chatNotice{Quit: true}
	}
	c.notices[who.key] = clock()
	c.fetch(who.account, t)
	n := chatNotice{Provider: c.config.Provider}
	for _, m := range t.messages {
		if m.Kind == fromStaff && m.Id > c.known(t) {
			n.Id, n.Author, n.Text = m.Id, m.Author, m.Text
			n.Count++
		}
	}
	if n.Count > 0 { // Sonst kommt der Text gleich, bis dahin wartet das Fenster unsichtbar.
		if text := []rune(n.Text); len(text) > 300 {
			n.Text = string(text[:300]) + "…"
		}
		n.Company, n.Color, n.LogoId = c.config.Company, c.config.Color, idOf(c.config.Logo)
	}
	c.Unlock()
	if n.Count > 0 {
		c.seen(who, n.Id, false)
	}
	return n
}

// open ist „Antworten“ in der Meldung: Das Agent-Fenster aus dem Tray zeigt sich mit dem Bereich „Chat“. Läuft es gerade nicht, startet die
// Meldung es („panel“), der Wunsch bleibt so lange stehen. Ist das Agent-Fenster ausgeschaltet, gibt es dafür ein eigenes („closed“).
func (c *chatRooms) open(who caller, window bool) result {
	c.Lock()
	defer c.Unlock()
	if window {
		c.front[who.key] = clock()
		c.news.beat()
		if c.recent(c.panels, who.key) {
			return yes
		}
		return no("panel")
	}
	if !c.recent(c.views, who.key) {
		return no("closed")
	}
	c.front[who.key] = clock()
	return yes
}

func (c *chatRooms) later(who caller, id int64) result {
	c.Lock()
	defer c.Unlock()
	if t := c.rooms[key(who.account)]; t != nil {
		t.later, t.laterUntil = max(t.later, min(id, t.state.LastId)), clock().Add(again)
	}
	return yes
}

// known: Bis hier braucht es keine Meldung.
func (c *chatRooms) known(t *talk) int64 {
	if clock().Before(t.laterUntil) {
		return max(t.state.ReadId, t.later)
	}
	return t.state.ReadId
}

func (c *chatRooms) wanted(t *talk) bool { return t.state.LastStaffId > c.known(t) }

// needsNotice: Wartet auf diesen Benutzer eine Nachricht, von der er noch nichts weiß?
func (c *chatRooms) needsNotice(account string, who uint32) bool {
	if quiet.until(account) != nil {
		return false
	}
	c.Lock()
	defer c.Unlock()
	t := c.rooms[key(account)]
	return c.on() && t != nil && c.wanted(t) && !c.recent(c.active, who) && !c.recent(c.notices, who)
}

func (c *chatRooms) anyWaiting() (<-chan struct{}, bool) {
	c.Lock()
	defer c.Unlock()
	any := false
	for _, t := range c.rooms {
		any = any || c.wanted(t)
	}
	return c.news.next(), any && c.on()
}

// chatLoop meldet eine neue Nachricht neben der Uhr des Benutzers, auch wenn das Agent-Fenster ausgeschaltet ist. Die Meldung beendet sich selbst.
func chatLoop(ctx context.Context) {
	started := map[uint32]time.Time{}
	for ctx.Err() == nil {
		next, any := chat.anyWaiting()
		if any {
			if tool := tools.ConnectAt(1, 12, 0); tool != "" {
				if u := who(ctx); u != nil && chat.needsNotice(u.Account, u.Key) && clock().Sub(started[u.Key]) > 8*time.Second {
					started[u.Key] = clock()
					if err := start(*u, tool, "chat"); err != nil {
						logs.Info("Chat", "Meldung zum Chat nicht gestartet: %v", err)
					}
				}
			}
		}
		select {
		case <-ctx.Done():
		case <-next:
		case <-time.After(time.Second):
		}
	}
}
