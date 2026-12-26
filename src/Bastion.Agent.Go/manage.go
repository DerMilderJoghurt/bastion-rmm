package main

import (
	"bufio"
	"bytes"
	"compress/gzip"
	"context"
	_ "embed"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"regexp"
	"strings"
	"syscall"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

// OPNsense ändern. Die Arbeit macht opnsense.php mit den eigenen Klassen der Firewall, der Agent passt auf:
//
//   - Vor jeder Änderung sichert er die config.xml.
//   - Danach baut er eine neue Verbindung zum Server auf. Gelingt das nicht, spielt er die Sicherung wieder ein.
//   - Auf Wunsch bleibt die Änderung nur, wenn sie jemand rechtzeitig bestätigt.
//
// Das alles läuft in einem eigenen Prozess (opn-change), damit es auch zu Ende geht, wenn der Agent dabei endet.
// Was gelesen und geändert wird, sagt der Server, hier steht nichts über einzelne Bereiche.

//go:embed opnsense.php
var opnHelper []byte

const (
	opnMark      = "@bastion "
	opnReadLimit = 40 * time.Second
	opnStepLimit = 3 * time.Minute
	opnDeadline  = 5 * time.Minute  // so lange darf eine Änderung unbestätigt bleiben
	opnPatience  = 90 * time.Second // so lange darf der Server danach weg sein
	opnAnswer    = 36 * time.Second // länger wartet der Auftrag nicht, danach fragt der Server nach
	opnReloadAll = "/usr/local/etc/rc.reload_all"
	opnLoader    = "/usr/local/opnsense/mvc/script/load_phalcon.php"
	opnBase      = "/usr/local/opnsense/mvc/app/library/OPNsense/Mvc/Controller.php" // gibt es seit 24.7
)

func manageable() bool {
	return system() == "opnsense" && tool.Exists(opnLoader) && tool.Exists(opnBase)
}

// opnPlan ist der Auftrag des Servers. Die Schritte versteht nur opnsense.php.
type opnPlan struct {
	ID      string            `json:"id"`
	By      string            `json:"by"`
	Label   string            `json:"label"`
	Confirm bool              `json:"confirm"`
	Steps   []json.RawMessage `json:"steps"`
	Apply   []json.RawMessage `json:"apply"`
	Config  string            `json:"config"` // ganze config.xml, gepackt, statt einzelner Schritte
}

// opnState steht im Datenordner und ist zugleich die Antwort an den Server.
type opnState struct {
	ID       string            `json:"id"`
	By       string            `json:"by"`
	Label    string            `json:"label"`
	State    string            `json:"state"`  // running, waiting, done, failed, undone, broken
	Phase    string            `json:"phase"`  // check, save, apply, probe, undo
	Reason   string            `json:"reason"` // warum es nicht geklappt hat: offline, backup, refused, unreachable, asked, late, restore, aborted
	Detail   string            `json:"detail"`
	Results  []json.RawMessage `json:"results"`
	Begun    time.Time         `json:"begunUtc"`
	Deadline *time.Time        `json:"deadlineUtc"`
	Ended    *time.Time        `json:"endedUtc"`
	Saved    bool              `json:"saved"`
	Confirm  bool              `json:"confirm"`
	Before   string            `json:"before"` // Prüfsumme der config.xml davor
	After    string            `json:"after"`

	Full  bool              `json:"-"`
	Apply []json.RawMessage `json:"-"`
	Pid   int               `json:"-"`
}

// opnFile hebt zusätzlich auf, was der Server nicht braucht.
type opnFile struct {
	opnState
	Full  bool              `json:"full"`
	Apply []json.RawMessage `json:"apply"`
	Pid   int               `json:"pid"`
}

func (s *opnState) over() bool { return s.State != "running" && s.State != "waiting" }

// opnManager kennt nur seine Umgebung über Funktionen, so lässt er sich ohne Firewall prüfen.
type opnManager struct {
	dir      string
	config   string
	helper   func(ctx context.Context, step any) ([]json.RawMessage, error)
	probe    func() error
	reload   func()
	pause    func(time.Duration)
	patience time.Duration
	deadline time.Duration
}

func newOpnManager(c *config) *opnManager {
	m := &opnManager{dir: c.path("opnsense"), config: firewallConfig, pause: time.Sleep, patience: opnPatience, deadline: opnDeadline}
	m.helper = m.php
	m.probe = func() error { return tryConnection(c) }
	m.reload = func() {
		ctx, stop := context.WithTimeout(context.Background(), 6*time.Minute)
		defer stop()
		if _, err := tool.OutputContext(ctx, opnReloadAll); err != nil {
			logs.Warn("OPNsense", "Neu laden aller Dienste: %v", err)
		}
	}
	return m
}

func (m *opnManager) file(name string) string { return filepath.Join(m.dir, name) }

func (m *opnManager) load() *opnState {
	f := readJSON[opnFile](m.file("change.json"))
	if f == nil {
		return nil
	}
	s := f.opnState
	s.Full, s.Apply, s.Pid = f.Full, f.Apply, f.Pid
	return &s
}

func (m *opnManager) store(s *opnState) {
	if err := writeJSON(m.file("change.json"), opnFile{*s, s.Full, s.Apply, s.Pid}); err != nil {
		logs.Error("OPNsense", "Der Stand der Änderung ließ sich nicht speichern: %v", err)
	}
}

// ---- opnsense.php ----

func (m *opnManager) php(ctx context.Context, step any) ([]json.RawMessage, error) {
	program, err := exec.LookPath("php")
	if err != nil {
		if program = "/usr/local/bin/php"; !tool.Exists(program) {
			return nil, errors.New("Auf der Firewall fehlt PHP.")
		}
	}
	input, err := json.Marshal(step)
	if err != nil {
		return nil, err
	}
	if err := os.MkdirAll(m.dir, 0o700); err != nil {
		return nil, err
	}
	script := m.file("helper.php")
	if old, err := os.ReadFile(script); err != nil || !bytes.Equal(old, opnHelper) {
		if err := writeFile(script, opnHelper, 0o600); err != nil {
			return nil, err
		}
	}
	cmd := exec.CommandContext(ctx, program, "-d", "display_errors=stderr", "-d", "memory_limit=768M", script)
	cmd.Dir = "/tmp"
	cmd.Stdin = bytes.NewReader(input)
	var output, problems bytes.Buffer
	cmd.Stdout, cmd.Stderr = &output, &problems
	err = cmd.Run()
	lines := opnLines(&output)
	if len(lines) == 0 {
		if ctx.Err() != nil {
			return nil, errors.New("Die OPNsense hat nicht rechtzeitig geantwortet.")
		}
		if text := logs.Mask(tool.LastLine(problems.String())); text != "" {
			return nil, errors.New("Die OPNsense meldet einen Fehler: " + tool.Clip(tool.Clean(text), 400))
		}
		if err != nil {
			return nil, fmt.Errorf("Die OPNsense meldet einen Fehler: %w", err)
		}
		return nil, errors.New("Die OPNsense hat nichts geantwortet.")
	}
	return lines, nil
}

func opnLines(r io.Reader) []json.RawMessage {
	var list []json.RawMessage
	in := bufio.NewReader(r)
	for {
		line, err := in.ReadString('\n')
		if text, ok := strings.CutPrefix(line, opnMark); ok && json.Valid([]byte(text)) {
			list = append(list, json.RawMessage(strings.TrimSpace(strings.ReplaceAll(text, `\u0000`, ""))))
		}
		if err != nil {
			return list
		}
	}
}

func (a *agent) opnAction(r feature.Request) feature.Result {
	if !manageable() {
		return feature.Failed("Das geht nur bei einer OPNsense ab Version 24.7.")
	}
	switch r.Kind {
	case "opn.change":
		return a.opnChange(r)
	case "opn.guard":
		return a.opnGuard(r)
	}
	return a.opnRead(context.Background(), r)
}

// ---- Lesen ----

// opnRead liest Bereiche und ruft Aktionen auf, die an den Einstellungen nichts ändern, z. B. Gutscheine anlegen.

func (a *agent) opnRead(ctx context.Context, r feature.Request) feature.Result {
	var plan map[string]any
	if json.Unmarshal([]byte(r.Args["plan"]), &plan) != nil {
		return feature.Failed("Der Auftrag ist unvollständig.")
	}
	plan["do"] = "read"
	if _, named := plan["by"]; !named {
		plan["by"] = r.RequestedBy
	}
	ctx, stop := context.WithTimeout(ctx, opnReadLimit)
	defer stop()
	lines, err := newOpnManager(a.cfg).helper(ctx, plan)
	if err != nil {
		return feature.Failed(err.Error())
	}
	parts := map[string]json.RawMessage{}
	for _, line := range lines {
		var head struct {
			Key   string `json:"key"`
			Error string `json:"error"`
		}
		if json.Unmarshal(line, &head) == nil && head.Key != "" {
			parts[head.Key] = line
		} else if head.Error != "" {
			return feature.Failed("Die OPNsense meldet einen Fehler: " + tool.Clip(head.Error, 400))
		}
	}
	data, err := json.Marshal(map[string]any{"version": opnsenseProduct().Version, "series": opnsenseProduct().Series, "parts": parts})
	if err != nil {
		return feature.Failed(err.Error())
	}
	return feature.Result{Ok: true, Output: tool.Ptr(base64.StdEncoding.EncodeToString(logs.Gzip(data)))}
}

// ---- Ändern ----

var opnID = regexp.MustCompile(`^[0-9a-f-]{8,40}$`)

func (a *agent) opnChange(r feature.Request) feature.Result {
	var plan opnPlan
	if json.Unmarshal([]byte(r.Args["plan"]), &plan) != nil || !opnID.MatchString(plan.ID) || len(plan.Steps) == 0 && plan.Config == "" {
		return feature.Failed("Der Auftrag ist unvollständig.")
	}
	m := newOpnManager(a.cfg)
	if s := m.load(); s != nil && !s.over() {
		if s.ID == plan.ID {
			return m.wait(plan.ID, opnAnswer)
		}
		return feature.Failed("An der Firewall läuft gerade schon eine Änderung von " + tool.FirstOf(s.By, "jemand anderem") + ".")
	}
	if err := m.begin(plan); err != nil {
		return feature.Failed("Die Änderung ließ sich nicht vorbereiten: " + err.Error())
	}
	if err := detached(a.cfg, a.cfg.program(), "opn-change"); err != nil {
		s := m.load()
		m.end(s, "failed", "backup", err.Error())
		return feature.Failed("Die Änderung ließ sich nicht starten: " + err.Error())
	}
	return m.wait(plan.ID, opnAnswer)
}

func (m *opnManager) begin(plan opnPlan) error {
	if err := os.MkdirAll(m.dir, 0o700); err != nil {
		return err
	}
	for _, name := range []string{"keep", "undo", "restore.xml"} {
		os.Remove(m.file(name))
	}
	if plan.Config != "" {
		data, err := unpack(plan.Config)
		if err != nil {
			return err
		}
		root, err := parseXML(bytes.NewReader(data))
		if err != nil || root.name != "opnsense" || len(root.all("interfaces")) == 0 {
			return errors.New("Das ist keine Sicherung einer OPNsense.")
		}
		if err := writeFile(m.file("restore.xml"), data, 0o600); err != nil {
			return err
		}
		plan.Config = ""
	}
	if err := writeJSON(m.file("plan.json"), plan); err != nil {
		return err
	}
	return writeJSON(m.file("change.json"), opnFile{opnState: opnState{ID: plan.ID, By: plan.By, Label: plan.Label, Confirm: plan.Confirm, State: "running", Phase: "check", Begun: time.Now().UTC()},
		Apply: plan.Apply, Full: tool.Exists(m.file("restore.xml"))})
}

const maxConfig = 32 << 20

func (m *opnManager) wait(id string, limit time.Duration) feature.Result {
	end := time.Now().Add(limit)
	for {
		s := m.load()
		if s == nil || s.ID != id {
			return feature.Failed("Diese Änderung kennt der Agent nicht mehr.")
		}
		if s.State != "running" || time.Now().After(end) {
			return feature.Answer("", s)
		}
		time.Sleep(300 * time.Millisecond)
	}
}

// opnGuard: „state“ fragt nach, „keep“ behält die Änderung, „undo“ nimmt sie zurück.
func (a *agent) opnGuard(r feature.Request) feature.Result {
	m := newOpnManager(a.cfg)
	s := m.load()
	if s == nil || r.Args["id"] != "" && s.ID != r.Args["id"] {
		return feature.Failed("Diese Änderung kennt der Agent nicht mehr.")
	}
	switch op := r.Args["op"]; op {
	case "keep", "undo":
		if s.State != "waiting" {
			break
		}
		if err := writeFile(m.file(op), []byte(s.ID), 0o600); err != nil {
			return feature.Failed(err.Error())
		}
		for range 60 {
			if s = m.load(); s == nil || s.State != "waiting" {
				break
			}
			time.Sleep(200 * time.Millisecond)
		}
		return m.wait(r.Args["id"], opnAnswer-12*time.Second)
	}
	return feature.Answer("", s)
}

// ---- Der eigene Prozess ----

func opnChangeCommand(c *config) int {
	c.openLog(true)
	m := newOpnManager(c)
	s := m.load()
	if s == nil || s.over() || s.Pid != 0 && s.Pid != os.Getpid() && isAgentProcess(s.Pid) {
		return 0
	}
	leaveGroup()
	ignoreStops()
	resumed := s.Pid != 0
	s.Pid = os.Getpid()
	m.store(s)
	m.work(s, resumed)
	logs.Info("OPNsense", "Änderung „%s“ von %s: %s %s", s.Label, s.By, s.State, s.Reason)
	return 0
}

// opnResume führt eine Änderung zu Ende, deren Prozess nicht mehr läuft, z. B. nach einem Neustart der Firewall.
func (a *agent) opnResume() {
	if system() != "opnsense" {
		return
	}
	s := newOpnManager(a.cfg).load()
	if s == nil || s.over() || s.Pid != 0 && isAgentProcess(s.Pid) || time.Since(s.Begun) < 10*time.Second && s.Pid == 0 {
		return
	}
	logs.Warn("OPNsense", "Eine Änderung vom %s war nicht zu Ende geführt und wird jetzt geprüft", s.Begun.Local().Format("02.01.2006 15:04"))
	if err := detached(a.cfg, a.cfg.program(), "opn-change"); err != nil {
		logs.Error("OPNsense", "Die Prüfung ließ sich nicht starten: %v", err)
	}
}

func (m *opnManager) end(s *opnState, state, reason, detail string) {
	now := time.Now().UTC()
	s.State, s.Reason, s.Detail, s.Ended, s.Deadline, s.Phase, s.Pid = state, reason, tool.Clip(tool.Clean(detail), 600), &now, nil, "", 0
	m.store(s)
	for _, name := range []string{"plan.json", "keep", "undo", "restore.xml"} {
		os.Remove(m.file(name))
	}
	// Die Sicherung enthält Kennwörter und liegt nur so lange hier, wie sie gebraucht wird. Ging das Zurücknehmen schief, bleibt sie.
	if state != "broken" {
		os.Remove(m.file("before.xml"))
	}
}

func (m *opnManager) work(s *opnState, resumed bool) {
	if resumed && s.Phase != "check" {
		if s.Phase == "undo" || s.Phase == "save" || !tool.Exists(m.file("before.xml")) {
			m.undo(s, tool.FirstOf(s.Reason, "aborted"), s.Detail)
			return
		}
		m.settle(s)
		return
	}
	if err := m.probe(); err != nil {
		m.end(s, "failed", "offline", err.Error())
		return
	}
	before, err := os.ReadFile(m.config)
	if err == nil {
		_, err = parseXML(bytes.NewReader(before))
	}
	if err == nil {
		err = writeFile(m.file("before.xml"), before, 0o600)
	}
	if err != nil {
		m.end(s, "failed", "backup", err.Error())
		return
	}
	s.Before, s.Phase = sha(before), "save"
	m.store(s)
	if !m.save(s) {
		return
	}
	if after, err := os.ReadFile(m.config); err == nil {
		s.After = sha(after)
	}
	deadline := time.Now().Add(m.deadline).UTC()
	s.Saved, s.Phase, s.Deadline = true, "apply", &deadline
	m.store(s)
	m.apply(s)
	m.settle(s)
}

// save führt die Schritte nacheinander aus. Lehnt die Firewall einen ab, gilt keiner davon.
func (m *opnManager) save(s *opnState) bool {
	steps := []json.RawMessage{}
	if s.Full {
		step, _ := json.Marshal(map[string]string{"do": "restore", "file": m.file("restore.xml")})
		steps = append(steps, step)
	} else if plan := readJSON[opnPlan](m.file("plan.json")); plan != nil {
		steps = plan.Steps
	}
	os.Remove(m.file("plan.json"))
	for i, step := range steps {
		line, detail := m.step(s, step)
		if detail == "" {
			s.Results = append(s.Results, line)
			m.store(s)
			continue
		}
		if line != nil {
			s.Results = append(s.Results, line)
		}
		if i > 0 || s.Full {
			if err := m.restore(s); err != nil {
				m.end(s, "broken", "restore", detail+" / "+err.Error())
				return false
			}
		}
		m.end(s, "failed", "refused", strings.TrimPrefix(detail, "-"))
		return false
	}
	return true
}

// step liefert die Antwort und bei einem Fehler den Grund, „-“ ohne Grund.
func (m *opnManager) step(s *opnState, step json.RawMessage) (json.RawMessage, string) {
	full := map[string]any{}
	if err := json.Unmarshal(step, &full); err != nil {
		return nil, err.Error()
	}
	full["by"], full["label"] = s.By, s.Label
	ctx, stop := context.WithTimeout(context.Background(), opnStepLimit)
	defer stop()
	lines, err := m.helper(ctx, full)
	if err != nil {
		return nil, err.Error()
	}
	line := lines[len(lines)-1]
	var answer struct {
		Ok    bool   `json:"ok"`
		Error string `json:"error"`
		Crash string `json:"crash"`
	}
	if err := json.Unmarshal(line, &answer); err != nil {
		return nil, err.Error()
	}
	if answer.Crash != "" {
		logs.Error("OPNsense", "%s: %s", answer.Crash, logs.Mask(answer.Error))
	}
	if answer.Ok {
		return line, ""
	}
	return line, tool.FirstOf(answer.Error, "-")
}

func (m *opnManager) apply(s *opnState) {
	for _, step := range s.Apply {
		if line, detail := m.step(s, step); detail != "" {
			logs.Warn("OPNsense", "Übernehmen gescheitert: %s", detail)
			s.Detail = tool.Clip(strings.TrimPrefix(detail, "-"), 600)
			if line != nil {
				s.Results = append(s.Results, line)
			}
			m.store(s)
		}
	}
	if s.Full {
		m.reload()
	}
}

// settle entscheidet, ob die Änderung bleibt.
func (m *opnManager) settle(s *opnState) {
	s.Phase = "probe"
	m.store(s)
	if err := m.reachable(m.patience); err != nil {
		m.undo(s, "unreachable", err.Error())
		return
	}
	if !s.Confirm {
		m.end(s, "done", "", s.Detail)
		return
	}
	s.State = "waiting"
	m.store(s)
	for {
		switch {
		case m.asked("keep", s.ID):
			m.end(s, "done", "", s.Detail)
			return
		case m.asked("undo", s.ID):
			m.undo(s, "asked", "")
			return
		case s.Deadline == nil || time.Now().After(*s.Deadline):
			m.undo(s, "late", "")
			return
		}
		m.pause(500 * time.Millisecond)
	}
}

func (m *opnManager) asked(name, id string) bool {
	data, err := os.ReadFile(m.file(name))
	return err == nil && string(data) == id
}

func (m *opnManager) reachable(limit time.Duration) (err error) {
	end := time.Now().Add(limit)
	for {
		m.pause(2 * time.Second)
		if err = m.probe(); err == nil || time.Now().After(end) {
			return err
		}
		logs.Info("OPNsense", "Der Server ist nach der Änderung noch nicht erreichbar: %v", err)
		m.pause(3 * time.Second)
	}
}

func (m *opnManager) restore(s *opnState) error {
	file := m.file("before.xml")
	if data, err := os.ReadFile(file); err != nil {
		return err
	} else if s.Before != "" && sha(data) != s.Before {
		return errors.New("Die Sicherung ist beschädigt.")
	}
	step, _ := json.Marshal(map[string]string{"do": "restore", "file": file})
	quiet := *s
	quiet.Label = "zurückgenommen: " + s.Label
	if _, detail := m.step(&quiet, step); detail != "" {
		return errors.New(strings.TrimPrefix(detail, "-"))
	}
	return nil
}

func (m *opnManager) undo(s *opnState, reason, detail string) {
	logs.Warn("OPNsense", "Änderung „%s“ wird zurückgenommen (%s) %s", s.Label, reason, detail)
	s.State, s.Phase, s.Reason, s.Detail, s.Deadline = "running", "undo", reason, tool.Clip(tool.Clean(detail), 600), nil
	m.store(s)
	var err error
	for range 3 {
		if err = m.restore(s); err == nil {
			break
		}
		m.pause(5 * time.Second)
	}
	if err != nil {
		m.end(s, "broken", "restore", err.Error())
		return
	}
	m.apply(s)
	if reason != "asked" && reason != "late" && !s.Full && m.reachable(m.patience/3) != nil {
		// Vielleicht hing noch etwas anderes daran, dann lädt die Firewall alles neu.
		m.reload()
	}
	m.end(s, "undone", reason, detail)
}

func unpack(text string) ([]byte, error) {
	raw, err := base64.StdEncoding.DecodeString(text)
	if err != nil {
		return nil, err
	}
	z, err := gzip.NewReader(bytes.NewReader(raw))
	if err != nil {
		return nil, err
	}
	data, err := io.ReadAll(io.LimitReader(z, maxConfig+1))
	if err == nil && len(data) > maxConfig {
		err = errors.New("Die Sicherung ist zu groß.")
	}
	return data, err
}

// ignoreStops: Lädt die Firewall alle Dienste neu, beendet sie dabei auch den Agent. Dieser Prozess muss trotzdem fertig werden.
// Nicht mit signal.Ignore, das erbten alle Programme, die er startet.
func ignoreStops() {
	signal.Notify(make(chan os.Signal, 4), syscall.SIGHUP, syscall.SIGTERM, syscall.SIGINT, syscall.SIGPIPE)
}
