package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"runtime/debug"
	"runtime/pprof"
	"sort"
	"strconv"
	"strings"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Der Wächter sorgt dafür, dass der Agent läuft und arbeitet.
//
//   - Der Zeitplan des Systems (cron, systemd, launchd) ruft alle fünf Minuten guard.sh auf. Läuft der Agent nicht, startet er ihn, auch wenn ihn
//     jemand beendet hat: Auf NAS tut das auch das System selbst, etwa bei Updates anderer Apps.
//   - Ein Agent, der nicht mehr arbeitet, beendet sich selbst und wird neu gestartet.
//
// Aus bleibt er, wenn der Wächter in Bastion pausiert ist. Bei Updates und der Deinstallation greift er nicht ein.

const (
	guardPatience = 20 * time.Second // so kurz nach dem Ende startet der Dienst vielleicht gerade neu
	guardBootWait = 3 * time.Minute  // so lange hat das System nach dem Einschalten Zeit, ihn selbst zu starten
	guardHang     = 10 * time.Minute // so lange darf er stillstehen; jeder Schritt der Verbindung dauert höchstens zwei Minuten
	guardHangMax  = 4 * time.Hour
	guardEvents   = 50
	guardScript   = "guard.sh"
	guardMark     = "bastion-guard"

	guardStopped = "stopped" // ordentlich beendet, aber nicht wieder gestartet
	guardCrashed = "crashed"
	guardHung    = "hung"
	guardBoot    = "boot" // nach dem Einschalten nicht gestartet
)

type guardEvent struct {
	ID     string     `json:"id"`
	At     time.Time  `json:"atUtc"`
	Reason string     `json:"reason"`
	Since  *time.Time `json:"downSinceUtc"`
	Detail *string    `json:"detail"`
}

type guardStatus struct {
	Kind        string     `json:"kind"` // schedule = Zeitplan, system = nur die Dienstverwaltung
	Active      bool       `json:"active"`
	Problem     *string    `json:"problem"`
	Paused      bool       `json:"paused"`
	PausedUntil *time.Time `json:"pausedUntilUtc"`
	PausedBy    *string    `json:"pausedBy"`
}

type guardPause struct {
	Until *time.Time
	By    string
}

// guardEnd steht im Datenordner, nachdem der Agent ordentlich zu Ende gegangen ist.
type guardEnd struct {
	Utc time.Time
	By  string
}

type guardDown struct {
	Since    time.Time
	Reason   string
	Detail   string
	Attempts int
	Next     time.Time
}

func (c *config) guardFile(name string) string { return c.path("guard", name) }

// ---- Pause ----

func (c *config) guardPaused() *guardPause {
	p := readJSON[guardPause](c.guardFile("pause.json"))
	if p == nil || p.Until != nil && !time.Now().Before(*p.Until) {
		return nil
	}
	return p
}

// pauseAction: „minutes“ ist 0 zum Fortsetzen, leer heißt bis auf Weiteres. Gerechnet wird mit der Uhr des Geräts.
func pauseAction(_ context.Context, h feature.Host, r feature.Request) feature.Result {
	a, ok := h.(*agent)
	if !ok {
		return feature.Failed("Der Agent läuft hier nicht als Dienst und hat deshalb keinen Wächter.")
	}
	defer wakeGuard()
	file := a.cfg.guardFile("pause.json")
	if r.Args["minutes"] == "0" {
		if err := os.Remove(file); err != nil && !os.IsNotExist(err) {
			return feature.Failed("Der Wächter ließ sich nicht umstellen: " + err.Error())
		}
		logs.Info("Wächter", "Fortgesetzt von %s", r.RequestedBy)
		return feature.Done("Der Wächter passt wieder auf.")
	}
	pause := guardPause{By: r.RequestedBy}
	if text := r.Args["minutes"]; text != "" {
		minutes, err := strconv.Atoi(text)
		if err != nil || minutes < 1 || minutes > 366*24*60 {
			return feature.Failed("Die Dauer der Pause ist ungültig.")
		}
		pause.Until = tool.Ptr(time.Now().Add(time.Duration(minutes) * time.Minute).UTC().Truncate(time.Second))
	}
	if err := writeJSON(file, pause); err != nil {
		return feature.Failed("Der Wächter ließ sich nicht umstellen: " + err.Error())
	}
	logs.Info("Wächter", "Pausiert von %s", r.RequestedBy)
	return feature.Done("Der Wächter ist pausiert.")
}

