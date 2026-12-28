package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"slices"
	"sort"
	"strconv"
	"strings"
	"syscall"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/parts"
)

const (
	maxOutput     = 200_000
	maxLogOutput  = 1_500_000
	maxListOutput = 6_000_000 // der Server nimmt Nachrichten bis 8 MB an
	maxDelay      = 86_400
	actionLimit   = 45 * time.Second // länger wartet der Server nicht
)

// actionKinds nennt dem Server, was dieser Agent kann.
func actionKinds() []string {
	kinds := []string{"agent.rejoin", "agent.restart", "folders.list", "inventory.section", "log", "log.verbose", "message", "net.check", "proc.kill", "proc.list", "restart", "shutdown", "svc.control", "svc.list", "sw.list", "sys.list", "users.list", "wol"}
	if isFirewall() {
		kinds = append(kinds, "opn.config")
	}
	if manageable() {
		kinds = append(kinds, "opn.call", "opn.change", "opn.guard", "opn.read")
	}
	if updatesPossible() {
		kinds = append(kinds, "updates.list")
	}
	kinds = append(kinds, feature.Actions()...)
	if system() == "homeassistant" {
		kinds = slices.DeleteFunc(kinds, haMissing)
	}
	slices.Sort(kinds)
	return slices.Compact(kinds)
}

// outputLimit: So viele Zeichen darf die Antwort auf einen Auftrag haben.
func outputLimit(kind string) int {
	switch kind {
	case "log", "opn.config", "sys.list":
		return maxLogOutput
	case "sw.list", "vuln.scan", "net.ssh", "net.rest", "net.flow", "net.traps", "opn.read", "opn.call", "apps.catalog":
		return maxListOutput
	}
	return maxOutput
}

func (a *agent) runAction(r feature.Request) (result feature.Result) {
	begun := time.Now()
	defer func() {
		if p := recover(); p != nil {
			logs.Error("Auftrag", "%s: %v", r.Kind, p)
			result = feature.Failed("Der Auftrag ist gescheitert.")
		}
		if result.Output != nil && len(*result.Output) > outputLimit(r.Kind) {
			logs.Warn("Auftrag", "%s: Die Antwort hat %d Zeichen, erlaubt sind %d", r.Kind, len(*result.Output), outputLimit(r.Kind))
			result = feature.Failed("Die Antwort ist zu groß.")
		}
		how := "erledigt"
		if !result.Ok {
			how = result.Message
		}
		// Was der Taskmanager jede Sekunde und der Server ständig fragt, gehört nicht ins Log.
		if quiet := r.Kind == "proc.list" || r.Kind == "log" || r.Kind == "net.ports" || r.Kind == "net.ssh" || r.Kind == "net.rest" || r.Kind == "net.flow" || r.Kind == "net.traps" || r.Kind == "opn.guard" && r.Args["op"] == "state"; !quiet || !result.Ok {
			logs.Info("Auftrag", "%s%s von %s: %s (%d ms)", r.Kind, actionDetail(r), r.RequestedBy, how, time.Since(begun).Milliseconds())
		}
	}()
	if r.Args == nil {
		r.Args = map[string]string{}
	}
	if run, ok := feature.FindAction(r.Kind); ok {
		ctx, stop := context.WithTimeout(context.Background(), actionLimit)
		defer stop()
		return run(ctx, a, r)
	}
	switch r.Kind {
	case "restart", "shutdown":
		return a.powerAction(r.Kind, r.Args)
	case "message":
		return sendMessage(r.Args)
	case "wol":
		return wakeOnLan(r.Args)
	case "log":
		return logAction(r.Args)
	case "log.verbose":
		return verboseAction(r.Args, r.RequestedBy)
	case "proc.list":
		return feature.Result{Ok: true, Output: tool.Ptr(processes().text())}
	case "proc.kill":
		return killProcess(r.Args)
	case "svc.list":
		list, err := listServices()
		if err != nil {
			return feature.Failed("Die Dienste lassen sich nicht lesen: " + err.Error())
		}
		return feature.Answer(fmt.Sprintf("%d Dienste", len(list)), list)
	case "svc.control":
		return controlService(r.Args)
	case "sw.list":
		list := collectSoftware()
		return feature.Answer(fmt.Sprintf("%d Programme", len(list)), list)
	case "users.list":
		return feature.Answer("", collectUsers())
	case "updates.list":
		scan := r.Args["scan"] == "1"
		if scan && osPlatform == "freebsd" {
			pkgUpdates.start(0)
		}
		state, err := collectUpdates()
		if err != nil {
			return feature.Failed(err.Error())
		}
		if state == nil && system() == "openwrt" {
			return feature.Failed("Auf dem Gerät fehlen die Paketlisten. Nach jedem Neustart holt sie erst „opkg update“ in der Shell.")
		}
		if state == nil {
			return feature.Failed("Updates zeigt der Agent auf diesem System nicht an.")
		}
		if scan {
			message := "Die Suche nach Updates ist fertig."
			if state.Job != nil {
				message = "Suche nach Updates gestartet."
			}
			return feature.Answer(message, state)
		}
		return feature.Answer("", state)
	case "sys.list":
		return systemAction(r.Args["kind"])
	case "folders.list":
		return listFolders(r.Args["path"])
	case "net.check":
		return checkNetworks(a.stopped, r.Args["nets"])
	case "inventory.section":
		return a.sectionAction(a.stopped, r.Args["section"])
	case "opn.config":
		return firewallBackup()
	case "opn.read", "opn.call", "opn.change", "opn.guard":
		return a.opnAction(r)
	case "agent.restart":
		return a.restartAction()
	case "agent.rejoin":
		return a.rejoin(r.Args)
	}
	return feature.Failed("Diesen Auftrag kennt der Agent nicht. Ist er aktuell?")
}

