//go:build unix

package pkgs

import (
	"context"
	"errors"
	"fmt"
	"os"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/report"
	"bastion-agent/unix/sys"
)

// Warteschlange für alles, was Programme und Updates installiert oder entfernt. Immer eins nach dem anderen, denn die
// Paketverwaltungen vertragen keine parallelen Läufe. Vor jedem Start prüft sie, ob am Gerät etwas anderes installiert,
// und wartet dann. Was wartet, übersteht einen Neustart.

const (
	maxFinished = 10
	maxWaiting  = 100
	maxOutput   = 12_000
	maxAttempts = 10
	// patience: So lange wartet die Schlange auf fremde Installationen. Danach hängt dort vermutlich etwas.
	patience = 2 * time.Hour

	opInstall   = "appinstall"
	opUpgrade   = "appupgrade"
	opUninstall = "appuninstall"
	opReinstall = "appreinstall"
	opRemove    = "uninstall" // aus dem Reiter „Software“
)

var errRemoved = errors.New("aus der Warteschlange entfernt")

// job ist ein Eintrag. Alles außer log und args ist durch jobs.mu geschützt.
type job struct {
	Job
	// args stehen so da, wie der Server den Auftrag geschickt hat.
	args map[string]string
	log  *sys.Output
	// begun: hat schon begonnen und wartet nur auf den nächsten Versuch.
	begun bool
	// gone: Beim Neuinstallieren ist das alte Programm weg, das neue noch nicht da. Ab hier lässt sich der Eintrag nicht mehr herausnehmen.
	gone    bool
	removed context.Context
	remove  context.CancelFunc
}

func (j *job) over() bool  { return j.Status == "ok" || j.Status == "failed" }
func (j *job) open() bool  { return j.Status == "queued" || j.Status == "running" }
func (j *job) key() string { return j.Manager + ":" + j.Package }

// single: ein einzelnes Paket einer Paketverwaltung.
func single(op string) bool {
	return op == opInstall || op == opUpgrade || op == opUninstall || op == opReinstall
}

func newJob(id, op, name string, args map[string]string) *job {
	j := &job{Job: Job{Id: id, Op: op, Name: name, RunAs: "system", Status: "queued", StartedUtc: time.Now().UTC(), Items: []string{}}, args: args, log: sys.NewOutput(maxOutput)}
	j.removed, j.remove = context.WithCancel(context.Background())
	key := args["id"]
	if single(op) {
		j.Manager, j.Package, _ = strings.Cut(key, ":")
		j.Name, j.Items, j.Version = or(name, j.Package), []string{key}, sys.Str(args["version"])
		return j
	}
	switch list := split(args["ids"]); {
	case len(list) > 0:
		j.Items = list
	case key != "":
		j.Items = []string{key}
	case op == "install":
		j.Items = nil // alle verfügbaren
	}
	if len(j.Items) == 1 {
		j.Package = j.Items[0]
	}
	return j
}

type jobs struct {
	mu      sync.Mutex
	list    []*job // der neueste vorn
	pumping bool
	paused  bool
	blocked time.Time
	changes chan struct{} // geschlossen und ersetzt bei jeder Änderung
	file    func() string
	disk    sync.Mutex
	loaded  bool

	// done meldet das Ergebnis jedes Auftrags, upgraded jede fertige Aktualisierung (problem leer = geklappt), idle läuft,
	// wenn alles abgearbeitet ist. execute erledigt, was kein einzelnes Paket ist.
	done     func(id, problem string)
	upgraded func(id, name, problem string)
	idle     func()
	execute  func(ctx context.Context, j *job) string
	// foreign nennt, was am Gerät sonst gerade installiert, leer = nichts.
	foreign func(ctx context.Context) string
	// pause bis zum nächsten Blick auf fremde Installationen (0) und bis zum nächsten Versuch.
	pause func(attempt int) time.Duration
	plan  func(ctx context.Context, id string, clean bool, folder string) (*reinstallPlan, error)
}

func newJobs() *jobs {
	return &jobs{changes: make(chan struct{}), file: inData("install-queue.json"), foreign: foreignInstall, plan: planReinstall,
		done: func(string, string) {}, upgraded: func(string, string, string) {}, idle: func() {}, pause: func(attempt int) time.Duration {
			if attempt == 0 {
				return 10 * time.Second
			}
			return time.Duration(min(300, 30*attempt)) * time.Second
		}}
}

func (q *jobs) busy() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	return slices.ContainsFunc(q.list, (*job).open)
}

