//go:build unix

package checks

import (
	"context"
	"encoding/json"
	"maps"
	"math/rand/v2"
	"os"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

const (
	parallel = 6 // so viele Messungen laufen höchstens zugleich
	longest  = 30 * time.Second
	late     = 10 * time.Minute
)

func init() {
	r := newRunner()
	feature.OnStart(r.loop)
	feature.OnConnected(func(ctx context.Context, h feature.Host) {
		r.ready.Do(func() { r.prepare(h) })
		r.mu.Lock()
		r.told, r.sendAgain = nil, time.Time{}
		r.mu.Unlock()
		r.wake()
	})
	feature.RegisterMessage("ConfigureChecks", func(_ context.Context, h feature.Host, args []json.RawMessage) {
		var setup Setup
		if len(args) == 0 || json.Unmarshal(args[0], &setup) != nil {
			logs.Warn("Checks", "Checks nicht übernommen: unverständliche Nachricht")
			return
		}
		r.ready.Do(func() { r.prepare(h) })
		r.configure(setup)
	})
	feature.RegisterAction("check", func(ctx context.Context, h feature.Host, q feature.Request) feature.Result {
		r.ready.Do(func() { r.prepare(h) })
		// Auf Checks wartet der Server vier Minuten statt der sonst üblichen 45 Sekunden.
		ctx, stop := context.WithTimeout(context.WithoutCancel(ctx), 230*time.Second)
		defer stop()
		switch q.Args["op"] {
		case "test":
			return r.test(ctx, q.Args)
		case "run":
			return r.runNow(ctx, q.Args["ids"])
		}
		return feature.Failed("Diesen Auftrag kennt der Agent nicht. Ist er aktuell?")
	})
}

// task ist eine laufende Messung, auf die auch mehrere warten können.
type task struct {
	done   chan struct{}
	result Result
}

func (t *task) finished() bool {
	select {
	case <-t.done:
		return true
	default:
		return false
	}
}

type entry struct {
	check   Check
	due     time.Time
	running *task
	live    *liveWindow
}

func (e *entry) busy() bool { return e.running != nil && !e.running.finished() }

type runner struct {
	mu          sync.Mutex
	entries     map[string]*entry
	offsets     []Offset
	configured  bool
	daily       map[string]time.Time // wann Checks mit Uhrzeit zuletzt liefen, damit das Gerät verpasste Läufe erkennt
	told        []sensorState
	sendAgain   time.Time
	configuring sync.Mutex
	sending     sync.Mutex
	awake       chan struct{}
	slots       chan struct{}
	ready       sync.Once
	host        feature.Host
	folder      string
	results     *store
	sensors     *sensorStore
}

func newRunner() *runner {
	return &runner{entries: map[string]*entry{}, daily: map[string]time.Time{}, awake: make(chan struct{}, 1), slots: make(chan struct{}, parallel)}
}

func (r *runner) prepare(h feature.Host) {
	r.host, r.folder = h, h.DataDir()
	r.results = &store{file: filepath.Join(r.folder, "check-results.jsonl")}
	r.sensors = &sensorStore{loaded: map[string]*loadedSensor{}, failed: map[string]failure{}, folder: filepath.Join(r.folder, "sensors"), version: h.Version(), download: h.Download, disk: diskOf, memory: memoryOf,
		key: func() string {
			// Der Schlüssel des eigenen Servers, der auch für Updates gilt.
			var state struct{ UpdatePublicKey string }
			sys.Load(filepath.Join(r.folder, "state.json"), &state)
			return state.UpdatePublicKey
		}}
	if exe, err := os.Executable(); err == nil {
		r.sensors.beside = filepath.Dir(exe)
	}
	r.results.load()
	r.restore()
}

func (r *runner) setupFile() string { return filepath.Join(r.folder, "checks.json") }
func (r *runner) dailyFile() string { return filepath.Join(r.folder, "checks-daily.json") }

// restore liest den Stand vor dem Neustart.
func (r *runner) restore() {
	var saved Setup
	if _, err := os.Stat(r.setupFile()); err != nil {
		return
	}
	if !sys.Load(r.setupFile(), &saved) {
		logs.Warn("Checks", "Gespeicherte Checks nicht lesbar")
		return
	}
	sys.Load(r.dailyFile(), &r.daily)
	if r.daily == nil {
		r.daily = map[string]time.Time{}
	}
	r.sensors.want(saved.Sensors)
	now := time.Now()
	// Nach dem Einschalten steht das Netz oft noch nicht. Etwas verteilt, damit nicht alle zugleich messen.
	r.apply(saved, func(c Check) time.Time {
		if len(c.DailyAt) > 0 && !(c.catchUp() && r.daily[c.Id].Before(last(now, c.DailyAt, saved.Offsets))) {
			return next(now, c.DailyAt, saved.Offsets)
		}
		return now.Add(time.Duration(15+rand.IntN(45)) * time.Second)
	})
}

// configure nimmt alle Checks dieses Geräts. Unveränderte behalten ihren Takt, neue und geänderte messen sofort.
func (r *runner) configure(setup Setup) {
	// Nacheinander: Kommen zwei Nachrichten kurz hintereinander, gilt am Ende die zweite.
	r.configuring.Lock()
	defer r.configuring.Unlock()
	for i := range setup.Checks {
		c := &setup.Checks[i]
		c.Id = strings.ToLower(c.Id)
		if c.Settings == nil {
			c.Settings = map[string]string{}
		}
		if c.Limits == nil {
			c.Limits = map[string]float64{}
		}
	}
	if setup.Checks == nil {
		setup.Checks = []Check{}
	}
	if setup.Sensors == nil {
		setup.Sensors = []Offer{}
	}
	r.sensors.want(setup.Sensors)
	r.apply(setup, func(Check) time.Time { return time.Now() })
	var err error
	if len(setup.Checks) == 0 {
		if err = os.Remove(r.setupFile()); os.IsNotExist(err) {
			err = nil
		}
	} else {
		err = sys.Save(r.setupFile(), setup)
	}
	if err != nil {
		logs.Warn("Checks", "Checks nicht gespeichert: %v", err)
	}
	r.wake()
}

func (r *runner) apply(setup Setup, first func(Check) time.Time) {
	r.mu.Lock()
	defer r.mu.Unlock()
	now := time.Now()
	moved := r.configured && !sameOffsets(r.offsets, setup.Offsets)
	r.offsets, r.configured = setup.Offsets, true
	wanted := map[string]bool{}
	before := len(r.entries)
	for _, c := range setup.Checks[:min(len(setup.Checks), maxPerAgent)] {
		if wanted[c.Id] {
			continue
		}
		wanted[c.Id] = true
		e := r.entries[c.Id]
		if e == nil {
			r.entries[c.Id] = &entry{check: c, due: first(c), live: &liveWindow{}}
			continue
		}
		if !e.check.measuresLike(c) {
			e.due, e.live = now, &liveWindow{}
		} else if moved && len(c.DailyAt) > 0 && e.due.After(now.Add(2*time.Minute)) {
			// Andere Zeitzone oder ein neues Jahr: Die Uhrzeit bleibt, der Zeitpunkt nicht. Was gleich ansteht, läuft noch.
			e.due = next(now, c.DailyAt, r.offsets)
		}
		e.check = c
	}
	maps.DeleteFunc(r.entries, func(id string, _ *entry) bool { return !wanted[id] })
	if before != len(r.entries) {
		logs.Info("Checks", "Dieses Gerät hat jetzt %d Checks", len(r.entries))
	}
}

func (r *runner) wake() {
	select {
	case r.awake <- struct{}{}:
	default:
	}
}

func (r *runner) loop(ctx context.Context, h feature.Host) {
	r.ready.Do(func() { r.prepare(h) })
	for ctx.Err() == nil {
		wait := time.Until(r.start(ctx))
		go r.flush()
		r.tell()
		// Höchstens 30 Sekunden am Stück: Nach dem Aufwachen oder einer umgestellten Uhr geht es so bald weiter.
		select {
		case <-ctx.Done():
		case <-r.awake:
		case <-time.After(min(max(wait, 100*time.Millisecond), longest)):
		}
	}
}

// start beginnt alles, was fällig ist, und sagt, wann es weitergeht.
func (r *runner) start(ctx context.Context) time.Time {
	r.mu.Lock()
	defer r.mu.Unlock()
	now := wallClock()
	soon := now.Add(longest)
	for _, e := range r.entries {
		if !e.due.After(now) {
			// Läuft die vorige Messung noch, fällt diese aus. Ebenso ein Lauf zur festen Uhrzeit, den das Gerät verschlafen hat und nicht nachholen soll.
			skip := len(e.check.DailyAt) > 0 && !e.check.catchUp() && now.Sub(e.due) > late
			if !skip && !e.busy() {
				if e.check.LiveSeconds == nil {
					e.running = r.measure(ctx, e.check, false)
				} else {
					e.running = r.measureLive(ctx, e.check, e.live)
				}
			}
			e.due = r.after(e, now)
		}
		if e.due.Before(soon) {
			soon = e.due
		}
	}
	return soon
}

// wallClock ohne die Laufzeituhr, denn die steht still, solange das Gerät schläft.
func wallClock() time.Time { return time.Now().Round(0) }

func (r *runner) after(e *entry, now time.Time) time.Time {
	if len(e.check.DailyAt) > 0 {
		return next(now, e.check.DailyAt, r.offsets)
	}
	return following(e.due, now, e.check.interval())
}

// following ist der nächste Termin im gleichen Takt. War das Gerät länger aus, wird nichts nachgeholt.
func following(due, now time.Time, interval time.Duration) time.Time {
	if t := due.Add(interval); t.After(now) && !t.After(now.Add(interval)) {
		return t
	}
	return now.Add(interval)
}

func (r *runner) measure(ctx context.Context, c Check, manual bool) *task {
	t := &task{done: make(chan struct{})}
	go func() {
		defer r.wake()
		defer close(t.done)
		sensor, problem := r.sensors.find(ctx, c.Sensor)
		t.result, _ = r.run(ctx, c, sensor, problem, manual)
		if ctx.Err() != nil {
			return // Der Agent hört gerade auf, das ist kein Ergebnis.
		}
		r.results.add(t.result)
		if len(c.DailyAt) > 0 {
			r.ranDaily(c.Id, t.result.AtUtc)
		}
	}()
	return t
}

// measureLive misst einmal im Live-Betrieb: gleich zeigen, für den Verlauf je Minute zusammenfassen.
func (r *runner) measureLive(ctx context.Context, c Check, window *liveWindow) *task {
	t := &task{done: make(chan struct{})}
	go func() {
		defer close(t.done)
		sensor, problem := r.sensors.find(ctx, c.Sensor)
		result, own := r.run(ctx, c, sensor, problem, false)
		t.result = result
		if ctx.Err() != nil {
			return
		}
		if r.host.Connected() {
			_ = r.host.Send("ReportLive", wireResult(result))
		}
		var m *manifest
		if sensor != nil {
			m = &sensor.manifest
		}
		// Eine Messung läuft erst los, wenn die vorige fertig ist, deshalb kommt hier nie jemand dazwischen.
		done := window.add(m, c, measured{result.AtUtc, Reading{result.Message, result.Values, own, result.Detail}, result.Status, result.DurationMs})
		for _, one := range done {
			r.results.add(one)
		}
		if len(done) > 0 {
			r.wake()
		}
	}()
	return t
}

// run misst und liefert dazu den Status, den der Sensor selbst meldet, also ohne Grenzwerte.
func (r *runner) run(ctx context.Context, c Check, sensor *loadedSensor, problem Reading, manual bool) (Result, Status) {
	r.slots <- struct{}{}
	defer func() { <-r.slots }()
	begun := time.Now()
	reading, status := problem, problem.Status
	if sensor != nil {
		reading, status = sensor.measure(ctx, c)
	}
	message := sys.Short(strings.TrimSpace(sys.Clean(reading.Message)), maxMessage)
	took := time.Since(begun).Milliseconds()
	logs.Debug("Checks", "Check %s: %d, %s (%d ms)", c.Name, status, message, took)
	if status == Unknown && sensor != nil && c.LiveSeconds == nil && ctx.Err() == nil {
		logs.Warn("Checks", "Check %s nicht ausgeführt: %s", c.Name, message)
	}
	return Result{CheckId: c.Id, AtUtc: begun.UTC().Round(0), Status: status, Message: message, Values: finite(reading.Values), DurationMs: int(took), Manual: manual, Detail: sys.Short(strings.TrimSpace(sys.Clean(reading.Detail)), maxDetail)}, reading.Status
}

func (r *runner) ranDaily(id string, at time.Time) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.daily[id] = at
	maps.DeleteFunc(r.daily, func(id string, _ time.Time) bool { e := r.entries[id]; return e == nil || len(e.check.DailyAt) == 0 })
	if err := sys.Save(r.dailyFile(), r.daily); err != nil {
		logs.Warn("Checks", "Letzter Lauf nicht gespeichert: %v", err)
	}
}

