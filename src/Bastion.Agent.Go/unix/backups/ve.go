//go:build unix

package backups

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"maps"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/sys"
	"bastion-agent/unix/virt"
)

const (
	pvesh   = "/usr/bin/pvesh"
	veTasks = "/var/log/pve/tasks"
	veLimit = 38 * time.Second
	maxTask = 400
)

var (
	vmidList = regexp.MustCompile(`^\d{1,9}(,\d{1,9})*$`)
	jobId    = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9_.:\-]{0,99}$`)
	nodeText = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9.\-]{0,62}$`)
	flagName = regexp.MustCompile(`^[a-z][a-z0-9\-]{1,40}$`)
)

func hasVE() bool { return virt.IsProxmox() }

func ask(ctx context.Context, timeout time.Duration, file string, args ...string) (string, error) {
	code, output, problem := sys.Command{File: file, Args: args, Timeout: timeout}.Split(ctx)
	name := filepath.Base(file)
	switch {
	case code == 0:
		return output, nil
	case problem == sys.Timeout:
		return "", errors.New(name + " hat nicht rechtzeitig geantwortet.")
	}
	return "", errors.New(cmp.Or(sys.Short(sys.LastLine(problem), 400), sys.Short(sys.LastLine(output), 400), name+" meldet einen Fehler."))
}

func pveGet(ctx context.Context, path string, args ...string) (sys.Node, error) {
	output, err := ask(ctx, veLimit, pvesh, append(append([]string{"get", path}, args...), "--output-format", "json")...)
	if err != nil {
		return sys.Node{}, err
	}
	return sys.Parse(output)
}

func node() string {
	name, _ := os.Hostname()
	name, _, _ = strings.Cut(name, ".")
	return name
}

type veGuest struct {
	id, name, node, pool string
	template             bool
}

type veState struct {
	jobs     []sys.Node
	guests   []veGuest
	stores   map[string]sys.Node
	runs     []veRun
	nodes    []string
	clusters bool
}

type veRun struct {
	upid, status string
	start, end   time.Time
	log          veLog
	lines        []string
}

// Fertige Protokolle ändern sich nicht mehr. Behalten wird nur, was noch in der Liste steht.
var veKnown = map[string]veRun{}

// Aufträge, Gäste und Ziele der letzten vollen Abfrage, für das schnelle Nachsehen.
var veStatic struct {
	at      time.Time
	state   veState
	version string
}

func readVe(ctx context.Context, quick bool) (veState, error) {
	if quick && time.Since(veStatic.at) < staticFor {
		s := veStatic.state
		return s, s.readTasks(ctx)
	}
	var s veState
	jobs, err := pveGet(ctx, "/cluster/backup")
	if err != nil {
		return s, err
	}
	s.jobs = jobs.Items()
	all, err := pveGet(ctx, "/cluster/resources")
	if err != nil {
		return s, err
	}
	for _, r := range all.Items() {
		switch r.Get("type").Str() {
		case "qemu", "lxc":
			s.guests = append(s.guests, veGuest{r.Get("vmid").Text(), r.Get("name").Str(), r.Get("node").Str(), r.Get("pool").Str(), r.Get("template").Text() == "1"})
		case "node":
			if r.Get("status").Str() == "online" && nodeText.MatchString(r.Get("node").Str()) {
				s.nodes = append(s.nodes, r.Get("node").Str())
			}
		}
	}
	s.clusters = len(s.nodes) > 1
	s.stores = map[string]sys.Node{}
	if stores, err := pveGet(ctx, "/storage"); err == nil {
		for _, n := range stores.Items() {
			s.stores[n.Get("storage").Str()] = n
		}
	}
	veStatic.at, veStatic.state = time.Now(), s
	return s, s.readTasks(ctx)
}

func (s *veState) readTasks(ctx context.Context) error {
	tasks, err := pveGet(ctx, "/nodes/"+node()+"/tasks", "--typefilter", "vzdump", "--source", "all", "--limit", fmt.Sprint(maxTask))
	if err != nil {
		return err
	}
	seen := map[string]veRun{}
	for _, t := range tasks.Items() {
		upid, end := t.Get("upid").Str(), unix(t.Get("endtime"))
		r, ok := veKnown[upid]
		if !ok || r.end.IsZero() {
			lines := taskLog(veTasks, upid)
			r = veRun{upid, cmp.Or(t.Get("status").Str(), t.Get("exitstatus").Str()), unix(t.Get("starttime")), end, parseVe(lines), clean(lines)}
		}
		if len(seen) >= 60 && !r.end.IsZero() {
			r.lines = nil
		}
		seen[upid] = r
		s.runs = append(s.runs, r)
	}
	veKnown = seen
	return nil
}