func (q *jobs) snapshot(output bool) []Job {
	q.mu.Lock()
	defer q.mu.Unlock()
	list, place := make([]Job, len(q.list)), 0
	for i := len(q.list) - 1; i >= 0; i-- {
		x := q.list[i]
		list[i] = x.Job
		list[i].Missing = x.gone && x.Status == "failed"
		if x.Status == "queued" {
			place++
			list[i].Place = place
		}
		if output {
			list[i].Output = x.log.String()
		}
	}
	return list
}

func (q *jobs) changed() {
	q.mu.Lock()
	close(q.changes)
	q.changes = make(chan struct{})
	q.mu.Unlock()
}

// watch schickt den Stand ohne Ausgaben, sobald sich etwas ändert, bis ctx endet oder send scheitert.
func (q *jobs) watch(ctx context.Context, send func([]Job) error) {
	last := ""
	for ctx.Err() == nil {
		q.mu.Lock()
		next := q.changes
		q.mu.Unlock()
		if now := q.snapshot(false); sys.JSON(now) != last {
			if send(now) != nil {
				return
			}
			last = sys.JSON(now)
		}
		select {
		case <-ctx.Done():
			return
		case <-next:
		}
		// Mehrere Klicks hintereinander gehen zusammen raus.
		sleep(ctx, 250*time.Millisecond)
	}
}

func sleep(ctx context.Context, d time.Duration) {
	select {
	case <-ctx.Done():
	case <-time.After(d):
	}
}

// ---------- Einreihen und entfernen ----------

func (q *jobs) dismiss(id string) bool {
	q.mu.Lock()
	before := len(q.list)
	q.list = slices.DeleteFunc(q.list, func(x *job) bool { return x.Id == id && x.over() })
	gone := len(q.list) < before
	q.mu.Unlock()
	if gone {
		q.changed()
	}
	return gone
}

// cancel nimmt einen wartenden Eintrag heraus. Was schon installiert, lässt sich nicht gefahrlos abbrechen.
func (q *jobs) cancel(id string) bool {
	q.mu.Lock()
	i := slices.IndexFunc(q.list, func(x *job) bool { return x.Id == id && x.Status == "queued" })
	if i < 0 {
		q.mu.Unlock()
		return false
	}
	x := q.list[i]
	q.list, x.Status = slices.Delete(q.list, i, i+1), "removed"
	q.mu.Unlock()
	x.remove()
	q.save()
	q.changed()
	q.done(id, "Aus der Warteschlange entfernt.")
	return true
}

func kindOf(op string) string {
	switch op {
	case opUpgrade, "install", "extra":
		return "upgrade"
	case opUninstall, opRemove:
		return "uninstall"
	}
	return op
}

// covers: Tut der wartende oder laufende Eintrag schon dasselbe?
func covers(known *job, op string, items []string) bool {
	if kindOf(known.Op) != kindOf(op) {
		return false
	}
	// „Alle“ meint nur, was unter „Verfügbare Updates“ steht, nicht die weiteren Quellen.
	if known.Items == nil {
		return op != "extra"
	}
	if items == nil {
		return false
	}
	if len(items) == 0 {
		return known.Op == op
	}
	return !slices.ContainsFunc(items, func(i string) bool {
		return !slices.ContainsFunc(known.Items, func(k string) bool { return strings.EqualFold(k, i) })
	})
}

// left sind die Kennungen, um die sich noch kein wartender oder laufender Eintrag kümmert.
func (q *jobs) left(op string, items []string) []string {
	q.mu.Lock()
	defer q.mu.Unlock()
	return slices.DeleteFunc(slices.Clone(items), func(i string) bool {
		return slices.ContainsFunc(q.list, func(x *job) bool { return x.open() && covers(x, op, []string{i}) })
	})
}

// add reiht einen Auftrag ein. Ohne Kennung in der Antwort ging es nicht.
func (q *jobs) add(op, name string, args map[string]string) (id, text string) {
	x := newJob(sys.NewId(), op, name, args)
	q.mu.Lock()
	open := 0
	for _, k := range q.list {
		if !k.open() {
			continue
		}
		open++
		if covers(k, x.Op, x.Items) {
			defer q.mu.Unlock()
			if k.Status == "running" {
				return k.Id, "Das läuft auf diesem Gerät schon."
			}
			return k.Id, "Das steht auf diesem Gerät schon in der Warteschlange."
		}
	}
	if open >= maxWaiting {
		q.mu.Unlock()
		return "", fmt.Sprintf("In der Warteschlange des Geräts stehen schon %d Einträge.", maxWaiting)
	}
	q.list = append([]*job{x}, q.list...)
	q.trim()
	place := 0
	if open > 0 {
		for _, k := range q.list {
			if k.Status == "queued" {
				place++
			}
		}
	}
	q.mu.Unlock()
	q.save()
	q.changed()
	q.pump()
	if place > 0 {
		return x.Id, fmt.Sprintf("In die Warteschlange eingereiht, Platz %d.", place)
	}
	switch op {
	case opInstall:
		return x.Id, "Installation gestartet."
	case opUpgrade:
		return x.Id, "Aktualisierung gestartet."
	case opReinstall:
		return x.Id, "Neuinstallation gestartet."
	case opUninstall, opRemove:
		return x.Id, "Deinstallation gestartet."
	}
	return x.Id, "Gestartet. Das kann eine Weile dauern."
}

