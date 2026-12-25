//go:build unix

package pkgs

import (
	"context"
	"errors"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"bastion-agent/unix/sys"
)

func testQueue(t *testing.T, run func(j *job) string) *jobs {
	q := newJobs()
	file := filepath.Join(t.TempDir(), "queue.json")
	q.file = func() string { return file }
	q.foreign = func(context.Context) string { return "" }
	q.pause = func(int) time.Duration { return 5 * time.Millisecond }
	q.execute = func(_ context.Context, j *job) string { return run(j) }
	return q
}

func until(t *testing.T, done func() bool) {
	t.Helper()
	for range 1000 {
		if done() {
			return
		}
		time.Sleep(5 * time.Millisecond)
	}
	t.Fatal("dauert zu lange")
}

func idle(t *testing.T, q *jobs) { t.Helper(); until(t, func() bool { return !q.busy() }) }

func just(ids string) map[string]string { return map[string]string{"ids": ids} }

func add(q *jobs, op, name, ids string) string { _, text := q.add(op, name, just(ids)); return text }

type record struct {
	sync.Mutex
	list []string
}

func (n *record) add(s string) { n.Lock(); n.list = append(n.list, s); n.Unlock() }
func (n *record) all() string  { n.Lock(); defer n.Unlock(); return strings.Join(n.list, " ") }

func TestEinsNachDemAnderen(t *testing.T) {
	var order record
	var now, most atomic.Int32
	q := testQueue(t, func(j *job) string {
		most.Store(max(most.Load(), now.Add(1)))
		time.Sleep(15 * time.Millisecond)
		order.add(j.Name)
		now.Add(-1)
		if j.Name == "B" {
			return "ging schief"
		}
		return ""
	})
	for _, name := range []string{"A", "B", "C"} {
		add(q, "install", name, name)
	}
	idle(t, q)
	list := q.snapshot(true)
	eq(t, []any{order.all(), most.Load(), list[0].Status, list[1].Status, list[2].Status}, []any{"A B C", 1, "ok", "failed", "ok"})
}

func TestPlatzUndNichtsDoppelt(t *testing.T) {
	gate := make(chan struct{})
	q := testQueue(t, func(*job) string { <-gate; return "" })
	eq(t, add(q, "install", "A", "a"), "Gestartet. Das kann eine Weile dauern.")
	until(t, func() bool { return q.snapshot(false)[0].Status == "running" })
	eq(t, []string{add(q, "install", "B", "b"), add(q, "uninstall", "B", "b"), add(q, "install", "B", "B"), add(q, "install", "A", "a")},
		[]string{"In die Warteschlange eingereiht, Platz 1.", "In die Warteschlange eingereiht, Platz 2.", "Das steht auf diesem Gerät schon in der Warteschlange.", "Das läuft auf diesem Gerät schon."})
	list := q.snapshot(false)
	eq(t, []any{q.left("install", []string{"a", "b", "c"}), list[0].Place, list[0].Op, list[1].Place, list[2].Place}, []any{[]string{"c"}, 2, "uninstall", 1, 0})
	close(gate)
	idle(t, q)
}

func TestAlleDeckenEinzelneAb(t *testing.T) {
	gate := make(chan struct{})
	q := testQueue(t, func(*job) string { <-gate; return "" })
	add(q, "install", "Alle", "")
	if q.snapshot(false)[0].Items != nil {
		t.Error("Alle haben keine Kennungen")
	}
	eq(t, []int{len(q.left("install", []string{"a"})), len(q.left("extra", []string{"a"})), len(q.left("uninstall", []string{"a"}))}, []int{0, 1, 1})
	close(gate)
	idle(t, q)
}

func TestWartendeEntfernen(t *testing.T) {
	gate := make(chan struct{})
	var ran, reported record
	q := testQueue(t, func(j *job) string { ran.add(j.Name); <-gate; return "" })
	q.done = func(id, problem string) { reported.add(id + problem) }
	a, _ := q.add("install", "A", just("a"))
	until(t, func() bool { return q.snapshot(false)[0].Status == "running" })
	b, _ := q.add("install", "B", just("b"))
	eq(t, []bool{q.cancel(a), q.cancel(b), q.cancel(b)}, []bool{false, true, false})
	close(gate)
	idle(t, q)
	eq(t, ran.all(), "A")
	if !strings.Contains(reported.all(), b+"Aus der Warteschlange") || !q.dismiss(a) || q.dismiss(a) || len(q.snapshot(true)) != 0 {
		t.Error(reported.all())
	}
}

