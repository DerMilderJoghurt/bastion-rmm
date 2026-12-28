//go:build unix

package backups

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

const (
	pbsManager = "/usr/sbin/proxmox-backup-manager"
	pbsDebug   = "/usr/bin/proxmox-backup-debug" // beantwortet dieselben Abfragen wie die Oberfläche, nur mehr als der Manager
	pbsTasks   = "/var/log/proxmox-backup/tasks"
	pbsLimit   = 45 * time.Second
)

var (
	storeName = regexp.MustCompile(`^[A-Za-z0-9_][A-Za-z0-9._\-]*$`)
	groupText = regexp.MustCompile(`^([^:]+):(?:(.+):)?(vm|ct|host)/([^:/]+)(?::(.+))?$`)
	badSnap   = regexp.MustCompile(`((?:ns/[^\s:]+/)*(?:vm|ct|host)/[^/\s:]+/\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ)`)
	garbage   = regexp.MustCompile(`Removed garbage: ([\d.]+ \w+)`)
	skipped   = regexp.MustCompile(`(?i)(owner check failed|skipp)`)
)

func hasPBS() bool { return sys.IsFile(pbsManager) && sys.IsDir("/etc/proxmox-backup") }

func pbsList(ctx context.Context, args ...string) (sys.Node, error) {
	output, err := ask(ctx, pbsLimit, pbsManager, append(args, "--output-format", "json")...)
	if err != nil {
		return sys.Node{}, err
	}
	return sys.Parse(output)
}

func pbsApi(ctx context.Context, method, path string, args ...string) (sys.Node, error) {
	if !sys.IsFile(pbsDebug) {
		return sys.Node{}, errors.New("proxmox-backup-debug fehlt.")
	}
	output, err := ask(ctx, pbsLimit, pbsDebug, append(append([]string{"api", method, path}, args...), "--output-format", "json")...)
	if err != nil {
		return sys.Node{}, err
	}
	return sys.Parse(output)
}

type pbsTask struct {
	upid, kind, id, status string
	start, end             time.Time
}

type pbsLog struct {
	lines, damaged []string
	problem        string
	freed          int64
	skipped        int
	percent        *int
}

var pbsKnown = map[string]pbsLog{}

func parsePbs(lines []string) pbsLog {
	l := pbsLog{lines: clean(lines), percent: lastPercent(lines)}
	for _, line := range lines {
		low := strings.ToLower(line)
		// Vor jeder Zeile steht die Uhrzeit.
		_, text, _ := strings.Cut(line, ": ")
		switch {
		case strings.HasPrefix(text, "TASK ERROR: "):
			l.problem = strings.TrimPrefix(text, "TASK ERROR: ")
		case strings.HasPrefix(line, "TASK ERROR: "):
			l.problem = strings.TrimPrefix(line, "TASK ERROR: ")
		case garbage.MatchString(line):
			l.freed = size(garbage.FindStringSubmatch(line)[1])
		case skipped.MatchString(line):
			l.skipped++
		}
		if m := badSnap.FindString(line); m != "" && (strings.Contains(low, "failed") || strings.HasPrefix(strings.TrimSpace(text), m)) && !slices.Contains(l.damaged, m) {
			l.damaged = append(l.damaged, m)
		}
	}
	return l
}

type pbsState struct {
	version string
	stores  []string
	about   map[string]string
	verify  []sys.Node
	prune   []sys.Node
	sync    []sys.Node
	gc      []sys.Node
	tasks   []pbsTask
	names   map[string]string // „store:ns:vm/103“ → Name aus den Notizen
	log     func(t pbsTask) pbsLog
}

// firstOf nimmt die ausführliche Liste mit dem nächsten Termin und sonst die einfache.
func firstOf(ctx context.Context, api string, args ...string) []sys.Node {
	if n, err := pbsApi(ctx, "get", api); err == nil && n.IsList() {
		return n.Items()
	}
	n, _ := pbsList(ctx, args...)
	return n.Items()
}

