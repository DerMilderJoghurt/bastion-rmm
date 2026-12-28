//go:build unix

package backups

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"os/exec"
	"regexp"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// Synology beschreibt diesen Weg nicht offiziell, die Oberfläche selbst benutzt ihn. Ein Update von DSM kann ihn ändern. Deshalb wird jedes Feld nur
// gelesen, wenn es da ist, und eine unverständliche Antwort führt zu einer Meldung statt zu einem falschen Stand.
const synoApi = "/usr/syno/bin/synowebapi"

var hyperLogs = []string{"/var/packages/HyperBackup/var/log/synolog/synobackup.log", "/var/log/synolog/synobackup.log"}

func synoPackage(name string) bool { return sys.IsFile(synoApi) && sys.IsDir("/var/packages/"+name) }
func hasActive() bool              { return synoPackage("ActiveBackup") }
func hasHyper() bool               { return synoPackage("HyperBackup") }

func synoVersion(name string) string {
	for _, line := range sys.Lines(sys.File("/var/packages/" + name + "/INFO")) {
		if v, ok := strings.CutPrefix(line, "version="); ok {
			return strings.Trim(v, `"`)
		}
	}
	return ""
}

func syno(ctx context.Context, api string, args ...string) (sys.Node, error) {
	code, output, problem := sys.Command{File: synoApi, Args: append([]string{"--exec", "api=" + api}, args...), Timeout: 45 * time.Second}.Split(ctx)
	if problem == sys.Timeout {
		return sys.Node{}, errors.New("Das NAS hat nicht rechtzeitig geantwortet.")
	}
	return synoAnswer(code, output)
}

func synoAnswer(code int, output string) (sys.Node, error) {
	// Vor der Antwort steht oft eine Zeile über den Aufruf.
	if i := strings.IndexByte(output, '{'); i >= 0 {
		if n, err := sys.Parse(output[i:]); err == nil {
			if n.Get("success").Bool() {
				return n.Get("data"), nil
			}
			return n, fmt.Errorf("Das NAS lehnt die Abfrage ab (Fehler %s).", cmp.Or(n.Get("error", "code").Text(), fmt.Sprint(code)))
		}
	}
	return sys.Node{}, errors.New("Das NAS antwortet nicht wie erwartet. Vielleicht hat ein Update von DSM etwas geändert.")
}

// ---- Active Backup for Business ----

var activeKinds = map[int64]string{1: "Virtuelle Maschinen", 2: "PC", 3: "Physischer Server", 4: "Dateiserver", 5: "NAS"}

func activeResult(n sys.Node) string {
	switch sys.Val(n.Get("status").Int()) {
	case 1:
		return ""
	case 2:
		return "ok"
	case 3:
		return "warn"
	case 4, 5:
		return "bad"
	}
	return "unknown"
}

func activeRun(n sys.Node) Run {
	r := Run{Start: unix(n.Get("time_start")), End: unix(n.Get("time_end")), Result: activeResult(n), Sent: sys.Val(n.Get("transfered_bytes").Int())}
	r.Size = r.Sent
	failed, warned, good := sys.Val(n.Get("error_count").Int()), sys.Val(n.Get("warning_count").Int()), sys.Val(n.Get("success_count").Int())
	switch {
	case sys.Val(n.Get("status").Int()) == 5:
		r.Note = "Der Lauf wurde abgebrochen."
	case r.Result == "bad" && failed > 0 && good+warned > 0:
		r.Note = fmt.Sprintf("%d von %d Geräten fehlgeschlagen.", failed, failed+warned+good)
	case r.Result == "bad":
		r.Note = "Die Sicherung ist fehlgeschlagen. Den Grund zeigt Active Backup unter „Aktivitäten“."
	case r.Result == "warn":
		r.Note = "Nur teilweise gesichert."
	}
	return r
}