func TestFremdeInstallation(t *testing.T) {
	var other atomic.Value
	other.Store("apt-get")
	var started atomic.Bool
	q := testQueue(t, func(*job) string { started.Store(true); return "" })
	q.foreign = func(context.Context) string { return other.Load().(string) }
	waits := func() bool { l := q.snapshot(false); return len(l) > 0 && l[0].Wait != nil }
	id, _ := q.add("install", "A", just("a"))
	until(t, waits)
	one := q.snapshot(false)[0]
	eq(t, []any{one.Status, *one.Wait, one.Place, started.Load()}, []any{"queued", "Auf dem Gerät läuft eine andere Installation: apt-get", 1, false})
	if !q.cancel(id) {
		t.Error("lässt sich nicht entfernen")
	}
	idle(t, q)
	add(q, "install", "A", "a")
	until(t, waits)
	other.Store("")
	idle(t, q)
	one = q.snapshot(false)[0]
	eq(t, []any{one.Status, one.Wait == nil, started.Load()}, []any{"ok", true, true})
}

func TestWiederholtAberNichtEwig(t *testing.T) {
	tries := 0
	var q *jobs
	q = testQueue(t, func(j *job) string {
		_, problem, _ := q.repeat(context.Background(), j, j.log.Line, func() (*int, string, string) {
			if tries++; tries < 3 {
				return nil, "x", "E: Could not get lock /var/lib/dpkg/lock-frontend"
			}
			return nil, "", ""
		})
		return problem
	})
	add(q, "install", "A", "a")
	idle(t, q)
	eq(t, []any{tries, q.snapshot(false)[0].Status}, []any{3, "ok"})
	tries = -1000
	add(q, "install", "B", "b")
	idle(t, q)
	eq(t, []any{tries, q.snapshot(false)[0].Status}, []any{-1000 + maxAttempts, "failed"})
}

func TestUeberstehtNeustart(t *testing.T) {
	gate := make(chan struct{})
	before := testQueue(t, func(*job) string { <-gate; return "" })
	add(before, "install", "Läuft", "a")
	until(t, func() bool { return before.snapshot(false)[0].Status == "running" })
	add(before, "install", "Wartet", "b")
	add(before, "install", "Danach", "c")
	before.add(opInstall, "Mit Lizenz", map[string]string{"id": "snap:beispiel", "extra": "/key=GEHEIM"})
	data, _ := os.ReadFile(before.file())
	if strings.Contains(string(data), "GEHEIM") || !strings.Contains(string(data), `"Started":true`) {
		t.Error(string(data))
	}
	var ran record
	after := testQueue(t, func(j *job) string { ran.add(j.Name); return "" })
	after.file = before.file
	after.restore()
	idle(t, after)
	eq(t, ran.all(), "Wartet Danach")
	for _, j := range after.snapshot(false) {
		if j.Name == "Läuft" && !strings.Contains(*j.Message, "neu gestartet") || j.Name == "Mit Lizenz" && !strings.Contains(*j.Message, "Weitere Parameter") {
			t.Error(*j.Message)
		}
	}
	until(t, func() bool { return !sys.Exists(after.file()) })
	close(gate)
	idle(t, before)
}

func TestVorDemUpdateBeginntNichtsNeues(t *testing.T) {
	var ran record
	q := testQueue(t, func(j *job) string { ran.add(j.Name); return "" })
	if !q.hold(context.Background(), time.Second) {
		t.Error("nichts läuft")
	}
	add(q, "install", "A", "a")
	time.Sleep(50 * time.Millisecond)
	eq(t, ran.all(), "")
	q.release()
	idle(t, q)
	eq(t, ran.all(), "A")
}

func TestMeldetAenderungen(t *testing.T) {
	q := testQueue(t, func(*job) string { return "" })
	ctx, stop := context.WithCancel(context.Background())
	defer stop()
	seen := make(chan []Job, 20)
	go q.watch(ctx, func(l []Job) error { seen <- l; return nil })
	eq(t, len(<-seen), 0)
	add(q, "install", "A", "a")
	for l := range seen {
		if len(l) == 1 && l[0].Status == "ok" && l[0].Output == "" {
			break
		}
	}
}