// ---- Eingriffe ----

// guardNote merkt sich einen Eingriff als eigene Datei. Agent und Wächter sind zwei Prozesse und kommen sich so nicht in die Quere.
func (c *config) guardNote(reason string, since *time.Time, detail string) string {
	now := time.Now().UTC()
	if since != nil {
		since = tool.Ptr(since.UTC())
	}
	e := guardEvent{ID: strconv.FormatInt(now.UnixNano(), 36), At: now, Reason: reason, Since: since, Detail: tool.Optional(tool.Clip(logs.Mask(tool.Clean(detail)), 500))}
	file := c.guardFile("event-" + e.ID + ".json")
	if err := writeJSON(file, e); err != nil {
		return ""
	}
	if list := c.guardEventFiles(); len(list) > guardEvents {
		for _, old := range list[:len(list)-guardEvents] {
			os.Remove(old)
		}
	}
	return file
}

func (c *config) guardEventFiles() []string {
	list, _ := filepath.Glob(c.guardFile("event-*.json"))
	sort.Strings(list)
	return list
}

// ---- Meldung an den Server ----

var guardWake = make(chan struct{}, 1)

func wakeGuard() {
	select {
	case guardWake <- struct{}{}:
	default:
	}
}

func init() {
	feature.RegisterAction("guard.pause", pauseAction)
	feature.OnStart(keepGuard)
	feature.OnConnected(reportGuard)
}

func reportGuard(ctx context.Context, h feature.Host) {
	a, ok := h.(*agent)
	if !ok || !a.cfg.asService() {
		return
	}
	before := ""
	for {
		status, events, files := a.cfg.guardStatus(), []guardEvent{}, a.cfg.guardEventFiles()
		for _, file := range files {
			if e := readJSON[guardEvent](file); e != nil {
				events = append(events, *e)
			}
		}
		text, _ := json.Marshal(status)
		if string(text) != before || len(files) > 0 {
			err := h.Invoke(nil, "ReportGuard", map[string]any{"status": status, "events": events})
			if err != nil {
				return // die Verbindung ist weg, oder der Server ist älter und kennt das nicht. Die Eingriffe bleiben liegen.
			}
			for _, file := range files {
				os.Remove(file)
			}
			before = string(text)
		}
		wait := time.NewTimer(time.Minute)
		select {
		case <-ctx.Done():
			wait.Stop()
			return
		case <-guardWake:
			wait.Stop()
		case <-wait.C:
		}
	}
}

var guardProblem atomic.Pointer[string]

func (c *config) guardStatus() guardStatus {
	s := guardStatus{Kind: "system", Active: true}
	if placeKind() != "homeassistant" {
		s.Kind, s.Problem = "schedule", guardProblem.Load()
		s.Active = s.Problem == nil
	}
	if p := c.guardPaused(); p != nil {
		s.Paused, s.PausedUntil, s.PausedBy = true, p.Until, tool.Optional(p.By)
	}
	return s
}

// asService: Nur ein installierter Agent bekommt einen Wächter. Unter Home Assistant ist das die App.
func (c *config) asService() bool {
	return system() == "homeassistant" || filepath.Base(c.program()) == programName && installedService(c).exists()
}

// ---- Eintrag im Zeitplan ----

type guardSetup struct {
	*serviceSetup
	boots  bool       // auch nach dem Einschalten startet ihn nur dieser Zeitplan
	reload [][]string // liest den Zeitplan neu ein, nach dem Eintragen wie nach dem Entfernen
}

