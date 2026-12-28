//go:build unix

// Package backups liest die Sicherungen von Proxmox VE, Proxmox Backup Server und Synology und startet, bricht ab oder räumt auf (ab 0.102.0).
// Alles geht über die Programme, die der Hersteller mitliefert, mit den Rechten des Agents. Inhalte der Sicherungen liest Bastion nie.
package backups

import (
	"cmp"
	"context"
	"encoding/json"
	"fmt"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/sys"
)

const (
	VE, PBS             = "Proxmox VE", "Proxmox Backup Server"
	ActiveBackup, Hyper = "Active Backup for Business", "Hyper Backup"

	RunsPerJob     = 50
	detailedPerJob = 3
	maxDetail      = 3900 // so viel speichert der Server je Feld
	softStop       = "soft"
	nowStop        = "now"
)

// Run ist ein Lauf. Result ist ok, warn, bad oder leer, solange er läuft.
type Run struct {
	Start, End                          time.Time
	Result, Mode, Note, Target, Version string
	Size, Processed, Read, Sent         int64
	Percent                             *int
	Objects, Log                        string
	Failed                              []Machine
	upid                                string
}

// Machine ist ein Gast mit Kennung und Name.
type Machine struct{ Id, Name string }

// Job ist ein Auftrag. Stops, Locked, Fault und die übrigen Angaben beschreibt SystemAreas im .NET-Teil.
type Job struct {
	Product, Id, Title, Kind, Type, Modes, Stops, Locked string
	Target, Note, Version, About, Store, Problem, Fault  string
	Guests                                               []string
	Off                                                  bool
	Next                                                 time.Time
	Runs                                                 []Run
}

func (j Job) running() *Run {
	for i := range j.Runs {
		if j.Runs[i].Result == "" {
			return &j.Runs[i]
		}
	}
	return nil
}

func (j Job) last() *Run {
	for i := range j.Runs {
		if j.Runs[i].Result != "" {
			return &j.Runs[i]
		}
	}
	return nil
}

type source struct {
	product string
	there   func() bool
	jobs    func(ctx context.Context, quick bool) []Job
	start   func(ctx context.Context, o order) (string, error)
	stop    func(ctx context.Context, o order) (string, error)
}

var sources = []source{
	{VE, hasVE, veJobs, startVE, stopVE},
	{PBS, hasPBS, pbsJobs, startPBS, stopPBS},
	{ActiveBackup, hasActive, activeJobs, startActive, stopActive},
	{Hyper, hasHyper, hyperJobs, startHyper, stopHyper},
}

// Available sagt, ob eines der Programme da ist.
func Available() bool { return slices.ContainsFunc(sources, func(s source) bool { return s.there() }) }

var (
	gate   sync.Mutex
	recent struct {
		at   time.Time
		jobs []Job
	}
)

// All liest alle Aufträge. Aufträge und Verlauf sind zwei Bereiche und kommen kurz nacheinander, der zweite nimmt, was der erste eben gelesen hat.
func All(ctx context.Context) []Job { return all(ctx, false) }

// all liest mit quick nur die Aufgaben neu. Eine offene Seite fragt alle paar Sekunden, Aufträge und Namen ändern sich so schnell nicht.
func all(ctx context.Context, quick bool) []Job {
	gate.Lock()
	defer gate.Unlock()
	if !quick && recent.jobs != nil && time.Since(recent.at) < 30*time.Second {
		return recent.jobs
	}
	var list []Job
	for _, s := range sources {
		if s.there() {
			list = append(list, s.jobs(ctx, quick)...)
			if list == nil {
				list = []Job{}
			}
		}
	}
	for i := range list {
		slices.SortStableFunc(list[i].Runs, func(a, b Run) int { return b.Start.Compare(a.Start) })
		list[i].Runs = list[i].Runs[:min(len(list[i].Runs), RunsPerJob)]
	}
	if !quick {
		recent.at, recent.jobs = time.Now(), list
	}
	return list
}

// staticFor ist, wie lange Aufträge und Namen beim schnellen Nachsehen gelten.
const staticFor = 10 * time.Minute

