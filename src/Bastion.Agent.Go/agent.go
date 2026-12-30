package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"math/rand/v2"
	"net/http"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

const (
	hubPath       = "/hubs/agent"
	trialPath     = "/hubs/agent-trial"
	registerPath  = "/api/agent/register"
	reinstallPath = "/api/agent/reinstall"
)

// agent hält die Verbindung zum Server und verteilt dessen Aufträge.
type agent struct {
	cfg      *config
	updater  *updater
	channels *channelHost
	reexec   atomic.Bool // nach dem Ende neu starten statt beenden
	leave    context.CancelFunc
	stopped  context.Context // endet mit dem Agent

	mu      sync.Mutex
	hub     *hub
	info    *serverInfo
	power   string // selbst ausgelöst: restart oder shutdown
	reports chan string
	minutes atomic.Int64
	reset   atomic.Bool                   // gleich neu verbinden, ohne Pause
	beats   atomic.Uint64                 // zählt mit, solange die Verbindung vorankommt
	leaving time.Time                     // seit wann er sich deinstalliert
	learned chan struct{}                 // der Server hat andere Adressen gemeldet
	next    string                        // Adresse für den nächsten Versuch, leer = die gespeicherte
	avoid   time.Time                     // bis dahin kein neuer Umzug, der letzte kam nicht zustande
	misses  int                           // vergebliche Versuche hintereinander
	removal atomic.Pointer[removalTicket] // Home Assistant entfernt die App gerade
}

func newAgent(cfg *config) *agent {
	a := &agent{cfg: cfg, reports: make(chan string, 4), learned: make(chan struct{}, 1)}
	a.minutes.Store(60)
	a.updater = newUpdater(cfg, a)
	a.channels = &channelHost{agent: a}
	return a
}

func (a *agent) current() *hub {
	a.mu.Lock()
	defer a.mu.Unlock()
	return a.hub
}

func (a *agent) run(ctx context.Context) {
	ctx, a.leave = context.WithCancel(ctx)
	defer a.leave()
	a.stopped = ctx
	feature.Start(ctx, a)
	go a.opnResume()
	pkgUpdates.done = func() { a.wantInventory(reasonUpdates) }
	go a.inventories(ctx)
	delays := []time.Duration{2, 5, 15, 30, 60}
	attempt := 0
	for ctx.Err() == nil {
		a.beats.Add(1)
		connected, err := a.connect(ctx)
		if ctx.Err() != nil {
			return
		}
		if connected {
			attempt = 0
		}
		if a.reset.Swap(false) {
			attempt = 0
		} else if err != nil {
			// install.sh sucht diesen Text und den des abgelehnten Tokens im Log.
			logs.Warn("Verbindung", "Verbindung fehlgeschlagen: %v", err)
		}
		pause := delays[min(attempt, len(delays)-1)]*time.Second + time.Duration(rand.IntN(3000))*time.Millisecond
		attempt++
		if !sleep(ctx, pause) {
			return
		}
	}
}

// sleep wartet und meldet false, wenn vorher Schluss ist.
func sleep(ctx context.Context, d time.Duration) bool {
	t := time.NewTimer(d)
	defer t.Stop()
	select {
	case <-ctx.Done():
		return false
	case <-t.C:
		return true
	}
}

// connect meldet das Gerät bei Bedarf an und hält die Verbindung, bis sie endet.
func (a *agent) connect(ctx context.Context) (connected bool, err error) {
	state := a.cfg.loadState()
	if state == nil {
		if state, err = register(ctx, a.cfg, a.cfg.ServerURL); err != nil {
			return false, fmt.Errorf("Anmeldung am Server gescheitert: %w", err)
		}
	}
	a.beats.Add(1)
	saved := state
	state = a.target(saved)
	h, err := dialHub(ctx, a.cfg, state, hubPath, a.handle)
	if errors.Is(err, errRejected) {
		// Antwortet unter der anderen Adresse der eigene Server, stimmt mit dieser hier etwas nicht. Die Zugangsdaten bleiben dann.
		if address := a.other(ctx, saved, state.ServerURL); address != "" {
			a.goTo(address)
			return false, fmt.Errorf("unter %s: %w, der Agent nimmt %s", state.ServerURL, err, address)
		}
		if a.cfg.EnrollmentToken == "" {
			return false, err
		}
		logs.Warn("Verbindung", "%v, das Gerät meldet sich neu an", err)
		// Der Server erkennt das Gerät an den alten Zugangsdaten wieder, wenn es sie noch gibt.
		if _, err = register(ctx, a.cfg, state.ServerURL); err == nil {
			a.reset.Store(true)
		}
		return false, err
	}
	if err != nil {
		a.missed(ctx, saved, state)
		return false, fmt.Errorf("Server nicht erreichbar: %w", err)
	}
	defer h.close()
	a.arrived(state)
	a.mu.Lock()
	a.hub = h
	a.mu.Unlock()
	defer func() {
		a.mu.Lock()
		a.hub, a.info = nil, nil
		a.mu.Unlock()
	}()
	logs.Info("Verbindung", "Mit %s verbunden", state.ServerURL)
	logs.Resolve("Verbindung") // steht die Verbindung, sind frühere Verbindungsfehler erledigt
	a.beats.Add(1)
	if err := h.invoke(nil, "Heartbeat", heartbeat()); err != nil {
		return false, err
	}
	a.beats.Add(1)
	a.updater.connected()
	a.wantInventory(reasonConnect)
	go a.uploadLog(h)
	go a.homeward(h)
	feature.Connected(h.ctx, a)

	beat := time.NewTicker(30 * time.Second)
	defer beat.Stop()
	for {
		select {
		case <-ctx.Done():
			return true, nil
		case <-h.ctx.Done():
			return true, fmt.Errorf("Verbindung getrennt: %w", context.Cause(h.ctx))
		case <-beat.C:
			_ = h.send("Heartbeat", heartbeat())
			a.beats.Add(1)
		}
	}
}