// Aufträge und Namen der letzten vollen Abfrage, für das schnelle Nachsehen.
var pbsStatic struct {
	at    time.Time
	state pbsState
}

func readPbs(ctx context.Context, names, quick bool) (pbsState, error) {
	if quick && time.Since(pbsStatic.at) < staticFor {
		s := pbsStatic.state
		s.tasks = nil
		return s, s.readTasks(ctx)
	}
	s := pbsState{about: map[string]string{}, names: map[string]string{}}
	stores, err := pbsList(ctx, "datastore", "list")
	if err != nil {
		return s, err
	}
	for _, d := range stores.Items() {
		if name := d.Get("name").Str(); storeName.MatchString(name) {
			s.stores = append(s.stores, name)
		}
	}
	s.verify = firstOf(ctx, "/admin/verify", "verify-job", "list")
	s.prune = firstOf(ctx, "/admin/prune", "prune-job", "list")
	s.sync = firstOf(ctx, "/admin/sync", "sync-job", "list")
	s.gc = firstOf(ctx, "/admin/gc", "garbage-collection", "list")
	if usage, err := pbsApi(ctx, "get", "/status/datastore-usage"); err == nil {
		for _, u := range usage.Items() {
			if used, total := sys.Val(u.Get("used").Int()), sys.Val(u.Get("total").Int()); total > 0 {
				s.about[u.Get("store").Str()] = fmt.Sprintf("Datenspeicher %s, %d %% belegt", u.Get("store").Str(), used*100/total)
			}
		}
	}
	if names {
		s.version = pbsVersion(ctx)
		for _, store := range s.stores {
			groups, err := pbsApi(ctx, "get", "/admin/datastore/"+store+"/groups")
			if err != nil {
				continue
			}
			for _, g := range groups.Items() {
				if text := sys.Single(g.Get("comment").Str()); text != "" && len(text) <= 80 {
					s.names[store+"::"+g.Get("backup-type").Str()+"/"+g.Get("backup-id").Text()] = text
				}
			}
			// Der Name steht meist an der einzelnen Sicherung: Proxmox VE schreibt ihn als Notiz dazu.
			if snaps, err := pbsApi(ctx, "get", "/admin/datastore/"+store+"/snapshots"); err == nil {
				newest := map[string]int64{}
				for _, n := range snaps.Items() {
					key, at, text := store+"::"+n.Get("backup-type").Str()+"/"+n.Get("backup-id").Text(), sys.Val(n.Get("backup-time").Int()), sys.Single(n.Get("comment").Str())
					if text != "" && len(text) <= 80 && at > newest[key] {
						newest[key], s.names[key] = at, text
					}
				}
			}
		}
	}
	if names {
		pbsStatic.at, pbsStatic.state = time.Now(), s
	}
	return s, s.readTasks(ctx)
}

func (s *pbsState) readTasks(ctx context.Context) error {
	tasks, err := pbsList(ctx, "task", "list", "--all", "--limit", "1000")
	if err != nil {
		return err
	}
	for _, t := range tasks.Items() {
		s.tasks = append(s.tasks, pbsTask{t.Get("upid").Str(), t.Get("worker_type").Str(), strings.ReplaceAll(t.Get("worker_id").Str(), `\x3a`, ":"), t.Get("status").Str(), unix(t.Get("starttime")), unix(t.Get("endtime"))})
	}
	// Fertige Protokolle ändern sich nicht mehr, behalten wird nur, was noch in der Liste steht.
	for upid := range pbsKnown {
		if !slices.ContainsFunc(s.tasks, func(t pbsTask) bool { return t.upid == upid }) {
			delete(pbsKnown, upid)
		}
	}
	s.log = func(t pbsTask) pbsLog {
		l, ok := pbsKnown[t.upid]
		if !ok {
			if l = parsePbs(taskLog(pbsTasks, t.upid)); !t.end.IsZero() {
				pbsKnown[t.upid] = l
			}
		}
		return l
	}
	return nil
}