func broken(product, problem string) []Job {
	return []Job{{Product: product, Title: "Alle Aufträge", Problem: problem, Fault: "other"}}
}

// ---- Zeilen für den Server ----

func state(result string) (string, string) {
	switch result {
	case "ok":
		return "Erfolgreich", "ok"
	case "warn":
		return "Mit Warnung", "warn"
	case "bad":
		return "Fehlgeschlagen", "bad"
	}
	return "Unbekannt", "info"
}

func duration(r Run) string {
	if r.End.IsZero() || !r.End.After(r.Start) {
		return ""
	}
	d := r.End.Sub(r.Start)
	switch {
	case d >= time.Hour:
		return fmt.Sprintf("%d Std. %d Min.", int(d.Hours()), int(d.Minutes())%60)
	case d >= time.Minute:
		return fmt.Sprintf("%d Min.", int(d.Minutes()))
	}
	return fmt.Sprintf("%d Sek.", int(d.Seconds()))
}

func positive(n int64) any {
	if n <= 0 {
		return nil
	}
	return n
}

// JobRow sind Name und Wert je Spalte, abwechselnd.
func JobRow(j Job) []any {
	now, last := j.running(), j.last()
	text, tone := "Noch kein Lauf", "warn"
	switch {
	case j.Problem != "":
		text, tone = "Nicht lesbar", "bad"
	case now != nil && now.Percent != nil:
		text, tone = fmt.Sprintf("Läuft, %d %%", *now.Percent), "info"
	case now != nil:
		text, tone = "Läuft", "info"
	case last != nil:
		text, tone = state(last.Result)
	}
	row := []any{"title", j.Title, "product", j.Product, "kind", j.Kind, "state", text, "tone", tone, "next", j.Next, "target", j.Target, "id", j.Id, "type", j.Type, "modes", j.Modes,
		"version", j.Version, "about", j.About, "stops", j.Stops, "locked", j.Locked, "guests", strings.Join(j.Guests, ","), "store", j.Store}
	note := cmp.Or(j.Problem, j.Note)
	if j.Problem != "" {
		row = append(row, "fault", cmp.Or(j.Fault, "other"))
	}
	if j.Off {
		row = append(row, "plan", "Zeitplan ausgeschaltet")
	}
	if last != nil {
		at := last.End
		if at.IsZero() {
			at = last.Start
		}
		row = append(row, "last", at, "mode", last.Mode, "duration", duration(*last), "size", positive(last.Size), "result", last.Result)
		if now == nil {
			note = cmp.Or(j.Problem, last.Note, j.Note)
		}
		var failed []string
		for _, m := range last.Failed {
			failed = append(failed, m.Id+"\t"+m.Name)
		}
		row = append(row, "failed", failed)
	}
	running := int64(0)
	if now != nil {
		running = 1
		row = append(row, "begun", now.Start)
		if now.Percent != nil {
			row = append(row, "percent", int64(*now.Percent))
		}
	}
	return append(row, "note", note, "running", running)
}

// RunRows sind die beendeten Läufe aller Aufträge, die neuesten zuerst.
func RunRows(jobs []Job) [][]any {
	type entry struct {
		at  time.Time
		row []any
	}
	var list []entry
	for _, j := range jobs {
		for i, r := range j.Runs {
			if r.Result == "" {
				continue
			}
			text, tone := state(r.Result)
			row := []any{"start", r.Start, "title", j.Title, "product", j.Product, "state", text, "tone", tone, "mode", r.Mode, "duration", duration(r), "size", positive(r.Size), "note", r.Note, "id", j.Id, "end", r.End,
				"processed", positive(r.Processed), "read", positive(r.Read), "sent", positive(r.Sent), "target", cmp.Or(r.Target, j.Target), "version", r.Version}
			if i < detailedPerJob+1 {
				row = append(row, "objects", r.Objects, "log", r.Log)
			}
			list = append(list, entry{r.Start, row})
		}
	}
	slices.SortStableFunc(list, func(a, b entry) int { return b.at.Compare(a.at) })
	rows := make([][]any, len(list))
	for i, e := range list {
		rows[i] = e.row
	}
	return rows
}

