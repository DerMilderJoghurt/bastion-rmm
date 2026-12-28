package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"

	"bastion-agent/tool"
)

const (
	programName = "bastion-agent"
	serviceName = "bastion-agent"
	bsdName     = "bastion_agent" // rc.subr verträgt keinen Bindestrich
)

// place sagt, wohin der Agent auf diesem System gehört und wer ihn startet.
type place struct {
	kind    string // systemd, openrc, procd, freebsd, opnsense, pfsense, synology, qnap, unraid, truenas, sysv
	program string
	data    string
	logs    string // eigener Ordner für das Log, sonst im Datenordner
	size    int    // MB für das Log
	copy    string // Kopie des Programms, von der das System nach dem Einschalten startet
	note    string
}

func placeKind() string {
	switch s := system(); s {
	case "truenas", "unraid":
		return s
	}
	return serviceManager()
}

// newPlace wählt den Ort. Er muss Neustarts und Updates des Systems überstehen.
func newPlace(dir string) (*place, error) {
	p := &place{kind: placeKind()}
	if dir != "" && (!filepath.IsAbs(dir) || filepath.Clean(dir) == "/") {
		return nil, errors.New("--dir braucht einen vollständigen Pfad.")
	}
	folder := "/opt/bastion-agent"
	switch p.kind {
	case "freebsd", "opnsense", "pfsense", "synology":
		folder = "/usr/local/bastion-agent"
	case "launchd":
		folder = "/usr/local/bastion-agent"
	case "procd":
		p.logs, p.size = "/tmp/bastion-agent-log", 1
	case "qnap":
		volume, _ := tool.Output(10*time.Second, "/sbin/getcfg", "SHARE_DEF", "defVolMP", "-f", "/etc/config/def_share.info")
		if volume = strings.TrimSpace(volume); !strings.HasPrefix(volume, "/") || !tool.IsDir(volume) {
			return nil, errors.New("Auf dem QNAP ist noch kein Volume eingerichtet.")
		}
		folder = filepath.Join(volume, ".qpkg", "BastionAgent")
	case "unraid":
		// Das System liegt im Arbeitsspeicher, nur der USB-Stick übersteht einen Neustart. Programme starten von ihm aber nicht.
		folder = "/usr/local/bastion-agent"
		p.data = "/boot/config/plugins/bastion-agent/data"
		p.copy = "/boot/config/plugins/bastion-agent/" + programName
		p.logs, p.size = "/var/log/bastion-agent", 2
	case "truenas":
		if dir == "" {
			pool := firstPool()
			if pool == "" {
				return nil, errors.New("Auf dem TrueNAS ist noch kein Pool eingerichtet.")
			}
			folder = filepath.Join(pool, ".bastion-agent")
		}
	}
	if dir != "" {
		folder = filepath.Clean(dir)
		if p.kind == "unraid" {
			return nil, errors.New("Auf Unraid steht der Ordner fest.")
		}
	}
	p.program = filepath.Join(folder, programName)
	if p.data == "" {
		p.data = filepath.Join(folder, "data")
		// Unter Linux mit systemd liegen die Daten dort, wo sie der .NET-Agent hat.
		if p.kind == "systemd" && dir == "" {
			p.data = "/var/lib/bastion-agent"
		}
		if p.kind == "launchd" && dir == "" {
			p.data = "/Library/Application Support/BastionRMM"
		}
	}
	return p, nil
}

// firstPool nennt den ersten Pool eines TrueNAS, dessen Ordner sich beschreiben lässt.
func firstPool() string {
	entries, _ := os.ReadDir("/mnt")
	for _, e := range entries {
		path := filepath.Join("/mnt", e.Name())
		info, err := e.Info()
		top, topErr := os.Stat("/mnt")
		if err == nil && topErr == nil && e.IsDir() && !strings.HasPrefix(e.Name(), ".") && deviceOf(info) != deviceOf(top) {
			return path
		}
	}
	return ""
}