func pbsVersion(ctx context.Context) string {
	text := sys.Read(ctx, 15*time.Second, pbsManager, "version")
	return sys.Find(regexp.MustCompile(`\d+\.\d+(?:\.\d+)?(?:-\d+)?`), strings.Replace(text, "proxmox-backup-server", "", 1))
}

var pbsKinds = map[string]string{"verify": "Prüfen (Verify)", "prune": "Alte Sicherungen entfernen (Prune)", "gc": "Garbage Collection", "sync": "Abgleich (Sync)"}

func pbsJobs(ctx context.Context, quick bool) []Job {
	s, err := readPbs(ctx, true, quick)
	if err != nil {
		return broken(PBS, err.Error())
	}
	return s.list()
}

func (s pbsState) list() []Job {
	var list []Job
	base := func(kind, label string, n sys.Node, store string) Job {
		title := sys.Short(sys.Single(n.Get("comment").Str()), 120)
		if title == "" {
			if title = label; len(s.stores) > 1 || kind == "sync" {
				title += " " + store
			}
		}
		for i := 2; slices.ContainsFunc(list, func(j Job) bool { return j.Title == title }); i++ {
			title = fmt.Sprintf("%s (%d)", strings.TrimSuffix(title, fmt.Sprintf(" (%d)", i-1)), i)
		}
		about := s.about[store]
		return Job{Product: PBS, Id: kind + ":" + cmp.Or(n.Get("id").Str(), store), Title: title, Kind: pbsKinds[kind], Type: kind, Modes: "normal", Stops: nowStop, Target: store, Store: store, Version: s.version, About: about,
			Next: unix(n.Get("next-run")), Off: n.Get("schedule").Str() == "" || n.Get("disable").Bool()}
	}
	alone := func(jobs []sys.Node, store string) bool {
		n := 0
		for _, j := range jobs {
			if j.Get("store").Str() == store {
				n++
			}
		}
		return n == 1
	}
	fill := func(j *Job, n sys.Node, worker string, jobs []sys.Node) {
		id, store := n.Get("id").Str(), n.Get("store").Str()
		for _, t := range s.tasks {
			if t.kind != worker {
				continue
			}
			parts := strings.Split(t.id, ":")
			// Aufräumen nennt je nach Version nur den Datenspeicher, dann passt es nur, wenn es dort genau einen Auftrag gibt.
			if t.upid != n.Get("last-run-upid").Str() && !(id != "" && slices.Contains(parts, id)) && !(parts[0] == store && len(parts) == 1 && alone(jobs, store)) {
				continue
			}
			j.Runs = append(j.Runs, s.task(t, j.Type))
		}
		list = append(list, *j)
	}
	for _, n := range s.verify {
		j := base("verify", "Prüfung", n, n.Get("store").Str())
		fill(&j, n, "verificationjob", s.verify)
	}
	for _, n := range s.prune {
		j := base("prune", "Aufräumen", n, n.Get("store").Str())
		j.Note = keepText(n)
		fill(&j, n, "prunejob", s.prune)
	}
	for _, n := range s.gc {
		store := n.Get("store").Str()
		if store == "" {
			continue
		}
		j := base("gc", "Speicher freigeben", n, store)
		j.Id = "gc:" + store
		for _, t := range s.tasks {
			if t.kind == "garbage_collection" && t.id == store {
				j.Runs = append(j.Runs, s.task(t, "gc"))
			}
		}
		list = append(list, j)
	}
	for _, n := range s.sync {
		local, remote := n.Get("store").Str(), n.Get("remote-store").Str()
		if at := n.Get("remote").Str(); at != "" {
			remote = at + ", " + remote
		}
		push := n.Get("sync-direction").Str() == "push"
		j := base("sync", map[bool]string{true: "Kopie nach", false: "Kopie von"}[push], n, cmp.Or(remote, local))
		j.Store, j.About = local, s.about[local]
		if push {
			j.Kind += ", Push"
		} else {
			j.Kind, j.Target = j.Kind+", Pull", local
		}
		fill(&j, n, "syncjob", s.sync)
	}
	return append(list, s.groups()...)
}

