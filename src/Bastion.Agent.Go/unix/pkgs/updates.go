//go:build unix

package pkgs

import (
	"context"
	"errors"
	"fmt"
	"os"
	"regexp"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/unix/report"
	"bastion-agent/unix/sys"
)

// Suche und Installation dauern Minuten, deshalb laufen sie im Hintergrund; die Weboberfläche fragt den Stand ab. apt und
// dnf haben eigene Listen mit Sicherheitsupdates, die übrigen Paketverwaltungen liefern Programme mit alter und neuer Version.

const (
	scanInterval = 12 * time.Hour // so alt darf ein Suchlauf werden, bevor das Inventar einen neuen anstößt
	maxExtras    = 100
	reportOutput = 60_000
)

// Finished ist JobResultDto: das Ergebnis eines Auftrags für den Activity Feed.
type Finished struct {
	JobId   string `json:"jobId"`
	Ok      bool   `json:"ok"`
	Message string `json:"message"`
}

// Source ist eine weitere Quelle, die ein anderes Paket beisteuert (Docker-Images).
type Source struct {
	Name string
	Scan func(ctx context.Context, notes *[]string) ([]Extra, error)
}

// Sources ergänzen Pakete in ihrer init.
var Sources []Source

type manager struct {
	mu                   sync.Mutex
	scanned, appsScanned *time.Time
	source               string
	available, history   []Update
	scanning, installing *work  // Suchen und Installieren dürfen zugleich laufen.
	due                  string // Suche, die nach der Warteschlange oder der laufenden Suche fällig ist
	current              *job   // Eintrag, den execute gerade abarbeitet
	lastError            string
	apps                 []App
	managers             []string
	extras               []Extra // nil, solange noch nicht gesucht wurde
	extraNotes           []string
	compared             []string
	failures             kept[Failure]
	successes            kept[Update]
	runs                 runs
	output               *sys.Output
	installs             *jobs
	installerCode        *int

	finished chan Finished
	revision atomic.Int64
}

// work ist, was gerade läuft, mit dem Stand für den Balken.
type work struct {
	asked       bool // Jemand hat die Suche angestoßen.
	op, message string
	percent     int
}

type workKey struct{}

// Updates ist der eine Stand des Agents.
var Updates = newManager()

func newManager() *manager {
	m := &manager{output: sys.NewOutput(48_000), finished: make(chan Finished, 200), installs: newJobs()}
	m.failures.file, m.successes.file = inData("update-failures.json"), inData("update-successes.json")
	m.runs.index = -1
	m.installs.done = m.complete
	m.installs.upgraded = func(id, name, problem string) { m.track(id, name, problem, nil) }
	m.installs.execute = m.execute
	m.installs.idle = func() {
		// Erst wenn alles abgearbeitet ist, lohnt sich der Blick auf den neuen Stand.
		m.mu.Lock()
		op := or(m.due, "appscan")
		m.due = ""
		m.mu.Unlock()
		m.search(op, "", true)
	}
	return m
}

// Supported: Linux mit apt, dnf, zypper oder pacman, dazu macOS (Homebrew lässt sich nachinstallieren).
func Supported() bool { return sys.Mac || len(Managers()) > 0 }

// classic: Updates kommen aus dem eigenen Suchlauf mit Sicherheitsupdates.
func classic() bool { m := main(); return m == "apt" || m == "dnf" }

// complete merkt ein Ergebnis vor. Ohne Verbindung sammeln sich höchstens 200, dann fällt das älteste weg.
func (m *manager) complete(id, problem string) {
	if id == "" {
		return
	}
	for {
		select {
		case m.finished <- Finished{id, problem == "", problem}:
			return
		default:
			select {
			case <-m.finished:
			default:
			}
		}
	}
}

// Complete meldet das Ergebnis eines Auftrags, der anderswo im Agent lief.
func Complete(id, problem string) { Updates.complete(id, problem) }

// Results liefert fertige Aufträge.
func (m *manager) Results() <-chan Finished { return m.finished }

// Revision zählt fertige Suchläufe. Ändert sich der Wert, geht gleich ein neues Inventar an den Server.
func (m *manager) Revision() int64 { return m.revision.Load() }

// Count ist die Anzahl ausstehender System-Updates, nil vor dem ersten Suchlauf. Ist der letzte Lauf zu alt, beginnt ein neuer.
func (m *manager) Count() *int {
	if !Supported() {
		return nil
	}
	interval := scanInterval
	if small() != nil {
		interval = 2 * scanInterval
	}
	old := func(t *time.Time) bool { return t == nil || time.Since(*t) > interval }
	m.mu.Lock()
	op := ""
	if s := small(); m.scanning == nil && (s == nil || s.ready == nil || s.ready()) {
		if old(m.scanned) {
			op = "scan"
		} else if m.appsScanned != nil && old(m.appsScanned) {
			op = "appscan"
		}
	}
	var count *int
	if m.scanned != nil {
		count = sys.Ptr(len(m.available))
	}
	m.mu.Unlock()
	if op != "" {
		m.search(op, "", false)
	}
	return count
}