// placeOf beschreibt den laufenden Agent, auch wenn er in einem anderen Ordner liegt als üblich.
func placeOf(c *config) *place {
	p, err := newPlace("")
	if err != nil {
		p = &place{kind: placeKind()}
	}
	p.program, p.data, p.copy = c.program(), c.dir, c.ProgramCopy
	return p
}

func (p *place) config() *config {
	return &config{dir: p.data, file: filepath.Join(p.data, "config.json"), LogDirectory: p.logs, LogMegabytes: p.size}
}

// fresh behält, was jemand in der alten config.json selbst eingestellt hat.
func (p *place) fresh(old *config) *config {
	c := p.config()
	if old != nil {
		c.AutoUpdate = old.AutoUpdate
		c.LogDirectory = tool.FirstOf(old.LogDirectory, c.LogDirectory)
		if old.LogMegabytes > 0 {
			c.LogMegabytes = old.LogMegabytes
		}
	}
	c.ProgramCopy = p.copy
	return c
}

func (p *place) removeFiles() {
	folder := filepath.Dir(p.program)
	for _, suffix := range []string{"", ".new", "-previous", ".setup-old"} {
		os.Remove(p.program + suffix)
	}
	// Dorthin kommen nachgeladene Sensoren, wenn aus dem Datenordner nichts starten darf, siehe unix/checks/programs.go.
	os.RemoveAll(filepath.Join(folder, "bastion-sensors"))
	for _, path := range []string{p.data, p.logs, filepath.Dir(p.copy)} {
		if ownFolder(path) {
			os.RemoveAll(path)
		}
	}
	// In einem Ordner mit anderem Namen liegt vielleicht noch etwas Fremdes.
	if !ownFolder(p.data) {
		for _, name := range []string{"config.json", "state.json", "agent.pid", superviseFile, uninstallMark, removalFile} {
			os.Remove(filepath.Join(p.data, name))
		}
		os.RemoveAll(filepath.Join(p.data, "update"))
		os.RemoveAll(filepath.Join(p.data, "guard"))
		os.Remove(p.data)
	}
	os.Remove(folder) // nur wenn sonst nichts mehr darin liegt
}

// ownFolder erkennt Ordner, die nur dem Agent gehören können. Nur die löscht die Deinstallation samt Inhalt.
func ownFolder(path string) bool {
	if removable(path) != nil {
		return false
	}
	name := strings.ToLower(filepath.Base(path))
	if name == "data" {
		name = strings.ToLower(filepath.Base(filepath.Dir(path)))
	}
	return strings.Contains(name, "bastion")
}

func (p *place) service() *serviceSetup { return setupFor(p) }

func installedService(c *config) *serviceSetup { return setupFor(placeOf(c)) }

// ---- Dienst ----

type serviceFile struct {
	path    string
	text    string
	mode    os.FileMode
	mark    string // gesetzt: nur diese Zeilen gehören uns, der Rest der Datei gehört dem System
	prepend bool
}

// serviceSetup beschreibt, was die Installation anlegt und welche Befehle den Dienst steuern.
type serviceSetup struct {
	files          []serviceFile
	enable         [][]string
	disable        [][]string
	restartCommand [][]string
	stopCommand    [][]string
}

func (s *serviceSetup) paths() (list []string) {
	for _, f := range s.files {
		list = append(list, f.path)
	}
	return
}

func (s *serviceSetup) shared(path string) bool {
	return slices.ContainsFunc(s.files, func(f serviceFile) bool { return f.path == path && f.mark != "" })
}

func (s *serviceSetup) exists() bool {
	for _, f := range s.files {
		if f.mark == "" {
			return tool.Exists(f.path)
		}
		if data, err := os.ReadFile(f.path); err == nil {
			return strings.Contains(string(data), f.mark)
		}
	}
	return false
}

func (s *serviceSetup) install() error {
	for _, f := range s.files {
		text := f.text
		if f.mark != "" {
			before, _ := os.ReadFile(f.path)
			if info, err := os.Stat(f.path); err == nil {
				f.mode = info.Mode().Perm()
			}
			text = withLines(string(before), f)
		}
		if err := os.MkdirAll(filepath.Dir(f.path), 0o755); err != nil {
			return err
		}
		if err := writeFile(f.path, []byte(text), f.mode); err != nil {
			return err
		}
	}
	return runAll(s.enable)
}