func (s pbsState) task(t pbsTask, kind string) Run {
	r := Run{Start: t.start, End: t.end, Result: outcome(t.status, !t.end.IsZero()), upid: t.upid, Mode: pbsKinds[kind]}
	l := s.log(t)
	r.Log = fit(l.lines)
	if r.Result == "" {
		r.Percent = l.percent
		return r
	}
	r.Size = l.freed
	if r.Result == "ok" || r.Result == "unknown" {
		return r
	}
	r.Note = cmp.Or(l.problem, t.status)
	store, _, _ := strings.Cut(t.id, ":")
	switch {
	case len(l.damaged) > 0:
		var objects, whose []string
		for _, d := range l.damaged {
			parts := strings.Split(d, "/")
			group, at := strings.Join(parts[len(parts)-3:len(parts)-1], "/"), parts[len(parts)-1]
			name := cmp.Or(s.names[store+"::"+group], group)
			if !slices.Contains(whose, name) {
				whose = append(whose, name)
			}
			when := at
			if v, err := time.Parse(time.RFC3339, at); err == nil {
				when = v.Local().Format("02.01.2006, 15:04 Uhr")
			}
			objects = append(objects, object(name+" ("+group+")", "bad", 0, 0, 0, "Sicherung vom "+when+" ist beschädigt."))
		}
		r.Objects = fit(objects)
		if n := len(l.damaged); n == 1 {
			r.Note = "1 Sicherung von " + whose[0] + " ist beschädigt."
		} else {
			r.Note = fmt.Sprintf("%d Sicherungen von %s sind beschädigt.", n, sys.Short(strings.Join(whose, ", "), 200))
		}
	case l.skipped > 0 && r.Result == "warn":
		r.Note = map[bool]string{true: "1 Gruppe übersprungen.", false: fmt.Sprintf("%d Gruppen übersprungen.", l.skipped)}[l.skipped == 1]
	}
	return r
}

// groups sind die Sicherungen, die hier landen, je Gast oder Rechner ein Eintrag. Gehört der sendende Proxmox VE zu Bastion, zeigt der Server stattdessen dessen Auftrag.
func (s pbsState) groups() []Job {
	index, list := map[string]int{}, []Job{}
	for _, t := range s.tasks {
		m := groupText.FindStringSubmatch(t.id)
		if t.kind != "backup" || m == nil {
			continue
		}
		store, ns, kind, id := m[1], cmp.Or(m[2], m[5]), m[3], m[4]
		key := store + ":" + ns + ":" + kind + "/" + id
		i, ok := index[key]
		if !ok {
			if len(list) >= 500 {
				continue
			}
			label := map[string]string{"vm": "VM", "ct": "CT", "host": "Rechner"}[kind] + " " + id
			if name := s.names[key]; name != "" && name != id {
				label += " „" + name + "“"
			}
			j := Job{Product: PBS, Id: "guest:" + key, Title: label, Kind: "Anderer Proxmox VE, nicht in Bastion", Type: "guest", Target: store, Store: store, Version: s.version, About: s.about[store], Guests: []string{id},
				Locked: "Der sendende Proxmox-Server ist nicht in Bastion. Starten geht nur dort."}
			if ns != "" {
				j.Target += ", " + ns
				j.Store += "|" + ns
			}
			if kind == "host" {
				j.Kind, j.Locked = "Rechner mit Backup-Client", "Diese Sicherung startet der Rechner selbst. Starten geht nur dort."
			}
			i = len(list)
			index[key] = i
			list = append(list, j)
		}
		if len(list[i].Runs) >= RunsPerJob {
			continue
		}
		r := Run{Start: t.start, End: t.end, Result: outcome(t.status, !t.end.IsZero()), upid: t.upid}
		if r.Result == "bad" || r.Result == "warn" {
			r.Note = t.status
		}
		if len(list[i].Runs) < detailedPerJob {
			r.Log = fit(s.log(t).lines)
		}
		list[i].Runs = append(list[i].Runs, r)
	}
	slices.SortStableFunc(list, func(a, b Job) int { return cmp.Compare(a.Title, b.Title) })
	return list
}