// trim wirft alte fertige Einträge weg; mu ist gehalten.
func (q *jobs) trim() {
	over := 0
	q.list = slices.DeleteFunc(q.list, func(x *job) bool {
		if x.over() {
			over++
		}
		return x.over() && over > maxFinished
	})
}

// ---------- Neustart ----------

// saved steht in derselben Form da wie beim .NET-Agent, damit nach dem Umstieg nichts verloren geht.
type saved struct {
	Id, Op, Name   string
	Started, Extra bool
	Args           map[string]string
	Gone           bool
}

func (q *jobs) save() {
	q.disk.Lock()
	defer q.disk.Unlock()
	list := []saved{}
	q.mu.Lock()
	for _, x := range slices.Backward(q.list) {
		if !x.open() {
			continue
		}
		s := saved{Id: x.Id, Op: x.Op, Name: x.Name, Started: x.Status == "running" || x.begun, Extra: strings.TrimSpace(x.args["extra"]) != "", Args: map[string]string{}, Gone: x.gone}
		for k, v := range x.args {
			// Weitere Parameter können Lizenzschlüssel enthalten und stehen deshalb nie auf der Platte.
			if k != "extra" {
				s.Args[k] = v
			}
		}
		list = append(list, s)
	}
	q.mu.Unlock()
	if len(list) == 0 {
		_ = os.Remove(q.file())
		return
	}
	_ = sys.Save(q.file(), list)
}

// restore holt nach einem Neustart zurück, was noch wartete. Was gerade lief, hat vielleicht gewirkt und beginnt nicht von vorn.
func (q *jobs) restore() {
	q.mu.Lock()
	again := q.loaded
	q.loaded = true
	q.mu.Unlock()
	var list []saved
	if again || !sys.Load(q.file(), &list) {
		return
	}
	// In der Liste steht der neueste Auftrag vorn, in der Datei der älteste.
	for _, s := range slices.Backward(list) {
		op, problem := s.Op, ""
		switch {
		case s.Gone:
			// Zwischen Deinstallieren und Installieren unterbrochen: Das Programm fehlt, der zweite Teil muss noch laufen.
			op = opInstall
		case s.Started:
			problem = "Dabei wurde das Gerät oder der Agent neu gestartet. Ob es gewirkt hat, zeigt die Liste nach der nächsten Suche."
		case s.Extra:
			problem = "Das Gerät wurde neu gestartet. Weitere Parameter merkt sich Bastion nicht, bitte noch einmal starten."
		}
		if s.Args == nil {
			s.Args = map[string]string{}
		}
		x := newJob(s.Id, op, s.Name, s.Args)
		if problem != "" {
			x.Status, x.Message, x.FinishedUtc = "failed", &problem, sys.Ptr(time.Now().UTC())
		}
		q.mu.Lock()
		if slices.ContainsFunc(q.list, func(k *job) bool { return k.Id == s.Id }) {
			q.mu.Unlock()
			continue
		}
		// Was inzwischen neu dazukam, steht weiter hinten in der Reihe und damit weiter vorn in der Liste.
		at := 0
		for i, k := range q.list {
			if k.open() {
				at = i + 1
			}
		}
		q.list = slices.Insert(q.list, at, x)
		q.mu.Unlock()
		if problem != "" {
			q.done(s.Id, problem)
		}
	}
	q.save()
	q.changed()
	q.pump()
}

// hold beginnt nichts Neues mehr und wartet auf das, was gerade läuft (vor dem Update des Agents). false = es dauert zu lange.
func (q *jobs) hold(ctx context.Context, limit time.Duration) bool {
	q.mu.Lock()
	q.paused = true
	q.mu.Unlock()
	for end := time.Now().Add(limit); ; sleep(ctx, time.Second) {
		q.mu.Lock()
		working := slices.ContainsFunc(q.list, func(x *job) bool { return x.Status == "running" || x.begun && x.Status == "queued" })
		q.mu.Unlock()
		if !working {
			return true
		}
		if ctx.Err() != nil || time.Now().After(end) {
			return false
		}
	}
}