func (s *serviceSetup) remove() {
	_ = runAll(s.disable)
	for _, f := range s.files {
		if f.mark == "" {
			os.Remove(f.path)
			continue
		}
		if before, err := os.ReadFile(f.path); err == nil {
			mode := f.mode
			if info, err := os.Stat(f.path); err == nil {
				mode = info.Mode().Perm()
			}
			_ = writeFile(f.path, []byte(withoutLines(string(before), f.mark)), mode)
		}
	}
}

func (s *serviceSetup) restart() error { return runAll(s.restartCommand) }
func (s *serviceSetup) stop()          { _ = runAll(s.stopCommand) }

func withoutLines(text, mark string) string {
	var kept []string
	for _, line := range strings.SplitAfter(text, "\n") {
		if !strings.Contains(line, mark) {
			kept = append(kept, line)
		}
	}
	return strings.Join(kept, "")
}

// withLines setzt unsere Zeilen in eine Datei des Systems, vor ein abschließendes „exit“.
func withLines(text string, f serviceFile) string {
	text = withoutLines(text, f.mark)
	if text != "" && !strings.HasSuffix(text, "\n") {
		text += "\n"
	}
	if text == "" && strings.HasPrefix(f.text, "/bin/sh ") {
		text = "#!/bin/sh\n"
	}
	lines := strings.SplitAfter(strings.TrimSuffix(text, "\n"), "\n")
	if last := len(lines) - 1; last >= 0 && strings.HasPrefix(strings.TrimSpace(lines[last]), "exit") {
		return strings.Join(lines[:last], "") + f.text + lines[last] + "\n"
	}
	return text + f.text
}

func runAll(commands [][]string) error {
	for _, command := range commands {
		optional := command[0] == "-"
		if optional {
			command = command[1:]
		}
		cmd := exec.Command(command[0], command[1:]...)
		cmd.Dir = "/"
		done := make(chan error, 1)
		var text strings.Builder
		cmd.Stdout, cmd.Stderr = &text, &text
		cmd.WaitDelay = 2 * time.Second // was der Dienst im Hintergrund offen hält, soll nicht aufhalten
		if err := cmd.Start(); err != nil {
			if optional {
				continue
			}
			return err
		}
		go func() { done <- cmd.Wait() }()
		var err error
		select {
		case err = <-done:
			if errors.Is(err, exec.ErrWaitDelay) {
				err = nil
			}
		case <-time.After(90 * time.Second):
			_ = cmd.Process.Kill()
			err = errors.New("antwortet nicht")
		}
		if err != nil && !optional {
			return fmt.Errorf("%s: %w %s", strings.Join(command, " "), err, tool.LastLine(tool.Clean(text.String())))
		}
	}
	return nil
}

func quote(s string) string { return "'" + strings.ReplaceAll(s, "'", `'\''`) + "'" }

