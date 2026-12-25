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
	job, message         string
	lastError            string
	progress             int
	apps                 []App
	managers             []string
	extras               []Extra // nil, solange noch nicht gesucht wurde
	extraNotes           []string
	compared             []string
	failures             kept[Failure]
	successes            kept[Update]
	runs                 runs
	output               *sys.Output
	installs             jobs
	installerCode        *int

	finished chan Finished
	revision atomic.Int64
}

// Updates ist der eine Stand des Agents.
var Updates = newManager()

func newManager() *manager {
	m := &manager{output: sys.NewOutput(48_000), finished: make(chan Finished, 200)}
	m.failures.file, m.successes.file = inData("update-failures.json"), inData("update-successes.json")
	m.runs.index = -1
	m.installs.done = m.complete
	m.installs.upgraded = func(id, name, problem string) { m.track(id, name, problem, nil) }
	m.installs.idle = func() {
		if err := m.appScan(context.Background()); err == nil {
			m.revision.Add(1)
		}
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
	old := func(t *time.Time) bool { return t == nil || time.Since(*t) > scanInterval }
	m.mu.Lock()
	op := ""
	if m.job == "" {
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
		m.start(op, nil, "", quitLeave)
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
	s := State{ScannedUtc: m.scanned, Source: sys.Str(m.source), Available: sys.List(slices.Clone(m.available)), History: sys.List(newest(append(slices.Clone(m.history), m.successes.all()...), 1000)),
		Job: sys.Str(m.job), Progress: m.progress, JobMessage: sys.Str(m.message), LastError: sys.Str(m.lastError), RebootPending: reboot, Supported: Supported(),
		Apps: sys.List(slices.Clone(m.apps)), Managers: sys.List(slices.Clone(m.managers)), Installable: Installable(), Extras: slices.Clone(m.extras), Compared: slices.Clone(m.compared),
		Failures: sys.List(m.failures.all()), Runs: m.runs.states(), Flatpak: flatpakState.Load()}
	if len(m.extraNotes) > 0 {
		s.ExtraNotes = slices.Clone(m.extraNotes)
	}
	if withInstalls {
		s.Installs, s.Output = m.installs.snapshot(), sys.Ptr(m.output.String())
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

// List antwortet auf updates.list.
func (m *manager) List(_ context.Context, r sys.Request) sys.Result {
	// Fortschritt laufender Aufträge: nur die Aufträge, ohne Suche und ohne die langen Listen.
	if r.Args["jobs"] == "1" {
		return sys.Data("", State{Available: []Update{}, History: []Update{}, Supported: Supported(), Installs: m.installs.snapshot()})
	}
	// Beim ersten Öffnen gleich suchen; der Dialog „Software installieren“ braucht nur die Anwendungen.
	op, appsOnly := "scan", r.Args["apps"] == "1"
	if appsOnly {
		op = "appscan"
	}
	m.mu.Lock()
	first := m.scanned == nil && !(appsOnly && m.appsScanned != nil) && m.job == "" && m.lastError == ""
	m.mu.Unlock()
	if first && Supported() {
		m.start(op, nil, "", quitLeave)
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

// Action antwortet auf updates.action.
func (m *manager) Action(_ context.Context, r sys.Request) sys.Result {
	if !Supported() {
		return sys.Fail("Auf diesem Gerät gibt es keine bekannte Paketverwaltung (apt, dnf, zypper, pacman).")
	}
	op, id := r.Args["op"], r.Args["id"]
	quit := map[string]quitMode{"ask": quitAsk, "force": quitForce}[r.Args["quit"]]
	started := func(message, job string) sys.Result {
		return sys.Result{Ok: true, Message: message, Output: sys.Ptr(sys.JobPrefix + job)}
	}
	begin := func(message string, ids []string) sys.Result {
		job := sys.NewId()
		if !m.start(op, ids, job, quit) {
			return sys.Fail("Es läuft gerade ein anderer Auftrag. Bitte kurz warten.")
		}
		return started(message, job)
	}
	switch op {
	case "appdismiss":
		if m.installs.dismiss(id) {
			return sys.Ok("Eintrag entfernt.")
		}
		return sys.Fail("Der Eintrag läuft noch oder ist schon weg.")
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
		return begin("Homebrew wird installiert.", nil)
	case "flathubinstall":
		if !slices.Contains(Installable(), flathub) {
			if FlatpakInstalled() {
				return sys.Fail("Flathub ist schon eingerichtet.")
			}
			return sys.Fail("Flatpak ist auf diesem Gerät nicht installiert.")
		}
		return begin("Flathub wird eingerichtet.", nil)
	case "appscan":
		return begin("Anwendungen werden geprüft.", nil)
	case "appinstall", "appupgrade", "appuninstall":
		if !ValidId(id) {
			return sys.Fail("Ungültige Paket-Kennung.")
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
		message := map[string]string{"appinstall": "Installation gestartet.", "appupgrade": "Aktualisierung gestartet.", "appuninstall": "Deinstallation gestartet."}[op]
		return started(message, m.installs.add(op, id, name, r.Args["version"], r.Args["extra"]))
	case "extra":
		// Mehrere Einträge stehen in „ids“, ein einzelner in „id“.
		ids := split(or(r.Args["ids"], id))
		slices.Sort(ids)
		ids = slices.Compact(ids)
		if len(ids) > maxExtras {
			return sys.Fail(fmt.Sprintf("Höchstens %d Einträge auf einmal.", maxExtras))
		}
		if len(ids) == 0 || slices.ContainsFunc(ids, func(i string) bool { return !extraId.MatchString(i) }) {
			return sys.Fail("Unbekannter Eintrag.")
		}
		return begin("Gestartet. Das kann eine Weile dauern.", ids)
	case "scan", "install":
		ids := split(r.Args["ids"])
		if slices.ContainsFunc(ids, func(i string) bool { return !safeId.MatchString(i) }) {
			return sys.Fail("Ungültige Update-Kennung.")
		}
		m.mu.Lock()
		running, available := m.job, len(m.available)
		m.mu.Unlock()
		switch {
		case running == "scan":
			return sys.Fail("Es wird gerade nach Updates gesucht.")
		case running != "":
			return sys.Fail("Es werden gerade Updates installiert.")
		case op == "install" && len(ids) == 0 && available == 0:
			return sys.Fail("Es sind keine Updates verfügbar.")
		case op == "scan":
			return begin("Suche nach Updates gestartet.", nil)
		}
		return begin("Installation gestartet. Das kann eine Weile dauern.", ids)
	}
	return sys.Fail("Unbekannte Aktion.")
}

// start beginnt einen Auftrag im Hintergrund; false, wenn schon einer läuft.
func (m *manager) start(op string, ids []string, id string, quit quitMode) bool {
	m.mu.Lock()
	defer m.mu.Unlock()
	if m.job != "" {
		return false
	}
	m.job, m.progress, m.lastError = op, 0, ""
	if op != "scan" && op != "appscan" {
		m.output.Clear()
		m.runs.clear()
	}
	switch op {
	case "scan":
		m.message = "Suche nach Updates …"
	case "install":
		m.message = "Updates werden heruntergeladen …"
	case "extra":
		m.message = fmt.Sprintf("%d Programme werden vorbereitet …", len(ids))
		if len(ids) == 1 {
			m.message = m.extraName(ids[0]) + " wird vorbereitet …"
		}
	case "appscan":
		m.message = "Anwendungen werden geprüft …"
	case "brewinstall":
		m.message = "Homebrew wird installiert …"
	case "flathubinstall":
		m.message = "Flathub wird eingerichtet …"
	}
	go func() {
		problem := m.work(context.Background(), op, ids, quit)
		m.revision.Add(1)
		m.mu.Lock()
		m.lastError, m.job, m.message, m.progress = problem, "", "", 0
		m.mu.Unlock()
		m.complete(id, problem)
	}()
	return true
}

func text(err error) string {
	if err == nil {
		return ""
	}
	return err.Error()
}

func (m *manager) work(ctx context.Context, op string, ids []string, quit quitMode) (problem string) {
	defer func() {
		if r := recover(); r != nil {
			problem = fmt.Sprintf("Der Auftrag ist gescheitert: %v", r)
		}
	}()
	changes := op == "install" || op == "extra"
	switch op {
	case "brewinstall":
		problem = text(installBrew(ctx))
	case "flathubinstall":
		problem = text(addFlathub(ctx, nil))
	case "extra":
		problem = m.runExtras(ctx, ids, quit)
	case "install":
		problem = m.install(ctx, ids, quit)
	}
	if changes {
		// Eingespielt ist jetzt alles. Was noch kommt, ist nur die Suche nach dem neuen Stand.
		m.output.Line("[programm] Neue Suche nach Updates")
		m.mu.Lock()
		m.job, m.progress, m.message = "scan", 0, "Neue Suche nach Updates …"
		m.mu.Unlock()
	}
	var err error
	if op == "install" || op == "scan" {
		// Scheitert die Hauptsuche, sollen die weiteren Quellen trotzdem erscheinen.
		err = m.scan(ctx)
	} else if op != "extra" || slices.ContainsFunc(ids, func(i string) bool { return strings.HasPrefix(i, "adopt:") }) {
		err = m.appScan(ctx)
	}
	problem = or(problem, text(err))
	// Auf dem Mac braucht der Reiter „Software“ den Vergleich der Apps, dort gehört er auch zur Suche nach Anwendungen.
	if changes || op == "scan" || op == "appscan" && sys.Mac {
		m.extraScan(ctx)
	}
	if changes {
		m.output.Line("Die Listen sind auf dem neuen Stand.")
	}
	return problem
}

func (m *manager) show(percent int, message string) {
	m.mu.Lock()
	m.progress, m.message = percent, message
	m.mu.Unlock()
}

// ---------- Suchen ----------

func updatesOf(apps []App) []Update {
	var list []Update
	for _, a := range apps {
		if sys.Val(a.Available) != "" {
			list = append(list, Update{Id: a.Source + ":" + a.Id, Title: a.Name, Category: sys.Ptr(labelOf(a.Source)), Status: "available", Source: &a.Source, CurrentVersion: &a.Version, NewVersion: a.Available})
		}
	}
	return list
}

func (m *manager) scan(ctx context.Context) error {
	m.show(10, "Paketlisten werden aktualisiert …")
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
	m.show(90, "Weitere Quellen werden geprüft …")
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
	return m.runAll(items, 100, doing, func(id, _ string) error {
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
func (m *manager) runAll(items []target, share int, doing func(string) string, run func(id, name string) error) string {
	var problems []string
	show := func() {
		if percent, text := m.runs.now(share); text != "" {
			m.show(percent, text)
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
		m.installerCode = nil
		problem := text(run(i.id, i.name))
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
	return m.runAll(items, share, func(string) string { return "wird aktualisiert" }, func(id, name string) error {
		update := func() error {
			if !ValidId(id) {
				return errors.New("Ungültige Paket-Kennung.")
			}
			command, err := PackageCommand(ctx, id, "upgrade", "", "")
			if err != nil {
				return err
			}
			m.output.Line("[start] " + command.Display())
			code, out := command.run(30*time.Minute).Stream(ctx, m.output.Add)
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
	m.show(50, "Updates werden installiert …")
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
	code, out := c.Stream(ctx, m.output.Add)
	m.output.SetWatch(nil)
	problem := ""
	if code != 0 {
		problem = fmt.Sprintf("Installation fehlgeschlagen (Code %d): %s", code, sys.LastLine(out))
		m.output.Line("[fehler] " + problem)
	}
	p := &proof{&code, own.String()}
	// Mehrere Pakete gehen in einem Lauf. Woran er scheitert, gilt für alle zusammen.
	if len(packages) != 1 {
		report.Reports.Add(report.Run{Action: report.Upgrade, Key: allPackages, Title: "Systempakete", Source: source, Error: problem, Code: &code, Output: p.output, Custom: len(packages) > 1})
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