func heartbeat() map[string]any {
	return map[string]any{"agentTimeUtc": time.Now().UTC(), "uptime": timeSpan(uptime())}
}

// timeSpan schreibt eine Dauer so, wie .NET sie liest: Tage.Stunden:Minuten:Sekunden.
func timeSpan(d time.Duration) string {
	s := int64(max(d, 0) / time.Second)
	return fmt.Sprintf("%d.%02d:%02d:%02d", s/86400, s/3600%24, s/60%60, s%60)
}

func uptime() time.Duration {
	if boot := bootTime(); !boot.IsZero() {
		return time.Since(boot)
	}
	return 0
}

// stopping meldet dem Server, ob das ganze Gerät herunterfährt. Endet nur der Agent, bleibt es still und der Server wertet ihn als nicht erreichbar.
func (a *agent) stopping() {
	h := a.current()
	if h == nil {
		return
	}
	a.mu.Lock()
	kind := a.power
	a.mu.Unlock()
	if tool.Exists(a.cfg.path(uninstallMark)) {
		kind = "removed"
	}
	if kind == "" {
		kind = shutdownKind()
	}
	if kind != "" {
		a.announce(h, kind)
	}
}

func (a *agent) announce(h *hub, kind string) {
	logs.Info("Agent", "Melde dem Server: %s", kind)
	done := make(chan error, 1)
	go func() { done <- h.invoke(nil, "ReportShutdown", kind) }()
	select {
	case <-done:
	case <-time.After(3 * time.Second):
	}
}

// ---- Anmeldung ----

func register(ctx context.Context, c *config, address string) (*agentState, error) {
	base, err := c.server(address)
	if err != nil {
		return nil, err
	}
	if c.EnrollmentToken == "" {
		return nil, errors.New("es ist kein Installations-Token hinterlegt")
	}
	host := hostName()
	body := map[string]any{"enrollmentToken": c.EnrollmentToken, "hostname": tool.Clip(host, 255), "osPlatform": osPlatform, "agentVersion": version, "protocolVersion": 1}
	old := c.loadState()
	if old != nil {
		body["previous"] = map[string]string{"agentId": old.AgentID, "agentSecret": old.AgentSecret}
	}
	data, _ := json.Marshal(body)
	ctx, stop := context.WithTimeout(ctx, time.Minute)
	defer stop()
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, base.String()+registerPath, bytes.NewReader(data))
	if err != nil {
		return nil, err
	}
	request.Header.Set("Content-Type", "application/json")
	response, err := c.client().Do(request)
	if err != nil {
		return nil, err
	}
	defer response.Body.Close()
	answer, _ := io.ReadAll(io.LimitReader(response.Body, 64*1024))
	if response.StatusCode == http.StatusUnauthorized {
		return nil, errors.New("das Enrollment-Token wurde vom Server abgelehnt")
	}
	if response.StatusCode/100 != 2 {
		return nil, fmt.Errorf("der Server antwortet mit %s", response.Status)
	}
	var ids struct{ AgentID, AgentSecret string }
	if json.Unmarshal(answer, &ids) != nil || ids.AgentID == "" || ids.AgentSecret == "" {
		return nil, errors.New("unverständliche Antwort des Servers")
	}
	s := &agentState{AgentID: ids.AgentID, AgentSecret: ids.AgentSecret, ServerURL: base.String()}
	if old != nil && old.knows(s.ServerURL) {
		s.UpdatePublicKey, s.Addresses, s.ServerCertificate = old.UpdatePublicKey, old.Addresses, old.ServerCertificate
	}
	if err := c.saveState(s); err != nil {
		return nil, fmt.Errorf("Zugangsdaten nicht gespeichert: %w", err)
	}
	logs.Info("Verbindung", "Gerät angemeldet als %s", s.AgentID)
	if c.OwnComputer {
		// Das Eintragen übernimmt das Fenster des Agents, sobald jemand am Bildschirm angemeldet ist. Es hat dafür einen Tag Zeit.
		claim, _ := json.Marshal(map[string]time.Time{"UntilUtc": time.Now().UTC().Add(24 * time.Hour)})
		if err := writeFile(c.path("own-claim.json"), claim, 0o600); err != nil {
			logs.Warn("Verbindung", "Vormerkung für den eigenen Computer nicht gespeichert: %v", err)
		}
	}
	return s, nil
}

