package main

import (
	"context"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"io"
	mathrand "math/rand/v2"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"time"

	"bastion-agent/logs"
)

// Der Server kann zwei Adressen haben und sie tauschen (ab 0.107.0). Der Agent kennt beide, nimmt die andere, wenn seine nicht geht, und zieht zur Hauptadresse um.
// Vorher muss die Gegenstelle zeigen, dass sie der eigene Server ist. Gespeichert wird eine Adresse erst, wenn die Verbindung darüber steht.

const (
	proofPath    = "/api/agent/proof"
	missesBefore = 2 // so oft muss die eigene Adresse scheitern, bevor der Agent die andere probiert
	homePause    = 30 * time.Minute
	homeSpread   = 2 * time.Minute // nicht alle Agents zugleich
	homeRetry    = 6 * time.Hour   // der Nachweis stimmt, die Verbindung kommt aber nicht zustande
	maxAddresses = 5
)

var errMoving = errors.New("Wechsel zur Hauptadresse")

// proofOf rechnet wie ServerProof.Of im Server.
func proofOf(secret, nonce, address string) string {
	key := sha256.Sum256([]byte(secret))
	mac := hmac.New(sha256.New, key[:])
	mac.Write([]byte("bastion-server\n" + strings.ToLower(nonce) + "\n" + address))
	return hex.EncodeToString(mac.Sum(nil))
}

// proves meldet, ob hinter der Adresse der Server steht, der das Geheimnis dieses Agents kennt. Das Geheimnis selbst schickt der Agent dabei nicht.
func (c *config) proves(ctx context.Context, s *agentState, address string) bool {
	return c.asks(ctx, s, address) || c.refused.Load() && c.proveCertificate(ctx, address) && c.asks(ctx, s, address)
}

func (c *config) asks(ctx context.Context, s *agentState, address string) bool {
	base, err := c.server(address)
	if err != nil {
		return false
	}
	raw := make([]byte, 32)
	rand.Read(raw)
	nonce := hex.EncodeToString(raw)
	ctx, stop := context.WithTimeout(ctx, 15*time.Second)
	defer stop()
	query := url.Values{"agent": {s.AgentID}, "nonce": {nonce}, "address": {address}}
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, base.String()+proofPath+"?"+query.Encode(), nil)
	if err != nil {
		return false
	}
	client := *c.client()
	client.CheckRedirect = func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }
	response, err := client.Do(request)
	if err != nil {
		logs.Debug("Verbindung", "Adresse %s antwortet nicht: %v", address, err)
		return false
	}
	defer response.Body.Close()
	answer, _ := io.ReadAll(io.LimitReader(response.Body, 1024))
	return response.StatusCode == http.StatusOK && hmac.Equal([]byte(strings.TrimSpace(string(answer))), []byte(proofOf(s.AgentSecret, nonce, address)))
}

// knows meldet, ob die Adresse zu dem Server gehört, bei dem dieser Agent angemeldet ist.
func (s *agentState) knows(address string) bool {
	return sameAddress(s.ServerURL, address) || slices.ContainsFunc(s.Addresses, func(a string) bool { return sameAddress(a, address) })
}

// at ist derselbe Stand mit einer anderen Adresse.
func (s *agentState) at(address string) *agentState {
	moved := *s
	moved.ServerURL = address
	return &moved
}

// learn merkt sich, welche Adressen der Server hat.
func (a *agent) learn(addresses []string) {
	state := a.cfg.loadState()
	if state == nil || len(addresses) == 0 {
		return
	}
	var list []string
	for _, address := range addresses {
		if base, err := a.cfg.server(address); err == nil && len(list) < maxAddresses {
			list = append(list, base.String())
		}
	}
	if len(list) == 0 || slices.Equal(list, state.Addresses) {
		return
	}
	state.Addresses = list
	if err := a.cfg.saveState(state); err != nil {
		logs.Warn("Verbindung", "Adressen des Servers nicht gespeichert: %v", err)
		return
	}
	logs.Info("Verbindung", "Adressen des Servers: %s", strings.Join(list, ", "))
	select {
	case a.learned <- struct{}{}:
	default:
	}
}

// target nennt den Stand, mit dem sich der Agent jetzt verbindet.
func (a *agent) target(state *agentState) *agentState {
	a.mu.Lock()
	defer a.mu.Unlock()
	next := a.next
	a.next = ""
	if next == "" {
		return state
	}
	return state.at(next)
}

func (a *agent) goTo(address string) {
	a.mu.Lock()
	a.next = address
	a.mu.Unlock()
}

// other sucht eine andere bekannte Adresse, hinter der nachweislich derselbe Server steht.
func (a *agent) other(ctx context.Context, state *agentState, not string) string {
	for _, address := range append(slices.Clone(state.Addresses), state.ServerURL) {
		if !sameAddress(address, not) && a.cfg.proves(ctx, state, address) {
			return address
		}
	}
	return ""
}

// missed zählt vergebliche Versuche und weicht nach ein paar davon auf die andere Adresse aus.
func (a *agent) missed(ctx context.Context, state, tried *agentState) {
	// Es lag am Zertifikat, und der Server zeigt, dass das neue seines ist: Dann geht der nächste Versuch.
	if a.cfg.refused.Load() && a.cfg.proveCertificate(ctx, tried.ServerURL) {
		a.goTo(tried.ServerURL)
		return
	}
	if !sameAddress(state.ServerURL, tried.ServerURL) {
		a.mu.Lock()
		a.avoid = time.Now().Add(homeRetry)
		a.mu.Unlock()
	}
	if a.misses++; a.misses < missesBefore {
		return
	}
	if address := a.other(ctx, state, tried.ServerURL); address != "" {
		logs.Info("Verbindung", "%s ist nicht erreichbar, der Agent nimmt %s", tried.ServerURL, address)
		a.goTo(address)
	}
}

// arrived merkt sich die Adresse, über die die Verbindung gerade steht.
func (a *agent) arrived(used *agentState) {
	a.misses = 0
	state := a.cfg.loadState()
	if state == nil || state.ServerURL == used.ServerURL {
		return
	}
	state.ServerURL = used.ServerURL
	if err := a.cfg.saveState(state); err != nil {
		logs.Warn("Verbindung", "Adresse des Servers nicht gespeichert: %v", err)
	}
}

// homeward bringt den Agent zur Hauptadresse, sobald sie nachweislich geht.
func (a *agent) homeward(h *hub) {
	wait := 5*time.Second + mathrand.N(homeSpread)
	for {
		timer := time.NewTimer(wait)
		select {
		case <-h.ctx.Done():
			timer.Stop()
			return
		case <-a.learned:
			timer.Stop()
			wait = time.Second + mathrand.N(homeSpread)
			continue
		case <-timer.C:
		}
		wait = homePause + mathrand.N(homeSpread)
		state := a.cfg.loadState()
		if state == nil || len(state.Addresses) == 0 || sameAddress(state.Addresses[0], state.ServerURL) {
			continue
		}
		a.mu.Lock()
		later := time.Now().Before(a.avoid)
		a.mu.Unlock()
		if later || !a.cfg.proves(h.ctx, state, state.Addresses[0]) {
			continue
		}
		logs.Info("Verbindung", "Der Agent wechselt von %s zu %s", state.ServerURL, state.Addresses[0])
		a.goTo(state.Addresses[0])
		a.reset.Store(true)
		h.cancel(errMoving)
		return
	}
}