func activeJobs(ctx context.Context, _ bool) []Job {
	tasks, err := syno(ctx, "SYNO.ActiveBackup.Task", "version=1", "method=list", "load_status=true", "load_result=true", "load_devices=true", "load_versions=false")
	if err != nil {
		return broken(ActiveBackup, err.Error())
	}
	history := map[string][]Run{}
	if h, err := syno(ctx, "SYNO.ActiveBackup.Log", "version=1", "method=list_result", "offset=0", "limit=500"); err == nil {
		for _, n := range h.Get("results").Items() {
			// Andere Aktionen wie Aufräumen stehen in derselben Liste, haben aber keine Dauer.
			if r := activeRun(n); !r.Start.IsZero() {
				id := n.Get("task_id").Text()
				history[id] = append(history[id], r)
			}
		}
	}
	return activeList(tasks, history, synoVersion("ActiveBackup"))
}

func activeList(tasks sys.Node, history map[string][]Run, version string) []Job {
	list := []Job{}
	for _, t := range tasks.Get("tasks").Items() {
		id := t.Get("task_id").Text()
		kind := cmp.Or(activeKinds[sys.Val(t.Get("backup_type").Int())], "Sicherung")
		if n := sys.Val(t.Get("device_count").Int()); n == 1 {
			kind += ", 1 Gerät"
		} else if n > 1 {
			kind += fmt.Sprintf(", %d Geräte", n)
		}
		j := Job{Product: ActiveBackup, Id: id, Title: cmp.Or(t.Get("task_name").Str(), "Aufgabe "+id), Kind: kind, Type: "active", Modes: "normal", Stops: nowStop, Target: t.Get("share_name").Str(), Version: version,
			Next: unix(t.Get("next_trigger_time")), Runs: history[id], Off: t.Has("next_trigger_time") && sys.Val(t.Get("next_trigger_time").Int()) <= 0}
		if t.Has("allow_manual_backup") && !t.Get("allow_manual_backup").Bool() {
			j.Modes, j.Locked = "", "Active Backup erlaubt für diese Aufgabe keinen Start von Hand."
		}
		if last := activeRun(t.Get("last_result")); !last.Start.IsZero() {
			known := false
			for i, r := range j.Runs {
				if r.Start.Equal(last.Start) {
					j.Runs[i], known = last, true
				}
			}
			if !known {
				j.Runs = append([]Run{last}, j.Runs...)
			}
		}
		if t.Get("status").Str() == "backingup" && j.running() == nil {
			j.Runs = append([]Run{{Start: time.Now()}}, j.Runs...)
		}
		if r := j.running(); r != nil {
			if done := t.Get("progress").Real(); done != nil && *done >= 0 && *done <= 100 {
				p := int(*done)
				r.Percent = &p
			}
		}
		if t.Get("target_status").Str() == "offline" {
			j.Note = "Das Ziel ist nicht erreichbar."
		}
		list = append(list, j)
	}
	return list
}

func number(id string) (string, error) {
	n, err := strconv.ParseUint(id, 10, 31)
	if err != nil {
		return "", errors.New("Diese Aufgabe gibt es auf dem NAS nicht.")
	}
	return fmt.Sprint(n), nil
}

func startActive(ctx context.Context, o order) (string, error) {
	id, err := number(o.Id)
	if err != nil {
		return "", err
	}
	if _, err = syno(ctx, "SYNO.ActiveBackup.Task", "version=1", "method=backup", "trigger_type=1", "task_ids=["+id+"]"); err != nil {
		return "", err
	}
	return fmt.Sprintf("„%s“ gestartet.", o.Name), nil
}

func stopActive(ctx context.Context, o order) (string, error) {
	id, err := number(o.Id)
	if err != nil {
		return "", err
	}
	if _, err = syno(ctx, "SYNO.ActiveBackup.Task", "version=1", "method=cancel", "task_ids=["+id+"]"); err != nil {
		return "", err
	}
	return fmt.Sprintf("„%s“ wird abgebrochen.", o.Name), nil
}

// ---- Hyper Backup ----