func setupFor(p *place) *serviceSetup {
	program, data := quote(p.program), quote(p.data)
	run := "BASTION_DATA_DIR=" + data + " " + program
	own := func(op string) [][]string {
		return [][]string{{"/usr/bin/env", "BASTION_DATA_DIR=" + p.data, p.program, op}}
	}
	// Für Systeme, die Dienste nur starten: Der Agent hält sich selbst am Laufen.
	script := "#!/bin/sh\n# Bastion Agent\nBASTION_DATA_DIR=" + data + "; export BASTION_DATA_DIR\n" +
		"case \"$1\" in\n    start|stop|status) " + program + " \"$1\" ;;\n    restart|reload|force-reload) " + program + " stop; " + program + " start ;;\n    *) echo \"Aufruf: $0 {start|stop|restart|status}\"; exit 1 ;;\nesac\n"
	self := &serviceSetup{restartCommand: append(own("stop"), own("start")...), stopCommand: own("stop")}

	switch p.kind {
	case "systemd":
		return &serviceSetup{
			files: []serviceFile{{path: "/etc/systemd/system/bastion-agent.service", mode: 0o644, text: `[Unit]
Description=Bastion RMM Agent
Wants=network-online.target
After=network-online.target
StartLimitIntervalSec=0

[Service]
ExecStart=` + systemdQuote(p.program) + ` run
Environment=` + systemdQuote("BASTION_DATA_DIR="+p.data) + `
WorkingDirectory=/
Restart=always
RestartSec=10
TimeoutStopSec=30

[Install]
WantedBy=multi-user.target
`}},
			enable:         [][]string{{"systemctl", "daemon-reload"}, {"systemctl", "enable", serviceName}},
			disable:        [][]string{{"-", "systemctl", "disable", serviceName}},
			restartCommand: [][]string{{"-", "systemctl", "daemon-reload"}, {"-", "systemctl", "reset-failed", serviceName}, {"systemctl", "restart", serviceName}},
			stopCommand:    [][]string{{"-", "systemctl", "stop", serviceName}},
		}
	case "launchd":
		const label = "system/de.bastion-rmm.agent"
		file := "/Library/LaunchDaemons/de.bastion-rmm.agent.plist"
		return &serviceSetup{
			files:   []serviceFile{{path: file, mode: 0o644, text: launchdFile(p)}},
			enable:  [][]string{{"-", "launchctl", "enable", label}},
			disable: [][]string{{"-", "launchctl", "bootout", label}},
			// Der alte Dienst verschwindet erst nach einem Moment, so lange lehnt launchd den neuen ab.
			restartCommand: [][]string{{"/bin/sh", "-c", "launchctl bootout " + label + " 2>/dev/null; n=0; until launchctl bootstrap system " + file + " 2>/dev/null; do n=$((n + 1)); [ $n -lt 30 ] || exit 1; sleep 1; done"}},
			stopCommand:    [][]string{{"-", "launchctl", "bootout", label}},
		}
	case "openrc":
		return &serviceSetup{
			files: []serviceFile{{path: "/etc/init.d/bastion-agent", mode: 0o755, text: `#!/sbin/openrc-run
name="Bastion Agent"
supervisor=supervise-daemon
command=` + program + `
command_args="run"
export BASTION_DATA_DIR=` + data + `
respawn_delay=10
respawn_max=0
retry="TERM/20/KILL/5"

depend() {
	need localmount
	after net firewall
}
`}},
			enable:         [][]string{{"rc-update", "add", serviceName, "default"}},
			disable:        [][]string{{"-", "rc-update", "del", serviceName, "default"}},
			restartCommand: [][]string{{"rc-service", serviceName, "restart"}},
			stopCommand:    [][]string{{"-", "rc-service", serviceName, "stop"}},
		}
	case "procd":
		return &serviceSetup{
			files: []serviceFile{{path: "/etc/init.d/bastion-agent", mode: 0o755, text: `#!/bin/sh /etc/rc.common
START=95
STOP=10
USE_PROCD=1

start_service() {
	procd_open_instance
	procd_set_param command ` + program + ` run
	procd_set_param env BASTION_DATA_DIR=` + data + `
	procd_set_param respawn 3600 10 0
	procd_set_param term_timeout 20
	procd_close_instance
}
`},
				// Damit der Agent ein Update von OpenWrt übersteht.
				{path: "/etc/sysupgrade.conf", mode: 0o644, mark: "bastion-agent", text: filepath.Dir(p.program) + "/\n/etc/init.d/bastion-agent\n/etc/rc.d/S95bastion-agent\n/etc/rc.d/K10bastion-agent\n"}},
			enable:         [][]string{{"/etc/init.d/bastion-agent", "enable"}},
			disable:        [][]string{{"-", "/etc/init.d/bastion-agent", "disable"}},
			restartCommand: [][]string{{"/etc/init.d/bastion-agent", "restart"}},
			stopCommand:    [][]string{{"-", "/etc/init.d/bastion-agent", "stop"}},
		}
	case "freebsd", "opnsense":
		self.files = []serviceFile{
			{path: "/usr/local/etc/rc.d/" + bsdName, mode: 0o755, text: `#!/bin/sh
#
# PROVIDE: bastion_agent
# REQUIRE: NETWORKING
# KEYWORD: shutdown

. /etc/rc.subr

name=bastion_agent
desc="Bastion Agent"
rcvar=bastion_agent_enable
start_cmd="` + bsdName + `_run start"
stop_cmd="` + bsdName + `_run stop"
status_cmd="` + bsdName + `_run status"

bastion_agent_run() {
	` + run + ` "$1"
}

load_rc_config $name
: ${bastion_agent_enable:=NO}
run_rc_command "$1"
`},
			{path: "/etc/rc.conf.d/" + bsdName, mode: 0o644, text: bsdName + "_enable=\"YES\"\n"},
		}
		if p.kind == "opnsense" {
			self.files = append(self.files, serviceFile{path: "/usr/local/etc/rc.syshook.d/start/95-bastion-agent", mode: 0o755, text: "#!/bin/sh\n/usr/local/etc/rc.d/" + bsdName + " start\n"})
		}
	case "pfsense":
		// pfSense startet beim Einschalten alles in diesem Ordner, was auf .sh endet.
		self.files = []serviceFile{{path: "/usr/local/etc/rc.d/bastion_agent.sh", mode: 0o755, text: script}}
	case "synology":
		self.files = []serviceFile{{path: "/usr/local/etc/rc.d/bastion-agent.sh", mode: 0o755, text: script}}
	case "qnap":
		shell := filepath.Join(filepath.Dir(p.program), "bastion-agent.sh")
		self.files = []serviceFile{{path: shell, mode: 0o755, text: script}}
		// Kein Eintrag im App Center: Seit QTS 5.0 beendet und deaktiviert das NAS dort Apps ohne Signatur von QNAP von selbst. Nach dem
		// Einschalten startet ihn stattdessen der Zeitplan des Wächters. Vor 0.88.0 gab es den Eintrag.
		self.enable = [][]string{{"-", "/sbin/rmcfg", "BastionAgent", "-f", "/etc/config/qpkg.conf"}}
		self.disable = self.enable
	case "unraid":
		start := filepath.Join(filepath.Dir(p.copy), "start.sh")
		self.files = []serviceFile{
			{path: start, mode: 0o644, text: "#!/bin/sh\n# Der USB-Stick erlaubt keine Programme, deshalb läuft der Agent aus einer Kopie.\nmkdir -p " + quote(filepath.Dir(p.program)) +
				" && cp " + quote(p.copy) + " " + program + " && chmod 755 " + program + " && " + run + " start\n"},
			{path: "/boot/config/go", mode: 0o755, mark: "bastion-agent", text: "/bin/sh " + start + " &\n"},
		}
	case "truenas":
		start := filepath.Join(filepath.Dir(p.program), "start.sh")
		self.files = []serviceFile{{path: start, mode: 0o755, text: "#!/bin/sh\n" + run + " start\n"}}
		self.enable = [][]string{{p.program, "truenas-task", "add", start}}
		self.disable = [][]string{{"-", p.program, "truenas-task", "remove", start}}
	default:
		self.files = sysvFiles(script, run)
		if self.files[0].path == "/etc/init.d/bastion-agent" {
			switch {
			case tool.Has("update-rc.d"):
				self.enable = [][]string{{"update-rc.d", serviceName, "defaults"}}
				self.disable = [][]string{{"-", "update-rc.d", "-f", serviceName, "remove"}}
			case tool.Has("chkconfig"):
				self.enable = [][]string{{"chkconfig", "--add", serviceName}, {"chkconfig", serviceName, "on"}}
				self.disable = [][]string{{"-", "chkconfig", "--del", serviceName}}
			default:
				self.enable = [][]string{{"/bin/sh", "-c", "for r in 2 3 4 5; do for d in /etc/rc$r.d /etc/init.d/rc$r.d /etc/rc.d/rc$r.d; do [ ! -d $d ] || { ln -sf /etc/init.d/bastion-agent $d/S99bastion-agent; ok=1; }; done; done; [ \"$ok\" = 1 ]"}}
				self.disable = [][]string{{"-", "/bin/sh", "-c", "rm -f /etc/rc[0-6].d/S99bastion-agent /etc/init.d/rc[0-6].d/S99bastion-agent /etc/rc.d/rc[0-6].d/S99bastion-agent"}}
			}
		}
	}
	return self
}

