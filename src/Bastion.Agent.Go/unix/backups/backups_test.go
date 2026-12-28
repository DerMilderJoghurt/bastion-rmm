//go:build unix

package backups

import (
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/sys"
)

const veText = `INFO: starting new backup job: vzdump 101 102 103 --mode snapshot --storage pbs-demo --quiet 1 --compress zstd
INFO: Starting Backup of VM 101 (qemu)
INFO: VM Name: DEMO-DC-01
INFO:  38% (12.0 GiB of 32.0 GiB) in 3s, read: 341.3 MiB/s, write: 0 B/s
INFO: transferred 1.50 GiB in 62 seconds (24.8 MiB/s)
INFO: Finished Backup of VM 101 (00:12:05)
INFO: Starting Backup of VM 102 (lxc)
INFO: CT Name: demo-web
INFO: root.pxar: had to backup 512.0 MiB of 2.0 GiB (compressed 100 MiB) in 10.5s
INFO: Finished Backup of VM 102 (01:02:03)
INFO: Starting Backup of VM 103 (qemu)
INFO: VM Name: DEMO-EX-01
ERROR: Backup of VM 103 failed - job failed with err -5 - Input/output error
INFO: Backup job finished with errors
TASK ERROR: job errors`

func parse(t *testing.T, text string) sys.Node {
	t.Helper()
	n, err := sys.Parse(text)
	if err != nil {
		t.Fatal(err)
	}
	return n
}

func demoVe(t *testing.T) veState {
	jobs := parse(t, `[{"id":"backup-1","comment":"Alle Gäste nachts","vmid":"101,102,103","storage":"pbs-demo","mode":"snapshot","enabled":1,"next-run":1893456000,"compress":"zstd","prune-backups":{"keep-daily":"7","keep-last":"3"},"schedule":"21:00","type":"vzdump"},
		{"id":"backup-2","all":1,"exclude":"102","storage":"usb","enabled":0}]`)
	return veState{jobs: jobs.Items(), nodes: []string{node()}, stores: map[string]sys.Node{"pbs-demo": parse(t, `{"type":"pbs","server":"192.0.2.20","datastore":"backup-01"}`)},
		guests: []veGuest{{"101", "DEMO-DC-01", node(), "", false}, {"102", "demo-web", node(), "", false}, {"103", "DEMO-EX-01", node(), "", false}}}
}

func TestProxmoxLauf(t *testing.T) {
	log := parseVe(strings.Split(veText, "\n"))
	if len(log.guests) != 3 || log.guests[0].sent != 1610612736 || log.guests[1].seconds != 3723 || log.guests[1].size != 2<<30 || log.guests[2].result != "bad" {
		t.Fatalf("%+v", log.guests)
	}
	s := demoVe(t)
	begin := time.Unix(1_800_000_000, 0)
	s.runs = []veRun{{upid: "UPID:a:00000001:00000001:00000001:vzdump::root@pam:", status: "job errors", start: begin, end: begin.Add(time.Hour), log: log}}
	jobs := s.list("9.1.2/abc", nil)
	if len(jobs) != 2 {
		t.Fatalf("%+v", jobs)
	}
	j := jobs[0]
	r := j.last()
	if r == nil || r.Note != "1 von 3 fehlgeschlagen: DEMO-EX-01, job failed with err -5 - Input/output error" || len(r.Failed) != 1 || r.Failed[0].Id != "103" {
		t.Fatalf("%+v", j)
	}
	if j.Store != "192.0.2.20|backup-01|" || j.Version != "9.1.2" || j.Next.IsZero() || j.Off || !jobs[1].Off || strings.Join(jobs[1].Guests, ",") != "101,103" {
		t.Fatalf("%+v", jobs)
	}
	values := map[string]any{}
	row := JobRow(j)
	for i := 0; i < len(row); i += 2 {
		values[row[i].(string)] = row[i+1]
	}
	if values["state"] != "Fehlgeschlagen" || values["guests"] != "101,102,103" || strings.Join(values["failed"].([]string), "") != "103\tDEMO-EX-01" {
		t.Fatalf("%+v", values)
	}
}

func TestProxmoxLaeuft(t *testing.T) {
	lines := strings.Split(veText, "\n")[:4]
	s := demoVe(t)
	s.runs = []veRun{{upid: "x", start: time.Now(), log: parseVe(lines)}}
	r := s.list("", nil)[0].running()
	if r == nil || r.Percent == nil || *r.Percent != 12 {
		t.Fatalf("%+v", r)
	}
}

