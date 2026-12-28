package main

import (
	"net/http"
	"net/http/httptest"
	"net/url"
	"testing"
)

// Nur wenn Bastion das Gerät ausdrücklich als gelöscht kennt, meldet sich ein vorhandener Agent neu an.
func TestForgotten(t *testing.T) {
	answer, code := "", http.StatusOK
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost || r.URL.Path != reinstallPath || r.Header.Get("X-Bastion-Agent-Id") != "id" || r.Header.Get("X-Bastion-Agent-Secret") != "geheim" {
			t.Errorf("unerwartete Anfrage %s %s", r.Method, r.URL.Path)
		}
		w.WriteHeader(code)
		_, _ = w.Write([]byte(answer))
	}))
	defer server.Close()
	base, _ := url.Parse(server.URL)
	state := &agentState{AgentID: "id", AgentSecret: "geheim", ServerURL: server.URL}
	for _, c := range []struct {
		answer string
		code   int
		gone   bool
		fails  bool
	}{{"removed", 200, true, false}, {"unknown", 200, false, false}, {"busy", 200, false, true}, {"removed", 404, false, false}, {"<html>", 200, false, false}} {
		answer, code = c.answer, c.code
		if gone, err := forgotten(state, base, ""); gone != c.gone || (err != nil) != c.fails {
			t.Errorf("%q (%d): %v, %v", c.answer, c.code, gone, err)
		}
	}
	server.Close()
	if gone, err := forgotten(state, base, ""); gone || err != nil {
		t.Errorf("ohne Server: %v, %v", gone, err)
	}
}