func plistText(s string) string {
	return strings.NewReplacer("&", "&amp;", "<", "&lt;", ">", "&gt;").Replace(s)
}

func launchdFile(p *place) string {
	return `<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>de.bastion-rmm.agent</string>
    <key>ProgramArguments</key><array><string>` + plistText(p.program) + `</string></array>
    <key>EnvironmentVariables</key><dict><key>BASTION_DATA_DIR</key><string>` + plistText(p.data) + `</string></dict>
    <key>WorkingDirectory</key><string>/</string>
    <key>RunAtLoad</key><true/>
    <key>KeepAlive</key><true/>
</dict>
</plist>
`
}

func sysvFiles(script, run string) []serviceFile {
	head := `### BEGIN INIT INFO
# Provides:          bastion-agent
# Required-Start:    $remote_fs $network
# Required-Stop:     $remote_fs $network
# Default-Start:     2 3 4 5
# Default-Stop:      0 1 6
# Short-Description: Bastion Agent
### END INIT INFO
# chkconfig: 2345 95 05
# description: Bastion Agent
`
	if tool.IsDir("/etc/init.d") {
		return []serviceFile{{path: "/etc/init.d/bastion-agent", mode: 0o755, text: strings.Replace(script, "# Bastion Agent\n", head, 1)}}
	}
	for _, path := range []string{"/etc/rc.d/rc.local", "/etc/rc.local"} {
		if tool.Exists(path) || path == "/etc/rc.local" {
			return []serviceFile{{path: path, mode: 0o755, mark: "bastion-agent", text: run + " start\n"}}
		}
	}
	return nil
}