// Software sind ausstehende Updates aus Homebrew, Snap, Flatpak und Microsoft AutoUpdate; nil, solange noch nicht gesucht wurde.
func (m *manager) Software() []App {
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.appsScanned == nil {
		return nil
	}
	list := []App{}
	for _, a := range m.apps {
		switch a.Source {
		case "brew", "cask", "mau", "snap", "flatpak":
			if new := sys.Val(a.Available); new != "" && new != a.Version && len(list) < 500 {
				a.Description, a.Installed = nil, nil
				list = append(list, a)
			}
		}
	}
	return list
}

// ---------- Stand ----------

func (m *manager) state(withInstalls bool) State {
	reboot, _ := RebootPending()
	m.mu.Lock()
	defer m.mu.Unlock()
	now := m.installing
	if now == nil {
		now = m.scanning
	}
	if now == nil {
		now = &work{}
	}
	s := State{ScannedUtc: m.scanned, Source: sys.Str(m.source), Available: sys.List(slices.Clone(m.available)), History: sys.List(newest(append(slices.Clone(m.history), m.successes.all()...), 1000)),
		Job: sys.Str(now.op), Progress: now.percent, JobMessage: sys.Str(now.message), LastError: sys.Str(m.lastError), RebootPending: reboot, Supported: Supported(),
		Apps: sys.List(slices.Clone(m.apps)), Managers: sys.List(slices.Clone(m.managers)), Installable: Installable(), Extras: slices.Clone(m.extras), Compared: slices.Clone(m.compared),
		Failures: sys.List(m.failures.all()), Runs: m.runs.states(), Flatpak: flatpakState.Load(), Queue: true}
	if len(m.extraNotes) > 0 {
		s.ExtraNotes = slices.Clone(m.extraNotes)
	}
	if withInstalls {
		s.Installs, s.Output = m.installs.snapshot(true), sys.Ptr(m.output.String())
	}
	return s
}

// Snapshot ist der Stand für das Inventar, ohne selbst zu suchen; nil, solange noch nicht gesucht wurde.
func (m *manager) Snapshot() any {
	m.mu.Lock()
	none := m.scanned == nil
	m.mu.Unlock()
	if none {
		return nil
	}
	return m.state(false)
}

// Peek ist der Stand für das Agent-Fenster, ohne zu suchen und ohne die Ausgaben der Aufträge.
func (m *manager) Peek() State { return m.state(false) }

// List antwortet auf updates.list.
func (m *manager) List(_ context.Context, r sys.Request) sys.Result {
	// Fortschritt laufender Aufträge: nur die Aufträge, ohne Suche und ohne die langen Listen.
	if r.Args["jobs"] == "1" {
		return sys.Data("", State{Available: []Update{}, History: []Update{}, Supported: Supported(), Installs: m.installs.snapshot(true)})
	}
	// Beim ersten Öffnen gleich suchen; der Dialog „Software installieren“ braucht nur die Anwendungen.
	op, appsOnly := "scan", r.Args["apps"] == "1"
	if appsOnly {
		op = "appscan"
	}
	m.mu.Lock()
	first := m.scanned == nil && !(appsOnly && m.appsScanned != nil) && m.scanning == nil && m.lastError == ""
	m.mu.Unlock()
	if first && Supported() {
		m.search(op, "", false)
	}
	return sys.Data("", m.state(true))
}

// ---------- Aufträge ----------

func split(list string) []string {
	var parts []string
	for _, p := range strings.Split(list, ",") {
		if p = strings.TrimSpace(p); p != "" {
			parts = append(parts, p)
		}
	}
	return parts
}

var extraId = regexp.MustCompile(`^(macos|adopt|msproducts|store|vendor):[A-Za-z0-9][A-Za-z0-9.+_-]{0,127}$`)

func queued(id, text string) sys.Result {
	if id == "" {
		return sys.Fail(text)
	}
	return sys.Result{Ok: true, Message: text, Output: sys.Ptr(sys.JobPrefix + id)}
}