// ---- Verbindung ----

// tell meldet, mit welchen Sensoren das Gerät misst, aber nur wenn sich etwas geändert hat.
func (r *runner) tell() {
	if !r.host.Connected() {
		return
	}
	states := r.sensors.states()
	r.mu.Lock()
	defer r.mu.Unlock()
	if len(states) > 0 && !reflect.DeepEqual(states, r.told) && r.host.Send("ReportSensors", states) == nil {
		r.told = states
	}
}

func (r *runner) flush() {
	r.mu.Lock()
	wait := time.Now().Before(r.sendAgain)
	r.mu.Unlock()
	if wait || !r.host.Connected() || r.results.count() == 0 || !r.sending.TryLock() {
		return
	}
	defer r.sending.Unlock()
	for {
		list := r.results.next()
		if len(list) == 0 {
			return
		}
		wire := make([]wireResult, len(list))
		for i, one := range list {
			wire[i] = wireResult(*one)
		}
		if err := r.host.Invoke(nil, "ReportChecks", wire); err != nil {
			// Bleibt liegen und geht später hinaus.
			r.mu.Lock()
			r.sendAgain = time.Now().Add(time.Minute)
			r.mu.Unlock()
			logs.Debug("Checks", "Ergebnisse von Checks noch nicht gemeldet: %v", err)
			return
		}
		r.results.done(list)
	}
}