func (s veState) name(id string) string {
	for _, g := range s.guests {
		if g.id == id {
			return cmp.Or(g.name, "VM "+id)
		}
	}
	return "VM " + id
}

func split(text string) []string {
	return strings.FieldsFunc(text, func(r rune) bool { return r == ',' || r == ';' || r == ' ' })
}

// members sind die Gäste eines Auftrags im ganzen Verbund.
func (s veState) members(job sys.Node) []string {
	if ids := split(job.Get("vmid").Text()); len(ids) > 0 {
		return ids
	}
	skip, pool := split(job.Get("exclude").Text()), job.Get("pool").Str()
	var ids []string
	for _, g := range s.guests {
		if !slices.Contains(skip, g.id) && (pool == "" || g.pool == pool) && (pool != "" || job.Get("all").Text() == "1") {
			ids = append(ids, g.id)
		}
	}
	return ids
}

func same(a, b []string) bool {
	a, b = slices.Sorted(slices.Values(a)), slices.Sorted(slices.Values(b))
	return slices.Equal(a, b)
}

func veId(job sys.Node) string { return cmp.Or(job.Get("id").Str(), job.Get("id").Text()) }

// owner ordnet einen Lauf seinem Auftrag zu. Neuere Versionen schreiben die Kennung dazu, sonst zählt, ob Gäste und Ziel genau passen.
func (s veState) owner(r veRun, started map[string]string) string {
	if id := cmp.Or(r.log.args["job-id"], started[r.upid]); id != "" {
		return id
	}
	is := func(key string, job sys.Node) bool { return job.Get(key).Text() == "1" }
	for _, exact := range []bool{true, false} {
		for _, job := range s.jobs {
			if r.log.args["storage"] != "" && job.Get("storage").Str() != "" && r.log.args["storage"] != job.Get("storage").Str() {
				continue
			}
			if mode := r.log.args["mode"]; mode != "" && mode != cmp.Or(job.Get("mode").Str(), "snapshot") {
				continue
			}
			switch {
			case is("all", job):
				if r.log.args["all"] == "1" && same(split(r.log.args["exclude"]), split(job.Get("exclude").Text())) {
					return veId(job)
				}
			case job.Get("pool").Str() != "":
				if r.log.args["pool"] == job.Get("pool").Str() {
					return veId(job)
				}
			case exact:
				if same(r.log.vmids, split(job.Get("vmid").Text())) {
					return veId(job)
				}
			// Im Verbund sichert jeder Server nur seinen Teil der Gäste.
			case s.clusters && len(r.log.vmids) > 0 && r.log.args["quiet"] == "1":
				all := split(job.Get("vmid").Text())
				if !slices.ContainsFunc(r.log.vmids, func(id string) bool { return !slices.Contains(all, id) }) {
					return veId(job)
				}
			}
		}
	}
	return ""
}

func (s veState) run(r veRun, total int) Run {
	run := Run{Start: r.start, End: r.end, Result: outcome(r.status, !r.end.IsZero()), upid: r.upid, Mode: map[string]string{"snapshot": "Im Betrieb", "suspend": "Angehalten", "stop": "Heruntergefahren"}[r.log.args["mode"]]}
	var objects []string
	var bad, warned []guest
	for _, g := range r.log.guests {
		run.Sent += g.sent
		run.Processed += g.size
		name := cmp.Or(g.name, s.name(g.id))
		result := g.result
		if result == "bad" {
			bad = append(bad, g)
			run.Failed = append(run.Failed, Machine{g.id, name})
		} else if result == "warn" {
			warned = append(warned, g)
		}
		objects = append(objects, object(fmt.Sprintf("%s (%s %s)", name, map[bool]string{true: "CT", false: "VM"}[g.kind == "lxc"], g.id), result, g.size, g.sent, g.seconds, g.note))
	}
	run.Size, run.Objects, run.Log = run.Sent, fit(objects), fit(r.lines)
	if run.Result == "" {
		done := 0
		for _, g := range r.log.guests {
			if g.result != "" {
				done++
			}
		}
		if total = max(total, len(r.log.guests)); total > 0 && len(r.log.guests) > 0 {
			p := min(99, (done*100+sys.Val(r.log.percent))/total)
			run.Percent = &p
		}
		return run
	}
	first := func(list []guest) string { return cmp.Or(list[0].name, s.name(list[0].id)) + ", " + list[0].note }
	switch {
	case len(bad) > 0 && len(r.log.guests) == 1:
		run.Note = first(bad)
	case len(bad) > 0:
		run.Note = fmt.Sprintf("%d von %d fehlgeschlagen: %s", len(bad), len(r.log.guests), first(bad))
	case run.Result == "bad":
		run.Note = cmp.Or(r.log.problem, r.status)
	case len(warned) > 0:
		run.Note = first(warned)
	case run.Result == "warn":
		run.Note = r.status
	}
	return run
}

