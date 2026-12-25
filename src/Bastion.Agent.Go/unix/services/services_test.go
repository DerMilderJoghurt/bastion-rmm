//go:build unix

package services

import (
	"reflect"
	"testing"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

func eq(t *testing.T, got, want any) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("ist   %v\nsoll  %v", got, want)
	}
}

func TestDiensteVonSystemd(t *testing.T) {
	list := parseUnits("cron.service loaded active running Regular background program\nkaputt.service loaded failed failed Geht nicht\nssh.service loaded inactive dead\n", "cron.service enabled enabled\nssh.service masked enabled\nneu.service disabled enabled\nvorlage@.service static -\n")
	var got []string
	for _, s := range list {
		got = append(got, s.Name+"|"+s.DisplayName+"|"+s.Status+"|"+s.StartType)
	}
	eq(t, got, []string{"cron.service|Regular background program|running|auto", "kaputt.service|Geht nicht|failed|manual", "neu.service|neu.service|stopped|manual", "ssh.service|ssh.service|stopped|disabled"})
	eq(t, failed("kaputt.service loaded failed failed Geht nicht\n"), []string{"kaputt"})
	eq(t, execPath("{ path=/usr/sbin/cron ; argv[]=/usr/sbin/cron -f ; ignore_errors=no }"), "/usr/sbin/cron")
}

func TestGesperrteDienste(t *testing.T) {
	for _, path := range []string{"/usr/lib/systemd/system/cron.service", unitFolder + "/bastion-agent.service", unitFolder + "/snap.x.service", unitFolder + "/gibt-es-nicht.service", ""} {
		if locked(path) == "" {
			t.Fatalf("%s wäre löschbar", path)
		}
	}
	for name, args := range map[string]sys.Args{"Ungültiger Dienstname.": {"name": "a;b", "op": "start"}, "Unbekannte Aktion.": {"name": "a", "op": "x"}, "Diese Sicherung gibt es nicht mehr.": {"op": "restore", "id": "../x"}} {
		eq(t, control(t.Context(), args, "").Message, name)
	}
	eq(t, control(t.Context(), sys.Args{"name": "bastion-agent.service", "op": "stop"}, "").Ok, false)
}

func TestDiensteVonLaunchd(t *testing.T) {
	loaded := ParseLoaded("PID\tStatus\tLabel\n312\t0\tcom.example.job\n-\t0\tcom.apple.ruhig\n")
	eq(t, loaded, map[string]int{"com.example.job": 312, "com.apple.ruhig": 0})
	off := parseDisabled("disabled services = {\n\t\"com.example.aus\" => disabled\n\t\"com.example.alt\" => true\n\t\"com.example.job\" => enabled\n}\n")
	eq(t, off, map[string]bool{"com.example.aus": true, "com.example.alt": true, "com.example.job": false})
	jobs := []job{*fromPlist("/a", plist.Dict{"Label": "com.apple.ruhig"}), *fromPlist("/b", plist.Dict{"Label": "com.example.job", "ProgramArguments": []any{"/usr/local/bin/job"}, "KeepAlive": true}), *fromPlist("/c", plist.Dict{"Label": "com.example.aus", "Program": "/x/y"})}
	var got []string
	for _, s := range build(jobs, loaded, off) {
		got = append(got, s.Name+"|"+s.DisplayName+"|"+s.Status+"|"+s.StartType)
	}
	eq(t, got, []string{"com.example.aus|y|stopped|disabled", "com.example.job|job|running|auto", "com.apple.ruhig|com.apple.ruhig|stopped|manual"})
	eq(t, fromPlist("/x", plist.Dict{"Label": "a b"}), (*job)(nil))
	eq(t, Commands("start", "x", "/x.plist", false), [][]string{{"bootstrap", "system", "/x.plist"}, {"kickstart", "system/x"}})
	eq(t, explain(150, ""), "macOS schützt diesen Dienst (System Integrity Protection).")
}