func TestProxmoxZuordnung(t *testing.T) {
	s := demoVe(t)
	of := func(line string) string {
		log := parseVe([]string{"INFO: starting new backup job: vzdump " + line})
		return s.owner(veRun{upid: "u", log: log}, map[string]string{"u2": "backup-2"})
	}
	for line, want := range map[string]string{
		"103 102 101 --storage pbs-demo --mode snapshot":         "backup-1",
		"103 --storage pbs-demo --mode snapshot --remove 0":      "", // von Hand, nur ein Gast
		"--all 1 --exclude 102 --storage usb":                    "backup-2",
		"--all 1 --storage usb":                                  "",
		"103 --storage pbs-demo --job-id backup-1 --mode stop":   "backup-1",
		"101 102 103 --storage andere --mode snapshot --quiet 1": "",
	} {
		if got := of(line); got != want {
			t.Errorf("%s: %q statt %q", line, got, want)
		}
	}
	if s.owner(veRun{upid: "u2"}, map[string]string{"u2": "backup-2"}) != "backup-2" {
		t.Error("von Bastion gestartet")
	}
}

func TestProxmoxAufruf(t *testing.T) {
	s := demoVe(t)
	args, err := veArgs(s.jobs[0], nil)
	if got := strings.Join(args, " "); err != nil || got != "--compress zstd --mode snapshot --prune-backups keep-daily=7,keep-last=3 --storage pbs-demo --vmid 101,102,103" {
		t.Fatal(got, err)
	}
	if args, _ = veArgs(s.jobs[1], []string{"103"}); strings.Join(args, " ") != "--storage usb --vmid 103" {
		t.Fatal(args)
	}
	if _, err = veArgs(parse(t, `{"script":"a\nb"}`), nil); err == nil {
		t.Fatal("Steuerzeichen")
	}
	if got := refusal("UPID:x\nINFO: a\nparameter verification failed - vmid: invalid format\n"); !strings.Contains(got, "invalid format") {
		t.Fatal(got)
	}
}

func TestBackupServer(t *testing.T) {
	at := time.Unix(1_800_000_000, 0)
	verify := []string{
		"2026-12-27T06:00:00+01:00: verify backup-01:vm/103/2026-12-24T20:31:07Z",
		"2026-12-27T06:10:00+01:00:   percentage done: 12.50% (1/8 groups)",
		"2026-12-27T06:20:00+01:00: verify backup-01:vm/103/2026-12-24T20:31:07Z/drive-scsi0.img.fidx failed: chunks could not be verified",
		"2026-12-27T06:30:00+01:00: Failed to verify the following snapshots/groups:",
		"2026-12-27T06:30:00+01:00: \tvm/103/2026-12-24T20:31:07Z",
		"2026-12-27T06:30:00+01:00: \tvm/103/2026-12-25T20:31:05Z",
		"2026-12-27T06:30:00+01:00: TASK ERROR: verification failed - please check the log for details"}
	s := pbsState{stores: []string{"backup-01"}, about: map[string]string{"backup-01": "Datenspeicher backup-01, 71 % belegt"}, names: map[string]string{"backup-01::vm/103": "DEMO-EX-01"},
		verify: parse(t, `[{"id":"v-1","store":"backup-01","schedule":"sun 06:00","comment":"Prüfung wöchentlich"}]`).Items(),
		prune:  parse(t, `[{"id":"p-1","store":"backup-01","schedule":"daily","keep-daily":7,"keep-weekly":1}]`).Items(),
		gc:     parse(t, `[{"store":"backup-01","schedule":"daily"}]`).Items(),
		tasks: []pbsTask{{"u1", "verificationjob", "backup-01:v-1", "verification failed - please check the log for details", at, at.Add(time.Hour)}, {"u2", "prunejob", "backup-01", "OK", at, at.Add(time.Second)},
			{"u3", "garbage_collection", "backup-01", "", at, time.Time{}}, {"u4", "backup", "backup-01:vm/103", "OK", at, at.Add(time.Minute)}, {"u5", "backup", "backup-01:kunde:ct/210", "client error", at, at.Add(time.Minute)}},
		log: func(p pbsTask) pbsLog {
			if p.upid == "u1" {
				return parsePbs(verify)
			}
			if p.upid == "u3" {
				return parsePbs([]string{"2026-12-27T06:00:00+01:00: processed 45% (100 chunks)"})
			}
			return pbsLog{}
		}}
	jobs := s.list()
	if len(jobs) != 5 {
		t.Fatalf("%d", len(jobs))
	}
	if r := jobs[0].last(); r.Note != "2 Sicherungen von DEMO-EX-01 sind beschädigt." || strings.Count(r.Objects, "\n") != 1 || strings.Contains(r.Log, "percentage") {
		t.Fatalf("%+v", r)
	}
	if jobs[1].Title != "Aufräumen" || jobs[1].Note != "Es bleiben: 7 Tage und 1 Woche." || jobs[1].last() == nil {
		t.Fatalf("%+v", jobs[1])
	}
	if r := jobs[2].running(); r == nil || *r.Percent != 45 {
		t.Fatalf("%+v", jobs[2])
	}
	if jobs[3].Title != "CT 210" || jobs[3].Store != "backup-01|kunde" || jobs[3].last().Result != "bad" || jobs[4].Title != "VM 103 „DEMO-EX-01“" || jobs[4].Modes != "" {
		t.Fatalf("%+v", jobs[3:])
	}
}

