package main

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/ha"
	"bastion-agent/unix/homeassistant"
)

// Dienste, je nach System aus einer anderen Quelle. Starten, stoppen und neu starten läuft immer über die Dienstverwaltung des Systems.

func collectServices() []service {
	list, err := listServices()
	if err != nil {
		logs.Warn("Dienste", "Nicht lesbar: %v", err)
		return nil
	}
	return list
}

func listServices() (list []service, err error) {
	switch serviceManager() {
	case "homeassistant":
		list, err = haServices()
	case "opnsense":
		list, err = opnsenseServices()
	case "pfsense":
		list, err = pfsenseServices()
	case "freebsd":
		list = rcServices()
	case "systemd":
		list = systemdServices()
	case "procd":
		list, err = procdServices()
	case "openrc":
		list = openrcServices("/etc/init.d", "/run/openrc", "/etc/runlevels")
	case "synology":
		list = synologyServices()
	case "qnap":
		list = qnapServices()
	default:
		list = sysvServices()
	}
	if err != nil {
		return nil, err
	}
	if list == nil {
		list = []service{}
	}
	sort.SliceStable(list, func(a, b int) bool {
		return strings.ToLower(list[a].DisplayName) < strings.ToLower(list[b].DisplayName)
	})
	return list, nil
}

var validService = regexp.MustCompile(`^[A-Za-z0-9_@.][A-Za-z0-9_@.:+ -]{0,255}$`)

func isOwnService(name string) bool {
	if serviceManager() == "homeassistant" {
		return name == ha.Self()
	}
	name = strings.ToLower(strings.TrimSuffix(strings.TrimSuffix(name, ".service"), ".sh"))
	return strings.NewReplacer("-", "", "_", "").Replace(name) == "bastionagent"
}

func controlService(args map[string]string) feature.Result {
	name, op := strings.TrimSpace(args["name"]), args["op"]
	if !validService.MatchString(name) {
		return feature.Failed("Ungültiger Dienstname.")
	}
	if op == "starttype" {
		return serviceStartType(name, args["type"])
	}
	if op != "start" && op != "stop" && op != "restart" {
		return feature.Failed("Das gibt es mit dem kleinen Agent nicht.")
	}
	if op != "start" && isOwnService(name) {
		return feature.Failed("Den Bastion-Agent selbst kann man hier nicht stoppen. Neu starten geht über „Agent neu starten“.")
	}
	if serviceManager() == "homeassistant" {
		return homeassistant.Control(name, op)
	}
	command, err := serviceCommand(name, op)
	if err != nil {
		return feature.Failed(err.Error())
	}
	text, err := tool.Output(60*time.Second, command[0], command[1:]...)
	if err != nil {
		return feature.Failed("„" + name + "“: " + err.Error())
	}
	// configd meldet Fehler nur im Text.
	if serviceManager() == "opnsense" && (strings.Contains(text, "not found") || strings.Contains(text, "Execute error")) {
		return feature.Failed("„" + name + "“: " + tool.LastLine(text))
	}
	return feature.Done("„" + name + "“ " + map[string]string{"start": "gestartet.", "stop": "gestoppt.", "restart": "neu gestartet."}[op])
}