func TestErkenntWasGeradeInstalliert(t *testing.T) {
	for _, x := range [][3]string{
		{"apt-get", "apt-get -y install nginx", "apt-get"}, {"apt-get", "apt-get update", ""}, {"dpkg", "dpkg -l", ""}, {"dpkg", "/usr/bin/dpkg --status-fd 4 --unpack nginx.deb", "dpkg"},
		{"python3", "/usr/bin/python3 /usr/bin/dnf upgrade -y", "dnf"}, {"python3", "python3 /opt/dienst.py install", ""}, {"pacman", "pacman -Ss firefox", ""}, {"pacman", "pacman -Syu --noconfirm", "pacman"}, {"pacman", "pacman -S vim", "pacman"},
		{"installer", "/usr/sbin/installer -pkg /tmp/Beispiel.pkg -target /", "Beispiel"}, {"softwareupdate", "/usr/sbin/softwareupdate -l", ""}, {"softwareupdate", "/usr/sbin/softwareupdate -i -a", "Softwareupdate von macOS"},
		{"ruby", "ruby /opt/homebrew/Library/Homebrew/brew.rb upgrade", "Homebrew"}, {"gedit", "gedit install.txt", ""},
	} {
		if got := findInstall([]program{{10, 1, x[0], x[1]}}, 5); got != x[2] {
			t.Errorf("%s: %q", x[1], got)
		}
	}
	mine := []program{{5, 1, "bastion-agent", "bastion-agent"}, {6, 5, "sh", "sh -c apt-get"}, {7, 6, "apt-get", "apt-get install nginx"}}
	eq(t, []string{findInstall(mine, 5), findInstall(append(mine, program{8, 1, "apt-get", "apt-get upgrade"}), 5)}, []string{"", "apt-get"})
	// Kreise in der Liste (wiederverwendete Nummern) halten nicht auf.
	if own([]program{{8, 9, "a", ""}, {9, 8, "b", ""}}, 8, 5) {
		t.Error("Kreis")
	}
	eq(t, lockers("1: POSIX  ADVISORY  WRITE 1234 fd:01:131 0 EOF\n2: FLOCK  ADVISORY  READ 77 fd:01:9 0 EOF\n1: -> POSIX  ADVISORY  WRITE 99 fd:01:131 0 EOF"), []int{1234})
	mac := parsePs("    1     0 /sbin/launchd\n  812     1 /usr/sbin/installer -pkg /tmp/Mein Programm.pkg -target /\n")
	eq(t, []any{mac[1].id, mac[1].parent, mac[1].name, findInstall(mac, 5)}, []any{812, 1, "installer", "Mein Programm"})
	if sys.Linux && len(linuxPrograms()) == 0 {
		t.Error("keine Programme gelesen")
	}
}

// ---------- Neu installieren ----------

type steps struct {
	t   *testing.T
	log string
}

// shell schreibt auf, dass es lief, und endet wie angegeben.
func (s steps) shell(name, then, tool string) *Command {
	return &Command{File: "/bin/sh", Args: []string{"-c", "echo " + name + " >> '" + s.log + "'; " + then}, Tool: tool}
}

func (s steps) run(plan reinstallPlan, mode string) (Job, string, []string) {
	s.t.Helper()
	_ = os.Remove(s.log)
	s.t.Setenv("BASTION_DATA_DIR", s.t.TempDir())
	q := testQueue(s.t, nil)
	var upgraded record
	q.upgraded = func(id, _, problem string) { upgraded.add(id + problem) }
	q.plan = func(context.Context, string, bool, string) (*reinstallPlan, error) { return &plan, nil }
	_, text := q.add(opReinstall, "Beispiel", map[string]string{"id": "apt:beispiel", "mode": mode})
	eq(s.t, text, "Neuinstallation gestartet.")
	idle(s.t, q)
	return q.snapshot(true)[0], strings.Join(strings.Fields(sys.File(s.log)), " "), upgraded.list
}

func TestNeuInstallieren(t *testing.T) {
	s := steps{t, filepath.Join(t.TempDir(), "log")}
	good := func(name string) *Command { return s.shell(name, "exit 0", "test") }
	bad := func(name, then string) *Command { return s.shell(name, then, "test") }
	check := func(plan reinstallPlan, mode, ran, status string, missing bool, message string) {
		t.Helper()
		j, order, _ := s.run(plan, mode)
		if order != ran || j.Status != status || j.Missing != missing || !strings.Contains(sys.Val(j.Message), message) {
			t.Errorf("%s: %s %v %s\n%s", order, j.Status, j.Missing, sys.Val(j.Message), j.Output)
		}
	}
	check(reinstallPlan{good("laden"), good("weg"), *good("neu")}, modeClean, "laden weg neu", "ok", false, "")
	check(reinstallPlan{bad("laden", "exit 3"), good("weg"), *good("neu")}, modeClean, "laden", "failed", false, "Das Programm ist unverändert installiert.")
	check(reinstallPlan{good("laden"), bad("weg", "echo klemmt; exit 5"), *good("neu")}, modeClean, "laden weg", "failed", false, "klemmt")
	check(reinstallPlan{nil, good("weg"), *bad("neu", "exit 7")}, modeClean, "weg neu neu", "failed", true, "„Beispiel“ ist jetzt nicht mehr installiert.")
	check(reinstallPlan{nil, good("weg"), *bad("neu", "[ $(grep -c neu '"+s.log+"') -ge 2 ]")}, modeClean, "weg neu neu", "ok", false, "")
	check(reinstallPlan{good("laden"), good("weg"), *s.shell("neu", "[ $(grep -c neu '"+s.log+"') -ge 3 ] || { echo 'E: Could not get lock /var/lib/dpkg/lock-frontend'; exit 100; }", "apt-get")}, modeClean, "laden weg neu neu neu", "ok", false, "")
	check(reinstallPlan{nil, nil, *good("neu")}, modeOver, "neu", "ok", false, "")
	// Eine gelungene Neuinstallation erledigt auch das Update, das vorher nicht klappte.
	_, _, upgraded := s.run(reinstallPlan{nil, nil, *good("neu")}, modeOver)
	eq(t, upgraded, []string{"apt:beispiel"})
}