func veTitle(job sys.Node, members []string, s veState) string {
	switch {
	case job.Get("comment").Str() != "":
		return sys.Short(sys.Single(job.Get("comment").Str()), 120)
	case job.Get("all").Text() == "1":
		return "Alle Gäste"
	case job.Get("pool").Str() != "":
		return "Pool " + job.Get("pool").Str()
	case len(members) == 1:
		return s.name(members[0])
	}
	return fmt.Sprintf("%d Gäste", len(members))
}

func veJobs(ctx context.Context, quick bool) []Job {
	s, err := readVe(ctx, quick)
	if err != nil {
		return broken(VE, err.Error())
	}
	if !quick {
		veStatic.version = virt.ProxmoxVersion(ctx)
	}
	return s.list(veStatic.version, loadStarted())
}

func (s veState) list(version string, started map[string]string) []Job {
	version, _, _ = strings.Cut(version, "/")
	byJob := map[string][]veRun{}
	for _, r := range s.runs {
		id := s.owner(r, started)
		byJob[id] = append(byJob[id], r)
	}
	var list []Job
	titles := map[string]int{}
	for _, job := range s.jobs {
		if only := job.Get("node").Str(); only != "" && only != node() && !(len(byJob[veId(job)]) > 0) {
			continue
		}
		members := s.members(job)
		storage := cmp.Or(job.Get("storage").Str(), job.Get("dumpdir").Str())
		what := fmt.Sprintf("%d Gäste", len(members))
		if len(members) == 1 {
			what = s.name(members[0])
		}
		mode := map[string]string{"stop": "Stop", "suspend": "Suspend"}[job.Get("mode").Str()]
		kind := []string{what, cmp.Or(mode, "Snapshot")}
		if c := job.Get("compress").Text(); c != "" && c != "0" {
			kind = append(kind, c)
		}
		j := Job{Product: VE, Id: veId(job), Title: veTitle(job, members, s), Kind: strings.Join(kind, ", "), Type: "vzdump", Modes: "normal", Stops: nowStop, Target: storage, Version: version, Guests: members,
			Off: job.Has("enabled") && job.Get("enabled").Text() == "0", Next: unix(job.Get("next-run")), Store: s.store(storage)}
		if titles[j.Title]++; titles[j.Title] > 1 {
			j.Title = fmt.Sprintf("%s (%d)", j.Title, titles[j.Title])
		}
		if len(members) == 0 {
			j.Modes, j.Locked = "", "Zu diesem Auftrag gehört kein Gast."
		}
		local := 0
		for _, g := range s.guests {
			if g.node == node() && slices.Contains(members, g.id) {
				local++
			}
		}
		for _, r := range byJob[j.Id] {
			j.Runs = append(j.Runs, s.run(r, cmp.Or(local, len(members))))
		}
		list = append(list, j)
		delete(byJob, j.Id)
	}
	// Was jemand in Proxmox von Hand gestartet hat, gehört zu keinem Auftrag, soll im Verlauf aber nicht fehlen.
	var loose []Run
	for _, runs := range byJob {
		for _, r := range runs {
			loose = append(loose, s.run(r, len(r.log.vmids)))
		}
	}
	if len(loose) > 0 {
		list = append(list, Job{Product: VE, Id: "manual", Title: "Von Hand gestartet", Kind: "Einzelne Gäste, außerhalb der Aufträge", Type: "manual", Stops: nowStop, Version: version, Runs: loose, Locked: "Das ist kein Auftrag, sondern sammelt einzeln gestartete Sicherungen."})
	}
	return list
}

// store beschreibt ein Ziel auf einem Proxmox Backup Server: Server, Datenspeicher und Namensraum. Damit findet Bastion den passenden Server.
func (s veState) store(storage string) string {
	n := s.stores[storage]
	if n.Get("type").Str() != "pbs" {
		return ""
	}
	return strings.Join([]string{n.Get("server").Str(), n.Get("datastore").Str(), n.Get("namespace").Str()}, "|")
}

// ---- Starten und abbrechen ----

