package main

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"os"
	"strings"
	"syscall"
	"time"

	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Ab 0.95.0 meldet das Gerät nach der Deinstallation, ob der Agent wirklich weg ist. Seine Zugangsdaten gibt es dann nicht mehr. Deshalb holt
// er sich vorher einen Beleg, der nur für diese eine Meldung gilt.

const (
	uninstalledPath = "/api/agent/uninstalled"
	removalFile     = "uninstall.json"
	// Länger braucht keine Deinstallation. Läuft der Agent danach noch, ist sie gescheitert und darf neu beginnen.
	removalPatience = 15 * time.Minute
)

// Was geblieben ist, siehe UninstallLeft in Bastion.Shared.
const (
	leftService = "service"
	leftProcess = "process"
	leftProgram = "program"
	leftData    = "data"
	leftStart   = "start"
	leftOther   = "other"
)

type removalTicket struct {
	AgentID   string `json:"agentId"`
	Ticket    string `json:"ticket"`
	ServerURL string `json:"serverUrl"`
}

type removalLeft struct {
	Kind   string `json:"kind"`
	Detail string `json:"detail"`
}

type removalReport struct {
	AgentID string        `json:"agentId"`
	Ticket  string        `json:"ticket"`
	Ok      bool          `json:"ok"`
	Left    []removalLeft `json:"left"`
	Code    *int          `json:"code"`
	Log     *string       `json:"log"`
}

func (c *config) loadRemoval() *removalTicket {
	data, err := os.ReadFile(c.path(removalFile))
	t := &removalTicket{}
	if err != nil || json.Unmarshal(data, t) != nil || t.AgentID == "" || t.Ticket == "" || t.ServerURL == "" {
		return nil
	}
	return t
}

func (c *config) saveRemoval(t *removalTicket) error {
	data, _ := json.Marshal(t)
	return writeFile(c.path(removalFile), data, 0o600)
}

// report schickt das Ergebnis und versucht es so lange, bis der Server antwortet oder die Zeit um ist.
func (t *removalTicket) report(c *config, left []removalLeft, code *int, log []string, patience time.Duration) error {
	base, err := c.server(t.ServerURL)
	if err != nil {
		return err
	}
	r := removalReport{AgentID: t.AgentID, Ticket: t.Ticket, Ok: len(left) == 0, Left: left, Code: code}
	if text := strings.TrimSpace(strings.Join(log, "\n")); text != "" {
		r.Log = &text
	}
	body, err := json.Marshal(r)
	if err != nil {
		return err
	}
	until := time.Now().Add(patience)
	for wait := 2 * time.Second; ; wait = min(2*wait, time.Minute) {
		again, err := t.send(c, base.String()+uninstalledPath, body, min(patience, 30*time.Second))
		if err == nil || !again || time.Now().Add(wait).After(until) {
			return err
		}
		time.Sleep(wait)
	}
}

func (t *removalTicket) send(c *config, address string, body []byte, limit time.Duration) (again bool, err error) {
	ctx, stop := context.WithTimeout(context.Background(), limit)
	defer stop()
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, address, bytes.NewReader(body))
	if err != nil {
		return false, err
	}
	request.Header.Set("Content-Type", "application/json")
	response, err := c.client().Do(request)
	if err != nil {
		return true, err
	}
	defer response.Body.Close()
	_, _ = io.Copy(io.Discard, io.LimitReader(response.Body, 1<<16))
	switch response.StatusCode {
	case http.StatusOK, http.StatusNoContent:
		return false, nil
	case http.StatusNotFound, http.StatusBadRequest:
		// Der Beleg gilt nicht mehr, etwa weil jemand den Eintrag gelöscht hat.
		return false, fmt.Errorf("der Server nimmt das Ergebnis nicht an (HTTP %d)", response.StatusCode)
	}
	return true, fmt.Errorf("HTTP %d", response.StatusCode)
}

// uninstall entfernt den Agent, nachdem jemand das Gerät in Bastion entfernt hat.
func (a *agent) uninstall() {
	a.mu.Lock()
	if !a.leaving.IsZero() && time.Since(a.leaving) < removalPatience {
		a.mu.Unlock()
		return // läuft schon, der Server fragt nach einer kurzen Unterbrechung noch einmal
	}
	a.leaving = time.Now()
	h, reports := a.hub, a.info != nil && a.info.UninstallReports
	a.mu.Unlock()
	if !reports {
		a.uninstallAtOnce(h)
		return
	}
	if !a.uninstallReported(h) {
		a.mu.Lock()
		a.leaving = time.Time{}
		a.mu.Unlock()
	}
}

