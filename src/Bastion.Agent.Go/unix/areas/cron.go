//go:build unix

package areas

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"time"

	"bastion-agent/unix/autostart"
	"bastion-agent/unix/backup"
	"bastion-agent/unix/sys"
)

// Cronjobs mit ihrem ganzen Zeitplan. Tabellen der Benutzer ändert das Programm crontab, Dateien in /etc/cron.d und /etc/crontab der Agent. Vor
// jeder Änderung prüft er, dass die Zeile noch so dasteht, und hebt die alte Fassung der Datei auf.

type cronEntry struct {
	file, owner, comment string
	job                  autostart.Job
}

type savedCron struct {
	What  string  `json:"what"`
	File  string  `json:"file"`
	Owner *string `json:"owner"`
	Text  string  `json:"text"`
}

func cronJobs(ctx context.Context) []cronEntry {
	var list []cronEntry
	tables, missing := autostart.Tables()
	if len(missing) > 0 {
		sys.Note(ctx)
	}
	for _, t := range tables {
		type key struct {
			line string
			on   bool
		}
		for _, j := range distinct(t.Jobs(), func(j autostart.Job) key { return key{j.Line, j.Enabled} }) {
			list = append(list, cronEntry{t.File, t.Owner, autostart.CommentOf(t.Text, j.Line, j.Enabled), j})
		}
	}
	return list
}

func cronRow(e cronEntry, now time.Time) Row {
	r := row("title", e.job.Command, "when", autostart.Describe(e.job.When), "account", cmp.Or(e.owner, e.job.User), "state", "Aus", "source", e.file, "note", e.comment, "expr", e.job.When, "id", e.job.Line, "kind", "user")
	if e.job.Enabled {
		r.put("state", "An").put("tone", "ok").put("next", autostart.ParseExpression(e.job.When).Next(now))
	}
	if e.owner == "" {
		r.put("kind", "system")
	}
	return r
}

func crons(ctx context.Context) []Row {
	list := []Row{}
	for _, e := range cronJobs(ctx) {
		list = append(list, cronRow(e, time.Now()))
	}
	if sys.Mac {
		return list
	}
	// Timer und die Ordner cron.daily und Verwandte zeigt Bastion hier nur an.
	entries, _ := autostart.Entries(ctx)
	for _, t := range entries {
		if t.Type != "timer" && t.Type != "crondir" {
			continue
		}
		r := row("title", cmp.Or(t.Command, t.Name), "when", t.Schedule, "next", t.Next, "account", cmp.Or(t.User, "root"), "state", "Aus", "source", t.Location, "note", t.Description, "id", t.Id, "kind", t.Type,
			"locked", "Skripte aus diesem Ordner startet cron von selbst. Schalten lassen sie sich unter „Autostart / Aufgaben“.")
		if t.Type == "timer" {
			r.put("source", t.Name).put("locked", "Timer von systemd zeigt Bastion hier nur an. Schalten lassen sie sich unter „Autostart / Aufgaben“.")
		}
		if t.Enabled {
			r.put("state", "An").put("tone", "ok")
		}
		if t.Failed {
			r.put("state", "Zuletzt fehlgeschlagen").put("tone", "bad")
		}
		list = append(list, r)
	}
	return list
}

func cronUsers() []string {
	var names []string
	for _, p := range people() {
		names = append(names, p.name)
	}
	if !sys.Mac {
		for _, a := range autostart.Accounts() {
			if a.Uid > 0 && a.Uid < 1000 && slices.Contains([]string{"www-data", "postgres", "nginx", "apache", "backup"}, a.Name) {
				names = append(names, a.Name)
			}
		}
	}
	return sys.List(distinct(names, func(s string) string { return s }))
}

func knownUser(name string) bool {
	if sys.Mac {
		return slices.Contains(cronUsers(), name)
	}
	return slices.ContainsFunc(autostart.Accounts(), func(a autostart.Account) bool { return a.Name == name })
}