// Welcher Lauf zu welchem Auftrag gehört, wenn Bastion ihn gestartet hat.
func startedFile() string { return filepath.Join(sys.DataDir(), "backup-started.json") }
func loadStarted() map[string]string {
	known := map[string]string{}
	sys.Load(startedFile(), &known)
	return known
}

// Diese Angaben eines Auftrags nimmt vzdump, so wie „Jetzt ausführen“ in Proxmox. Alles andere regelt nur den Zeitplan.
var veKeep = []string{"all", "bwlimit", "compress", "dumpdir", "exclude", "exclude-path", "fleecing", "ionice", "lockwait", "mailnotification", "mailto", "mode", "notes-template", "notification-mode", "pbs-change-detection-mode",
	"performance", "pigz", "pool", "protected", "prune-backups", "quiet", "script", "stdexcludes", "stopwait", "storage", "tmpdir", "vmid", "zstd"}

// veArgs baut den Aufruf. only sind nur bestimmte Gäste.
func veArgs(job sys.Node, only []string) ([]string, error) {
	var args []string
	add := func(name, value string) error {
		if !flagName.MatchString(name) || sys.HasControl(value) {
			return fmt.Errorf("Die Angabe „%s“ des Auftrags ist nicht lesbar.", sys.Single(name))
		}
		args = append(args, "--"+name, value)
		return nil
	}
	for _, key := range veKeep {
		if len(only) > 0 && slices.Contains([]string{"all", "exclude", "pool", "vmid"}, key) || !job.Has(key) {
			continue
		}
		v := job.Get(key)
		var err error
		switch {
		case v.IsList():
			for _, one := range v.Items() {
				err = cmp.Or(err, add(key, one.Text()))
			}
		case v.IsObject():
			var parts []string
			for _, k := range v.Keys() {
				parts = append(parts, k+"="+v.Get(k).Text())
			}
			err = add(key, strings.Join(parts, ","))
		case v.Text() == "" || (key == "exclude" || key == "vmid") && v.Text() == "0":
		default:
			err = add(key, v.Text())
		}
		if err != nil {
			return nil, err
		}
	}
	if len(only) > 0 {
		args = append(args, "--vmid", strings.Join(only, ","))
	}
	return args, nil
}

func startVE(ctx context.Context, o order) (string, error) {
	if !jobId.MatchString(o.Id) || o.Mode != "normal" {
		return "", errors.New("Diese Art der Sicherung gibt es bei Proxmox VE nicht.")
	}
	s, err := readVe(ctx, false)
	if err != nil {
		return "", err
	}
	i := slices.IndexFunc(s.jobs, func(j sys.Node) bool { return veId(j) == o.Id })
	if i < 0 {
		return "", errors.New("Diesen Auftrag gibt es in Proxmox VE nicht mehr.")
	}
	job := s.jobs[i]
	if j, ok := find(s.list("", loadStarted()), o.Id); ok && j.running() != nil {
		return "", errors.New("Dieser Auftrag läuft gerade schon.")
	}
	members := s.members(job)
	if len(members) == 0 {
		return "", errors.New("Zu diesem Auftrag gehört kein Gast.")
	}
	var only []string
	if o.Only != "" {
		if len(o.Only) > 4000 || !vmidList.MatchString(o.Only) {
			return "", errors.New("Die Liste der Gäste ist nicht lesbar.")
		}
		for _, id := range strings.Split(o.Only, ",") {
			if slices.Contains(members, id) {
				only = append(only, id)
			}
		}
		if len(only) == 0 {
			return "", errors.New("Diese Gäste gehören nicht mehr zu dem Auftrag.")
		}
	}
	args, err := veArgs(job, only)
	if err != nil {
		return "", err
	}
	// Wie in Proxmox selbst: Ohne festen Server startet jeder, der Gäste des Auftrags hat.
	var on []string
	wanted := cmp.Or(strings.Join(only, ","), strings.Join(members, ","))
	for _, n := range s.nodes {
		if fixed := job.Get("node").Str(); fixed != "" && fixed != n {
			continue
		}
		if slices.ContainsFunc(s.guests, func(g veGuest) bool { return g.node == n && slices.Contains(strings.Split(wanted, ","), g.id) }) {
			on = append(on, n)
		}
	}
	if len(on) == 0 {
		return "", errors.New("Kein Server mit Gästen dieses Auftrags ist gerade online.")
	}
	for _, n := range on {
		// Ältere Versionen kennen die Kennung noch nicht.
		if err = launch(ctx, n, o.Id, append(slices.Clone(args), "--job-id", o.Id)); err != nil && strings.Contains(err.Error(), "job-id") {
			err = launch(ctx, n, o.Id, args)
		}
		if err != nil {
			return "", err
		}
	}
	what := "alle Gäste"
	if len(only) > 0 {
		var names []string
		for _, id := range only {
			names = append(names, s.name(id))
		}
		what = strings.Join(names, ", ")
	}
	return fmt.Sprintf("„%s“ gestartet: %s.", o.Name, what), nil
}