func systemdQuote(s string) string {
	return `"` + strings.NewReplacer(`\`, `\\`, `"`, `\"`, "%", "%%").Replace(s) + `"`
}

// trueNASTask trägt den Start in „Init/Shutdown Scripts“ und den Wächter in „Cron Jobs“ ein. Dienste, die jemand selbst anlegt, übersteht ein
// Update von TrueNAS nicht.
func trueNASTask(args []string) int {
	if len(args) != 2 {
		return 1
	}
	name, add := "initshutdownscript", args[0] == "add"
	task := map[string]any{"type": "COMMAND", "command": args[1], "when": "POSTINIT", "enabled": true, "comment": "Bastion Agent"}
	if args[0] == "watch" || args[0] == "unwatch" {
		name, add = "cronjob", args[0] == "watch"
		task = map[string]any{"user": "root", "command": args[1], "enabled": true, "description": "Bastion Agent", "stdout": true, "stderr": true,
			"schedule": map[string]string{"minute": "*", "hour": "*", "dom": "*", "month": "*", "dow": "*"}} // true heißt hier: keine Mail mit der Ausgabe
	}
	text, err := tool.Output(time.Minute, "midclt", "call", name+".query")
	if err != nil {
		fmt.Fprintln(os.Stderr, "TrueNAS antwortet nicht:", err)
		return 1
	}
	var tasks []struct {
		ID      int    `json:"id"`
		Command string `json:"command"`
	}
	if err := json.Unmarshal([]byte(text), &tasks); err != nil {
		return 1
	}
	for _, t := range tasks {
		if t.Command == args[1] {
			if add {
				return 0
			}
			_, _ = tool.Output(time.Minute, "midclt", "call", name+".delete", strconv.Itoa(t.ID))
		}
	}
	if !add {
		return 0
	}
	data, _ := json.Marshal(task)
	if _, err := tool.Output(time.Minute, "midclt", "call", name+".create", string(data)); err != nil {
		fmt.Fprintln(os.Stderr, "Der Eintrag ließ sich in TrueNAS nicht anlegen:", err)
		return 1
	}
	return 0
}

func ignoreHangup() {
	signal.Notify(make(chan os.Signal, 1), syscall.SIGHUP, syscall.SIGTERM, syscall.SIGPIPE)
}