func TestNeustartZwischenEntfernenUndInstallieren(t *testing.T) {
	q := testQueue(t, nil)
	_ = os.WriteFile(q.file(), []byte(`[{"Id":"abc","Op":"appreinstall","Name":"Beispiel","Started":true,"Extra":false,"Args":{"op":"appreinstall","id":"apt:beispiel","mode":"clean"},"Gone":true}]`), 0o600)
	q.paused = true
	q.restore()
	one := q.snapshot(false)[0]
	// Der erste Teil ist durch, übrig ist eine gewöhnliche Installation.
	eq(t, []any{one.Op, one.Status, one.Package}, []any{"appinstall", "queued", "beispiel"})
}

func TestBefehleZumNeuinstallieren(t *testing.T) {
	for _, x := range [][4]string{
		{"apt", "-y -o a install -- curl", "-y -o a install --reinstall --download-only -- curl", "-y -o a install --reinstall -- curl"},
		{"dnf", "install -y -- curl", "reinstall --downloadonly -y -- curl", "reinstall -y -- curl"},
		{"zypper", "-n install -- curl", "-n install --force --download-only -- curl", "-n install --force -- curl"},
		{"pacman", "-S --noconfirm --needed -- curl", "-Sw --noconfirm -- curl", "-S --noconfirm -- curl"},
		{"cask", "-u anna brew install --cask curl", "-u anna brew fetch --cask curl", "-u anna brew reinstall --force --cask curl"},
		{"brew", "-u anna brew install curl", "-u anna brew fetch curl", "-u anna brew reinstall curl"},
	} {
		fetch, over := reinstallArgs(x[0], "curl", strings.Fields(x[1]), false)
		eq(t, []string{strings.Join(fetch, " "), strings.Join(over, " ")}, []string{x[2], x[3]})
	}
	_, over := reinstallArgs("dnf", "curl", []string{"install", "-y", "--", "curl"}, true)
	eq(t, over[0], "upgrade")
	plan := snapReinstall(snap{Name: "beispiel", TrackingChannel: "latest/stable", Confinement: "classic"}, Command{Tool: "snap"}, nil, "/tmp/x")
	eq(t, plan.install.Args, []string{"install", "--classic", "--channel=latest/stable", "beispiel"})
	eq(t, plan.fetch.Args, []string{"download", "--channel=latest/stable", "--target-directory=/tmp/x", "beispiel"})
	if skippedBy(Command{Tool: "apt-get"})("Reading package lists...\nReinstallation of eigenes is not possible, it cannot be downloaded.\n0 upgraded") == "" || skippedBy(Command{Tool: "apt-get"})("Setting up curl") != "" {
		t.Error("apt ohne Paket")
	}
	for id, want := range map[string]bool{"snap:firefox|over": false, "snap:firefox|clean": true, "mau:MSWD|clean": false, "apt:|over": false, "apt:curl|over": true, "apt:curl|weg": false} {
		if name, mode, _ := strings.Cut(id, "|"); reinstallAllowed(name, mode) != want {
			t.Error(id)
		}
	}
	if _, err := planReinstall(context.Background(), "snap:firefox", false, ""); err == nil || errors.Is(err, errRemoved) {
		t.Error("Snap darüber")
	}
}

func TestUnbekannteQuelle(t *testing.T) {
	q := testQueue(t, nil)
	q.add(opInstall, "X", map[string]string{"id": "gibtesnicht:x"})
	idle(t, q)
	one := q.snapshot(true)[0]
	eq(t, []any{one.Status, one.Output, one.RunAs}, []any{"failed", "[fehler] Diese Paketquelle gibt es auf dem Gerät nicht.\n", "system"})
}