func serviceCommand(name, op string) ([]string, error) {
	script := func(dir string) ([]string, error) {
		path := filepath.Join(dir, name)
		if strings.ContainsAny(name, " ") || !tool.IsExecutable(path) {
			return nil, errors.New("Diesen Dienst gibt es hier nicht.")
		}
		return []string{path, op}, nil
	}
	switch serviceManager() {
	case "opnsense":
		// Mehrere gleiche Dienste, etwa VPN-Verbindungen, tragen eine Kennung dahinter.
		name, id, _ := strings.Cut(name, ":")
		command := []string{"configctl", "service", op, name}
		if id != "" {
			command = append(command, id)
		}
		return command, nil
	case "pfsense":
		return []string{"/usr/local/sbin/pfSsh.php", "playback", "svc", op, name}, nil
	case "freebsd":
		return []string{"service", name, "one" + op}, nil
	case "systemd":
		return []string{"systemctl", op, name}, nil
	case "openrc":
		return []string{"rc-service", name, op}, nil
	case "synology":
		if tool.IsDir("/run/systemd/system") {
			return []string{"systemctl", op, name}, nil
		}
		if op == "restart" {
			return []string{"synopkg", "restart", name}, nil
		}
		return []string{"synopkg", op, name}, nil
	case "qnap":
		return []string{"qpkg_service", op, name}, nil
	}
	if system() == "unraid" {
		return script("/etc/rc.d")
	}
	return script("/etc/init.d")
}

func serviceStartType(name, kind string) feature.Result {
	if isOwnService(name) {
		return feature.Failed("Der Starttyp des Bastion-Agents lässt sich hier nicht ändern, sonst wäre das Gerät nach einem Neustart nicht mehr erreichbar.")
	}
	if kind != "auto" && kind != "manual" {
		return feature.Failed("Diesen Starttyp gibt es hier nicht.")
	}
	if serviceManager() == "homeassistant" {
		return haStartType(name, kind)
	}
	on := kind == "auto"
	pick := func(yes, no []string) []string {
		if on {
			return yes
		}
		return no
	}
	var command []string
	switch serviceManager() {
	case "systemd":
		command = pick([]string{"systemctl", "enable", name}, []string{"systemctl", "disable", name})
	case "openrc":
		command = pick([]string{"rc-update", "add", name, "default"}, []string{"rc-update", "del", name})
	case "procd":
		if !tool.IsExecutable("/etc/init.d/" + name) {
			return feature.Failed("Diesen Dienst gibt es hier nicht.")
		}
		command = pick([]string{"/etc/init.d/" + name, "enable"}, []string{"/etc/init.d/" + name, "disable"})
	default:
		return feature.Failed("Welche Dienste starten, legt bei diesem System dessen eigene Oberfläche fest.")
	}
	if _, err := tool.Output(60*time.Second, command[0], command[1:]...); err != nil {
		return feature.Failed("Starttyp von „" + name + "“ nicht geändert: " + err.Error())
	}
	return feature.Done("Starttyp von „" + name + "“ geändert.")
}

// ---- systemd ----

func systemdServices() []service {
	units, _ := tool.Output(30*time.Second, "systemctl", "list-units", "--type=service", "--all", "--no-legend", "--no-pager", "--plain")
	files, _ := tool.Output(30*time.Second, "systemctl", "list-unit-files", "--type=service", "--no-legend", "--no-pager", "--plain")
	return parseSystemd(units, files)
}

func parseSystemd(units, files string) []service {
	kinds := map[string]string{}
	for _, line := range tool.SplitLines(files) {
		if f := strings.Fields(line); len(f) >= 2 && kinds[f[0]] == "" {
			kinds[f[0]] = f[1]
		}
	}
	start := func(state string) string {
		switch state {
		case "enabled", "enabled-runtime":
			return "auto"
		case "masked", "masked-runtime":
			return "disabled"
		}
		return "manual"
	}
	var list []service
	seen := map[string]bool{}
	for _, line := range tool.SplitLines(units) {
		f := strings.Fields(strings.TrimLeft(line, "●*x "))
		if len(f) < 4 || !strings.HasSuffix(f[0], ".service") {
			continue
		}
		status := "stopped"
		switch {
		case f[3] == "running":
			status = "running"
		case f[3] == "failed":
			status = "failed"
		case strings.HasPrefix(f[3], "start"), f[3] == "auto-restart", f[3] == "reload":
			status = "starting"
		case strings.HasPrefix(f[3], "stop-"), f[3] == "stop":
			status = "stopping"
		}
		seen[f[0]] = true
		list = append(list, service{Name: f[0], DisplayName: tool.FirstOf(strings.Join(f[4:], " "), f[0]), Status: status, StartType: start(kinds[f[0]])})
	}
	for unit, state := range kinds {
		if !seen[unit] && !strings.Contains(unit, "@") {
			list = append(list, service{Name: unit, DisplayName: unit, Status: "stopped", StartType: start(state)})
		}
	}
	return list
}