func (g *guardSetup) install() error {
	if err := g.serviceSetup.install(); err != nil {
		return err
	}
	return runAll(g.reload)
}

func (g *guardSetup) remove() {
	g.serviceSetup.remove()
	_ = runAll(g.reload)
}

// guardFor beschreibt den Zeitplan des Systems. nil heißt: Es gibt keinen, unter Home Assistant hält der Supervisor den Agent am Laufen.
func guardFor(p *place) *guardSetup {
	list := guardChoices(p)
	switch {
	case len(list) == 0:
		return nil
	case len(list) > 1 && !cronRuns():
		return list[1]
	}
	return list[0]
}

// cronRuns gilt für Linux mit systemd. Den Ordner /etc/cron.d gibt es dort oft auch ohne cron.
func cronRuns() bool {
	if tool.IsDir("/etc/cron.d") {
		for _, name := range []string{"cron", "crond", "cronie"} {
			if _, err := tool.Output(10*time.Second, "systemctl", "is-active", name); err == nil {
				return true
			}
		}
	}
	return false
}

// removeGuard entfernt alles, was der Wächter auf diesem System je angelegt haben kann.
func removeGuard(p *place) {
	for _, g := range guardChoices(p) {
		if g.exists() {
			g.remove()
		}
	}
}

// guardChoices nennt die Möglichkeiten für dieses System, die beste zuerst.
func guardChoices(p *place) []*guardSetup {
	script := filepath.Join(filepath.Dir(p.program), guardScript)
	command := "/bin/sh " + quote(script)
	const every = "*/5 * * * * "
	quiet := command + " >/dev/null 2>&1\n"
	setup := func(files ...serviceFile) *guardSetup {
		return &guardSetup{serviceSetup: &serviceSetup{files: append(files, serviceFile{path: script, mode: 0o755, text: guardText(p)})}}
	}
	cron := setup(serviceFile{path: "/etc/cron.d/bastion-agent", mode: 0o644, text: every + "root " + quiet})
	switch p.kind {
	case "homeassistant":
		return nil
	case "systemd":
		const unit = "/etc/systemd/system/bastion-agent-guard"
		timer := setup(serviceFile{path: unit + ".timer", mode: 0o644, text: `[Unit]
Description=Bastion RMM Agent, Wächter

[Timer]
OnBootSec=5min
OnUnitActiveSec=5min
AccuracySec=15s

[Install]
WantedBy=timers.target
`}, serviceFile{path: unit + ".service", mode: 0o644, text: `[Unit]
Description=Bastion RMM Agent, Wächter

[Service]
Type=oneshot
ExecStart=/bin/sh ` + systemdQuote(script) + `
LogLevelMax=notice
`})
		timer.enable = [][]string{{"systemctl", "daemon-reload"}, {"systemctl", "enable", "--now", "bastion-agent-guard.timer"}}
		timer.disable = [][]string{{"-", "systemctl", "disable", "--now", "bastion-agent-guard.timer"}}
		return []*guardSetup{cron, timer}
	case "launchd":
		const label = "de.bastion-rmm.agent.guard"
		file := "/Library/LaunchDaemons/" + label + ".plist"
		g := setup(serviceFile{path: file, mode: 0o644, text: `<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>` + label + `</string>
    <key>ProgramArguments</key><array><string>/bin/sh</string><string>` + plistText(script) + `</string></array>
    <key>StartInterval</key><integer>300</integer>
</dict>
</plist>
`})
		g.disable = [][]string{{"-", "launchctl", "bootout", "system/" + label}}
		g.enable = append(g.disable, []string{"-", "launchctl", "enable", "system/" + label}, []string{"/bin/sh", "-c", "n=0; until launchctl bootstrap system " + file + " 2>/dev/null; do n=$((n + 1)); [ $n -lt 30 ] || exit 1; sleep 1; done"})
		return []*guardSetup{g}
	case "openrc":
		// Welches cron läuft, ist hier von System zu System verschieden. Ein eigener Dienst geht überall.
		const service = "/etc/init.d/" + guardMark
		g := setup(serviceFile{path: service, mode: 0o755, text: `#!/sbin/openrc-run
name="Bastion Agent, Wächter"
supervisor=supervise-daemon
command=/bin/sh
command_args="` + strings.ReplaceAll(quote(script), `"`, `\"`) + ` loop"
respawn_delay=10
respawn_max=0
`})
		g.enable = [][]string{{"rc-update", "add", guardMark, "default"}, {"rc-service", guardMark, "restart"}}
		g.disable = [][]string{{"-", "rc-service", guardMark, "stop"}, {"-", "rc-update", "del", guardMark, "default"}}
		return []*guardSetup{g}
	case "procd":
		// Der cron von OpenWrt schriebe bei jedem Aufruf eine Zeile ins Systemlog.
		const service = "/etc/init.d/" + guardMark
		g := setup(serviceFile{path: service, mode: 0o755, text: `#!/bin/sh /etc/rc.common
START=96
STOP=09
USE_PROCD=1

start_service() {
	procd_open_instance
	procd_set_param command ` + command + ` loop
	procd_set_param respawn 3600 10 0
	procd_close_instance
}
`}, serviceFile{path: "/etc/sysupgrade.conf", mode: 0o644, mark: guardMark, text: service + "\n/etc/rc.d/S96" + guardMark + "\n/etc/rc.d/K09" + guardMark + "\n"})
		g.enable = [][]string{{service, "enable"}, {service, "restart"}}
		g.disable = [][]string{{"-", service, "stop"}, {"-", service, "disable"}}
		return []*guardSetup{g}
	case "qnap":
		g := setup(serviceFile{path: "/etc/config/crontab", mode: 0o644, mark: guardScript, text: every + quiet})
		g.boots = true
		g.reload = [][]string{{"crontab", "/etc/config/crontab"}, {"-", "/etc/init.d/crond.sh", "restart"}}
		return []*guardSetup{g}
	case "synology":
		// DSM verlangt Tabulatoren. DSM 7 hat systemd, ältere Fassungen haben synoservice.
		g := setup(serviceFile{path: "/etc/crontab", mode: 0o644, mark: guardScript, text: "*/5\t*\t*\t*\t*\troot\t" + quiet})
		g.reload = [][]string{{"-", "/bin/sh", "-c", "systemctl restart crond || synoservice -restart crond"}}
		return []*guardSetup{g}
	case "unraid":
		// Der dcron von Unraid kennt hier keine Spalte für den Benutzer und liest neue Dateien, sobald sie in cron.update stehen.
		g := setup(serviceFile{path: "/etc/cron.d/bastion-agent", mode: 0o644, text: every + quiet})
		g.reload = [][]string{{"/bin/sh", "-c", "echo bastion-agent >> /etc/cron.d/cron.update"}}
		return []*guardSetup{g}
	case "truenas":
		g := setup()
		g.enable = [][]string{{p.program, "truenas-task", "watch", command}}
		g.disable = [][]string{{"-", p.program, "truenas-task", "unwatch", command}}
		return []*guardSetup{g}
	}
	return []*guardSetup{cron}
}