// uninstallAtOnce gilt für Server vor 0.98.0: Sie löschen das Gerät mit dieser Bestätigung und erwarten danach nichts mehr.
func (a *agent) uninstallAtOnce(h *hub) {
	logs.Info("Agent", "Das Gerät wurde in Bastion entfernt, der Agent deinstalliert sich")
	if h != nil {
		if err := h.invoke(nil, "ConfirmUninstall"); err != nil {
			logs.Warn("Agent", "Bestätigung an den Server gescheitert: %v", err)
		}
	}
	if err := startUninstall(a.cfg); err != nil {
		logs.Error("Agent", "Deinstallation gescheitert: %v", err)
	}
}

// uninstallReported behält die Zugangsdaten, bis die Deinstallation sie löscht: Bricht sie ab, etwa weil das Gerät ausgeschaltet wird, meldet
// sich der Agent beim nächsten Start wieder und versucht es noch einmal.
func (a *agent) uninstallReported(h *hub) (started bool) {
	if h == nil {
		return false
	}
	logs.Info("Agent", "Das Gerät wird in Bastion entfernt, der Agent deinstalliert sich")
	var ticket *removalTicket
	if err := h.invoke(&ticket, "UninstallStarted"); err != nil {
		logs.Warn("Agent", "Beginn der Deinstallation nicht gemeldet, der Agent bleibt vorerst: %v", err)
		return false
	}
	state := a.cfg.loadState()
	if ticket == nil || ticket.Ticket == "" || state == nil {
		logs.Info("Agent", "Das Entfernen ist nicht mehr angefordert, der Agent bleibt")
		return false
	}
	ticket.AgentID, ticket.ServerURL = state.AgentID, state.ServerURL
	err := a.startRemoval(ticket)
	if err == nil {
		return true
	}
	logs.Error("Agent", "Deinstallation nicht gestartet: %v", err)
	os.Remove(a.cfg.path(removalFile))
	if err := ticket.report(a.cfg, []removalLeft{{leftStart, err.Error()}}, nil, nil, 5*time.Minute); err != nil {
		logs.Warn("Agent", "Ergebnis der Deinstallation nicht gemeldet: %v", err)
	}
	return false
}

func (a *agent) startRemoval(ticket *removalTicket) error {
	c := a.cfg
	c.confirmUpdate()
	if system() == "homeassistant" {
		// Der Supervisor beendet dabei diesen Container. Bis dahin gibt es kein Skript, das danach noch etwas melden könnte.
		a.removal.Store(ticket)
		err := haRemove()
		if err != nil {
			a.removal.Store(nil)
		}
		return err
	}
	if !removesItself(c) {
		logs.Warn("Agent", "Der Agent läuft nicht als installierter Dienst. Er löscht nur die Zugangsdaten und beendet sich.")
		if err := os.Remove(c.path("state.json")); err != nil {
			return err
		}
		if err := ticket.report(c, nil, nil, nil, 30*time.Second); err != nil {
			logs.Warn("Agent", "Ergebnis der Deinstallation nicht gemeldet: %v", err)
		}
		return syscall.Kill(os.Getpid(), syscall.SIGTERM)
	}
	if err := c.saveRemoval(ticket); err != nil {
		return err
	}
	return detached(c, c.program(), "uninstall", "--yes", "--report")
}

// removed läuft beim Beenden. In Home Assistant ist das der Moment, in dem die App verschwindet.
func (a *agent) removed() {
	if ticket := a.removal.Swap(nil); ticket != nil {
		if err := ticket.report(a.cfg, nil, nil, nil, 4*time.Second); err != nil {
			logs.Warn("Agent", "Ergebnis der Deinstallation nicht gemeldet: %v", err)
		}
	}
}

// remains sieht nach, was von der Installation noch da ist, und warum.
func (p *place) remains(service *serviceSetup, pid int) (left []removalLeft, log []string) {
	if pid > 1 && isAgentProcess(pid) {
		left = append(left, removalLeft{leftProcess, fmt.Sprintf("Prozess %d", pid)})
	}
	add := func(kind, path string) {
		if !tool.Exists(path) {
			return
		}
		if kind != leftService && (kind == leftProgram || ownFolder(path)) {
			if err := os.RemoveAll(path); err != nil {
				log = append(log, err.Error())
			}
			if !tool.Exists(path) {
				return
			}
		}
		left = append(left, removalLeft{kind, path})
	}
	for _, path := range service.paths() {
		if !service.shared(path) {
			add(leftService, path)
		}
	}
	add(leftProgram, p.program)
	add(leftData, p.data)
	return left, log
}