// ---- Aufträge ----

func (r *runner) test(ctx context.Context, args map[string]string) feature.Result {
	var c Check
	var o Offer
	if json.Unmarshal([]byte(args["check"]), &c) != nil || json.Unmarshal([]byte(args["sensor"]), &o) != nil || !sensorId.MatchString(o.Id) {
		return feature.Failed("Der Auftrag ist unvollständig.")
	}
	sensor, problem := r.sensors.get(ctx, o)
	if sensor == nil {
		return feature.Failed(strings.TrimSuffix(problem, ".") + ".")
	}
	result, _ := r.run(ctx, c, sensor, Reading{}, true)
	r.sensors.tidy()
	return feature.Answer("", []Result{result})
}

func (r *runner) runNow(ctx context.Context, ids string) feature.Result {
	wanted := map[string]bool{}
	for id := range strings.SplitSeq(ids, ",") {
		if id = strings.ToLower(strings.TrimSpace(id)); id != "" {
			wanted[id] = true
		}
	}
	var tasks []*task
	r.mu.Lock()
	now := wallClock()
	for _, id := range slices.Sorted(maps.Keys(r.entries)) {
		e := r.entries[id]
		if len(wanted) > 0 && !wanted[id] {
			continue
		}
		// Die Messung läuft auch weiter, wenn niemand mehr wartet.
		if e.check.LiveSeconds != nil {
			tasks = append(tasks, r.measure(context.WithoutCancel(ctx), e.check, true))
			continue
		}
		if !e.busy() { // Misst er gerade, zählt dieses Ergebnis.
			e.running = r.measure(context.WithoutCancel(ctx), e.check, true)
			if e.due = now.Add(e.check.interval()); len(e.check.DailyAt) > 0 {
				e.due = next(now, e.check.DailyAt, r.offsets)
			}
		}
		tasks = append(tasks, e.running)
	}
	r.mu.Unlock()
	if len(tasks) == 0 {
		return feature.Failed("Auf dem Gerät gibt es diesen Check nicht. Ist er eingeschaltet?")
	}
	list := make([]Result, len(tasks))
	for i, t := range tasks {
		select {
		case <-t.done:
			list[i] = t.result
		case <-ctx.Done():
			return feature.Failed("Die Messung läuft noch. Das Ergebnis erscheint gleich im Verlauf.")
		}
	}
	return feature.Answer("", list)
}