func hyperJobs(ctx context.Context, _ bool) []Job {
	tasks, err := syno(ctx, "SYNO.Backup.Task", "version=1", "method=list")
	if err != nil {
		return broken(Hyper, err.Error())
	}
	var text strings.Builder
	for _, path := range hyperLogs {
		if sys.IsFile(path) {
			text.WriteString(sys.File(path + ".1"))
			text.WriteString("\n" + sys.File(path))
			break
		}
	}
	history := hyperRuns(text.String())
	version := synoVersion("HyperBackup")
	list := []Job{}
	for _, t := range tasks.Get("task_list").Items() {
		id := t.Get("task_id").Text()
		detail, _ := syno(ctx, "SYNO.Backup.Task", "version=1", "method=status", "task_id="+id, `additional=["last_bkp_time","last_bkp_end_time","next_bkp_time","last_bkp_result","is_modified","last_bkp_progress"]`)
		list = append(list, hyperJob(t, detail, history, version))
	}
	return list
}

func hyperTime(n sys.Node) time.Time {
	if at := unix(n); !at.IsZero() && at.Year() > 2000 {
		return at
	}
	for _, layout := range []string{"2006/01/02 15:04:05", "2006/01/02 15:04", "2006-01-02 15:04:05", "2006-01-02 15:04"} {
		if at, err := time.ParseInLocation(layout, n.Str(), time.Local); err == nil {
			return at
		}
	}
	return time.Time{}
}

var hyperWords = map[string]string{"done": "ok", "success": "ok", "partial": "warn", "version_deleting": "ok", "cancel": "bad", "discard": "bad", "failed": "bad", "suspend": "bad", "failed_checking": "bad", "cksum_failed": "bad", "dest_missing": "bad", "version_delete_failed": "warn"}
var hyperNotes = map[string]string{"partial": "Nur teilweise gesichert.", "cancel": "Der Lauf wurde abgebrochen.", "discard": "Der Lauf wurde verworfen.", "failed": "Die Sicherung ist fehlgeschlagen. Den Grund zeigt das Protokoll von Hyper Backup.", "suspend": "Die Sicherung ist angehalten.",
	"failed_checking": "Die Prüfung der Sicherung ist fehlgeschlagen.", "cksum_failed": "Die Prüfsumme der Sicherung stimmt nicht.", "dest_missing": "Das Ziel fehlt oder ist nicht erreichbar.", "version_delete_failed": "Alte Versionen ließen sich nicht löschen."}

func hyperJob(t, detail sys.Node, history map[string][]Run, version string) Job {
	id, name := t.Get("task_id").Text(), cmp.Or(t.Get("name").Str(), t.Get("task_name").Str())
	j := Job{Product: Hyper, Id: id, Title: cmp.Or(name, "Aufgabe "+id), Kind: "Hyper Backup", Type: "hyper", Modes: "normal", Stops: nowStop, Version: version, Target: cmp.Or(t.Get("target_id").Str(), t.Get("repo_name").Str()),
		Next: hyperTime(detail.Get("next_bkp_time")), Runs: history[name]}
	word := detail.Get("last_bkp_result").Str()
	start, end := hyperTime(detail.Get("last_bkp_time")), hyperTime(detail.Get("last_bkp_end_time"))
	if result := hyperWords[word]; result != "" && !start.IsZero() && j.last() == nil {
		j.Runs = append([]Run{{Start: start, End: end, Result: result, Note: hyperNotes[word]}}, j.Runs...)
	}
	busy := cmp.Or(detail.Get("status").Str(), t.Get("status").Str())
	if busy != "" && busy != "none" || word == "backingup" || word == "resuming" {
		if j.running() == nil {
			if start.IsZero() || j.last() != nil && !start.After(j.last().Start) {
				start = time.Now()
			}
			j.Runs = append([]Run{{Start: start}}, j.Runs...)
		}
		if done := detail.Get("last_bkp_progress").Real(); done != nil && *done >= 0 && *done <= 100 {
			p := int(*done)
			j.running().Percent = &p
		}
	} else {
		// Ein Beginn ohne Ende im Protokoll, obwohl nichts läuft: Das NAS war dazwischen aus.
		for i := range j.Runs {
			if j.Runs[i].Result == "" {
				j.Runs[i].Result, j.Runs[i].Note = "bad", "Der Lauf hat kein Ende im Protokoll. Vielleicht war das NAS dazwischen aus."
			}
		}
	}
	switch state := cmp.Or(detail.Get("state").Str(), t.Get("state").Str()); state {
	case "", "backupable", "none", "error_detect", "done", "success":
	case "unauth":
		j.Modes, j.Locked = "", "Die Anmeldung am Ziel ist abgelaufen. Bitte in Hyper Backup neu anmelden."
	case "broken":
		j.Modes, j.Locked = "", "Das Ziel ist beschädigt. Bitte in Hyper Backup nachsehen."
	default:
		j.Note = "Stand laut Hyper Backup: " + state
	}
	if j.Locked != "" {
		j.Note = j.Locked
	}
	return j
}

