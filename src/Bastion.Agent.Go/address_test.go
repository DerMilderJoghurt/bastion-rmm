package main

import (
	"net/http"
	"net/http/httptest"
	"testing"
	"time"
)

// Dieselben Werte prüft AddressTests im Server.
func TestProof(t *testing.T) {
	if got := proofOf("geheim", "00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff00ff", "https://rmm.example.de"); got != "f8000ee5a21654edfe18cb4626ac064486582609730ae029428908ba223ce314" {
		t.Error(got)
	}
}

func proofServer(t *testing.T, secret string) (*httptest.Server, *int) {
	asked := 0
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-Bastion-Agent-Secret") != "" {
			t.Error("Das Geheimnis darf hier nicht mitgehen")
		}
		if r.URL.Path != proofPath {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		asked++
		q := r.URL.Query()
		_, _ = w.Write([]byte(proofOf(secret, q.Get("nonce"), q.Get("address"))))
	}))
	t.Cleanup(server.Close)
	return server, &asked
}

func TestAddresses(t *testing.T) {
	mine, _ := proofServer(t, "geheim")
	other, _ := proofServer(t, "anderes")
	onward := httptest.NewServer(http.RedirectHandler(mine.URL+proofPath, http.StatusFound))
	defer onward.Close()
	c := &config{dir: t.TempDir(), AllowInsecureHTTP: true}
	a := newAgent(c)
	if err := c.saveState(&agentState{AgentID: "id", AgentSecret: "geheim", ServerURL: "http://127.0.0.1:1"}); err != nil {
		t.Fatal(err)
	}
	a.learn([]string{mine.URL, "http://127.0.0.1:1", "ftp://falsch"})
	state := c.loadState()
	if len(state.Addresses) != 2 || !state.knows(mine.URL+"/") || state.knows(other.URL) || len(a.learned) != 1 {
		t.Fatalf("gemerkt: %v", state.Addresses)
	}
	ctx := t.Context()
	if !c.proves(ctx, state, mine.URL) || c.proves(ctx, state, other.URL) || c.proves(ctx, state, onward.URL) || c.proves(ctx, state, "http://127.0.0.1:1") {
		t.Error("Nur der eigene Server darf den Nachweis bestehen")
	}

	// Erst nach dem zweiten Fehlversuch nimmt der Agent die andere Adresse, gespeichert wird sie erst mit der Verbindung.
	a.missed(ctx, state, state)
	if a.target(state) != state {
		t.Error("zu früh gewechselt")
	}
	a.missed(ctx, state, state)
	next := a.target(state)
	if next.ServerURL != mine.URL || c.loadState().ServerURL == mine.URL {
		t.Errorf("Ziel %s, gespeichert %s", next.ServerURL, c.loadState().ServerURL)
	}
	if a.target(state) != state {
		t.Error("Das Ziel gilt nur für einen Versuch")
	}
	a.arrived(next)
	if s := c.loadState(); s.ServerURL != mine.URL || len(s.Addresses) != 2 || a.misses != 0 {
		t.Errorf("nach der Verbindung: %+v", s)
	}

	// Scheitert der Umzug, bleibt die alte Adresse, und es dauert bis zum nächsten Versuch.
	a.missed(ctx, state, state.at(mine.URL))
	if !a.avoid.After(time.Now().Add(time.Hour)) {
		t.Error("Der Agent würde es gleich wieder versuchen")
	}
	// Ein Server ohne Einstellung ändert nichts.
	a.learn(nil)
	if len(c.loadState().Addresses) != 2 {
		t.Error("Adressen vergessen")
	}
}