// ---- OpenRC (Alpine) ----

// openrcServices liest den Stand aus den Ordnern, die OpenRC selbst dafür führt.
func openrcServices(scripts, state, levels string) []service {
	var list []service
	entries, _ := os.ReadDir(scripts)
	for _, e := range entries {
		name := e.Name()
		path := filepath.Join(scripts, name)
		if !tool.IsExecutable(path) || name == "functions.sh" {
			continue
		}
		head, _ := os.ReadFile(path)
		line, _, _ := strings.Cut(string(head), "\n")
		if !strings.Contains(line, "openrc-run") && !strings.Contains(line, "runscript") {
			continue
		}
		s := service{Name: name, DisplayName: name, Status: "stopped", StartType: "manual"}
		for _, pair := range [][2]string{{"failed", "failed"}, {"stopping", "stopping"}, {"starting", "starting"}, {"started", "running"}} {
			if _, err := os.Lstat(filepath.Join(state, pair[0], name)); err == nil {
				s.Status = pair[1]
			}
		}
		if m := openrcDescription.FindStringSubmatch(string(head)); m != nil && !strings.Contains(m[1], "$") {
			s.Description = tool.Optional(m[1])
		}
		if s.Status == "running" {
			s.Pid = openrcPid(filepath.Join(state, "daemons", name))
		}
		if found, _ := filepath.Glob(filepath.Join(levels, "*", name)); len(found) > 0 {
			s.StartType = "auto"
		}
		list = append(list, s)
	}
	return list
}

var openrcDescription = regexp.MustCompile(`(?m)^description="([^"]*)"`)

func openrcPid(dir string) int {
	files, _ := filepath.Glob(filepath.Join(dir, "*"))
	for _, file := range files {
		if pidfile := readPairs(file)["pidfile"]; pidfile != "" {
			return tool.Int(tool.ReadText(pidfile))
		}
	}
	return 0
}

// ---- procd (OpenWrt) ----

func procdServices() ([]service, error) {
	text, err := tool.Output(15*time.Second, "ubus", "call", "service", "list")
	if err != nil {
		return nil, err
	}
	links, _ := filepath.Glob("/etc/rc.d/S*")
	scripts, _ := os.ReadDir("/etc/init.d")
	var names []string
	for _, s := range scripts {
		if tool.IsExecutable("/etc/init.d/" + s.Name()) {
			names = append(names, s.Name())
		}
	}
	return parseProcd([]byte(text), names, links)
}

func parseProcd(ubus []byte, scripts, links []string) ([]service, error) {
	var running map[string]struct {
		Instances map[string]struct {
			Running bool
			Pid     int
		}
	}
	if err := json.Unmarshal(ubus, &running); err != nil {
		return nil, errors.New("die Liste der Dienste ist nicht lesbar")
	}
	auto := map[string]bool{}
	for _, link := range links {
		if name := filepath.Base(link); len(name) > 3 {
			auto[strings.TrimLeft(name[1:], "0123456789")] = true
		}
	}
	var list []service
	for _, name := range scripts {
		s := service{Name: name, DisplayName: name, Status: "stopped", StartType: "manual"}
		if auto[name] {
			s.StartType = "auto"
		}
		for _, i := range running[name].Instances {
			if i.Running {
				s.Status, s.Pid = "running", i.Pid
			}
		}
		if len(running[name].Instances) == 0 && auto[name] {
			// Ohne eigenen Prozess: Das Skript richtet beim Start nur etwas ein.
			s.Description = tool.Ptr("Läuft nur beim Start, ohne eigenen Prozess")
		}
		list = append(list, s)
	}
	return list, nil
}