// guardText ist das Skript des Zeitplans. Solange der Agent läuft, braucht es dessen Programm nicht zu starten.
func guardText(p *place) string {
	return `#!/bin/sh
# Wächter des Bastion Agents: Sieht alle fünf Minuten nach, ob der Agent läuft. Der Agent legt diese Datei selbst an.
look() {
    pid=$(cat ` + quote(filepath.Join(p.data, "agent.pid")) + ` 2>/dev/null)
    if [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null; then
        # Ein beendeter Prozess, den noch niemand abgeholt hat, hat unter Linux kein Programm mehr.
        if [ -d "/proc/$pid" ]; then name=$(readlink "/proc/$pid/exe" 2>/dev/null); else name=$(ps -o comm= -p "$pid" 2>/dev/null); fi
        case "$name" in *bastion-agent*) return ;; esac
    fi
    BASTION_DATA_DIR=` + quote(p.data) + ` ` + quote(p.program) + ` watch
}
look
while [ "$1" = loop ]; do sleep 300; look; done
`
}

func (g *guardSetup) complete() bool {
	for _, f := range g.files {
		data, err := os.ReadFile(f.path)
		if err != nil || f.mark == "" && string(data) != f.text || f.mark != "" && !strings.Contains(string(data), f.text) {
			return false
		}
	}
	return true
}

