//go:build unix

package autostart

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"maps"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"

	"bastion-agent/unix/sys"
)

// Linux: Timer von systemd, cron (System, Benutzer und die Ordner cron.daily und Verwandte) und der Autostart grafischer Oberflächen.
// Dienste stehen im Reiter „Dienste“ und fehlen hier. Neue Aufgaben werden Timer von systemd, weil es dort ein Ergebnis und den nächsten Lauf
// gibt, ohne systemd eine Datei in /etc/cron.d. Bearbeiten lassen sich Zeilen aus cron und die Timer, die Bastion angelegt hat.

const (
	unitFolder, cronFolder = "/etc/systemd/system", "/etc/cron.d"
	prefix                 = "bastion-task-"
	cronMark, unitMark     = "# Angelegt mit Bastion RMM: ", "# Angelegt mit Bastion RMM "
	maxTable               = 1 << 20
)

var (
	userName = regexp.MustCompile(`(?i)^[a-z_][a-z0-9_.-]{0,63}\$?$`)
	stamp    = regexp.MustCompile(`[A-Z][a-z]{2} (\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}) UTC`)
	// Spools sind die Ordner mit den Tabellen der Benutzer.
	Spools = []string{"/var/spool/cron/crontabs", "/var/spool/cron", "/var/spool/cron/tabs"}
)

func session() *syscall.SysProcAttr { return &syscall.SysProcAttr{Setsid: true} }

func hasSystemd() bool { return sys.IsDir("/run/systemd/system") }

func readLinux(ctx context.Context) (items []item, notes []string) {
	missing := func(name string, err error) {
		sys.Note(ctx)
		notes = append(notes, name+": "+clip(err.Error(), 200))
	}
	if hasSystemd() {
		timers, err := readTimers(ctx)
		if err != nil {
			missing("Timer von systemd", err)
		}
		items = append(items, timers...)
	}
	tables, unread := readCron()
	for _, e := range unread {
		missing(e.file, e.err)
	}
	return append(append(items, tables...), readDesktop()...), notes
}

// ---- systemd ----

func systemctl(ctx context.Context, args ...string) (string, error) {
	return execute(ctx, map[string]string{"TZ": "UTC"}, "systemctl", args...)
}

func control(args ...string) func(ctx context.Context) error {
	return func(ctx context.Context) error { _, err := systemctl(ctx, args...); return err }
}

type timerTimes struct {
	unit, activates string
	next, last      *time.Time
}

// parseTimers liest „systemctl list-timers --all“ in UTC. Die Spalten LEFT und PASSED sind je nach Version verschieden, deshalb zählen nur
// Zeitpunkte und die letzten beiden Spalten.
func parseTimers(output string) []timerTimes {
	var list []timerTimes
	for _, line := range sys.Lines(output) {
		columns := strings.Fields(line)
		n := len(columns)
		if n < 3 || !strings.HasSuffix(columns[n-2], ".timer") {
			continue
		}
		var times []*time.Time
		for _, m := range stamp.FindAllStringSubmatch(line, -1) {
			if t, err := time.Parse(time.DateTime, m[1]); err == nil {
				times = append(times, &t)
			}
		}
		if columns[0] == "-" || columns[0] == "n/a" {
			times = append([]*time.Time{nil}, times...)
		}
		times = append(times, nil, nil)
		list = append(list, timerTimes{columns[n-2], columns[n-1], times[0], times[1]})
	}
	return list
}

type properties map[string]string

// parseShow liest Blöcke aus „systemctl show“ nach ihrer Id. Mehrfach genannte Eigenschaften werden aneinandergehängt.
func parseShow(output string) map[string]properties {
	units := map[string]properties{}
	for block := range strings.SplitSeq(strings.ReplaceAll(output, "\r", ""), "\n\n") {
		values := properties{}
		for line := range strings.SplitSeq(block, "\n") {
			key, value, ok := strings.Cut(line, "=")
			if !ok || key == "" {
				continue
			}
			if before, again := values[key]; again {
				value = before + "\n" + value
			}
			values[key] = value
		}
		if id := values["Id"]; id != "" {
			units[id] = values
		}
	}
	return units
}