// launch startet vzdump über pvesh. Es läuft bis zum Ende der Sicherung im Vordergrund, deshalb als eigene Einheit von systemd: So überlebt es auch einen Neustart des Agents.
func launch(ctx context.Context, on, job string, args []string) error {
	unit := "bastion-vzdump-" + sys.NewId()
	output := filepath.Join(os.TempDir(), unit+".log")
	defer os.Remove(output)
	begin := time.Now().Add(-2 * time.Second)
	command := append([]string{"--collect", "--quiet", "--unit", unit, "--property", "StandardOutput=file:" + output, "--property", "StandardError=file:" + output, "--setenv", "LC_ALL=C", pvesh, "create", "/nodes/" + on + "/vzdump"}, args...)
	if _, err := ask(ctx, 20*time.Second, "/usr/bin/systemd-run", command...); err != nil {
		return err
	}
	for range 12 {
		time.Sleep(time.Second)
		text := sys.File(output)
		if tasks, err := pveGet(ctx, "/nodes/"+on+"/tasks", "--typefilter", "vzdump", "--source", "all", "--limit", "5"); err == nil {
			for _, t := range tasks.Items() {
				if unix(t.Get("starttime")).After(begin) {
					remember(t.Get("upid").Str(), job)
					return nil
				}
			}
		}
		if code := sys.Read(ctx, 5*time.Second, "/usr/bin/systemctl", "is-active", unit); strings.TrimSpace(code) != "active" && strings.TrimSpace(code) != "activating" {
			if problem := refusal(text); problem != "" {
				return errors.New(problem)
			}
		}
	}
	if problem := refusal(sys.File(output)); problem != "" {
		return errors.New(problem)
	}
	return errors.New("Proxmox VE hat die Sicherung angenommen, sie ist aber noch nicht in der Aufgabenliste. Sieh bitte dort nach.")
}

// refusal ist die Meldung, mit der pvesh einen Auftrag ablehnt.
func refusal(text string) string {
	var lines []string
	for _, line := range sys.Lines(text) {
		if line = strings.TrimSpace(line); line != "" && !strings.HasPrefix(line, "INFO:") && !strings.HasPrefix(line, "UPID:") && !strings.HasPrefix(line, "pvesh ") {
			lines = append(lines, line)
		}
	}
	return sys.Short(strings.Join(lines, " "), 400)
}

func remember(upid, job string) {
	if !upidText.MatchString(upid) {
		return
	}
	known := loadStarted()
	known[upid] = job
	if len(known) > 300 {
		// Die Kennung enthält den Startzeitpunkt, die ältesten fallen weg.
		old := slices.SortedFunc(maps.Keys(known), func(a, b string) int { return cmp.Compare(stamp(a), stamp(b)) })
		for _, k := range old[:len(old)-300] {
			delete(known, k)
		}
	}
	_ = sys.Save(startedFile(), known)
}

func stamp(upid string) string {
	parts := strings.Split(upid, ":")
	if len(parts) < 5 {
		return ""
	}
	return parts[4]
}

func stopVE(ctx context.Context, o order) (string, error) {
	if o.Mode != nowStop {
		return "", errors.New("Proxmox VE kann eine Sicherung nur sofort abbrechen.")
	}
	s, err := readVe(ctx, false)
	if err != nil {
		return "", err
	}
	j, ok := find(s.list("", loadStarted()), o.Id)
	if !ok {
		return "", errors.New("Diesen Auftrag gibt es in Proxmox VE nicht mehr.")
	}
	stopped := 0
	for _, r := range j.Runs {
		if r.Result == "" && upidText.MatchString(r.upid) {
			if _, err := ask(ctx, veLimit, pvesh, "delete", "/nodes/"+node()+"/tasks/"+r.upid); err != nil {
				return "", err
			}
			stopped++
		}
	}
	if stopped == 0 {
		return "", errors.New("Dieser Auftrag läuft hier gerade nicht.")
	}
	return fmt.Sprintf("„%s“ wird abgebrochen.", o.Name), nil
}