func actionDetail(r feature.Request) string {
	switch r.Kind {
	case "svc.control":
		return fmt.Sprintf(" %s %s", r.Args["op"], r.Args["name"])
	case "proc.kill":
		return " " + r.Args["pid"]
	case "restart", "shutdown":
		return fmt.Sprintf(" in %d s", tool.Number(r.Args["delay"]))
	}
	return ""
}

// ---- Neustart und Herunterfahren ----

func (a *agent) powerAction(kind string, args map[string]string) feature.Result {
	delay := time.Duration(min(max(tool.Number(args["delay"]), 0), maxDelay)) * time.Second
	what := map[string]string{"restart": "Neustart", "shutdown": "Herunterfahren"}[kind]
	if _, err := powerCommand(kind); err != nil && system() != "homeassistant" {
		return feature.Failed(err.Error())
	}
	if text := strings.TrimSpace(args["message"]); text != "" {
		_ = wall(text)
	}
	go func() {
		// Erst die Antwort hinausgehen lassen.
		time.Sleep(max(delay, time.Second))
		a.mu.Lock()
		a.power = kind
		a.mu.Unlock()
		if h := a.current(); h != nil {
			a.announce(h, kind)
		}
		err := runPower(kind)
		if err != nil {
			logs.Error("Auftrag", "%s gescheitert: %v", what, err)
			a.mu.Lock()
			a.power = ""
			a.mu.Unlock()
		}
	}()
	if delay == 0 {
		return feature.Done(what + " wird ausgeführt.")
	}
	return feature.Done(fmt.Sprintf("%s in %s geplant.", what, delayText(int(delay/time.Second))))
}

func delayText(seconds int) string {
	switch {
	case seconds < 60:
		return fmt.Sprintf("%d s", seconds)
	case seconds < 3600:
		return fmt.Sprintf("%d min", seconds/60)
	}
	return fmt.Sprintf("%d h %d min", seconds/3600, seconds%3600/60)
}

func runPower(kind string) error {
	if system() == "homeassistant" {
		return haPower(kind)
	}
	command, err := powerCommand(kind)
	if err == nil {
		_, err = tool.Output(time.Minute, command[0], command[1:]...)
	}
	return err
}