// Action antwortet auf updates.action.
func (m *manager) Action(_ context.Context, r sys.Request) sys.Result {
	if !Supported() {
		return sys.Fail("Auf diesem Gerät gibt es keine Paketverwaltung, die Bastion kennt.")
	}
	op, id := r.Args["op"], r.Args["id"]
	search := func(message string) sys.Result {
		m.mu.Lock()
		running := m.scanning != nil
		m.mu.Unlock()
		if running {
			return sys.Fail("Es wird gerade nach Updates gesucht.")
		}
		job := sys.NewId()
		m.search(op, job, false)
		return queued(job, message)
	}
	switch op {
	case "appdismiss":
		if m.installs.dismiss(id) {
			return sys.Ok("Eintrag entfernt.")
		}
		return sys.Fail("Der Eintrag läuft noch oder ist schon weg.")
	case "appcancel":
		if m.installs.cancel(id) {
			return sys.Ok("Aus der Warteschlange entfernt.")
		}
		return sys.Fail("Der Eintrag läuft schon oder ist nicht mehr da.")
	case "wingetinstall":
		return sys.Fail("winget gibt es nur unter Windows.")
	case "sourceinstall":
		return sys.Fail("Für diese Paketverwaltung gilt auf dem Gerät keine Paketquelle.")
	case "brewinstall":
		if !slices.Contains(Installable(), "brew") {
			if sys.Mac {
				return sys.Fail("Homebrew ist schon installiert.")
			}
			return sys.Fail("Homebrew gibt es hier nur auf dem Mac.")
		}
		return queued(m.installs.add(op, "Homebrew", map[string]string{"op": op}))
	case "flathubinstall":
		if !slices.Contains(Installable(), flathub) {
			if FlatpakInstalled() {
				return sys.Fail("Flathub ist schon eingerichtet.")
			}
			return sys.Fail("Flatpak ist auf diesem Gerät nicht installiert.")
		}
		return queued(m.installs.add(op, "Flathub", map[string]string{"op": op}))
	case "appscan":
		return search("Anwendungen werden geprüft.")
	case "scan":
		return search("Suche nach Updates gestartet.")
	case opInstall, opUpgrade, opReinstall, opUninstall:
		if !ValidId(id) {
			return sys.Fail("Ungültige Paket-Kennung.")
		}
		if s := small(); s != nil && s.bundle != nil && op == opUpgrade {
			return sys.Fail("Dieses Gerät aktualisiert sich nur im Ganzen. Das geht im Reiter „Updates“.")
		}
		if !ValidVersion(r.Args["version"]) {
			return sys.Fail("Ungültige Version.")
		}
		if r.Args["runAs"] == "user" {
			return sys.Fail("Als angemeldeter Benutzer geht es nur mit winget unter Windows.")
		}
		name := strings.TrimSpace(r.Args["name"])
		if len([]rune(name)) > 120 || sys.HasControl(name) {
			name = ""
		}
		if _, ok := SplitArguments(r.Args["extra"]); !ok {
			return sys.Fail("Die weiteren Parameter enthalten unerlaubte Zeichen (& | < > ^ % !) oder ein offenes Anführungszeichen.")
		}
		args := map[string]string{"op": op, "id": id, "name": name}
		if op == opReinstall {
			if args["mode"] = or(r.Args["mode"], modeOver); !reinstallAllowed(id, args["mode"]) {
				return sys.Fail("So lässt sich dieses Programm nicht neu installieren.")
			}
		} else {
			for _, key := range []string{"version", "extra"} {
				if v := r.Args[key]; strings.TrimSpace(v) != "" {
					args[key] = v
				}
			}
		}
		if why := strings.TrimSpace(r.Args["why"]); why != "" && len([]rune(why)) <= 300 && !sys.HasControl(why) {
			args["why"] = why
		}
		return queued(m.installs.add(op, name, args))
	case "extra":
		// Mehrere Einträge stehen in „ids“, ein einzelner in „id“.
		ids := unique(split(or(r.Args["ids"], id)))
		if len(ids) > maxExtras {
			return sys.Fail(fmt.Sprintf("Höchstens %d Einträge auf einmal.", maxExtras))
		}
		if len(ids) == 0 || slices.ContainsFunc(ids, func(i string) bool { return !extraId.MatchString(i) }) {
			return sys.Fail("Unbekannter Eintrag.")
		}
		return queued(m.batch(op, ids, r.Args["quit"]))
	case "install":
		ids := split(r.Args["ids"])
		if slices.ContainsFunc(ids, func(i string) bool { return !safeId.MatchString(i) }) {
			return sys.Fail("Ungültige Update-Kennung.")
		}
		m.mu.Lock()
		available := len(m.available)
		m.mu.Unlock()
		if len(ids) == 0 && available == 0 {
			return sys.Fail("Es sind keine Updates verfügbar.")
		}
		if s := small(); s != nil && s.noAll != "" && len(ids) == 0 {
			return sys.Fail(s.noAll)
		}
		return queued(m.batch(op, ids, r.Args["quit"]))
	}
	return sys.Fail("Unbekannte Aktion.")
}

