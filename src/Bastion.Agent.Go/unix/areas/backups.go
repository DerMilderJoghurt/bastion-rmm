//go:build unix

package areas

import (
	"context"

	"bastion-agent/unix/backups"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

const backupJobs, backupRuns = "sys.backup", "sys.backupruns"

// Aufträge und Verlauf der Sicherungsprogramme, siehe Paket backups. nil = keines davon ist da.
func addBackups() {
	known[backupJobs] = area{1, rows(func(ctx context.Context) []Row {
		if !backups.Available() {
			return nil
		}
		list := []Row{}
		for _, j := range backups.All(ctx) {
			list = append(list, row(backups.JobRow(j)...))
		}
		return list
	})}
	known[backupRuns] = area{1, rows(func(ctx context.Context) []Row {
		if !backups.Available() {
			return nil
		}
		list := []Row{}
		for _, r := range backups.RunRows(backups.All(ctx)) {
			list = append(list, row(r...))
		}
		return list
	})}
	changers[backupJobs] = func(ctx context.Context, op string, data []byte, _ string) sys.Result {
		return backups.Act(ctx, op, data)
	}
}

// applianceBackups: Auf einem NAS verwaltet das System alles selbst, seine Sicherungen zeigt Bastion trotzdem.
func applianceBackups() {
	if !backups.Available() {
		return
	}
	for _, kind := range []string{backupJobs, backupRuns} {
		parts.SlowArea(kind, 1, parts.Collect(known[kind].read))
	}
	parts.Actions(sys.Actions{"sys.action": func(ctx context.Context, r sys.Request) sys.Result {
		if r.Args["area"] != backupJobs {
			return sys.Fail("Diesen Bereich kennt der Agent nicht.")
		}
		return change(ctx, r)
	}})
}