func powerCommand(kind string) ([]string, error) {
	restart := kind == "restart"
	pick := func(yes, no []string) []string {
		if restart {
			return yes
		}
		return no
	}
	switch {
	case isFirewall():
		// Die eigenen Skripte sichern vorher Daten, die im Arbeitsspeicher liegen.
		return pick([]string{"/usr/local/etc/rc.reboot"}, []string{"/usr/local/etc/rc.halt"}), nil
	case osPlatform == "freebsd":
		return pick([]string{"shutdown", "-r", "now"}, []string{"shutdown", "-p", "now"}), nil
	case system() == "openwrt" || system() == "alpine" || system() == "qnap" || !tool.Has("shutdown"):
		command := pick([]string{"reboot"}, []string{"poweroff"})
		if !tool.Has(command[0]) {
			return nil, errors.New("Auf diesem System fehlt der Befehl „" + command[0] + "“.")
		}
		return command, nil
	}
	return pick([]string{"shutdown", "-r", "now"}, []string{"shutdown", "-h", "now"}), nil
}

// ---- Nachricht ----

func sendMessage(args map[string]string) feature.Result {
	text := tool.Clip(strings.TrimSpace(tool.Clean(args["message"])), 4000)
	if text == "" {
		return feature.Failed("Die Nachricht ist leer.")
	}
	title := tool.Clip(tool.FirstOf(tool.Clean(args["title"]), "Nachricht vom IT-Support"), 100)
	if err := wall(title + "\n\n" + text); err != nil {
		return feature.Failed("Auf diesem System lassen sich keine Nachrichten anzeigen.")
	}
	return feature.Done("Nachricht an alle Terminals gesendet.")
}

func wall(text string) error {
	path, err := exec.LookPath("wall")
	if err != nil {
		return err
	}
	cmd := exec.Command(path)
	cmd.Stdin = strings.NewReader(text + "\n")
	return cmd.Run()
}

// ---- Wake-on-LAN ----

func parseMac(text string) []byte {
	digits := hexOnly(text)
	if len(digits) != 12 || len(text) > 17 {
		return nil
	}
	mac, err := net.ParseMAC(strings.Join([]string{digits[0:2], digits[2:4], digits[4:6], digits[6:8], digits[8:10], digits[10:12]}, ":"))
	if err != nil {
		return nil
	}
	return mac
}

func wakeOnLan(args map[string]string) feature.Result {
	var macs [][]byte
	for _, text := range strings.Split(args["macs"], ",") {
		if mac := parseMac(strings.TrimSpace(text)); mac != nil && len(macs) < 16 {
			macs = append(macs, mac)
		}
	}
	if len(macs) == 0 {
		return feature.Failed("Keine gültige MAC-Adresse.")
	}
	targets := map[string]bool{"255.255.255.255": true}
	broadcast := func(ip net.IP, mask net.IPMask) {
		if ip = ip.To4(); ip == nil || len(mask) != 4 || ip.IsLoopback() {
			return
		}
		b := make(net.IP, 4)
		for i := range b {
			b[i] = ip[i] | ^mask[i]
		}
		targets[b.String()] = true
	}
	for _, a := range adapters() {
		for _, n := range a.v4 {
			broadcast(n.IP, n.Mask)
		}
	}
	for i, text := range strings.Split(args["ips"], ",") {
		if ip := net.ParseIP(strings.TrimSpace(text)).To4(); ip != nil && i < 8 && !ip.IsLoopback() {
			targets[ip.String()] = true
			broadcast(ip, net.CIDRMask(24, 32))
		}
	}
	conn, err := (&net.ListenConfig{Control: allowBroadcast}).ListenPacket(context.Background(), "udp4", ":0")
	if err != nil {
		return feature.Failed("Das Weckpaket ließ sich nicht senden: " + err.Error())
	}
	defer conn.Close()
	for _, mac := range macs {
		packet := append(bytes.Repeat([]byte{0xFF}, 6), bytes.Repeat(mac, 16)...)
		for target := range targets {
			for _, port := range []int{9, 7} {
				_, _ = conn.WriteTo(packet, &net.UDPAddr{IP: net.ParseIP(target), Port: port})
			}
		}
	}
	return feature.Done(fmt.Sprintf("Weckpaket für %d Netzwerkkarte(n) an %d Netz(e) gesendet.", len(macs), len(targets)))
}

func allowBroadcast(_, _ string, c syscall.RawConn) error {
	var failure error
	if err := c.Control(func(fd uintptr) {
		failure = syscall.SetsockoptInt(int(fd), syscall.SOL_SOCKET, syscall.SO_BROADCAST, 1)
	}); err != nil {
		return err
	}
	return failure
}

// ---- Log ----