func unique(ids []string) []string {
	seen := map[string]bool{}
	return slices.DeleteFunc(ids, func(i string) bool { again := seen[i]; seen[i] = true; return again })
}

// batch reiht mehrere Updates in einem Eintrag ein. Was schon wartet oder läuft, kommt nicht ein zweites Mal dazu.
func (m *manager) batch(op string, ids []string, quit string) (string, string) {
	if left := m.installs.left(op, ids); len(left) > 0 {
		ids = left
	}
	name := fmt.Sprintf("%d Updates", len(ids))
	m.mu.Lock()
	switch {
	case len(ids) == 0:
		name = "Alle verfügbaren Updates"
	case len(ids) == 1 && op == "extra":
		name = m.extraName(ids[0])
	case len(ids) == 1:
		if name = ids[0]; find(m.available, name) != nil {
			name = find(m.available, name).Title
		}
	case op == "extra":
		name = fmt.Sprintf("%d Programme", len(ids))
	}
	m.mu.Unlock()
	return m.installs.add(op, name, map[string]string{"op": op, "ids": strings.Join(ids, ","), "quit": quit})
}

// Restore nimmt nach dem Start wieder auf, was noch wartete.
func (m *manager) Restore() {
	if Supported() {
		m.installs.restore()
	}
}

// Watch schickt den Stand der Warteschlange, sobald er sich ändert (ReportInstallQueue).
func (m *manager) Watch(ctx context.Context, send func([]Job) error) { m.installs.watch(ctx, send) }

// Hold beginnt vor dem Update des Agents nichts Neues mehr und wartet auf das, was gerade läuft. Release hebt das wieder auf.
func (m *manager) Hold(ctx context.Context, limit time.Duration) bool {
	return m.installs.hold(ctx, limit)
}
func (m *manager) Release() { m.installs.release() }

func text(err error) string {
	if err == nil {
		return ""
	}
	return err.Error()
}

func guard(run func() string) (problem string) {
	defer func() {
		if r := recover(); r != nil {
			problem = fmt.Sprintf("Der Auftrag ist gescheitert: %v", r)
		}
	}()
	return run()
}

// search sucht im Hintergrund: scan = alles, appscan = nur Anwendungen. again: Läuft schon eine Suche, folgt danach eine zweite, weil die
// laufende den neuen Stand nicht kennt.
func (m *manager) search(op, id string, again bool) {
	now := &work{op: op, message: "Anwendungen werden geprüft …", asked: id != ""}
	if op == "scan" {
		now.message = "Suche nach Updates …"
	}
	m.mu.Lock()
	if m.scanning != nil {
		if again && m.due != "scan" {
			m.due = op
		}
		m.mu.Unlock()
		if id != "" {
			m.complete(id, "Es wurde gerade schon gesucht.")
		}
		return
	}
	m.scanning = now
	// Woran das Installieren gescheitert ist, soll die Suche danach nicht verdecken.
	if !again {
		m.lastError = ""
	}
	m.mu.Unlock()
	go func() {
		ctx := context.WithValue(context.Background(), workKey{}, now)
		problem := guard(func() string {
			var err error
			if op == "scan" {
				// Scheitert die Hauptsuche, sollen die weiteren Quellen trotzdem erscheinen.
				err = m.scan(ctx)
			} else {
				err = m.appScan(ctx)
			}
			// Auf dem Mac braucht der Reiter „Software“ den Vergleich der Apps, dort gehört er auch zur Suche nach Anwendungen.
			if op == "scan" || sys.Mac && err == nil {
				m.extraScan(ctx)
			}
			if again && err == errNoLists {
				return ""
			}
			return text(err)
		})
		m.revision.Add(1)
		busy, next := m.installs.busy(), ""
		m.mu.Lock()
		if problem != "" {
			m.lastError = problem
		}
		m.scanning = nil
		// Solange noch etwas in der Schlange steht, sucht sie am Ende selbst.
		if !busy {
			next, m.due = m.due, ""
		}
		m.mu.Unlock()
		if id != "" {
			m.complete(id, problem)
		}
		if next != "" {
			m.search(next, "", true)
		}
	}()
}