func TestVorschau(t *testing.T) {
	var p preview
	p.add("vm/103", "DEMO-EX-01", parse(t, `[{"backup-time":1766600000,"keep":false,"protected":false},{"backup-time":1766700000,"keep":true},{"backup-time":1766500000,"keep":true,"protected":true},{"backup-time":1766400000,"keep":false,"protected":true}]`))
	if p.Remove != 1 || p.Total != 4 || p.Guarded != 2 || len(p.Items) != 1 || !strings.HasPrefix(p.Items[0], "DEMO-EX-01 (vm/103), ") {
		t.Fatalf("%+v", p)
	}
}

func TestActiveBackup(t *testing.T) {
	if _, err := synoAnswer(1, "[Line 264] Exec WebAPI\n{\"error\":{\"code\":119},\"success\":false}"); err == nil || !strings.Contains(err.Error(), "119") {
		t.Fatal(err)
	}
	n, err := synoAnswer(0, `x {"data":{"tasks":[{"task_id":5,"task_name":"Büro-PCs","backup_type":2,"device_count":7,"allow_manual_backup":true,"next_trigger_time":1893456000,"share_name":"ActiveBackup","last_result":{"status":3,"time_start":1741946267,"time_end":1741946439,"transfered_bytes":2122801152,"error_count":0,"warning_count":1,"success_count":6}},{"task_id":6,"task_name":"Server","backup_type":3,"device_count":1,"status":"backingup","allow_manual_backup":false}]},"success":true}`)
	if err != nil {
		t.Fatal(err)
	}
	jobs := activeList(n, map[string][]Run{}, "3.1")
	if len(jobs) != 2 || jobs[0].Kind != "PC, 7 Geräte" || jobs[0].last().Result != "warn" || jobs[0].last().Size != 2122801152 || jobs[1].running() == nil || jobs[1].Modes != "" {
		t.Fatalf("%+v", jobs)
	}
}

func TestHyperBackup(t *testing.T) {
	text := "info\t2026/12/26 22:00:01\tSYSTEM:\t[Local][Auf USB-Platte] Backup task started.\ninfo\t2026/12/26 22:28:01\tSYSTEM:\t[Local][Auf USB-Platte] Backup task finished successfully. [120 files scanned]\n" +
		"info\t2026/12/27 22:00:01\tSYSTEM:\t[Local][Auf USB-Platte] Backup task started.\nerr\t2026/12/27 22:04:00\tSYSTEM:\t[Local][Auf USB-Platte] Failed to run backup task."
	// Zusätze in eckigen Klammern am Zeilenende sind kein Name.
	runs := hyperRuns(text)["Auf USB-Platte"]
	if len(runs) != 2 || runs[0].Result != "ok" || runs[1].Result != "bad" || runs[1].Note != "Failed to run backup task." {
		t.Fatalf("%+v", runs)
	}
	j := hyperJob(parse(t, `{"task_id":1,"name":"Auf USB-Platte","state":"backupable","status":"none"}`), parse(t, `{"next_bkp_time":"2026/12/28 22:00","last_bkp_result":"failed"}`), hyperRuns(text), "4.1")
	if j.Next.Hour() != 22 || j.running() != nil || len(j.Runs) != 2 {
		t.Fatalf("%+v", j)
	}
	if j = hyperJob(parse(t, `{"task_id":1,"name":"Neu","state":"unauth"}`), parse(t, `{"status":"backup"}`), nil, ""); j.running() == nil || j.Locked == "" {
		t.Fatalf("%+v", j)
	}
}