var hyperLine = regexp.MustCompile(`^(\w+)\t(\d{4}/\d\d/\d\d \d\d:\d\d:\d\d)\t[^\t]*\t(.*)$`)
var (
	brackets = regexp.MustCompile(`\[([^\]]+)\]`)
	place    = regexp.MustCompile(`^(?:\[[^\]]*\]\s*)+`)
)

// hyperRuns baut die Läufe aus dem Protokoll: „info<Tab>2026/12/27 22:00:01<Tab>SYSTEM:<Tab>[Local][Auf USB-Platte] Backup task started.“
func hyperRuns(text string) map[string][]Run {
	runs, logs := map[string][]Run{}, map[string][]string{}
	for _, line := range strings.Split(text, "\n") {
		m := hyperLine.FindStringSubmatch(strings.TrimRight(line, "\r"))
		if m == nil {
			continue
		}
		at, err := time.ParseInLocation("2006/01/02 15:04:05", m[2], time.Local)
		// Vorne stehen Ort und Name in Klammern. Klammern weiter hinten gehören zur Meldung.
		names := brackets.FindAllStringSubmatch(place.FindString(m[3]), -1)
		if err != nil || len(names) == 0 {
			continue
		}
		name, low := names[len(names)-1][1], strings.ToLower(m[3])
		list := runs[name]
		open := len(list) > 0 && list[len(list)-1].Result == ""
		if open || strings.Contains(low, "backup task started") {
			logs[name] = append(logs[name], m[2][11:]+"  "+m[3])
		}
		result := ""
		switch {
		case strings.Contains(low, "integrity"), strings.Contains(low, "rotat"):
			continue
		case strings.Contains(low, "started"):
			if open {
				list[len(list)-1].Result, list[len(list)-1].Note = "bad", "Der Lauf hat kein Ende im Protokoll. Vielleicht war das NAS dazwischen aus."
			}
			logs[name] = logs[name][len(logs[name])-1:]
			runs[name] = append(list, Run{Start: at})
			continue
		case strings.Contains(low, "finished successfully"):
			result = "ok"
		case strings.Contains(low, "partially"):
			result = "warn"
		case strings.Contains(low, "cancel"), strings.Contains(low, "failed"), m[1] == "err" && open:
			result = "bad"
		}
		if result != "" && open {
			r := &list[len(list)-1]
			r.End, r.Result, r.Log = at, result, fit(logs[name])
			if result != "ok" {
				r.Note = strings.TrimSpace(strings.TrimPrefix(m[3], place.FindString(m[3])))
			}
		}
	}
	return runs
}

func startHyper(ctx context.Context, o order) (string, error) {
	id, err := number(o.Id)
	if err != nil {
		return "", err
	}
	if _, err = syno(ctx, "SYNO.Backup.Task", "version=1", "method=backup", "task_id="+id); err != nil {
		// Das mitgelieferte Programm nimmt dieselbe Aufgabe an. Es wartet bis zum Ende, deshalb läuft es allein weiter.
		tool := "/usr/syno/bin/synobackup"
		if !sys.IsFile(tool) {
			return "", err
		}
		c := exec.Command(tool, "--backup", id, "--type", "image")
		if c.Start() != nil {
			return "", err
		}
		go func() { _ = c.Wait() }()
	}
	return fmt.Sprintf("„%s“ gestartet.", o.Name), nil
}

func stopHyper(ctx context.Context, o order) (string, error) {
	id, err := number(o.Id)
	if err != nil {
		return "", err
	}
	if _, err = syno(ctx, "SYNO.Backup.Task", "version=1", "method=cancel", "task_id="+id, `task_state="backupable"`); err != nil {
		return "", err
	}
	return fmt.Sprintf("„%s“ wird abgebrochen.", o.Name), nil
}