// ---- FreeBSD ----

func rcServices() []service {
	// „service -e“ startet dafür jedes Skript einmal, auf langsamen Geräten dauert das über eine halbe Minute. Hier liest eine Shell die
	// Einstellungen auf demselben Weg wie rc, und welche davon ein Skript einschaltet, steht in ihm selbst.
	settings := rcSettings(tool.OutputLines(30*time.Second, "/bin/sh", "-c", `. /etc/rc.subr; load_rc_config bastion_none; for f in /etc/rc.conf.d/* /usr/local/etc/rc.conf.d/*; do [ -f "$f" ] && . "$f"; done; set`))
	var names []string
	enabled := map[string]bool{}
	for _, dir := range []string{"/etc/rc.d", "/usr/local/etc/rc.d"} {
		files, _ := os.ReadDir(dir)
		for _, f := range files {
			path := filepath.Join(dir, f.Name())
			if f.IsDir() || !tool.IsExecutable(path) {
				continue
			}
			enabled[f.Name()] = settings[rcVariable(tool.ReadLines(path))]
			// Nur eingeschaltete und nachinstallierte: Die übrigen sind Bausteine des Startvorgangs.
			if enabled[f.Name()] || dir != "/etc/rc.d" {
				names = append(names, f.Name())
			}
		}
	}
	list := make([]service, len(names))
	parallel(4, len(names), func(i int) {
		name := names[i]
		s := service{Name: name, DisplayName: name, Status: "stopped", StartType: "manual"}
		if enabled[name] {
			s.StartType = "auto"
		}
		if name == bsdName { // das eigene Skript antwortet auf Deutsch
			s.Status, s.Pid, s.DisplayName = "running", os.Getpid(), "Bastion Agent"
			list[i] = s
			return
		}
		text, _ := tool.Output(5*time.Second, "service", name, "onestatus")
		if m := rcRunning.FindStringSubmatch(text); m != nil {
			s.Status, s.Pid = "running", tool.Int(m[1])
		} else if !strings.Contains(text, "is not running") {
			s.Description = tool.Ptr("Läuft nur beim Start, ohne eigenen Prozess")
		}
		list[i] = s
	})
	return list
}

// rcSettings nennt die eingeschalteten Dienste aus der Ausgabe von „set“, z. B. „cron_enable“.
func rcSettings(lines []string) map[string]bool {
	on := map[string]bool{}
	for _, line := range lines {
		if name, value, ok := strings.Cut(line, "="); ok && strings.HasSuffix(name, "_enable") {
			switch strings.ToLower(strings.Trim(value, `'"`)) {
			case "yes", "true", "on", "1":
				on[name] = true
			}
		}
	}
	return on
}

// rcVariable nennt die Einstellung, mit der ein Skript eingeschaltet wird. Bausteine des Startvorgangs haben keine.
func rcVariable(script []string) string {
	name := ""
	for _, line := range script {
		key, value, ok := strings.Cut(strings.TrimSpace(line), "=")
		if !ok || key != "name" && key != "rcvar" {
			continue
		}
		value, _, _ = strings.Cut(value, "#")
		value = strings.Trim(strings.TrimSpace(value), `'"`)
		if key == "name" {
			if name == "" {
				name = value
			}
		} else if strings.Contains(value, "set_rcvar") {
			return name + "_enable"
		} else {
			return strings.NewReplacer("${name}", name, "$name", name).Replace(value)
		}
	}
	return ""
}

var rcRunning = regexp.MustCompile(`is running as pids? (\d+)`)

func parallel(workers, count int, work func(int)) {
	next := make(chan int)
	var all sync.WaitGroup
	for range min(workers, count) {
		all.Add(1)
		go func() {
			defer all.Done()
			for i := range next {
				work(i)
			}
		}()
	}
	for i := range count {
		next <- i
	}
	close(next)
	all.Wait()
}