func logAction(args map[string]string) feature.Result {
	count := min(max(tool.Int(tool.FirstOf(args["lines"], "200")), 1), 5000)
	level := args["level"]
	lines, next := logs.Before(args["cursor"], count, level, args["q"])
	if args["page"] != "1" {
		return feature.Result{Ok: true, Output: tool.Ptr(strings.Join(lines, "\n"))}
	}
	if lines == nil {
		lines = []string{}
	}
	return feature.Answer("", map[string]any{"lines": lines, "cursor": next})
}

func verboseAction(args map[string]string, by string) feature.Result {
	switch args["on"] {
	case "1":
		logs.SetVerbose(time.Now().Add(24 * time.Hour))
		logs.Info("Agent", "Ausführliches Log eingeschaltet von %s", by)
	case "0":
		logs.SetVerbose(time.Time{})
		logs.Info("Agent", "Ausführliches Log ausgeschaltet von %s", by)
	}
	text := ""
	if until := logs.Verbose(); !until.IsZero() {
		text = until.UTC().Format(time.RFC3339)
	}
	return feature.Result{Ok: true, Output: &text}
}

// ---- Prozess beenden ----

func killProcess(args map[string]string) feature.Result {
	pid := tool.Int(args["pid"])
	if pid <= 1 {
		return feature.Failed("Diesen Prozess kann man nicht beenden.")
	}
	if pid == os.Getpid() {
		return feature.Failed("Den Bastion-Agent selbst kann man hier nicht beenden.")
	}
	pids := []int{pid}
	if args["tree"] == "1" || args["tree"] == "true" {
		pids = append(childrenOf(pid), pid)
	}
	if err := syscall.Kill(pid, 0); err != nil {
		return feature.Failed("Den Prozess gibt es nicht mehr.")
	}
	for _, p := range pids {
		if p != os.Getpid() {
			_ = syscall.Kill(p, syscall.SIGTERM)
		}
	}
	for range 20 {
		time.Sleep(100 * time.Millisecond)
		if syscall.Kill(pid, 0) != nil {
			return feature.Done("Prozess beendet.")
		}
	}
	for _, p := range pids {
		if p != os.Getpid() {
			_ = syscall.Kill(p, syscall.SIGKILL)
		}
	}
	return feature.Done("Prozess beendet.")
}

func childrenOf(pid int) []int {
	parents := map[int][]int{}
	for _, line := range tool.OutputLines(10*time.Second, "ps", "-ax", "-o", "pid=", "-o", "ppid=") {
		if f := strings.Fields(line); len(f) == 2 {
			parent := tool.Int(f[1])
			parents[parent] = append(parents[parent], tool.Int(f[0]))
		}
	}
	if len(parents) == 0 { // ps von BusyBox kennt die Angaben nicht
		files, _ := filepath.Glob("/proc/[0-9]*/stat")
		for _, file := range files {
			text := tool.ReadText(file)
			if end := strings.LastIndexByte(text, ')'); end > 0 {
				if f := strings.Fields(text[end+1:]); len(f) > 1 {
					id, _ := strconv.Atoi(filepath.Base(filepath.Dir(file)))
					parents[tool.Int(f[1])] = append(parents[tool.Int(f[1])], id)
				}
			}
		}
	}
	var list []int
	var walk func(int, int)
	walk = func(p, depth int) {
		for _, c := range parents[p] {
			if depth < 32 && c != pid {
				walk(c, depth+1)
				list = append(list, c)
			}
		}
	}
	walk(pid, 0)
	return list
}

// ---- Bereiche ----

func systemAction(kind string) feature.Result {
	result := map[string]json.RawMessage{}
	var last error
	var partial []string
	for _, area := range areas() {
		if kind != "" && area.kind != kind {
			continue
		}
		parts.Forget(area.kind) // live heißt frisch, nicht aus dem Zwischenspeicher
		text, err := area.json()
		if err != nil {
			last = err
		}
		if raw := json.RawMessage(text); json.Valid(raw) {
			result[area.kind] = raw
		} else if text != "" { // gepackt
			result[area.kind], _ = json.Marshal(text)
		}
		if err != nil && result[area.kind] != nil {
			partial = append(partial, area.kind)
		}
	}
	if len(result) == 0 {
		if last != nil {
			return feature.Failed(last.Error())
		}
		return feature.Failed("Das gibt es auf diesem Gerät nicht.")
	}
	answer := feature.Answer("", result)
	answer.Partial = partial
	return answer
}