// keepGuard ist die andere Richtung: Der Agent sieht nach, ob es den Wächter noch gibt.
func keepGuard(ctx context.Context, h feature.Host) {
	a, ok := h.(*agent)
	if !ok || !a.cfg.asService() {
		return
	}
	known := false
	for wait := 20 * time.Second; sleep(ctx, wait); wait = time.Hour {
		g := guardFor(placeOf(a.cfg))
		if g == nil || tool.Exists(a.cfg.path(uninstallMark)) {
			return
		}
		if placeKind() == "qnap" {
			if _, apps := readSections("/etc/config/qpkg.conf"); apps["BastionAgent"] != nil {
				_ = runAll(installedService(a.cfg).enable)
			}
		}
		// Was TrueNAS eingetragen hat, steht in keiner Datei. Ob es noch da ist, prüft der Eintrag selbst.
		if g.complete() && len(g.files) > 1 {
			known = true
			continue
		}
		var err error
		if g.files[0].path == "/etc/cron.d/bastion-agent" && !tool.IsDir("/etc/cron.d") {
			err = errors.New("Auf diesem System fehlt der Ordner /etc/cron.d.")
		} else {
			removeGuard(placeOf(a.cfg)) // cron kann dazugekommen oder verschwunden sein
			err = g.install()
		}
		if err != nil {
			logs.Warn("Wächter", "Der Zeitplan ließ sich nicht einrichten: %v", err)
			guardProblem.Store(tool.Ptr(tool.Clip(err.Error(), 300)))
		} else {
			if guardProblem.Swap(nil); !known {
				logs.Info("Wächter", "Im Zeitplan des Systems eingerichtet")
			}
			known = true
		}
		wakeGuard()
	}
}

// ---- Aufruf aus dem Zeitplan ----

// watchCommand läuft nur, wenn guard.sh keinen Agent gefunden hat.
func watchCommand(c *config) int {
	c.openLog(true)
	return watch(c, guardFor(placeOf(c)), time.Now(), bootTime(), func() bool {
		service := installedService(c)
		switch placeKind() {
		case "systemd", "launchd", "openrc", "procd":
			_ = runAll(service.enable) // jemand kann ihn auch abgeschaltet haben
			return service.restart() == nil && waitRunning(c, 0)
		}
		return startCommand(c) == 0
	})
}

func watch(c *config, g *guardSetup, now, boot time.Time, start func() bool) int {
	down := c.guardFile("down.json")
	// Ein laufender Aufseher startet den Agent selbst neu, und während eines Updates kümmert sich dessen Wächter.
	if g == nil || otherInstance(c) != 0 || supervisor(c) != 0 || guardRunning(c) || c.guardPaused() != nil || tool.Exists(c.path(uninstallMark)) {
		os.Remove(down)
		return 0
	}
	if !g.boots && !boot.IsZero() && now.Sub(boot) < guardBootWait {
		return 0
	}
	d := readJSON[guardDown](down)
	if d == nil || d.Since.After(now) || d.Since.Before(boot) {
		d = c.outage(now, boot)
	}
	if d.Reason == guardStopped && now.Sub(d.Since) < guardWait() || now.Before(d.Next) {
		return 0
	}
	event := ""
	if g.boots && d.Reason == guardBoot { // kein Eingriff, sondern der gewöhnliche Start
		logs.Info("Wächter", "Starte den Agent nach dem Einschalten")
	} else {
		logs.Warn("Wächter", "Der Agent läuft nicht (%s), starte ihn", tool.FirstOf(map[string]string{guardCrashed: "abgestürzt oder hart beendet", guardBoot: "nach dem Einschalten nicht gestartet"}[d.Reason], "beendet"))
		event = c.guardNote(d.Reason, &d.Since, d.Detail)
	}
	os.Remove(c.pidFile()) // sonst meldete der Agent den Absturz beim Start noch einmal
	if start() {
		return 0
	}
	os.Remove(event)
	d.Attempts++
	d.Next = now.UTC().Add(min(time.Minute<<min(d.Attempts, 6), time.Hour))
	_ = writeJSON(down, d)
	logs.Error("Wächter", "Der Agent startet nicht, nächster Versuch um %s", d.Next.Local().Format("15:04"))
	return 1
}