// execute erledigt einen Eintrag der Warteschlange, der kein einzelnes Paket ist, und gibt den Fehler zurück.
func (m *manager) execute(ctx context.Context, x *job) string {
	if x.Op == opRemove {
		m.mu.Lock()
		m.due = or(m.due, "appscan")
		m.mu.Unlock()
		return m.installs.uninstall(ctx, x)
	}
	ids, quit := x.Items, map[string]quitMode{"ask": quitAsk, "force": quitForce}[x.args["quit"]]
	now := &work{op: x.Op, message: x.Name + " wird installiert …"}
	switch {
	case x.Op == "install":
		now.message = "Updates werden heruntergeladen …"
	case x.Op == "extra" && len(ids) == 1:
		now.message = x.Name + " wird vorbereitet …"
	case x.Op == "extra":
		now.message = fmt.Sprintf("%d Programme werden vorbereitet …", len(ids))
	case x.Op == "flathubinstall":
		now.message = "Flathub wird eingerichtet …"
	}
	m.output.Clear()
	m.runs.clear()
	m.mu.Lock()
	m.installing, m.current, m.lastError = now, x, ""
	if m.due = or(m.due, "appscan"); x.Op == "install" || x.Op == "extra" {
		m.due = "scan"
	}
	m.mu.Unlock()
	ctx = context.WithValue(ctx, workKey{}, now)
	problem := guard(func() string {
		switch x.Op {
		case "brewinstall":
			return text(installBrew(ctx))
		case "flathubinstall":
			return text(addFlathub(ctx, nil))
		case "extra":
			return m.runExtras(ctx, ids, quit)
		case "install":
			return m.install(ctx, ids, quit)
		}
		return "Diesen Auftrag kennt der Agent nicht."
	})
	m.mu.Lock()
	m.installing, m.current = nil, nil
	if problem != "" {
		m.lastError = problem
	}
	m.mu.Unlock()
	// Der nächste Eintrag beginnt mit leerer Ausgabe, das Ende bleibt deshalb am Eintrag stehen.
	x.log.Add(m.output.String())
	return problem
}

// repeat wiederholt innerhalb eines Eintrags, was nur an einer anderen Installation scheitert.
func (m *manager) repeat(ctx context.Context, own *sys.Output, run func() (*int, string)) (*int, string) {
	m.mu.Lock()
	x := m.current
	m.mu.Unlock()
	if x == nil {
		return run()
	}
	code, problem, err := m.installs.repeat(ctx, x, m.output.Line, func() (*int, string, string) {
		own.Clear()
		code, problem := run()
		return code, problem, own.String()
	})
	if err != nil {
		return nil, err.Error()
	}
	return code, problem
}

// show setzt den Balken. Wozu ein Fortschritt gehört, sagt der Kontext, aus dem er kommt.
func (m *manager) show(ctx context.Context, percent int, message string) {
	if now, ok := ctx.Value(workKey{}).(*work); ok {
		m.mu.Lock()
		now.percent, now.message = percent, message
		m.mu.Unlock()
	}
}

// ---------- Suchen ----------

func updatesOf(apps []App) []Update {
	var list []Update
	for _, a := range apps {
		if sys.Val(a.Available) != "" {
			list = append(list, Update{Id: a.Source + ":" + a.Id, Title: a.Name, Category: sys.Ptr(labelOf(a.Source)), Status: "available", Source: &a.Source, CurrentVersion: &a.Version, NewVersion: a.Available, RebootRequired: a.Reboot})
		}
	}
	return list
}

func (m *manager) scan(ctx context.Context) error {
	m.show(ctx, 10, "Paketlisten werden aktualisiert …")
	var available, history []Update
	var apps []App
	source := main()
	switch source {
	case "apt":
		sys.Run(ctx, 10*time.Minute, "apt-get", "update", "-q")
		_, list := sys.Run(ctx, 2*time.Minute, "apt", "list", "--upgradable")
		history = parseAptHistory(sys.File("/var/log/apt/history.log"))
		available = append(parseAptUpgradable(list), updatesOf(scanAdditional(ctx))...)
	case "dnf":
		list, err := dnfUpdates(ctx)
		if err != nil {
			return err
		}
		if sys.Which("rpm") {
			_, out := sys.Run(ctx, 2*time.Minute, "rpm", "-qa", "--qf", `%{INSTALLTIME} %{NAME} %{VERSION}-%{RELEASE}\n`)
			history = parseRpmHistory(out)
		}
		available = append(list, updatesOf(scanAdditional(ctx))...)
	default:
		var err error
		if apps, err = ScanAll(ctx); err != nil {
			return err
		}
		available = updatesOf(apps)
		if sys.Mac {
			if data, err := os.ReadFile(macHistory); err == nil {
				history = parseMacHistory(data)
			}
		}
	}
	now := time.Now().UTC()
	m.mu.Lock()
	defer m.mu.Unlock()
	m.source, m.available, m.history, m.managers, m.scanned = source, available, history, DialogManagers(), &now
	if !classic() {
		m.apps, m.appsScanned = apps, &now
	}
	return nil
}

