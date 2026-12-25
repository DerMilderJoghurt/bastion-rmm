//go:build unix

package pkgs

import (
	"context"
	"fmt"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/report"
	"bastion-agent/unix/sys"
)

// Installationen aus dem Dialog „Software installieren“: eine nach der anderen, denn Paketverwaltungen vertragen keine
// parallelen Läufe. Die Konsolenausgabe läuft mit.

const (
	maxJobs   = 8
	maxOutput = 12_000
)

type job struct {
	Job
	log   *sys.Output
	extra string
}

type jobs struct {
	mu    sync.Mutex
	list  []*job
	queue sync.Mutex
	// done meldet das Ergebnis jedes Auftrags, upgraded jede fertige Aktualisierung (problem leer = geklappt), idle läuft
	// nach dem letzten Auftrag.
	done     func(id, problem string)
	upgraded func(id, name, problem string)
	idle     func()
}

func (j *jobs) busy() bool {
	j.mu.Lock()
	defer j.mu.Unlock()
	return slices.ContainsFunc(j.list, func(x *job) bool { return !x.over() })
}

func (j *job) over() bool { return j.Status == "ok" || j.Status == "failed" }

func (j *jobs) snapshot() []Job {
	j.mu.Lock()
	defer j.mu.Unlock()
	list := make([]Job, len(j.list))
	for i, x := range j.list {
		list[i] = x.Job
		list[i].Output = x.log.String()
	}
	return list
}

func (j *jobs) dismiss(id string) bool {
	j.mu.Lock()
	defer j.mu.Unlock()
	before := len(j.list)
	j.list = slices.DeleteFunc(j.list, func(x *job) bool { return x.Id == id && x.over() })
	return len(j.list) < before
}

// add reiht einen Auftrag ein: op = appinstall, appupgrade oder appuninstall, id = „quelle:paket“.
func (j *jobs) add(op, id, name, version, extra string) string {
	manager, pkg, _ := strings.Cut(id, ":")
	x := &job{Job: Job{Id: sys.NewId(), Op: op, Name: or(name, pkg), Package: pkg, Manager: manager, Version: sys.Str(version), RunAs: "system", Status: "queued", StartedUtc: time.Now().UTC()}, log: sys.NewOutput(maxOutput), extra: extra}
	j.mu.Lock()
	j.list = append([]*job{x}, j.list...)
	// Alte abgeschlossene Einträge fallen weg.
	for i := len(j.list) - 1; i > 0 && len(j.list) > maxJobs; i-- {
		if j.list[i].over() {
			j.list = slices.Delete(j.list, i, i+1)
		}
	}
	j.mu.Unlock()
	go j.run(x, id)
	return x.Id
}

func (j *jobs) run(x *job, id string) {
	j.queue.Lock()
	ctx := context.Background()
	j.mu.Lock()
	x.Status, x.StartedUtc = "running", time.Now().UTC()
	j.mu.Unlock()
	action := map[string]string{"appupgrade": report.Upgrade, "appuninstall": report.Uninstall}[x.Op]
	action = or(action, report.Install)
	var code *int
	problem := ""
	command, err := PackageCommand(ctx, id, action, sys.Val(x.Version), x.extra)
	if err != nil {
		problem = err.Error()
	} else {
		x.log.Line("[start] " + command.Display() + " runAs=System")
		exit, out := command.run(time.Hour).Stream(ctx, x.log.Add)
		if exit < 0 && out == sys.Timeout {
			x.log.Line("[fehler] Zeitüberschreitung nach 60 Minuten")
		}
		x.log.Line(fmt.Sprintf("[ende] Exit-Code %d", exit))
		code, problem = &exit, failure(command, exit, out)
	}
	j.finish(x, id, action, code, problem)
	j.queue.Unlock()
	if !j.busy() && j.idle != nil {
		j.idle()
	}
}

func (j *jobs) finish(x *job, id, action string, code *int, problem string) {
	if problem != "" {
		x.log.Line("[fehler] " + problem)
	}
	j.mu.Lock()
	x.Status, x.ExitCode, x.Message, x.FinishedUtc = "ok", code, sys.Str(problem), sys.Ptr(time.Now().UTC())
	if problem != "" {
		x.Status = "failed"
	}
	j.mu.Unlock()
	report.Reports.Add(report.Run{Action: action, Key: id, Title: x.Name, Source: x.Manager, Error: problem, Code: code, Output: x.log.String(), Version: sys.Val(x.Version), JobId: x.Id, Custom: strings.TrimSpace(x.extra) != ""})
	if action == report.Upgrade && j.upgraded != nil {
		j.upgraded(id, x.Name, problem)
	}
	if j.done != nil {
		j.done(x.Id, problem)
	}
}