// outage stellt fest, warum der Agent nicht läuft. Endet er ordentlich, nimmt er seine Nummer mit und hinterlässt ended.json. Was von vor dem
// Einschalten stammt, zählt nicht.
func (c *config) outage(now, boot time.Time) *guardDown {
	if info, err := os.Stat(c.pidFile()); err == nil && info.ModTime().After(boot) {
		return &guardDown{Since: now.UTC(), Reason: guardCrashed, Detail: c.crashReason()}
	}
	if end := readJSON[guardEnd](c.guardFile("ended.json")); end != nil && end.Utc.After(boot) && !end.Utc.After(now) {
		return &guardDown{Since: end.Utc, Reason: guardStopped, Detail: end.By}
	}
	return &guardDown{Since: boot.UTC(), Reason: guardBoot}
}

// guardWait lässt sich zum Testen verkürzen.
func guardWait() time.Duration { return testDuration("BASTION_GUARD_PATIENCE", guardPatience) }

func testDuration(name string, usual time.Duration) time.Duration {
	if d, err := time.ParseDuration(os.Getenv(name)); err == nil {
		return d
	}
	return usual
}

// ---- Anfang und Ende des Agents ----

// guardBegin läuft beim Start, bevor der Agent seine Nummer hinterlegt. Eine fremde heißt, der vorige ist nicht ordentlich zu Ende gegangen.
func (c *config) guardBegin() {
	info, err := os.Stat(c.pidFile())
	pid := readPid(c)
	if err == nil && pid != 0 && pid != os.Getpid() && info.ModTime().After(bootTime()) && system() != "homeassistant" && c.guardPaused() == nil {
		reason := c.crashReason()
		logs.Warn("Agent", "Der vorige Lauf ist abgestürzt oder wurde hart beendet. %s", reason)
		c.guardNote(guardCrashed, nil, reason)
	}
	os.Remove(c.guardFile("down.json"))
	os.Remove(c.guardFile("ended.json"))
	if os.MkdirAll(c.path("guard"), 0o700) != nil {
		return
	}
	// Go schreibt den Grund eines Absturzes sonst nur auf die Fehlerausgabe, und die liest bei einem Dienst niemand.
	if f, err := os.OpenFile(c.guardFile("crash.txt"), os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0o600); err == nil {
		_ = debug.SetCrashOutput(f, debug.CrashOptions{})
		f.Close()
	}
}

// crashReason ist die erste Zeile dessen, was Go beim Absturz geschrieben hat. Das Übrige kommt ins Log.
func (c *config) crashReason() string {
	data, _ := os.ReadFile(c.guardFile("crash.txt"))
	text := strings.TrimSpace(tool.Clean(string(data)))
	if text == "" {
		return ""
	}
	logs.Error("Agent", "Aufzeichnung des Absturzes: %s", tool.Clip(text, 8000))
	os.Remove(c.guardFile("crash.txt"))
	first, _, _ := strings.Cut(text, "\n")
	return first
}