var keepParts = []struct{ key, one, many string }{{"keep-last", "neueste Sicherung", "neuesten Sicherungen"}, {"keep-hourly", "Stunde", "Stunden"}, {"keep-daily", "Tag", "Tage"}, {"keep-weekly", "Woche", "Wochen"}, {"keep-monthly", "Monat", "Monate"}, {"keep-yearly", "Jahr", "Jahre"}}

func keepText(n sys.Node) string {
	var parts []string
	for _, k := range keepParts {
		if v := n.Get(k.key).Int(); v != nil && *v > 0 {
			parts = append(parts, fmt.Sprintf("%d %s", *v, map[bool]string{true: k.one, false: k.many}[*v == 1]))
		}
	}
	if len(parts) == 0 {
		return ""
	}
	last := parts[len(parts)-1]
	if len(parts) > 1 {
		last = strings.Join(parts[:len(parts)-1], ", ") + " und " + last
	}
	return "Es bleiben: " + last + "."
}

// ---- Starten, abbrechen, Vorschau ----

func pbsOrder(ctx context.Context, id string) (kind, name string, err error) {
	kind, name, _ = strings.Cut(id, ":")
	if !jobId.MatchString(name) {
		return "", "", errors.New("Diesen Auftrag gibt es auf dem Backup Server nicht.")
	}
	lists := map[string][]string{"verify": {"verify-job", "list"}, "prune": {"prune-job", "list"}, "sync": {"sync-job", "list"}, "gc": {"datastore", "list"}}
	args, ok := lists[kind]
	if !ok {
		return "", "", errors.New("Diese Sicherung lässt sich nur auf dem Gerät starten, das sie schickt.")
	}
	if kind == "sync" {
		// Ab Version 3.3 zeigt die Liste ohne Angabe nur eine Richtung.
		if n, err := pbsList(ctx, "sync-job", "list", "--sync-direction", "all"); err == nil {
			if slices.ContainsFunc(n.Items(), func(j sys.Node) bool { return j.Get("id").Str() == name }) {
				return kind, name, nil
			}
		}
	}
	n, err := pbsList(ctx, args...)
	if err != nil {
		return "", "", err
	}
	if !slices.ContainsFunc(n.Items(), func(j sys.Node) bool { return cmp.Or(j.Get("id").Str(), j.Get("name").Str()) == name }) {
		return "", "", errors.New("Diesen Auftrag gibt es auf dem Backup Server nicht mehr.")
	}
	return kind, name, nil
}

func startPBS(ctx context.Context, o order) (string, error) {
	kind, name, err := pbsOrder(ctx, o.Id)
	if err != nil {
		return "", err
	}
	if kind != o.Type || o.Mode != "normal" {
		return "", errors.New("Der Auftrag passt nicht mehr zu dem, was hier eingerichtet ist. Bitte neu laden.")
	}
	s, err := readPbs(ctx, false, false)
	if err != nil {
		return "", err
	}
	if j, ok := find(s.list(), o.Id); ok && j.running() != nil {
		return "", errors.New("Dieser Auftrag läuft gerade schon.")
	}
	args := []string{kind + "-job", "run", name}
	if kind == "gc" {
		args = []string{"garbage-collection", "start", name}
	}
	// Mit JSON als Ausgabe wartet das Programm nicht auf das Ende. Ältere Versionen tun es doch, die Aufgabe läuft dann trotzdem im Dienst weiter.
	if _, err = ask(ctx, 20*time.Second, pbsManager, append(args, "--output-format", "json")...); err != nil && !strings.Contains(err.Error(), "rechtzeitig") {
		return "", err
	}
	return fmt.Sprintf("„%s“ gestartet.", o.Name), nil
}