// fit kürzt auf das, was der Server speichert. Fehler und Warnungen haben Vorrang, die Reihenfolge bleibt.
func fit(lines []string) string {
	keep, left := make([]bool, len(lines)), maxDetail
	for _, urgent := range []bool{true, false} {
		for i, line := range lines {
			low := strings.ToLower(line)
			bad := strings.Contains(low, "error") || strings.Contains(low, "failed") || strings.Contains(low, "warn") || strings.Contains(line, "\tbad\t")
			if !keep[i] && bad == urgent && len(line)+1 <= left {
				keep[i] = true
				left -= len(line) + 1
			}
		}
	}
	var out []string
	for i, line := range lines {
		if keep[i] {
			out = append(out, line)
		}
	}
	return strings.Join(out, "\n")
}

// object ist eine Zeile unter „Gesicherte Systeme“: Name, Ergebnis, verarbeitet, gelesen, übertragen, Sekunden, Meldung.
func object(name, result string, processed, sent, seconds int64, note string) string {
	n := func(v int64) string {
		if v <= 0 {
			return ""
		}
		return fmt.Sprint(v)
	}
	return strings.Join([]string{sys.Single(name), result, n(processed), "", n(sent), n(seconds), sys.Single(note)}, "\t")
}

// ---- Aufträge vom Server ----

// order ist BackupStart.
type order struct {
	Product string `json:"product"`
	Id      string `json:"id"`
	Name    string `json:"name"`
	Mode    string `json:"mode"`
	Type    string `json:"type"`
	Only    string `json:"only"`
}

type progress struct {
	Product string `json:"product"`
	Id      string `json:"id"`
	Name    string `json:"name"`
	Percent *int   `json:"percent"`
}

// Act beantwortet die Aktionen des Bereichs sys.backup.
func Act(ctx context.Context, op string, data []byte) sys.Result {
	if op == "progress" {
		list := []progress{}
		var problems []string
		for _, j := range all(ctx, true) {
			if j.Problem != "" {
				problems = append(problems, j.Problem)
			} else if r := j.running(); r != nil {
				list = append(list, progress{j.Product, j.Id, j.Title, r.Percent})
			}
		}
		return sys.Data("", map[string]any{"jobs": list, "loading": false, "error": sys.Str(strings.Join(problems, " "))})
	}
	var o order
	if json.Unmarshal(data, &o) != nil {
		return sys.Fail("Der Auftrag ist unvollständig.")
	}
	i := slices.IndexFunc(sources, func(s source) bool { return s.product == o.Product && s.there() })
	if i < 0 {
		return sys.Fail("Diesen Auftrag gibt es auf dem Gerät nicht.")
	}
	run := sources[i].stop
	switch op {
	case "preview":
		if o.Product != PBS || o.Type != "prune" {
			return sys.Fail("Eine Vorschau gibt es nur für das Aufräumen am Proxmox Backup Server.")
		}
		p, err := prunePreview(ctx, o.Id)
		if err != nil {
			return sys.Fail(err.Error())
		}
		return sys.Data("", p)
	case "start", "prune":
		// Aufräumen löscht Sicherungen und braucht ein eigenes Recht. Der Server prüft es, der Agent nimmt es nur über den eigenen Befehl an.
		if (o.Type == "prune") != (op == "prune") {
			return sys.Fail("Aufräumen löscht Sicherungen und geht nur über „Aufräumen starten“.")
		}
		run = sources[i].start
	case "stop":
		if o.Mode != softStop && o.Mode != nowStop {
			return sys.Fail("Diese Art abzubrechen gibt es nicht.")
		}
	default:
		return sys.Fail("Diese Aktion kennt der Agent nicht.")
	}
	message, err := run(ctx, o)
	if err != nil {
		return sys.Fail(err.Error())
	}
	gate.Lock()
	recent.jobs = nil
	gate.Unlock()
	return sys.Text(message, "{}")
}

func find(jobs []Job, id string) (Job, bool) {
	i := slices.IndexFunc(jobs, func(j Job) bool { return j.Id == id && id != "" })
	if i < 0 {
		return Job{}, false
	}
	return jobs[i], true
}