func (q *jobs) release() {
	q.mu.Lock()
	q.paused = false
	q.mu.Unlock()
	q.pump()
}

// ---------- Abarbeiten ----------

func (q *jobs) pump() {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.pumping || q.paused || q.next() == nil {
		return
	}
	q.pumping = true
	go func() {
		for {
			q.mu.Lock()
			x := q.next()
			if q.paused {
				x = nil
			}
			q.pumping = x != nil
			q.mu.Unlock()
			if x == nil {
				break
			}
			q.run(x)
		}
		if !q.busy() {
			q.idle()
		}
	}()
}

// next ist der älteste wartende Eintrag; mu ist gehalten.
func (q *jobs) next() *job {
	for _, x := range slices.Backward(q.list) {
		if x.Status == "queued" {
			return x
		}
	}
	return nil
}

func (q *jobs) run(x *job) {
	defer func() {
		if r := recover(); r != nil {
			q.finish(x, nil, fmt.Sprintf("Der Auftrag ist gescheitert: %v", r))
		}
	}()
	ctx := context.Background()
	var code *int
	var problem string
	var err error
	switch {
	case x.Op == opReinstall:
		code, problem, err = q.reinstall(ctx, x)
	case single(x.Op):
		code, problem, err = q.single(ctx, x)
	default:
		if err = q.free(ctx, x); err == nil {
			if problem = "Diesen Auftrag kennt der Agent nicht."; q.execute != nil {
				problem = q.execute(ctx, x)
			}
			code = x.ExitCode
		}
	}
	if errors.Is(err, errRemoved) {
		return
	}
	if err != nil {
		code, problem = nil, err.Error()
	}
	q.finish(x, code, problem)
}

// waiting hält fest, warum es gerade nicht weitergeht; leer = es geht weiter.
func (q *jobs) waiting(x *job, why string) {
	q.mu.Lock()
	// Mehrere Programme in einem Auftrag: Er ist mittendrin und lässt sich nicht mehr einfach herausnehmen.
	if x.open() && !(x.gone || x.begun && len(x.Items) != 1) {
		x.Status = "queued"
	}
	same := sys.Val(x.Wait) == why
	x.Wait = sys.Str(why)
	q.mu.Unlock()
	if !same {
		q.changed()
	}
}

// free wartet, bis am Gerät niemand sonst installiert.
func (q *jobs) free(ctx context.Context, x *job) error {
	last := ""
	for {
		other := q.foreign(ctx)
		if other == "" {
			break
		}
		if q.blocked.IsZero() {
			q.blocked = time.Now()
		}
		if time.Since(q.blocked) > patience {
			return fmt.Errorf("Auf dem Gerät läuft seit über %d Stunden eine andere Installation (%s). So lange wartet Bastion nicht.", int(patience.Hours()), other)
		}
		if other != last {
			last = other
			x.log.Line("[hinweis] Wartet, auf dem Gerät läuft eine andere Installation: " + other)
		}
		q.waiting(x, "Auf dem Gerät läuft eine andere Installation: "+other)
		if sleep(x.removed, q.pause(0)); x.removed.Err() != nil {
			return errRemoved
		}
	}
	q.blocked = time.Time{}
	// Vor dem Update des Agents beginnt nichts Neues mehr.
	for {
		q.mu.Lock()
		hold := q.paused && !x.begun
		q.mu.Unlock()
		if !hold || x.removed.Err() != nil {
			break
		}
		sleep(x.removed, time.Second)
	}
	q.mu.Lock()
	if x.Status == "removed" {
		q.mu.Unlock()
		return errRemoved
	}
	if !x.begun {
		x.StartedUtc = time.Now().UTC()
	}
	x.Status, x.Wait, x.begun = "running", nil, true
	q.mu.Unlock()
	q.save()
	q.changed()
	return nil
}