func changeCron(ctx context.Context, op string, data []byte, by string) sys.Result {
	available := sys.Exists("/usr/bin/crontab") || sys.Exists("/bin/crontab")
	if op == "inspect" {
		return sys.Data("", map[string]any{"users": cronUsers(), "cron": available})
	}
	o, err := decode[autostart.CronOrder](data)
	if err != nil {
		return sys.Fail(err.Error())
	}
	if op == "save" {
		if bad := o.Problem(); bad != "" {
			return sys.Fail(bad)
		}
		if !knownUser(o.User) {
			return sys.Fail("Den Benutzer „" + o.User + "“ kennt das Gerät nicht.")
		}
		if o.Line == nil {
			if !available {
				return sys.Fail("Auf diesem Gerät ist cron nicht installiert.")
			}
			spools := autostart.Spools
			if sys.Mac {
				spools = []string{"/usr/lib/cron/tabs"}
			}
			folder := spools[max(0, slices.IndexFunc(spools, sys.IsDir))]
			return changeTable(ctx, filepath.Join(folder, o.User), o.User, by, "vor dem Anlegen", "Cronjob angelegt.", func(text string) (string, bool) { return autostart.SaveLine(text, o, false) })
		}
	}
	// Die Datei kommt aus der eigenen Liste, nicht aus dem Auftrag.
	all := cronJobs(ctx)
	i := slices.IndexFunc(all, func(e cronEntry) bool {
		return e.file == sys.Val(o.File) && e.job.Line == sys.Val(o.Line) && e.job.Enabled == o.WasOn
	})
	if i < 0 {
		return sys.Fail("Diese Zeile hat sich inzwischen geändert. Bitte neu abfragen.")
	}
	e := all[i]
	edit := func(what, done string, change func(string) (string, bool)) sys.Result {
		return changeTable(ctx, e.file, e.owner, by, what, done, change)
	}
	switch op {
	case "save":
		if e.owner != "" && o.User != e.owner {
			return sys.Fail("Der Benutzer lässt sich nur bei einem neuen Cronjob wählen.")
		}
		return edit("vor dem Ändern", "Cronjob geändert.", func(text string) (string, bool) { return autostart.SaveLine(text, o, e.owner == "") })
	case "toggle":
		done := "Cronjob eingeschaltet."
		if e.job.Enabled {
			done = "Cronjob ausgeschaltet. Er steht weiter in der Datei."
		}
		return edit("vor dem Umschalten", done, func(text string) (string, bool) { return autostart.SwitchLine(text, e.job.Line, !e.job.Enabled) })
	case "delete":
		return edit("vor dem Löschen", "Cronjob gelöscht. Die alte Fassung der Datei ist auf dem Gerät gesichert.", func(text string) (string, bool) {
			return autostart.RemoveLine(text, e.job.Line, e.job.Enabled)
		})
	case "run":
		command, plain := autostart.ShellCommand(e.job.Command)
		if !plain {
			return sys.Fail("Der Befehl bekommt seine Eingabe aus der Cron-Zeile (%), Bastion startet ihn deshalb nicht.")
		}
		if sys.Mac {
			return sys.Fail("Von Hand starten geht nur unter Linux.")
		}
		if err := autostart.Start(ctx, cmp.Or(e.owner, e.job.User), []string{"/bin/sh", "-c", command}, e.job.Env); err != nil {
			return sys.Fail(err.Error())
		}
		return sys.Ok("Befehl gestartet. Seine Ausgabe geht dorthin, wohin er sie selbst schreibt.")
	}
	return sys.Fail("Diese Aktion kennt der Agent nicht.")
}

func changeTable(ctx context.Context, file, owner, by, what, done string, change func(string) (string, bool)) sys.Result {
	var failed error
	err := autostart.ChangeTable(ctx, file, owner, func(text string) (string, bool) {
		next, ok := change(text)
		if ok && text != "" {
			// Ohne Sicherung wird nichts geändert.
			failed = backup.Add("cron", by, savedCron{what, file, sys.Str(owner), text})
		}
		return next, ok && failed == nil
	})
	if err = cmp.Or(failed, err); err != nil {
		if errors.Is(err, os.ErrPermission) {
			err = fmt.Errorf("Keine Rechte: %w", err)
		}
		return sys.Fail(err.Error())
	}
	return sys.Ok(done)
}