func readTimers(ctx context.Context) ([]item, error) {
	output, err := systemctl(ctx, "list-timers", "--all", "--no-pager", "--no-legend")
	if err != nil {
		return nil, err
	}
	known := map[string]timerTimes{}
	for _, t := range parseTimers(output) {
		known[t.unit] = t
	}
	units := slices.Collect(maps.Keys(known))
	// Ausgeschaltete Timer sind nicht geladen und stehen nur unter den Dateien.
	if output, err = systemctl(ctx, "list-unit-files", "--type=timer", "--no-pager", "--no-legend"); err != nil {
		return nil, err
	}
	for _, line := range sys.Lines(output) {
		if f := strings.Fields(line); len(f) > 0 && strings.HasSuffix(f[0], ".timer") && !strings.Contains(f[0], "@.") {
			units = append(units, f[0])
		}
	}
	timers, err := show(ctx, units, "Id,Description,UnitFileState,ActiveState,FragmentPath,Unit,TimersCalendar,TimersMonotonic")
	if err != nil {
		return nil, err
	}
	var targets []string
	for _, t := range timers {
		targets = append(targets, t["Unit"])
	}
	services, err := show(ctx, targets, "Id,ActiveState,Result,ExecMainStatus,ExecStart,User")
	if err != nil {
		return nil, err
	}
	var items []item
	for _, unit := range slices.Sorted(maps.Keys(timers)) {
		items = append(items, timerItem(unit, timers[unit], known[unit], services))
	}
	return items, nil
}

func show(ctx context.Context, units []string, fields string) (map[string]properties, error) {
	units = slices.DeleteFunc(units, func(u string) bool { return u == "" || u[0] == '-' })
	slices.Sort(units)
	if units = slices.Compact(units); len(units) == 0 {
		return nil, nil
	}
	output, err := systemctl(ctx, append([]string{"show", "--no-pager", "-p", fields, "--"}, units...)...)
	return parseShow(output), err
}

var argvPattern = regexp.MustCompile(`argv\[\]=(.*?) ;`)

func timerItem(unit string, timer properties, times timerTimes, services map[string]properties) item {
	short := strings.TrimSuffix(unit, ".timer")
	target := cmp.Or(timer["Unit"], times.activates, short+".service")
	service, file, path := services[target], timer["UnitFileState"], timer["FragmentPath"]
	result := service["Result"]
	fixed := file != "enabled" && file != "enabled-runtime" && file != "disabled"
	own := path == unitFolder+"/"+unit
	plan := readPlan(unit, path)
	name, command := short, cmp.Or(sys.Find(argvPattern, service["ExecStart"]), target)
	if plan != nil {
		name, command = plan.Name, plan.command()
	}
	i := item{plan: plan, Entry: Entry{Id: "timer|" + unit, Task: true, Type: "timer", Name: name, Enabled: timer["ActiveState"] == "active" || !fixed && file != "disabled",
		Command: clip(command, 400), User: cmp.Or(clip(service["User"], 64), "root"), Location: clip(path, 400), Schedule: timerSchedule(timer), Next: times.next, Last: times.last,
		Failed: times.last != nil && result != "" && result != "success", Running: service["ActiveState"] == "active" || service["ActiveState"] == "activating",
		System: !strings.HasPrefix(path, "/etc/"), Description: clip(timer["Description"], 400)}}
	switch code := service["ExecMainStatus"]; {
	case i.Failed && code != "" && code != "0":
		i.Result = fmt.Sprintf("Fehlgeschlagen (%s, Code %s)", result, code)
	case i.Failed:
		i.Result = fmt.Sprintf("Fehlgeschlagen (%s)", result)
	case times.last != nil && result == "success":
		i.Result = "Erfolgreich"
	}
	switch {
	case file == "masked":
		i.Note = "Dieser Timer ist gesperrt (masked)."
	case fixed:
		i.Note = "Dieser Timer lässt sich nicht einzeln ein- oder ausschalten."
	case plan == nil && own:
		i.Note = "Bearbeiten geht nur bei Timern, die Bastion angelegt hat."
	}
	if !fixed {
		i.toggle = func(ctx context.Context, on bool) error {
			if on {
				return control("enable", "--now", "--", unit)(ctx)
			}
			return control("disable", "--now", "--", unit)(ctx)
		}
	}
	if file != "masked" {
		i.run = control("start", "--no-block", "--", target)
	}
	// Nur Timer unter /etc. Was ein Paket mitbringt, käme mit dem nächsten Update zurück und lässt sich ausschalten.
	if own && !isLink(path) {
		i.remove = func(ctx context.Context) error { return deleteTimer(ctx, unit, plan != nil) }
	}
	if plan != nil {
		i.edit = func(ctx context.Context, next Plan) error { return editTimer(ctx, unit, *plan, next, i.Enabled) }
	}
	return i
}

