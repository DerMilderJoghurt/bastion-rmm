//go:build unix

package window

import (
	"path/filepath"
	"slices"
	"strconv"
	"sync"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// Bereich „Übersicht“ (ab 0.108.0): Ampel, Hinweise, Links, Problem melden, Neustart planen, Bitte nicht stören.

type (
	// homeData ist, was der Server zur Übersicht sagt (WindowHomeDto). Was nil ist, hat die IT ausgeschaltet.
	homeData struct {
		Lights  *[]homeLight `json:"lights"`
		Notes   *[]homeNote  `json:"notes"`
		Links   *[]homeLink  `json:"links"`
		Report  bool         `json:"report"`
		Photo   bool         `json:"photo"`
		Restart *homeRestart `json:"restart"`
		Quiet   bool         `json:"quiet"`
	}
	homeLight struct {
		Key   string     `json:"key"`
		State string     `json:"state"`
		Code  string     `json:"code"`
		Value *string    `json:"value"`
		At    *time.Time `json:"at"`
	}
	homeNote struct {
		Id      string    `json:"id"`
		Title   string    `json:"title"`
		Text    string    `json:"text"`
		Level   string    `json:"level"`
		FromUtc time.Time `json:"fromUtc"`
	}
	homeLink struct {
		Id    string `json:"id"`
		Label string `json:"label"`
		Url   string `json:"url"`
	}
	homeRestart struct {
		Planned *time.Time `json:"planned"`
		Mine    bool       `json:"mine"`
		Needed  bool       `json:"needed"`
	}
	// homeAnswer bekommt das Fenster. Bei „offline“ steht dabei der letzte bekannte Stand.
	homeAnswer struct {
		Ok    bool       `json:"ok"`
		Home  *homeData  `json:"home"`
		Quiet *time.Time `json:"quiet"`
		Error *string    `json:"error"`
	}
)

var homes = struct {
	sync.Mutex
	at   map[string]time.Time
	last map[string]*homeData
}{at: map[string]time.Time{}, last: map[string]*homeData{}}

// home fragt den Server. Ohne Verbindung gilt der letzte Stand.
func home(c caller) homeAnswer {
	if !shows(partHome) {
		return homeAnswer{Error: no("denied").Error}
	}
	homes.Lock()
	defer homes.Unlock()
	k := key(c.account)
	answer := func(h *homeData) homeAnswer {
		a := homeAnswer{Ok: true, Home: h}
		if h.Quiet {
			a.Quiet = quiet.until(c.account)
		}
		return a
	}
	last := homes.last[k]
	if last != nil && time.Since(homes.at[k]) < 5*time.Second {
		return answer(last)
	}
	if server := online(); server.Connected() {
		var h *homeData
		if err := server.Invoke(&h, "WindowHome", c.account); err != nil {
			logs.Warn(source, "Übersicht: Der Server antwortet nicht: %v", err)
		} else if h == nil {
			return homeAnswer{Error: no("denied").Error}
		} else {
			homes.at[k], homes.last[k] = time.Now(), h
			if !h.Quiet && quiet.until(c.account) != nil {
				quiet.set(c.account, 0)
			}
			return answer(h)
		}
	}
	if last == nil {
		return homeAnswer{Error: no("offline").Error}
	}
	a := answer(last)
	a.Error = no("offline").Error
	return a
}

// reportProblem: Die Nachricht steht schon im Chat, der Server hängt den Stand des Geräts an.
func reportProblem(c caller) result {
	return tellHome(c, "WindowReport", "Problem gemeldet", c.account)
}

// planRestart plant einen Neustart oder sagt ihn mit leerem Zeitpunkt ab. Was erlaubt ist, prüft der Server.
func planRestart(c caller, when string) result {
	if when == "" {
		return tellHome(c, "WindowRestart", "Neustart abgesagt", c.account, nil)
	}
	at, err := time.Parse(time.RFC3339, when)
	if err != nil {
		return no("denied")
	}
	return tellHome(c, "WindowRestart", "Neustart geplant", c.account, at.UTC().Format(time.RFC3339))
}

func tellHome(c caller, method, what string, args ...any) result {
	if !shows(partHome) {
		return no("denied")
	}
	server := online()
	if !server.Connected() {
		return no("offline")
	}
	var problem *string
	if err := server.Invoke(&problem, method, args...); err != nil {
		logs.Warn(source, "Übersicht: %s ging nicht: %v", what, err)
		return no("offline")
	}
	homes.Lock()
	delete(homes.at, key(c.account))
	homes.Unlock()
	if problem != nil {
		logs.Info(source, "Übersicht: %s, %s: %s", c.account, what, *problem)
		return no(*problem)
	}
	logs.Info(source, "Übersicht: %s, %s", c.account, what)
	return yes
}

func setQuiet(c caller, minutes string) result {
	n, err := strconv.Atoi(minutes)
	if h := home(c).Home; err != nil || n != 0 && !slices.Contains(quietChoices, n) || h == nil || !h.Quiet {
		return no("denied")
	}
	quiet.set(c.account, n)
	logs.Info(source, "Bitte nicht stören: %s, %d Minuten", c.account, n)
	return yes
}

// ---- Bitte nicht stören ----

// Es endet immer von selbst. Solange es läuft, geht keine Meldung zum Chat und keine Nachricht auf, die nicht dringend ist. Fernwartung fragt hier nicht nach.
var quietChoices = []int{60, 120, 240, 480}

type quietTimes struct {
	sync.Mutex
	loaded bool
	list   map[string]time.Time
}

var quiet = &quietTimes{}

func quietFile() string { return filepath.Join(sys.DataDir(), "quiet.json") }

func (q *quietTimes) load() {
	if !q.loaded {
		q.loaded = true
		sys.Load(quietFile(), &q.list)
	}
	if q.list == nil {
		q.list = map[string]time.Time{}
	}
}

func (q *quietTimes) until(account string) *time.Time {
	q.Lock()
	defer q.Unlock()
	q.load()
	at, now := q.list[key(account)], clock()
	if !at.After(now) || at.After(now.Add(9*time.Hour)) {
		return nil
	}
	return &at
}

func (q *quietTimes) set(account string, minutes int) {
	q.Lock()
	defer q.Unlock()
	q.load()
	delete(q.list, key(account))
	if minutes > 0 {
		q.list[key(account)] = clock().UTC().Add(time.Duration(minutes) * time.Minute)
	}
	if err := sys.Save(quietFile(), q.list); err != nil {
		logs.Warn(source, "Bitte nicht stören: %v", err)
	}
}