func additional(id string) bool {
	return strings.HasPrefix(id, "snap:") || strings.HasPrefix(id, "flatpak:")
}

// appScan liest nur die Anwendungen neu ein und ersetzt deren Updates in der Liste.
func (m *manager) appScan(ctx context.Context) error {
	apps, err := ScanAll(ctx)
	if err != nil {
		return err
	}
	fresh := updatesOf(apps)
	now := time.Now().UTC()
	m.mu.Lock()
	defer m.mu.Unlock()
	m.apps, m.managers, m.appsScanned = apps, DialogManagers(), &now
	if classic() {
		// apt/dnf: die Updates-Liste kommt aus dem eigenen Suchlauf und bleibt, nur Snap und Flatpak werden ersetzt.
		m.available = slices.DeleteFunc(slices.Clone(m.available), func(u Update) bool { return additional(u.Id) })
		fresh = slices.DeleteFunc(fresh, func(u Update) bool { return !additional(u.Id) })
	} else {
		m.available = nil
	}
	m.available = append(m.available, fresh...)
	return nil
}

// extraScan sammelt die weiteren Quellen. Jede steht für sich: Fällt eine aus, steht das als Hinweis in der Liste und die
// übrigen erscheinen trotzdem.
func (m *manager) extraScan(ctx context.Context) {
	m.show(ctx, 90, "Weitere Quellen werden geprüft …")
	m.mu.Lock()
	brew := map[string]bool{}
	for _, a := range m.apps {
		brew[a.Id] = brew[a.Id] || a.Source == "cask"
	}
	m.mu.Unlock()
	compared := map[string]bool{}
	var sources []Source
	if sys.Mac {
		sources = []Source{{"macOS", func(ctx context.Context, _ *[]string) ([]Extra, error) {
			found, err := systemUpdates(ctx)
			var list []Extra
			for _, u := range found {
				list = append(list, u.extra())
			}
			return list, err
		}}, {"Apps ohne Homebrew", func(ctx context.Context, notes *[]string) ([]Extra, error) {
			return appUpdates(ctx, brew, notes, compared), nil
		}}}
	} else {
		sources = append([]Source{{"Dienste mit altem Stand", func(context.Context, *[]string) ([]Extra, error) { return oldServices(), nil }}}, Sources...)
		sources = append(sources, Source{"Firmware", func(ctx context.Context, notes *[]string) ([]Extra, error) { return firmware(ctx, notes), nil }})
	}
	list, notes := []Extra{}, []string{}
	for _, s := range sources {
		found, err := s.Scan(ctx, &notes)
		if err != nil {
			notes = append(notes, s.Name+": "+err.Error())
		}
		list = append(list, found...)
	}
	known := []string{}
	for id := range compared {
		known = append(known, id)
	}
	slices.Sort(known)
	m.mu.Lock()
	m.extras, m.extraNotes, m.compared = list, notes, known
	m.mu.Unlock()
}

// ---------- Einspielen ----------

// extraName ruft nur auf, wer mu hält.
func (m *manager) extraName(id string) string {
	for _, x := range m.extras {
		if x.Id == id {
			return x.Name
		}
	}
	return id[strings.IndexByte(id, ':')+1:]
}

func (m *manager) runExtras(ctx context.Context, ids []string, quit quitMode) string {
	m.mu.Lock()
	var items []target
	for _, id := range ids {
		items = append(items, target{id, m.extraName(id)})
	}
	m.mu.Unlock()
	doing := func(id string) string {
		if strings.HasPrefix(id, "adopt:") {
			return "wird übernommen"
		}
		return "wird aktualisiert"
	}
	return m.runAll(ctx, items, 100, doing, func(id, _ string) error {
		if !sys.Mac {
			return errors.New("Das gibt es auf diesem System nicht.")
		}
		if token, ok := strings.CutPrefix(id, "adopt:"); ok {
			return adoptApp(ctx, token, m.output, quit)
		}
		if strings.HasPrefix(id, "macos:") {
			return installSystem(ctx, id, m.output)
		}
		return errors.New("Das gibt es auf dem Mac nicht.")
	})
}