// ---- Synology ----

func synologyServices() []service {
	list := []service{}
	for _, p := range synologyPackages("/var/packages") {
		s := service{Name: p.name, DisplayName: p.title, Status: "stopped", StartType: "manual", Description: tool.Optional(p.description)}
		if tool.Exists("/var/packages/" + p.name + "/enabled") {
			s.StartType = "auto"
		}
		list = append(list, s)
	}
	parallel(2, len(list), func(i int) {
		text, _ := tool.Output(20*time.Second, "synopkg", "status", list[i].Name)
		text = strings.ToLower(text)
		if strings.Contains(text, "is started") || strings.Contains(text, `"status":"running"`) {
			list[i].Status = "running"
		}
	})
	return list
}

// ---- QNAP ----

func qnapServices() []service {
	names, sections := readSections("/etc/config/qpkg.conf")
	var list []service
	processes := commandLines()
	for _, name := range names {
		q := sections[name]
		s := service{Name: name, DisplayName: tool.FirstOf(q["Display_Name"], q["Name"], name), Status: "stopped", StartType: "manual"}
		if strings.EqualFold(q["Enable"], "TRUE") {
			s.StartType = "auto"
		}
		// QTS sagt nicht, ob ein Programm läuft. Ein Prozess aus dessen Ordner ist der beste Hinweis.
		if path := q["Install_Path"]; path != "" {
			for _, c := range processes {
				if strings.Contains(c, path+"/") {
					s.Status = "running"
				}
			}
		}
		list = append(list, s)
	}
	return list
}

func commandLines() []string {
	var list []string
	files, _ := filepath.Glob("/proc/[0-9]*/cmdline")
	for _, f := range files {
		if data, err := os.ReadFile(f); err == nil {
			list = append(list, strings.ReplaceAll(string(data), "\x00", " "))
		}
	}
	return list
}

// ---- Startskripte ohne weitere Verwaltung ----

func sysvServices() []service {
	dir := "/etc/init.d"
	if system() == "unraid" {
		dir = "/etc/rc.d"
	}
	entries, _ := os.ReadDir(dir)
	var list []service
	for _, e := range entries {
		name := e.Name()
		path := filepath.Join(dir, name)
		text := ""
		if data, err := os.ReadFile(path); err == nil && tool.IsExecutable(path) && len(data) < 1<<20 {
			text = string(data)
		}
		if text == "" || name == "README" || name == "skeleton" || system() == "unraid" && !strings.HasPrefix(name, "rc.") || !sysvStart.MatchString(text) {
			continue
		}
		s := service{Name: name, DisplayName: strings.TrimPrefix(name, "rc."), Status: "unknown", StartType: "manual"}
		if links, _ := filepath.Glob("/etc/rc[2-5].d/S[0-9][0-9]" + name); len(links) > 0 || system() == "unraid" {
			s.StartType = "auto"
		}
		if m := sysvDescription.FindStringSubmatch(text); m != nil {
			s.Description = tool.Optional(m[1])
		}
		// Nur fragen, wenn das Skript die Frage kennt: Sonst täte es womöglich etwas anderes.
		if sysvStatus.MatchString(text) {
			_, err := tool.Output(5*time.Second, path, "status")
			s.Status = "stopped"
			if err == nil {
				s.Status = "running"
			}
		}
		list = append(list, s)
	}
	return list
}

var (
	sysvStart       = regexp.MustCompile(`(?m)^\s*["']?start["']?\s*(?:\|[^)\n]*)?\)`)
	sysvStatus      = regexp.MustCompile(`(?m)^\s*["']?status["']?\s*(?:\|[^)\n]*)?\)`)
	sysvDescription = regexp.MustCompile(`(?m)^#\s*Short-Description:\s*(.+)$`)
)