func stopPBS(ctx context.Context, o order) (string, error) {
	if o.Mode != nowStop {
		return "", errors.New("Der Backup Server kann eine Aufgabe nur sofort abbrechen.")
	}
	s, err := readPbs(ctx, false, false)
	if err != nil {
		return "", err
	}
	j, _ := find(s.list(), o.Id)
	r := j.running()
	if r == nil || !upidText.MatchString(r.upid) {
		return "", errors.New("Dieser Auftrag läuft gerade nicht.")
	}
	if j.Type == "guest" {
		return "", errors.New("Diese Sicherung lässt sich nur auf dem Gerät abbrechen, das sie schickt.")
	}
	if _, err := ask(ctx, pbsLimit, pbsManager, "task", "stop", r.upid); err != nil {
		return "", err
	}
	return fmt.Sprintf("„%s“ wird abgebrochen.", o.Name), nil
}

// preview ist BackupPrunePreview.
type preview struct {
	Remove  int      `json:"remove"`
	Total   int      `json:"total"`
	Groups  int      `json:"groups"`
	Guarded int      `json:"guarded"`
	Partial bool     `json:"partial"`
	Keep    *string  `json:"keep"`
	Items   []string `json:"items"`
}

// prunePreview fragt für jede Gruppe, was die Regeln des Auftrags löschen würden. Gelöscht wird dabei nichts (dry-run).
func prunePreview(ctx context.Context, id string) (preview, error) {
	p := preview{Items: []string{}}
	kind, name, err := pbsOrder(ctx, id)
	if err != nil {
		return p, err
	}
	if kind != "prune" {
		return p, errors.New("Eine Vorschau gibt es nur für das Aufräumen.")
	}
	jobs, err := pbsList(ctx, "prune-job", "list")
	if err != nil {
		return p, err
	}
	var job sys.Node
	for _, j := range jobs.Items() {
		if j.Get("id").Str() == name {
			job = j
		}
	}
	store, ns := job.Get("store").Str(), job.Get("ns").Str()
	if !storeName.MatchString(store) {
		return p, errors.New("Der Datenspeicher des Auftrags ist nicht lesbar.")
	}
	p.Keep = sys.Str(keepText(job))
	var keep []string
	for _, k := range keepParts {
		if v := job.Get(k.key).Int(); v != nil && *v > 0 {
			keep = append(keep, "--"+k.key, fmt.Sprint(*v))
		}
	}
	if len(keep) == 0 {
		return p, errors.New("Der Auftrag nennt keine Regel, was bleiben soll. Er löscht deshalb nichts.")
	}
	where := []string{}
	if ns != "" {
		where = []string{"--ns", ns}
	}
	path := "/admin/datastore/" + store
	groups, err := pbsApi(ctx, "get", path+"/groups", where...)
	if err != nil {
		return p, err
	}
	// Untergeordnete Namensräume räumt der Auftrag mit auf, hier zählt nur der oberste.
	if spaces, err := pbsApi(ctx, "get", path+"/namespace"); err != nil || len(spaces.Items()) > 1 && job.Get("max-depth").Text() != "0" {
		p.Partial = true
	}
	end := time.Now().Add(25 * time.Second)
	for _, g := range groups.Items() {
		if time.Now().After(end) {
			p.Partial = true
			break
		}
		kind, id := g.Get("backup-type").Str(), g.Get("backup-id").Text()
		list, err := pbsApi(ctx, "create", path+"/prune", append(append([]string{"--backup-type", kind, "--backup-id", id, "--dry-run", "true"}, where...), keep...)...)
		if err != nil {
			return p, err
		}
		p.add(kind+"/"+id, sys.Single(g.Get("comment").Str()), list)
	}
	return p, nil
}

func (p *preview) add(group, name string, list sys.Node) {
	p.Groups++
	for _, n := range list.Items() {
		p.Total++
		if n.Get("protected").Bool() {
			p.Guarded++
		}
		if n.Has("keep") && !n.Get("keep").Bool() && !n.Get("protected").Bool() {
			p.Remove++
			if len(p.Items) < 500 {
				label := group
				if name != "" {
					label = name + " (" + group + ")"
				}
				p.Items = append(p.Items, label+", "+unix(n.Get("backup-time")).Format("02.01.2006, 15:04"))
			}
		}
	}
}