// runAll arbeitet alles nacheinander ab, ein Fehler hält die übrigen nicht auf. share ist der Anteil am Balken, den diese
// Programme zusammen haben.
func (m *manager) runAll(ctx context.Context, items []target, share int, doing func(string) string, run func(id, name string) error) string {
	var problems []string
	show := func() {
		if percent, text := m.runs.now(share); text != "" {
			m.show(ctx, percent, text)
		}
	}
	m.runs.plan(items)
	own := sys.NewOutput(reportOutput)
	m.output.SetWatch(func(text string) {
		own.Add(text)
		if m.runs.read(text) {
			show()
		}
	})
	defer m.output.SetWatch(nil)
	for n, i := range items {
		m.runs.begin(n, i.name+" "+doing(i.id))
		show()
		m.output.Line("[programm] " + i.name)
		own.Clear()
		_, problem := m.repeat(ctx, own, func() (*int, string) {
			m.installerCode = nil
			return nil, guard(func() string { return text(run(i.id, i.name)) })
		})
		if problem == "" {
			m.output.Line("[fertig] " + i.name + " ist fertig.")
		} else {
			m.output.Line("[fehler] " + problem)
			if len(items) > 1 {
				problems = append(problems, i.name+": "+problem)
			} else {
				problems = append(problems, problem)
			}
		}
		m.runs.end(problem)
		m.track(i.id, i.name, problem, &proof{m.installerCode, own.String()})
	}
	return strings.Join(problems, "; ")
}

// upgradeAll aktualisiert Anwendungen über ihre Paketquelle.
func (m *manager) upgradeAll(ctx context.Context, ids []string, known []Update, share int, quit quitMode) string {
	var items []target
	for _, id := range ids {
		name := id
		if u := find(known, id); u != nil {
			name = u.Title
		}
		items = append(items, target{id, name})
	}
	return m.runAll(ctx, items, share, func(string) string { return "wird aktualisiert" }, func(id, name string) error {
		update := func() error {
			if !ValidId(id) {
				return errors.New("Ungültige Paket-Kennung.")
			}
			command, err := PackageCommand(ctx, id, "upgrade", "", "")
			if err != nil {
				return err
			}
			m.output.Line("[start] " + command.Display())
			code, out := command.stream(ctx, 30*time.Minute, m.output.Add)
			m.installerCode = &code
			m.output.Line(fmt.Sprintf("[ende] Exit-Code %d", code))
			if problem := failure(command, code, out); problem != "" {
				return errors.New(problem)
			}
			return nil
		}
		if quit == quitLeave {
			return update()
		}
		if control := controlFor(id); control != nil {
			return withQuit(ctx, name, control, quit, update, m.output.Line)
		}
		m.output.Line("[hinweis] Bastion weiß nicht, wo " + name + " liegt, und schließt es deshalb nicht.")
		return update()
	})
}

func find(list []Update, id string) *Update {
	if i := slices.IndexFunc(list, func(u Update) bool { return u.Id == id }); i >= 0 {
		return &list[i]
	}
	return nil
}

type proof struct {
	code   *int
	output string
}

// track merkt sich, ob ein Update geklappt hat (problem leer), für die Ansicht „Fehlgeschlagen“. Mit p geht zusätzlich eine
// Meldung an „Installationsfehler“; fehlt es, meldet der Auftrag selbst.
func (m *manager) track(id, title, problem string, p *proof) {
	m.mu.Lock()
	version, source := "", m.source
	if strings.Contains(id, ":") && id != allPackages {
		source, _, _ = strings.Cut(id, ":")
	}
	for _, x := range m.extras {
		if x.Id == id {
			version, source, title = sys.Val(x.Available), x.Source, x.Name
		}
	}
	for _, u := range m.available {
		if strings.EqualFold(u.Id, id) {
			version = or(sys.Val(u.NewVersion), version)
		}
	}
	m.mu.Unlock()
	recordFailure(&m.failures, id, title, source, version, problem)
	// Erledigtes verschwindet sofort aus den Listen. Gesucht wird erst, wenn die Warteschlange leer ist.
	if problem == "" {
		m.drop(id)
	}
	if p != nil {
		report.Reports.Add(report.Run{Action: report.Upgrade, Key: id, Title: title, Source: source, Error: problem, Code: p.code, Output: p.output, Version: version})
	}
	// Pakete stehen schon im Verlauf des Systems.
	if problem == "" && strings.Contains(id, ":") && id != allPackages {
		category := labelOf(source)
		if strings.HasPrefix(id, "adopt:") {
			category = "Übernahme in Homebrew"
		}
		done := Update{Id: id, Title: strings.TrimSpace(title + " " + version), Category: &category, Status: "installed", Date: sys.Ptr(time.Now().UTC()), Source: sys.Str(source)}
		m.successes.add([]Update{done}, maxDone, func(Update) bool { return false })
	}
}

func (m *manager) drop(id string) {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.available = slices.DeleteFunc(slices.Clone(m.available), func(u Update) bool { return strings.EqualFold(u.Id, id) })
	m.extras = slices.DeleteFunc(slices.Clone(m.extras), func(x Extra) bool { return x.Id == id })
	m.apps = slices.Clone(m.apps)
	for i := range m.apps {
		if a := &m.apps[i]; sys.Val(a.Available) != "" && strings.EqualFold(a.Source+":"+a.Id, id) {
			a.Version, a.Available = *a.Available, nil
		}
	}
}