// repeat wiederholt einen Schritt, solange er nur an einer anderen Installation scheitert. out ist die Ausgabe dieses Versuchs allein.
func (q *jobs) repeat(ctx context.Context, x *job, note func(string), run func() (code *int, problem, out string)) (*int, string, error) {
	for attempt := 1; ; attempt++ {
		if err := q.free(ctx, x); err != nil {
			return nil, "", err
		}
		code, problem, out := run()
		if attempt >= maxAttempts || problem == "" || !blockedByOther(problem+"\n"+out) {
			return code, problem, nil
		}
		pause := q.pause(attempt)
		wait := fmt.Sprintf("%d Sekunden", int(pause.Seconds()))
		if pause >= 90*time.Second {
			wait = fmt.Sprintf("%d Minuten", int(pause.Minutes()))
		}
		note(fmt.Sprintf("[hinweis] Eine andere Installation war noch nicht fertig. Neuer Versuch in %s (%d von %d).", wait, attempt+1, maxAttempts))
		q.waiting(x, fmt.Sprintf("Eine andere Installation war noch nicht fertig, Versuch %d von %d folgt gleich", attempt+1, maxAttempts))
		if sleep(x.removed, pause); x.removed.Err() != nil {
			return nil, "", errRemoved
		}
	}
}

// Die Programme laufen mit LC_ALL=C, die Meldungen sind deshalb immer englisch.
var otherInstall = []string{"Could not get lock", "Unable to acquire the dpkg frontend lock", "Waiting for process with pid", "another process is already running", "System management is locked"}

func blockedByOther(text string) bool {
	text = strings.ToLower(text)
	return !strings.Contains(text, "dpkg was interrupted") && slices.ContainsFunc(otherInstall, func(p string) bool { return strings.Contains(text, strings.ToLower(p)) })
}

// step führt einen Befehl aus, mit Ausgabe am Eintrag.
func (q *jobs) step(ctx context.Context, x *job, c Command, skipped func(string) string) (*int, string, error) {
	return q.repeat(ctx, x, x.log.Line, func() (*int, string, string) {
		x.log.Line("[start] " + c.Display() + " runAs=System")
		exit, out := c.stream(ctx, time.Hour, x.log.Add)
		if exit < 0 && out == sys.Timeout {
			x.log.Line("[fehler] Zeitüberschreitung nach 60 Minuten")
		}
		x.log.Line(fmt.Sprintf("[ende] Exit-Code %d", exit))
		problem := ""
		if skipped != nil {
			problem = skipped(out)
		}
		return &exit, or(problem, failure(c, exit, out)), out
	})
}

func (q *jobs) single(ctx context.Context, x *job) (*int, string, error) {
	verb := or(map[string]string{opUpgrade: "upgrade", opUninstall: "uninstall"}[x.Op], "install")
	if err := q.free(ctx, x); err != nil {
		return nil, "", err
	}
	logs.Info("pakete", "%s: %s beginnt (%s)", x.Name, x.Op, or(x.args["why"], "ohne Anlass"))
	command, err := PackageCommand(ctx, x.key(), verb, sys.Val(x.Version), x.args["extra"])
	if err != nil {
		return nil, err.Error(), nil
	}
	return q.step(ctx, x, command, nil)
}

// finish: melden, für „Installationsfehler“ festhalten und den Eintrag abschließen.
func (q *jobs) finish(x *job, code *int, problem string) {
	if single(x.Op) {
		action := report.Install
		switch {
		case x.Op == opUpgrade:
			action = report.Upgrade
		case x.Op == opUninstall:
			action = report.Uninstall
		// Fehlt das Programm nach einer Neuinstallation, ist der nächste sinnvolle Schritt eine Installation.
		case x.Op == opReinstall && !x.gone:
			if action = report.Reinstall; x.args["mode"] == modeClean {
				action = report.CleanReinstall
			}
		}
		report.Reports.Add(report.Run{Action: action, Key: x.key(), Title: x.Name, Source: x.Manager, Error: problem, Code: code, Output: x.log.String(), Version: sys.Val(x.Version), JobId: x.Id, Custom: strings.TrimSpace(x.args["extra"]) != ""})
		if x.Op == opUpgrade || x.Op == opReinstall && problem == "" {
			q.upgraded(x.key(), x.Name, problem)
		}
	}
	if problem != "" {
		x.log.Line("[fehler] " + problem)
	}
	if why := or(x.args["why"], "ohne Anlass"); problem != "" {
		logs.Warn("pakete", "%s: %s gescheitert (%s): %s", x.Name, x.Op, why, sys.LastLine(problem))
	} else {
		logs.Info("pakete", "%s: %s fertig (%s)", x.Name, x.Op, why)
	}
	q.mu.Lock()
	x.Status, x.ExitCode, x.Message, x.FinishedUtc, x.Wait = "ok", code, sys.Str(problem), sys.Ptr(time.Now().UTC()), nil
	if problem != "" {
		x.Status = "failed"
	}
	q.trim()
	q.mu.Unlock()
	q.save()
	q.changed()
	q.done(x.Id, problem)
}