var (
	timerRule = regexp.MustCompile(`(On\w+)=(.*?) ;`)
	spanPart  = regexp.MustCompile(`(\d+)([a-z]+)`)
	simple    = regexp.MustCompile(`^(?:([A-Z][a-z]{2}(?:(?:,|\.\.)[A-Z][a-z]{2})*) )?\*-\*-(\*|\d{2}(?:,\d{2})*) (\*|\d{2}(?:,\d{2})*|00/\d+):(\d{2}(?:/\d+)?):00$`)
	unitDays  = []string{"Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"}
	germanDay = strings.NewReplacer("Mon", "Mo", "Tue", "Di", "Wed", "Mi", "Thu", "Do", "Fri", "Fr", "Sat", "Sa", "Sun", "So", "..", "–", ",", ", ")
)

func timerSchedule(timer properties) string {
	var rules []string
	for _, m := range timerRule.FindAllStringSubmatch(timer["TimersCalendar"]+"\n"+timer["TimersMonotonic"], -1) {
		text := m[2]
		switch m[1] {
		case "OnCalendar":
			text = calendar(text)
		case "OnBootUSec", "OnStartupUSec", "OnActiveUSec":
			text = span(text) + " nach dem Start"
		case "OnUnitActiveUSec", "OnUnitInactiveUSec":
			text = "Alle " + span(text)
		}
		if !slices.Contains(rules, text) {
			rules = append(rules, text)
		}
	}
	if rules == nil {
		return "Zeitplan unbekannt"
	}
	return clip(strings.Join(rules, "; "), 400)
}

func span(text string) string {
	return spanPart.ReplaceAllStringFunc(text, func(s string) string {
		m := spanPart.FindStringSubmatch(s)
		unit := m[2]
		switch {
		case unit == "d" && m[1] == "1":
			unit = "Tag"
		case unit == "d":
			unit = "Tage"
		case unit == "w" && m[1] == "1":
			unit = "Woche"
		case unit == "w":
			unit = "Wochen"
		}
		return m[1] + " " + unit
	})
}

func calendar(text string) string {
	m := simple.FindStringSubmatch(text)
	if m == nil {
		return text
	}
	day, date, hour, minute := m[1], m[2], m[3], m[4]
	plain := day == "" && date == "*"
	number := func(s string) string { n, _ := strconv.Atoi(s); return strconv.Itoa(n) }
	if every, ok := strings.CutPrefix(minute, "00/"); ok {
		switch {
		case hour != "*" || !plain:
			return text
		case every == "1":
			return "Jede Minute"
		}
		return "Alle " + every + " Minuten"
	}
	if strings.Contains(minute, "/") {
		return text
	}
	every, stepped := strings.CutPrefix(hour, "00/")
	if hour == "*" || stepped {
		if !plain {
			return text
		}
		base := "Stündlich"
		if stepped && every != "1" {
			base = "Alle " + every + " Stunden"
		}
		if minute == "00" || stepped && every == "1" {
			return base
		}
		return base + ", Minute " + number(minute)
	}
	var times []string
	for h := range strings.SplitSeq(hour, ",") {
		times = append(times, h+":"+minute)
	}
	clock := "um " + strings.Join(times, ", ")
	switch {
	case day != "" && date != "*":
		return text
	case day == "Mon..Fri":
		return "Mo–Fr " + clock
	case day != "":
		return "Wöchentlich: " + germanDay.Replace(day) + " " + clock
	case date == "*":
		return "Täglich " + clock
	}
	days, _ := numbers(date)
	return "Monatlich am " + dots(days) + " " + clock
}

// ---- Eigene Timer ----

func timerUnit(p Plan) (string, error) {
	rules, err := onCalendar(p)
	return fmt.Sprintf("%s%s\n[Unit]\nDescription=%s\n\n[Timer]\n%s\n\n[Install]\nWantedBy=timers.target\n", unitMark, p.encode(), unitText(p.Name), rules), err
}