func (m *manager) install(ctx context.Context, ids []string, quit quitMode) string {
	m.mu.Lock()
	known := slices.Clone(m.available)
	m.mu.Unlock()
	all := len(ids) == 0
	if !classic() {
		if all {
			for _, u := range known {
				ids = append(ids, u.Id)
			}
		}
		if s := small(); s != nil && s.bundle != nil && len(ids) > 0 {
			if all {
				if ids = slices.DeleteFunc(ids, func(id string) bool { return id == s.apart }); len(ids) == 0 {
					return "Es gibt nur eine neue Hauptversion. Die startet nur, wenn sie allein ausgewählt ist."
				}
			}
			ids = s.bundle(ids)
		}
		// pacman: ein Systemupdate (-Syu) erledigt alle Pakete auf einmal.
		if main() == "pacman" && len(ids) > 1 {
			ids = ids[:1]
		}
		return m.upgradeAll(ctx, ids, known, 100, quit)
	}
	var extra, packages, problems []string
	system := false
	if all {
		for _, u := range known {
			if additional(u.Id) {
				extra = append(extra, u.Id)
			} else {
				system = true
			}
		}
	} else {
		for _, id := range ids {
			if additional(id) {
				extra = append(extra, id)
			} else {
				packages, system = append(packages, id), true
			}
		}
	}
	if len(extra) > 0 {
		share := 100
		if system {
			share = 45
		}
		if problem := m.upgradeAll(ctx, extra, known, share, quit); problem != "" {
			problems = append(problems, problem)
		}
	}
	if system {
		if len(extra) > 0 {
			m.output.Line("[programm] Systempakete")
		}
		if problem := m.installSystemPackages(ctx, packages, known); problem != "" {
			problems = append(problems, problem)
		}
	}
	return strings.Join(problems, "; ")
}

// installSystemPackages spielt Pakete von apt oder dnf in einem Lauf ein, ohne Namen alle.
func (m *manager) installSystemPackages(ctx context.Context, packages []string, known []Update) string {
	own := sys.NewOutput(reportOutput)
	m.output.SetWatch(own.Add)
	m.show(ctx, 50, "Updates werden installiert …")
	c := sys.Command{File: "dnf", Args: []string{"-y", "upgrade"}, Timeout: 2 * time.Hour}
	source := main()
	if source == "apt" {
		c.File, c.Env = "apt-get", aptEnv
		c.Args = append([]string{"-y"}, aptConf...)
		if len(packages) == 0 {
			c.Args = append(c.Args, "upgrade")
		} else {
			c.Args = append(append(c.Args, "install", "--only-upgrade", "--"), packages...)
		}
	} else if len(packages) > 0 {
		c.Args = append(append(c.Args, "--"), packages...)
	}
	code, problem := m.repeat(ctx, own, func() (*int, string) {
		code, out := c.Stream(ctx, m.output.Add)
		if code != 0 {
			return &code, fmt.Sprintf("Installation fehlgeschlagen (Code %d): %s", code, sys.LastLine(out))
		}
		return &code, ""
	})
	m.output.SetWatch(nil)
	if problem != "" {
		m.output.Line("[fehler] " + problem)
	}
	p := &proof{code, own.String()}
	// Mehrere Pakete gehen in einem Lauf. Woran er scheitert, gilt für alle zusammen.
	if len(packages) != 1 {
		report.Reports.Add(report.Run{Action: report.Upgrade, Key: allPackages, Title: "Systempakete", Source: source, Error: problem, Code: code, Output: p.output, Custom: len(packages) > 1})
	}
	covered := true
	if len(packages) == 0 {
		m.track(allPackages, "Alle Systempakete", problem, nil)
	}
	for _, u := range known {
		if additional(u.Id) {
			continue
		}
		if len(packages) == 0 && problem == "" {
			m.track(u.Id, u.Title, "", nil)
		} else if !slices.Contains(packages, u.Id) {
			covered = false
		}
	}
	for _, id := range packages {
		title, evidence := id, p
		if u := find(known, id); u != nil {
			title = u.Title
		}
		if len(packages) > 1 && problem != "" {
			evidence = nil
		}
		m.track(id, title, problem, evidence)
	}
	// Alle einzeln genannt und geklappt: Dann ist auch ein früherer Fehlschlag für alle zusammen erledigt.
	if len(packages) > 0 && covered && problem == "" {
		m.track(allPackages, "", "", nil)
	}
	return problem
}
