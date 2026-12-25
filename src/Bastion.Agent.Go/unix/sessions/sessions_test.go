//go:build unix

package sessions

import (
	"fmt"
	"strings"
	"testing"
	"time"
)

var (
	now  = time.Date(2026, 12, 24, 12, 0, 0, 0, time.UTC)
	boot = now.AddDate(0, 0, -2)
)

func after(d time.Duration) time.Time { return now.Add(d) }

func same(p *time.Time, want time.Time) bool { return p != nil && p.Equal(want) }

func text(list []Session) string {
	var out []string
	for _, s := range list {
		out = append(out, s.User+":"+s.State)
	}
	return strings.Join(out, " ")
}

func TestStand(t *testing.T) {
	first := next(nil, []Session{{User: "anna", State: active}}, now, boot)
	if first.Users[0].Since != nil {
		t.Error("schon vor dem Start des Agents so")
	}
	lock := next(&first, []Session{{User: "anna", State: locked}}, after(5*time.Minute), boot)
	if !same(lock.Users[0].Since, after(5*time.Minute)) {
		t.Error(lock)
	}
	if again := next(&lock, []Session{{User: "ANNA", State: locked}}, after(9*time.Minute), boot); !same(again.Users[0].Since, after(5*time.Minute)) {
		t.Error(again)
	}
	empty := next(&lock, nil, after(10*time.Minute), boot)
	if later := next(&empty, nil, after(3*time.Hour), boot); !same(empty.EmptySince, after(10*time.Minute)) || !same(later.EmptySince, after(10*time.Minute)) {
		t.Error(empty, later)
	}
	if next(&empty, []Session{{User: "ben", State: active}}, after(4*time.Hour), boot).EmptySince != nil {
		t.Error("jemand ist da")
	}
	if !same(next(nil, nil, now, after(-time.Minute)).EmptySince, after(-time.Minute)) || next(nil, nil, now, boot).EmptySince != nil {
		t.Error("nach dem Einschalten")
	}
	since := after(-2 * time.Hour)
	list := next(nil, []Session{{"carla", disconnected, &since}, {"anna", disconnected, nil}, {"ben", locked, nil}, {"Anna", active, nil}}, now, boot).Users
	if text(list) != "Anna:active ben:locked carla:disconnected" || !same(list[2].Since, since) {
		t.Error(list)
	}
}

func TestLesen(t *testing.T) {
	block := func(name, class, state, on, seat, lock string) string {
		return fmt.Sprintf("Name=%s\nClass=%s\nState=%s\nActive=%s\nSeat=%s\nLockedHint=%s\n", name, class, state, on, seat, lock)
	}
	out := strings.Join([]string{block("anna", "user", "active", "yes", "seat0", "yes"), block("ben", "user", "online", "no", "seat0", "no"), block("root", "user", "active", "yes", "", "no"),
		block("gdm", "greeter", "active", "yes", "seat0", "no"), block("alt", "user", "closing", "no", "", "no")}, "\n")
	if got := text(parseLogind(out)); got != "anna:locked ben:disconnected root:active" {
		t.Error(got)
	}
	if got := text(parseWho("anna  tty2  2026-12-24 08:00\nben pts/0 2026-12-24 09:00 (192.0.2.4)\n")); got != "anna:active ben:active" {
		t.Error(got)
	}
	person := func(name string, uid int, console bool, more string) string {
		return fmt.Sprintf("<dict><key>kCGSSessionUserNameKey</key><string>%s</string><key>kCGSSessionUserIDKey</key><integer>%d</integer><key>kCGSSessionOnConsoleKey</key><%t/><key>kCGSessionLoginDoneKey</key><true/>%s</dict>", name, uid, console, more)
	}
	root := func(users string) string {
		return `<?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><dict><key>IOConsoleLocked</key><false/><key>IOConsoleUsers</key><array>` + users + `</array></dict></plist>`
	}
	if got := text(parseMac(root(person("anna", 501, true, "<key>CGSSessionScreenIsLocked</key><true/>") + person("ben", 502, false, "") + person("root", 0, true, "")))); got != "anna:locked ben:disconnected" {
		t.Error(got)
	}
	if len(parseMac(root(""))) != 0 {
		t.Error("niemand da")
	}
}

func TestHerunterfahren(t *testing.T) {
	at, start := time.Date(2026, 12, 22, 10, 21, 0, 0, time.UTC), time.Date(2026, 12, 22, 10, 18, 40, 0, time.UTC)
	for line, want := range map[string]bool{
		"shutdown  ~                         Tue Dec 22 10:20 \n\nwtmp begins Mon Dec  1 09:00": true,
		"shutdown  ~                         Tue Dec 22 10:12":                                  false,
		"shutdown  ~                         Tue Dec 22 10:18":                                  false,
		"reboot    ~                         Tue Dec 22 10:20":                                  false,
		"": false,
	} {
		if shuttingDown(line, at, start) != want {
			t.Error(line)
		}
	}
	if !shuttingDown("shutdown  ~     Thu Dec 31 23:59", time.Date(2027, 1, 1, 0, 1, 0, 0, time.UTC), time.Time{}) {
		t.Error("Jahreswechsel")
	}
	for text, want := range map[string]bool{"/sbin/launchd\nshutdown: -r now\n": false, "/sbin/launchd\n/sbin/shutdown -r now\n": true, "reboot\n": true, "sudo reboot\n/sbin/reboot -q\n": true, "/sbin/shutdown -h now\n": false, "vi /tmp/reboot\n/usr/bin/reboot-check\n": false} {
		if restartCommand.MatchString(text) != want {
			t.Error(text)
		}
	}
	var p power
	p.apply(false, true, false)
	if p.kind != restart {
		t.Error(p.kind)
	}
	p.apply(false, false, true)
	if p.kind != "" {
		t.Error("abgebrochen")
	}
	p.apply(true, false, false)
	p.apply(false, false, false)
	if p.kind != shutdown {
		t.Error(p.kind)
	}
	if !due(now, after(3*time.Second)) || !due(after(time.Minute), now) || due(after(30*time.Minute), now) || due(now, after(time.Hour)) {
		t.Error("Zeitpunkt")
	}
}
