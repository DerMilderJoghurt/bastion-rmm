//go:build linux

package srv

import (
	"cmp"
	"context"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// Sicherungen und Prüfungen können Stunden dauern. Der Auftrag wartet kurz und arbeitet dann im Hintergrund weiter. Der Verlauf steht in der
// Tabelle „runs“ und auf der Platte, daraus kommt auch „Gesichert über Bastion“.

const (
	patience = 15 * time.Second
	keepRuns = 400
	showRuns = 100
)

// run ist ein Vorgang im Verlauf.
type run struct {
	Id, Service, Instance, Op, Title, Target string
	State, Message, Path, By                 string
	Start, End                               time.Time
	Size                                     int64
	// Deleted: Die Datei hat Bastion später nach der eingestellten Zeit gelöscht.
	Deleted bool
}

const (
	running = "running"
	good    = "ok"
	bad     = "bad"
	halted  = "halted"
)

type work struct {
	run
	do func(ctx context.Context, r *run) error
}

var book = struct {
	sync.Mutex
	list   []*run
	loaded bool
	host   feature.Host
}{}

func runsFile() string { return filepath.Join(sys.DataDir(), "serverdienste.json") }

func init() {
	feature.OnStart(func(_ context.Context, h feature.Host) { book.Lock(); book.host = h; book.Unlock() })
	// Ein Update mitten in einer Sicherung würde sie abbrechen.
	feature.OnBeforeUpdate(func(context.Context) (func(), bool) {
		book.Lock()
		defer book.Unlock()
		return nil, !slices.ContainsFunc(book.list, func(r *run) bool { return r.State == running })
	})
}

// open liest den Verlauf. Was beim letzten Ende des Agents noch lief, ist abgebrochen. Nur mit Sperre aufrufen.
func open() {
	if book.loaded {
		return
	}
	book.loaded = true
	sys.Load(runsFile(), &book.list)
	for _, r := range book.list {
		if r.State == running {
			r.State, r.End, r.Message = halted, time.Now(), "Der Agent wurde währenddessen beendet."
		}
	}
}

func save() {
	// Vorhandene Sicherungen bleiben im Verlauf, sonst fände expire sie später nicht mehr.
	extra := len(book.list) - keepRuns
	book.list = slices.DeleteFunc(book.list, func(r *run) bool {
		drop := extra > 0 && r.State != running && (r.Path == "" || r.Deleted || r.State != good)
		if drop {
			extra--
		}
		return drop
	})
	if err := sys.Save(runsFile(), book.list); err != nil {
		logs.Warn(source, "Der Verlauf ließ sich nicht speichern: %s", err)
	}
}

func history(service string) []Row {
	book.Lock()
	defer book.Unlock()
	open()
	rows := []Row{}
	for _, r := range slices.Backward(book.list) {
		if r.Service != service || len(rows) == showRuns {
			continue
		}
		x := row("id", r.Id, "title", r.Title, "target", r.Target, "start", r.Start, "end", r.End, "message", r.Message, "path", r.Path, "by", r.By, "run", r.State == running, "instance", r.Instance)
		if r.Size > 0 {
			x.put("size", r.Size)
		}
		if r.Deleted {
			x.put("message", "Die Datei ist inzwischen gelöscht, weil sie älter war als eingestellt.")
		}
		switch r.State {
		case running:
			x.tone("Läuft", "info")
		case good:
			x.tone("Erfolgreich", "ok")
		case halted:
			x.tone("Abgebrochen", "warn")
		default:
			x.tone("Fehlgeschlagen", "bad")
		}
		rows = append(rows, x)
	}
	return rows
}

// lastGood ist, wann ein Vorgang zuletzt geklappt hat.
func lastGood(service, instance, op, target string) time.Time {
	book.Lock()
	defer book.Unlock()
	open()
	for _, r := range slices.Backward(book.list) {
		if r.Service == service && r.Instance == instance && r.Op == op && r.Target == target && r.State == good && !r.Deleted {
			return r.End
		}
	}
	return time.Time{}
}

// start führt Vorgänge nacheinander aus und wartet kurz darauf. false = nichts begonnen.
func start(s *service, all []*work, by string) (string, bool) {
	book.Lock()
	open()
	all = slices.DeleteFunc(all, func(w *work) bool {
		return slices.ContainsFunc(book.list, func(r *run) bool {
			return r.State == running && r.Service == s.key && r.Instance == w.Instance && r.Op == w.Op && r.Target == w.Target
		})
	})
	if len(all) == 0 {
		book.Unlock()
		return "Das läuft schon.", false
	}
	for _, w := range all {
		w.Id, w.Service, w.By, w.Start, w.State = sys.NewId(), s.key, by, time.Now(), running
		book.list = append(book.list, &w.run)
	}
	save()
	host := book.host
	book.Unlock()

	done := make(chan struct{})
	go func() {
		defer close(done)
		for _, w := range all {
			one(s, w)
		}
	}()
	select {
	case <-done:
		return summary(all)
	case <-time.After(patience):
		go func() {
			<-done
			if host != nil {
				host.WantInventory()
			}
		}()
		return "Läuft im Hintergrund weiter. Der Stand steht unter „Zuletzt über Bastion“.", true
	}
}

func one(s *service, w *work) {
	// Gearbeitet wird an einer Kopie, damit ein Inventar zwischendurch nichts Halbes liest.
	mine := w.run
	mine.Start = time.Now()
	logs.Info(source, "%s: %s „%s“ beginnt, angestoßen von %s", s.title, mine.Title, mine.Target, cmp.Or(mine.By, "unbekannt"))
	err := func() (err error) {
		defer func() {
			if p := recover(); p != nil {
				err = fmt.Errorf("Interner Fehler: %v", p)
			}
		}()
		return w.do(context.Background(), &mine)
	}()
	mine.End, mine.State = time.Now(), good
	if err != nil {
		mine.State, mine.Message = bad, err.Error()
		logs.Warn(source, "%s: %s „%s“ gescheitert: %s", s.title, mine.Title, mine.Target, err)
	} else {
		logs.Info(source, "%s: %s „%s“ fertig nach %s, %d Bytes", s.title, mine.Title, mine.Target, span(int64(mine.End.Sub(mine.Start).Seconds())), mine.Size)
	}
	book.Lock()
	w.run = mine
	save()
	book.Unlock()
}

func summary(all []*work) (string, bool) {
	book.Lock()
	defer book.Unlock()
	failed := 0
	why := ""
	for _, w := range all {
		if w.State != good {
			failed++
			why = cmp.Or(why, w.Message)
		}
	}
	switch {
	case failed == 0 && len(all) == 1:
		return cmp.Or(all[0].Message, all[0].Title+" ist fertig."), true
	case failed == 0:
		return fmt.Sprintf("Fertig, %d von %d ohne Fehler.", len(all), len(all)), true
	case len(all) == 1:
		return why, false
	}
	return fmt.Sprintf("%d von %d gescheitert: %s", failed, len(all), why), failed < len(all)
}

// expire löscht alte Sicherungen, die Bastion selbst angelegt hat und die im Verlauf stehen, in genau diesem Ordner. Die neueste je Ziel bleibt immer.
func expire(service, folder string, days int) int {
	if days <= 0 {
		return 0
	}
	book.Lock()
	defer book.Unlock()
	open()
	newest, gone := map[string]bool{}, 0
	for _, r := range slices.Backward(book.list) {
		if r.Service != service || r.State != good || r.Path == "" || r.Deleted || filepath.Dir(r.Path) != folder {
			continue
		}
		key := r.Instance + "\x01" + r.Target
		if !newest[key] {
			newest[key] = true
			continue
		}
		if time.Since(r.End) < time.Duration(days)*24*time.Hour {
			continue
		}
		if err := os.Remove(r.Path); err != nil && !os.IsNotExist(err) {
			logs.Warn(source, "Alte Sicherung ließ sich nicht löschen: %s", err)
			continue
		}
		r.Deleted = true
		gone++
		logs.Info(source, "Alte Sicherung gelöscht: %s", r.Path)
	}
	if gone > 0 {
		save()
	}
	return gone
}