func (c *config) guardEnded(by string) {
	file := c.guardFile("ended.json")
	if by == "" {
		if e := readJSON[guardEnd](file); e != nil {
			by = e.By // „stop“ war schneller und weiß, wer es war
		}
	}
	_ = writeJSON(file, guardEnd{time.Now().UTC(), by})
}

// callers nennt die Programme, über die dieser Aufruf kam, das äußerste zuerst, z. B. „qpkg_service → sh“. Nur Namen, keine Argumente.
func callers() string {
	var names []string
	for pid, n := os.Getppid(), 0; pid > 1 && n < 8; n++ {
		name, parent := parentOf(pid)
		if name == "" {
			break
		}
		if !strings.HasPrefix(name, "bastion-agent") { // das eigene Startskript sagt nichts aus
			names = append([]string{name}, names...)
		}
		pid = parent
	}
	return strings.Join(names, " → ")
}

func parentOf(pid int) (name string, parent int) {
	if text := tool.ReadText(fmt.Sprintf("/proc/%d/status", pid)); text != "" {
		for _, line := range strings.Split(text, "\n") {
			key, v, _ := strings.Cut(line, ":")
			switch key {
			case "Name":
				name = strings.TrimSpace(v)
			case "PPid":
				parent = tool.Int(strings.TrimSpace(v))
			}
		}
		return
	}
	text, err := tool.Output(5*time.Second, "ps", "-o", "ppid=,comm=", "-p", strconv.Itoa(pid))
	first, rest, ok := strings.Cut(strings.TrimSpace(text), " ")
	if err != nil || !ok {
		return "", 0
	}
	return filepath.Base(strings.TrimSpace(rest)), tool.Int(first)
}

// ---- Stillstand ----

// watchHang zählt nach, ob die Verbindung noch vorankommt. Gezählt werden Prüfungen statt der Uhrzeit, damit der Ruhezustand nicht als
// Stillstand gilt.
func (a *agent) watchHang() {
	const step = 15 * time.Second
	c := a.cfg
	limit := hangLimit(readHangs(c))
	var before uint64
	still := time.Duration(0)
	for {
		time.Sleep(min(step, limit))
		if now := a.beats.Load(); now != before || c.guardPaused() != nil {
			before, still = now, 0
			continue
		}
		if still += min(step, limit); still >= limit {
			break
		}
	}
	// Vielleicht hängt der Agent gerade am Log oder am Datenträger. Beendet wird er trotzdem.
	done := make(chan struct{})
	go func() {
		defer close(done)
		_ = writeJSON(c.guardFile("hangs.json"), append(readHangs(c), time.Now().UTC()))
		since := time.Now().Add(-still)
		c.guardNote(guardHung, &since, "")
		removePid(c)
		var text bytes.Buffer
		_ = pprof.Lookup("goroutine").WriteTo(&text, 1)
		logs.Error("Wächter", "Der Agent arbeitet seit %.0f Minuten nicht mehr und startet neu. Stand: %s", still.Minutes(), tool.Clip(text.String(), 30000))
		logs.Close()
	}()
	select {
	case <-done:
	case <-time.After(15 * time.Second):
	}
	os.Exit(1) // die Dienstverwaltung oder der Aufseher startet ihn wieder
}

func readHangs(c *config) []time.Time {
	recent := []time.Time{}
	if list := readJSON[[]time.Time](c.guardFile("hangs.json")); list != nil {
		for _, t := range *list {
			if age := time.Since(t); age >= 0 && age < 24*time.Hour {
				recent = append(recent, t)
			}
		}
	}
	return recent
}

// hangLimit verdoppelt die Geduld mit jedem Stillstand der letzten 24 Stunden. Hilft der Neustart nicht, startet er wenigstens nicht dauernd.
func hangLimit(hangs []time.Time) time.Duration {
	limit := testDuration("BASTION_GUARD_HANG", guardHang)
	for range hangs {
		limit = min(limit*2, guardHangMax)
	}
	return limit
}