// systemd ersetzt % und $ selbst, das soll erst die Shell tun.
var unitCommand = strings.NewReplacer(`\`, `\\`, `"`, `\"`, "%", "%%", "$", "$$")

func unitText(s string) string { return strings.ReplaceAll(s, "%", "%%") }

func serviceUnit(p Plan) string {
	user := ""
	if p.User != asSystem {
		user = "User=" + p.User + "\n"
	}
	return fmt.Sprintf("# Angelegt mit Bastion RMM\n[Unit]\nDescription=%s\n\n[Service]\nType=oneshot\n%sExecStart=/bin/sh -c \"%s\"\n", unitText(p.Name), user, unitCommand.Replace(p.command()))
}

func onCalendar(p Plan) (string, error) {
	const catch = "\nPersistent=true"
	switch {
	case p.Kind == boot:
		return "OnBootSec=1min", nil
	case p.Kind == once:
		return fmt.Sprintf("OnCalendar=%s %s:00", p.Date, p.Time) + catch, nil
	case p.Kind == daily:
		return fmt.Sprintf("OnCalendar=*-*-* %s:00", p.Time) + catch, nil
	case p.Kind == weekly:
		var on []string
		for _, d := range p.Weekdays {
			on = append(on, unitDays[(d+6)%7])
		}
		return fmt.Sprintf("OnCalendar=%s *-*-* %s:00", strings.Join(on, ","), p.Time) + catch, nil
	case p.Kind == monthly:
		var on []string
		for _, d := range p.Days {
			on = append(on, fmt.Sprintf("%02d", d))
		}
		return fmt.Sprintf("OnCalendar=*-*-%s %s:00", strings.Join(on, ","), p.Time) + catch, nil
	case p.Kind == interval && p.Minutes > 0 && p.Minutes < 60 && 60%p.Minutes == 0:
		return fmt.Sprintf("OnCalendar=*:0/%d", p.Minutes), nil
	case p.Kind == interval && p.Minutes > 0 && p.Minutes%60 == 0 && 1440%p.Minutes == 0:
		return fmt.Sprintf("OnCalendar=*-*-* 0/%d:00:00", p.Minutes/60), nil
	case p.Kind == interval:
		return fmt.Sprintf("OnActiveSec=%dmin\nOnUnitActiveSec=%[1]dmin", p.Minutes), nil
	}
	return "", errors.New("Diesen Zeitplan gibt es unter Linux nicht.")
}

// readPlan ist die Aufgabe eines Timers, den Bastion angelegt und seither niemand von Hand geändert hat.
func readPlan(unit, path string) *Plan {
	name := strings.TrimSuffix(unit, ".timer")
	if !strings.HasPrefix(name, prefix) || path != unitFolder+"/"+unit {
		return nil
	}
	p := decode(fileText(path), unitMark, func(p Plan) string { s, _ := timerUnit(p); return s })
	if p == nil || fileText(unitFolder+"/"+name+".service") != serviceUnit(*p) {
		return nil
	}
	return p
}

// fileText ist der unveränderte Inhalt, leer, wenn die Datei fehlt.
func fileText(path string) string { data, _ := os.ReadFile(path); return string(data) }

func writeUnits(ctx context.Context, unit string, p Plan) error {
	timer, err := timerUnit(p)
	if err != nil {
		return err
	}
	if err := errors.Join(replace(unitFolder+"/"+unit+".service", serviceUnit(p)), replace(unitFolder+"/"+unit+".timer", timer)); err != nil {
		return err
	}
	return control("daemon-reload")(ctx)
}

func createLinux(ctx context.Context, p Plan) error {
	if p.User != asSystem && !knows(p.User) {
		return gone(p.User)
	}
	if hasSystemd() {
		unit := prefix + slug(p.Name)
		timer, service := unitFolder+"/"+unit+".timer", unitFolder+"/"+unit+".service"
		if sys.Exists(timer) || sys.Exists(service) {
			return exists(p.Name)
		}
		err := writeUnits(ctx, unit, p)
		if err == nil {
			err = control("enable", "--now", "--", unit+".timer")(ctx)
		}
		if err != nil {
			_, _ = os.Remove(timer), os.Remove(service)
		}
		return err
	}
	if !sys.IsDir(cronFolder) {
		return errors.New("Auf diesem Gerät gibt es weder systemd noch cron.")
	}
	file := cronFolder + "/" + prefix + slug(p.Name)
	if sys.Exists(file) {
		return exists(p.Name)
	}
	user := p.User
	if user == asSystem {
		user = "root"
	}
	line, err := planLine(p, user)
	if err != nil {
		return err
	}
	return replace(file, cronMark+p.Name+"\n"+line+"\n")
}

func editTimer(ctx context.Context, unit string, old, next Plan, enabled bool) error {
	next = old.changed(next)
	if next.User != asSystem && !knows(next.User) {
		return gone(next.User)
	}
	if err := writeUnits(ctx, strings.TrimSuffix(unit, ".timer"), next); err != nil || !enabled {
		return err
	}
	// Sonst holt „Persistent“ einen Lauf nach, den es mit dem alten Zeitplan nie gab.
	now := time.Now()
	_ = os.Chtimes("/var/lib/systemd/timers/stamp-"+unit, now, now)
	return control("restart", "--", unit)(ctx)
}

func deleteTimer(ctx context.Context, unit string, own bool) error {
	if err := control("disable", "--now", "--", unit)(ctx); err != nil {
		return err
	}
	if err := os.Remove(unitFolder + "/" + unit); err != nil {
		return err
	}
	// Der Dienst dazu kann auch anders gebraucht werden, deshalb geht nur der eigene mit.
	if own {
		_ = os.Remove(unitFolder + "/" + strings.TrimSuffix(unit, ".timer") + ".service")
	}
	_ = os.Remove("/var/lib/systemd/timers/stamp-" + unit)
	return control("daemon-reload")(ctx)
}

// ---- cron ----

type unread struct {
	file string
	err  error
}

// Table ist eine gelesene Cron-Datei. Owner ist leer bei Dateien des Systems, dort steht der Benutzer in jeder Zeile.
type Table struct{ File, Owner, Text string }

// Tables liest alle Cron-Dateien des Geräts, von einem Mac nur die der Benutzer.
func Tables() (list []Table, missing []unread) {
	add := func(file, owner string) {
		info, err := os.Stat(file)
		if errors.Is(err, os.ErrNotExist) || err == nil && (info.IsDir() || info.Size() >= maxTable) {
			return
		}
		data, err := os.ReadFile(file)
		if err != nil {
			missing = append(missing, unread{file, err})
			return
		}
		list = append(list, Table{file, owner, sys.Clean(string(data))})
	}
	spools := Spools
	if sys.Mac {
		spools = []string{"/usr/lib/cron/tabs"}
	} else {
		for _, file := range append([]string{"/etc/crontab"}, Files(cronFolder)...) {
			add(file, "")
		}
	}
	for _, spool := range spools {
		for _, file := range Files(spool) {
			if name := filepath.Base(file); userName.MatchString(name) {
				add(file, name)
			}
		}
	}
	return list, missing
}

func (t Table) Jobs() []Job { return ParseTable(t.Text, t.Owner == "") }

func readCron() (items []item, missing []unread) {
	tables, missing := Tables()
	for _, t := range tables {
		given := cronName(t.File, t.Text)
		seen := map[string]bool{}
		for _, job := range t.Jobs() {
			if !seen[job.Line] {
				seen[job.Line] = true
				items = append(items, cronItem(t, given, job))
			}
		}
	}
	for _, x := range [][2]string{{"hourly", "Stündlich"}, {"daily", "Täglich"}, {"weekly", "Wöchentlich"}, {"monthly", "Monatlich"}} {
		folder := "/etc/cron." + x[0]
		for _, file := range Files(folder) {
			// Dateien mit Punkt im Namen übergeht run-parts.
			if info, err := os.Stat(file); err == nil && !strings.Contains(filepath.Base(file), ".") {
				items = append(items, folderItem(file, folder, x[1], info.Mode()))
			}
		}
	}
	return items, missing
}

func folderItem(file, folder, when string, mode os.FileMode) item {
	on := mode&0o100 != 0
	i := item{Entry: Entry{Id: "crondir|" + file, Task: true, Type: "crondir", Name: filepath.Base(file), Enabled: on, Command: file, User: "root", Location: folder, Schedule: when, System: true},
		toggle: func(_ context.Context, on bool) error {
			if on {
				return os.Chmod(file, mode|0o111)
			}
			return os.Chmod(file, mode&^0o111)
		},
		remove: func(context.Context) error { return os.Remove(file) }}
	if on {
		i.run = func(ctx context.Context) error { return Start(ctx, "root", []string{file}, nil) }
	}
	return i
}

func cronItem(t Table, given string, job Job) item {
	user := cmp.Or(t.Owner, job.User)
	command, plain := ShellCommand(job.Command)
	i := item{Entry: Entry{Id: "cron|" + t.File + "|" + job.Line, Task: true, Type: "cron", Name: cmp.Or(given, clip(title(job.Command), 120)), Enabled: job.Enabled, Command: clip(job.Command, 400), User: user,
		Location: t.File, Schedule: Describe(job.When), System: t.Owner == "" && !strings.HasPrefix(t.File, cronFolder+"/") && strings.Contains(job.Command, "run-parts")},
		toggle: func(ctx context.Context, on bool) error {
			return ChangeTable(ctx, t.File, t.Owner, func(text string) (string, bool) { return SwitchLine(text, job.Line, on) })
		},
		remove: func(ctx context.Context) error { return deleteCron(ctx, t, job) }}
	if !plain {
		i.Note = "Der Befehl bekommt seine Eingabe aus der Cron-Zeile (%), Bastion startet ihn deshalb nicht."
		return i
	}
	if userName.MatchString(user) {
		i.run = func(ctx context.Context) error { return Start(ctx, user, []string{"/bin/sh", "-c", command}, job.Env) }
	}
	p := cronPlan(cmp.Or(given, title(job.Command)), job.When, command, user)
	i.plan = &p
	i.edit = func(ctx context.Context, next Plan) error { return editCron(ctx, t, job, next) }
	return i
}

var checksFirst = regexp.MustCompile(`^((if|then|do|!)\s+)+`)

// title ist ein kurzer Name aus dem Befehl: das erste Programm ohne Pfad und ohne vorangestellte Prüfung.
func title(command string) string {
	part := command
	for _, p := range regexp.MustCompile(`&&|\|\||;`).Split(command, -1) {
		p = checksFirst.ReplaceAllString(strings.TrimSpace(p), "")
		if p != "" && p[0] != '[' && !strings.HasPrefix(p, "test ") && !strings.HasPrefix(p, "cd ") {
			part = p
			break
		}
	}
	words := strings.Fields(strings.Trim(part, "(){} "))
	for len(words) > 0 && (slices.Contains([]string{"root", "nice", "ionice", "sudo", "exec", "command", "-v", "env"}, words[0]) || strings.Contains(words[0], "=")) {
		words = words[1:]
	}
	if len(words) == 0 {
		return command
	}
	base := func(s string) string { return s[strings.LastIndexByte(s, '/')+1:] }
	name := base(strings.Trim(words[0], `"'`))
	if slices.Contains([]string{"sh", "bash", "python3", "python", "perl", "php", "node"}, name) {
		for _, w := range words[1:] {
			if w[0] != '-' {
				return name + " " + base(w)
			}
		}
	}
	return cmp.Or(name, command)
}

// cronName ist der Name, den die Aufgabe beim Anlegen bekam.
func cronName(file, text string) string {
	rest, ok := strings.CutPrefix(text, cronMark)
	if !ok || !strings.HasPrefix(filepath.Base(file), prefix) {
		return ""
	}
	name, _, _ := strings.Cut(rest, "\n")
	return strings.TrimSpace(name)
}

// ChangeTable ändert eine Cron-Datei. change liefert den neuen Inhalt oder false, wenn die Zeile fehlt.
func ChangeTable(ctx context.Context, file, owner string, change func(text string) (string, bool)) error {
	// Auf dem Mac gibt es nur die Tabellen der Benutzer.
	if sys.Mac && owner == "" {
		return errors.New("Diese Datei ändert Bastion nicht.")
	}
	if isLink(file) {
		return fmt.Errorf("%s ist eine Verknüpfung, Bastion ändert sie nicht.", file)
	}
	data, err := os.ReadFile(file)
	if err != nil && !errors.Is(err, os.ErrNotExist) {
		return err
	}
	text, ok := change(string(data))
	if !ok {
		return errors.New("Die Zeile hat sich inzwischen geändert. Bitte neu abfragen.")
	}
	if owner == "" {
		return replace(file, text)
	}
	// Tabellen von Benutzern nur über crontab: Es prüft den Inhalt, setzt die Rechte und sagt cron Bescheid.
	folder, err := os.MkdirTemp("", "bastion-cron-")
	if err != nil {
		return err
	}
	defer os.RemoveAll(folder)
	draft := filepath.Join(folder, "crontab")
	if err := os.WriteFile(draft, []byte(withoutHead(text)), 0o600); err != nil {
		return err
	}
	return run(ctx, "crontab", "-u", owner, draft)
}

func planLine(p Plan, user string) (string, error) {
	when, err := cronWhen(p)
	if user != "" {
		user += " "
	}
	return when + " " + user + strings.ReplaceAll(p.command(), "%", `\%`), err
}

func cronWhen(p Plan) (string, error) {
	h, m := p.clock()
	join := func(list []int) string {
		var all []string
		for _, n := range list {
			all = append(all, strconv.Itoa(n))
		}
		return strings.Join(all, ",")
	}
	n := p.Minutes
	switch {
	case p.Kind == cron:
		return p.Cron, nil
	case p.Kind == boot:
		return "@reboot", nil
	case p.Kind == daily:
		return fmt.Sprintf("%d %d * * *", m, h), nil
	case p.Kind == weekly:
		var on []int
		for _, d := range p.Weekdays {
			on = append(on, d%7)
		}
		slices.Sort(on)
		return fmt.Sprintf("%d %d * * %s", m, h, join(on)), nil
	case p.Kind == monthly:
		return fmt.Sprintf("%d %d %s * *", m, h, join(p.Days)), nil
	case p.Kind != interval || n < 1:
	case n == 1:
		return "* * * * *", nil
	case n < 60 && 60%n == 0:
		return fmt.Sprintf("*/%d * * * *", n), nil
	case n == 60:
		return "0 * * * *", nil
	case n == 1440:
		return "0 0 * * *", nil
	case n%60 == 0 && 1440%n == 0:
		return fmt.Sprintf("0 */%d * * *", n/60), nil
	}
	return "", errors.New("Diesen Zeitplan kennt cron nicht.")
}

// cronPlan macht aus einer Cron-Zeile die Angaben des Dialogs. Was der nicht abbilden kann, bleibt in der Schreibweise von cron.
func cronPlan(name, when, command, user string) Plan {
	p := Plan{Name: name, Kind: cron, Command: &command, User: user, Cron: when}
	if user == "root" {
		p.User = asSystem
	}
	simple := p
	simple.Cron = ""
	if when == "@reboot" {
		simple.Kind = boot
		return simple
	}
	f := strings.Split(when, " ")
	if len(f) != 5 || f[3] != "*" {
		return p
	}
	simple.Kind = interval
	for _, simple.Minutes = range []int{1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30, 60, 120, 180, 240, 360, 480, 720} {
		if same, _ := cronWhen(simple); same == when {
			return simple
		}
	}
	simple.Minutes = 0
	m, okM := number(f[0])
	h, okH := number(f[1])
	if !okM || !okH || m > 59 || h > 23 {
		return p
	}
	simple.Time = fmt.Sprintf("%02d:%02d", h, m)
	switch {
	case f[2] == "*" && f[4] == "*":
		simple.Kind = daily
		return simple
	case f[2] == "*":
		week, ok := numbers(strings.Replace(f[4], "1-5", "1,2,3,4,5", 1))
		if !ok || slices.Max(week) > 7 {
			return p
		}
		for i, d := range week {
			if d == 0 {
				week[i] = 7
			}
		}
		simple.Kind, simple.Weekdays = weekly, sorted(week)
		return simple
	case f[4] == "*":
		days, ok := numbers(f[2])
		if !ok || slices.Min(days) < 1 || slices.Max(days) > 31 {
			return p
		}
		simple.Kind, simple.Days = monthly, sorted(days)
		return simple
	}
	return p
}

func editCron(ctx context.Context, t Table, job Job, next Plan) error {
	user := ""
	if t.Owner == "" {
		switch user = next.User; user {
		case asSystem:
			user = "root"
		case keep:
			user = job.User
		}
		if user != job.User && !knows(user) {
			return gone(user)
		}
	}
	if next.Kind == keep {
		next.Kind, next.Cron = cron, job.When
	}
	if next.Command == nil {
		return errors.New("Bitte einen Befehl angeben.")
	}
	line, err := planLine(next, user)
	if err != nil {
		return err
	}
	return ChangeTable(ctx, t.File, t.Owner, func(text string) (string, bool) { return ReplaceLine(text, job.Line, job.Enabled, line) })
}

// deleteCron entfernt eine Zeile. Eine Datei, die nur diese von Bastion angelegte Aufgabe enthält, geht als Ganzes.
func deleteCron(ctx context.Context, t Table, job Job) error {
	if t.Owner == "" && strings.HasPrefix(filepath.Base(t.File), prefix) && len(ParseTable(fileText(t.File), true)) == 1 {
		return os.Remove(t.File)
	}
	return ChangeTable(ctx, t.File, t.Owner, func(text string) (string, bool) { return dropLine(text, job.Line, job.Enabled) })
}

// Start führt einen Befehl als eigene Einheit von systemd aus, damit er einen Neustart des Agents überlebt. Ohne systemd als Prozess daneben.
func Start(ctx context.Context, user string, command []string, environment map[string]string) error {
	home := homeOf(user)
	env := map[string]string{"PATH": "/usr/local/sbin:/usr/local/bin:/sbin:/bin:/usr/sbin:/usr/bin", "HOME": home, "LOGNAME": user, "USER": user, "SHELL": "/bin/sh"}
	for k, v := range environment {
		if k != "LOGNAME" && k != "USER" {
			env[k] = v
		}
	}
	if hasSystemd() {
		args := []string{"--quiet", "--collect", "--no-block", "--uid=" + user, "--working-directory=" + home, "--description=Bastion: " + sys.Single(command[len(command)-1])}
		for _, k := range slices.Sorted(maps.Keys(env)) {
			args = append(args, "--setenv="+k+"="+env[k])
		}
		args = append(args, "--")
		// systemd ersetzt $NAME selbst, das soll erst die Shell tun.
		for _, a := range command {
			args = append(args, strings.ReplaceAll(a, "$", "$$"))
		}
		return run(ctx, "systemd-run", args...)
	}
	cmd := exec.Command("runuser", append([]string{"-u", user, "--"}, command...)...)
	cmd.Dir = home
	for k, v := range env {
		cmd.Env = append(cmd.Env, k+"="+v)
	}
	if detach(cmd) != nil {
		return errors.New("runuser ließ sich nicht starten.")
	}
	return nil
}

// Account ist ein Konto aus /etc/passwd.
type Account struct {
	Name string
	Uid  int
	Home string
}

func Accounts() []Account {
	var list []Account
	for _, line := range sys.Lines(sys.File("/etc/passwd")) {
		f := strings.Split(line, ":")
		if len(f) < 7 || !userName.MatchString(f[0]) {
			continue
		}
		if uid, ok := number(f[2]); ok {
			list = append(list, Account{f[0], uid, f[5]})
		}
	}
	return list
}

func knows(name string) bool {
	return slices.ContainsFunc(Accounts(), func(a Account) bool { return a.Name == name })
}

func homeOf(user string) string {
	for _, a := range Accounts() {
		if a.Name == user && sys.IsDir(a.Home) {
			return a.Home
		}
	}
	return "/"
}

// ---- Autostart der grafischen Oberfläche ----

func readDesktop() []item {
	var items []item
	add := func(file, user string) {
		// Im Ordner eines Benutzers könnte eine Verknüpfung auf beliebige Dateien zeigen.
		info, err := os.Lstat(file)
		if err != nil || !info.Mode().IsRegular() || info.Size() >= 256<<10 || !strings.HasSuffix(file, ".desktop") {
			return
		}
		values := desktopEntry(sys.Clean(fileText(file)))
		if values["Exec"] == "" {
			return
		}
		name := cmp.Or(values["Name[de]"], values["Name"], strings.TrimSuffix(filepath.Base(file), ".desktop"))
		items = append(items, item{Entry: Entry{Id: "desktop|" + file, Type: "desktop", Name: clip(name, 200), Enabled: values["Hidden"] != "true" && values["X-GNOME-Autostart-enabled"] != "false",
			Command: clip(values["Exec"], 400), User: user, Location: clip(file, 400), Schedule: "Bei der Anmeldung", System: user == "", Description: clip(cmp.Or(values["Comment[de]"], values["Comment"]), 400)},
			toggle: func(ctx context.Context, on bool) error { return setHidden(ctx, file, user, !on) },
			remove: func(ctx context.Context) error { return asUser(ctx, user, "rm", "--", file) }})
	}
	for _, file := range Files("/etc/xdg/autostart") {
		add(file, "")
	}
	for _, a := range Accounts() {
		if a.Uid >= 1000 && a.Uid < 60000 {
			for _, file := range Files(filepath.Join(a.Home, ".config/autostart")) {
				add(file, a.Name)
			}
		}
	}
	return items
}

func desktopEntry(text string) map[string]string {
	values, inside := map[string]string{}, false
	for line := range strings.SplitSeq(text, "\n") {
		if line = strings.TrimSpace(line); strings.HasPrefix(line, "[") {
			inside = line == "[Desktop Entry]"
			continue
		}
		if k, v, ok := strings.Cut(line, "="); inside && ok && k != "" {
			if k = strings.TrimSpace(k); values[k] == "" {
				values[k] = strings.TrimSpace(v)
			}
		}
	}
	return values
}

// asUser ändert Dateien eines Benutzers als er selbst: Als root könnte er den Agent sonst über eine Verknüpfung woandershin schreiben lassen.
func asUser(ctx context.Context, user string, command ...string) error {
	if user != "" {
		command = append([]string{"runuser", "-u", user, "--"}, command...)
	}
	return run(ctx, command[0], command[1:]...)
}

func setHidden(ctx context.Context, file, user string, hidden bool) error {
	command := []string{"sed", "-i", "-e", "/^Hidden=/d", "-e", "/^X-GNOME-Autostart-enabled=/d"}
	if hidden {
		command = append(command, "-e", `/^\[Desktop Entry\]/a Hidden=true`)
	}
	return asUser(ctx, user, append(command, "--", file)...)
}