// ---- Ordner zur Auswahl ----

func listFolders(path string) feature.Result {
	if path = strings.TrimSpace(path); path == "" {
		path = "/"
	}
	if !filepath.IsAbs(path) || strings.HasPrefix(path, "//") || strings.ContainsRune(path, 0) {
		return feature.Failed("Diesen Pfad gibt es auf dem Gerät nicht.")
	}
	path = filepath.Clean(path)
	entries, err := os.ReadDir(path)
	if errors.Is(err, os.ErrNotExist) {
		return feature.Failed("Diesen Ordner gibt es auf dem Gerät nicht.")
	}
	if err != nil {
		return feature.Failed("Der Ordner lässt sich nicht lesen: " + err.Error())
	}
	type folder struct {
		Name   string  `json:"name"`
		Path   string  `json:"path"`
		Hidden bool    `json:"hidden"`
		Label  *string `json:"label"`
	}
	list := []folder{}
	for _, e := range entries {
		if e.IsDir() {
			list = append(list, folder{Name: tool.Clean(e.Name()), Path: filepath.Join(path, e.Name()), Hidden: strings.HasPrefix(e.Name(), ".")})
		}
	}
	more := len(list) > 2000
	list = list[:min(len(list), 2000)]
	sort.Slice(list, func(a, b int) bool { return strings.ToLower(list[a].Name) < strings.ToLower(list[b].Name) })
	var parent *string
	if path != "/" {
		parent = tool.Ptr(filepath.Dir(path))
	}
	return feature.Answer("", map[string]any{"path": path, "parent": parent, "folders": list, "more": more})
}

// ---- Agent ----

func (a *agent) restartAction() feature.Result {
	go func() {
		time.Sleep(time.Second)
		a.reexec.Store(true)
		a.leave()
	}()
	return feature.Done("Der Agent startet neu.")
}

var guid = regexp.MustCompile(`^[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$`)

// rejoin führt auf Wunsch des Administrators den früheren Eintrag dieses Geräts weiter.
func (a *agent) rejoin(args map[string]string) feature.Result {
	state := a.cfg.loadState()
	if state == nil || !guid.MatchString(args["id"]) || args["secret"] == "" {
		return feature.Failed("Der Auftrag ist unvollständig.")
	}
	state.AgentID, state.AgentSecret = args["id"], args["secret"]
	if err := a.cfg.saveState(state); err != nil {
		return feature.Failed("Die Zugangsdaten ließen sich nicht speichern: " + err.Error())
	}
	// Der Server trennt den bisherigen Eintrag selbst, oft noch vor dem Agent.
	a.reset.Store(true)
	go func() {
		time.Sleep(time.Second)
		if h := a.current(); h != nil {
			h.fail(errors.New("neue Zugangsdaten"))
		}
	}()
	return feature.Done("Der Agent verbindet sich neu.")
}

// ---- Öffentliche IP ----

// reportPublicIP fragt nur, wenn der Server darum bittet, dieselben Dienste wie der .NET-Agent.
func (a *agent) reportPublicIP() {
	dialer := &net.Dialer{Timeout: 6 * time.Second}
	client := &http.Client{Timeout: 6 * time.Second, Transport: &http.Transport{DialContext: func(ctx context.Context, _, address string) (net.Conn, error) {
		return dialer.DialContext(ctx, "tcp4", address)
	}}}
	defer client.CloseIdleConnections()
	for _, url := range []string{"https://ident.me/", "https://api.ipify.org/", "https://icanhazip.com/"} {
		response, err := client.Get(url)
		if err != nil {
			continue
		}
		data, _ := io.ReadAll(io.LimitReader(response.Body, 1024))
		response.Body.Close()
		if ip := net.ParseIP(strings.TrimSpace(string(data))); response.StatusCode == http.StatusOK && ip.To4() != nil {
			if h := a.current(); h != nil {
				_ = h.invoke(nil, "ReportPublicIp", ip.String())
			}
			return
		}
	}
	logs.Info("Verbindung", "Öffentliche IP nicht ermittelt, kein Dienst hat geantwortet")
}