// ---- Aufträge des Servers ----

func argument[T any](args []json.RawMessage, i int) (v T, err error) {
	if i >= len(args) {
		return v, errors.New("Angabe fehlt")
	}
	return v, json.Unmarshal(args[i], &v)
}

func (a *agent) handle(target string, args []json.RawMessage) (any, error) {
	switch target {
	case "ServerInfo":
		info, err := argument[serverInfo](args, 0)
		if err == nil {
			a.serverInfo(&info)
		}
		return nil, err
	case "RequestInventory":
		a.wantInventory(reasonRequest)
	case "OfferUpdate":
		offer, err := argument[updateOffer](args, 0)
		if err == nil {
			go a.updater.offered(offer)
		}
		return nil, err
	case "StartChannel":
		request, err := argument[channelRequest](args, 0)
		if err == nil {
			a.channels.start(request)
		}
		return nil, err
	case "RunAction":
		request, err := argument[feature.Request](args, 0)
		if err != nil {
			return nil, err
		}
		return a.runAction(request), nil
	case "FindPublicIp":
		go a.reportPublicIP()
	case "Uninstall":
		go a.uninstall()
	default:
		if run, ok := feature.FindMessage(target); ok {
			go run(a.stopped, a, args)
			break
		}
		// Alles Übrige gehört zu Funktionen, die es nur im .NET-Agent gibt.
		logs.Debug("Verbindung", "%s gibt es hier nicht", target)
	}
	return nil, nil
}

func (a *agent) serverInfo(info *serverInfo) {
	a.mu.Lock()
	a.info = info
	a.mu.Unlock()
	if info.InventoryMinutes != nil {
		a.minutes.Store(int64(min(max(*info.InventoryMinutes, 5), 1440)))
	}
	state := a.cfg.loadState()
	if state == nil || info.UpdatePublicKey == "" {
		return
	}
	switch {
	case state.UpdatePublicKey == nil:
		// Beim ersten Verbinden gemerkt. Ab dann nimmt der Agent nur noch Updates mit diesem Schlüssel an.
		state.UpdatePublicKey = &info.UpdatePublicKey
		if err := a.cfg.saveState(state); err != nil {
			logs.Warn("Update", "Update-Schlüssel nicht gespeichert: %v", err)
		}
	case *state.UpdatePublicKey != info.UpdatePublicKey:
		logs.Warn("Update", "Der Server meldet einen anderen Update-Schlüssel als gemerkt. Updates bleiben aus, bis der Agent neu installiert ist.")
		return
	}
	a.learn(info.Addresses)
}

func (a *agent) serverSyncs() bool {
	a.mu.Lock()
	defer a.mu.Unlock()
	return a.info != nil && a.info.InventorySync
}

// ---- Log an den Server ----

type logReply struct {
	On       bool    `json:"on"`
	Position *string `json:"position"`
}

func (a *agent) uploadLog(h *hub) {
	if !sleep(h.ctx, time.Duration(5+rand.IntN(40))*time.Second) {
		return
	}
	var known *logReply
	for {
		logs.TakeUrgent()
		if err := sendLog(h, &known); err != nil {
			return // die Verbindung ist weg oder der Server kennt das nicht
		}
		for since := time.Now(); time.Since(since) < 5*time.Minute; {
			if !sleep(h.ctx, 10*time.Second) {
				return
			}
			if logs.Urgent() && time.Since(since) >= 30*time.Second {
				break
			}
		}
	}
}

func sendLog(h *hub, known **logReply) error {
	if *known == nil || !(*known).On {
		*known = &logReply{}
		if err := h.invoke(*known, "StoreLog", nil); err != nil {
			return err
		}
	}
	for (*known).On {
		text, to := logs.After(tool.Value((*known).Position), logs.PartBytes)
		if len(text) == 0 {
			return nil
		}
		var answer logReply
		if err := h.invoke(&answer, "StoreLog", map[string]any{"from": (*known).Position, "to": to, "data": logs.Gzip(text)}); err != nil {
			return err
		}
		stuck := tool.Value(answer.Position) == tool.Value((*known).Position)
		*known = &answer
		if stuck || !sleep(h.ctx, 100*time.Millisecond) {
			return nil
		}
	}
	return nil
}
