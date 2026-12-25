//go:build unix

package people

import (
	"context"
	"path/filepath"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// Der Wächter schaltet das eigene Admin-Konto ab, solange es niemand braucht. Das macht der Agent allein: Die Zeit endet auch ohne Server und
// nach einem Neustart, und ohne Verbindung öffnet er das Konto nach der eingestellten Zeit selbst.

// state ist, was sich der Agent über das Konto merkt, nie das Kennwort. Die Datei hat denselben Aufbau wie beim .NET-Agent.
type state struct {
	Account, Identity string
	// Hide blendet das Konto bei der Windows-Anmeldung aus. Hier bewirkt es nur, dass Freigaben ein Ende haben.
	Hide, OnDemand bool
	OfflineMinutes int
	OpenUntil      *time.Time
	Offline        bool
	Events         []stateEvent
}

type stateEvent struct {
	Kind  string
	AtUtc time.Time
}

type access struct {
	Active  bool          `json:"active"`
	Hidden  bool          `json:"hidden"`
	Closing bool          `json:"closing"`
	Problem *string       `json:"problem"`
	Events  []accessEvent `json:"events"`
}

type accessEvent struct {
	Kind  string    `json:"kind"`
	AtUtc time.Time `json:"atUtc"`
}

const (
	keepEvery = 15 * time.Second
	maxOpen   = 24 * time.Hour
	maxEvents = 50
)

func stateFile() string { return filepath.Join(sys.DataDir(), "admin-access.json") }

func loadState() *state {
	var s state
	if !sys.Load(stateFile(), &s) || s.Account == "" {
		return nil
	}
	return &s
}

func (s state) save() error { return sys.Save(stateFile(), s) }

func (s state) restricted() bool { return s.Hide || s.OnDemand }

// decide: Soll das Konto jetzt benutzbar sein, und nur wegen der fehlenden Verbindung?
func (s state) decide(now time.Time, alone time.Duration) (open, offline bool) {
	if !s.restricted() {
		return true, false
	}
	// Liegt das Ende unmöglich weit weg, hat jemand die Uhr verstellt.
	chosen := s.OpenUntil != nil && s.OpenUntil.After(now) && s.OpenUntil.Sub(now) <= maxOpen
	lost := s.OfflineMinutes > 0 && alone >= time.Duration(s.OfflineMinutes)*time.Minute
	return chosen || lost, lost && !chosen
}

type applied struct {
	id     string
	active bool
}

type accountKeeper struct {
	// gate: Nur einer arbeitet am Konto. Alles darunter gehört dem, der es hält.
	gate    sync.Mutex
	applied *applied
	last    *access
	offline time.Duration
	wake    chan struct{}
	fresh   atomic.Bool
}

var keeper = &accountKeeper{wake: make(chan struct{}, 1)}

// connected: Nach jedem Verbinden geht der Stand noch einmal an den Server.
func (k *accountKeeper) connected() {
	k.fresh.Store(true)
	select {
	case k.wake <- struct{}{}:
	default:
	}
}

func (k *accountKeeper) run(ctx context.Context, h feature.Host) {
	tick := time.NewTicker(keepEvery)
	defer tick.Stop()
	var reported *access
	for last := time.Now(); ; {
		select {
		case <-ctx.Done():
			return
		case <-tick.C:
		case <-k.wake:
		}
		passed := time.Since(last)
		last = time.Now()
		on := h.Connected()
		if k.fresh.Swap(false) {
			reported = nil
		}
		k.gate.Lock()
		if on {
			k.offline = 0
		} else {
			// Schlief das Gerät, zählt das nicht als fehlende Verbindung: Nach dem Aufwachen braucht der Agent erst ein paar Sekunden.
			k.offline += min(passed, 2*keepEvery)
		}
		now := k.apply(ctx, false)
		own := loadState()
		k.gate.Unlock()
		if !on || now == nil || own == nil || len(own.Events) == 0 && reported != nil && same(*now, *reported) {
			continue
		}
		send := *now
		send.Events = []accessEvent{}
		for _, e := range own.Events {
			send.Events = append(send.Events, accessEvent(e))
		}
		if err := h.Invoke(nil, "ReportAdminAccess", send); err != nil {
			logs.Debug(source, "Stand nicht gemeldet: %v", err)
			continue
		}
		reported = now
		if sent := len(own.Events); sent > 0 {
			k.forget(own.Events)
		}
	}
}

// forget nimmt gemeldete Ereignisse heraus. Inzwischen können neue dazugekommen sein.
func (k *accountKeeper) forget(sent []stateEvent) {
	k.gate.Lock()
	defer k.gate.Unlock()
	own := loadState()
	if own == nil {
		return
	}
	var rest []stateEvent
	for _, e := range own.Events {
		known := false
		for _, s := range sent {
			known = known || s.Kind == e.Kind && s.AtUtc.Equal(e.AtUtc)
		}
		if !known {
			rest = append(rest, e)
		}
	}
	own.Events = rest
	if err := own.save(); err != nil {
		logs.Warn(source, "Stand nicht gespeichert: %v", err)
	}
}

func same(a, b access) bool {
	return a.Active == b.Active && a.Hidden == b.Hidden && a.Closing == b.Closing && sys.Val(a.Problem) == sys.Val(b.Problem)
}

// apply stellt den gewünschten Zustand her. Der Aufrufer hält gate. fresh: Am Konto wurde gerade etwas geändert, der alte Stand gilt nicht mehr.
func (k *accountKeeper) apply(ctx context.Context, fresh bool) *access {
	own := loadState()
	if own == nil {
		return nil
	}
	if fresh {
		k.applied = nil
	}
	now := time.Now().UTC()
	open, offline := own.decide(now, k.offline)
	want := applied{own.Identity, !own.OnDemand || open}
	problem := ""
	if k.applied == nil || *k.applied != want {
		// Wer gerade damit arbeitet, wird nicht ausgesperrt.
		if !open && loggedOn(ctx, own.Account) {
			k.last = &access{Active: true, Closing: true}
			return k.last
		}
		if problem = setAccess(ctx, own.Account, own.Identity, want.active); problem == "" {
			k.applied = &want
			logs.Info(source, "%s: %s%s", own.Account, map[bool]string{true: "eingeschaltet", false: "ausgeschaltet"}[want.active], map[bool]string{true: ", ohne Verbindung zum Server"}[offline])
		} else {
			logs.Warn(source, "%s nicht umgestellt: %s", own.Account, problem)
			got := access{Active: true}
			if k.last != nil {
				got.Active = k.last.Active
			}
			got.Problem = &problem
			k.last = &got
			return k.last
		}
	}
	note := func(kind string) { own.Events = append(own.Events, stateEvent{kind, now}) }
	over := own.OpenUntil != nil && !open
	switch {
	case offline && !own.Offline:
		note("offline.open")
	case !offline && own.Offline:
		note("offline.closed")
	case over:
		note("closed")
	}
	if offline != own.Offline || over {
		own.Offline = offline
		if !open {
			own.OpenUntil = nil
		}
		own.Events = own.Events[max(0, len(own.Events)-maxEvents):]
		if err := own.save(); err != nil {
			logs.Warn(source, "Stand nicht gespeichert: %v", err)
		}
	}
	k.last = &access{Active: want.active}
	return k.last
}

// Release: Der Agent geht vom Gerät. Danach kümmert sich niemand mehr um das Konto, also bleibt es benutzbar.
func Release(ctx context.Context) {
	keeper.gate.Lock()
	defer keeper.gate.Unlock()
	own := loadState()
	if own == nil || !own.restricted() {
		return
	}
	own.Hide, own.OnDemand, own.OpenUntil = false, false, nil
	if own.save() == nil {
		keeper.apply(ctx, true)
	}
}
