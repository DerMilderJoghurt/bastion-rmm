package main

import (
	"crypto/ed25519"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"net/http"
	"net/http/httptest"
	"testing"
)

func TestNewServerCertificate(t *testing.T) {
	public, private, _ := ed25519.GenerateKey(nil)
	_, foreign, _ := ed25519.GenerateKey(nil)
	sum, key := "ab", private
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-Bastion-Agent-Secret") != "" {
			t.Error("Das Geheimnis darf hier nicht mitgehen")
		}
		_, _ = w.Write([]byte(base64.StdEncoding.EncodeToString(ed25519.Sign(key, []byte("bastion-server-certificate:v1\n"+r.URL.Query().Get("nonce")+"\n"+sum)))))
	}))
	defer server.Close()
	hash := sha256.Sum256(server.Certificate().Raw)
	own := hex.EncodeToString(hash[:])
	text := base64.StdEncoding.EncodeToString(public)
	c := &config{dir: t.TempDir(), ServerCertificateThumbprint: "cd"}
	a := newAgent(c)
	state := &agentState{AgentID: "id", AgentSecret: "geheim", ServerURL: server.URL, UpdatePublicKey: &text}
	if err := c.saveState(state); err != nil {
		t.Fatal(err)
	}
	try := func(c *config) bool {
		response, err := c.client().Get(server.URL)
		if err == nil {
			response.Body.Close()
		}
		return err == nil
	}
	if try(c) || !c.refused.Load() {
		t.Fatal("unbekanntes Zertifikat angenommen")
	}
	if c.proveCertificate(t.Context(), server.URL) {
		t.Error("Die Unterschrift gilt für ein anderes Zertifikat")
	}
	sum, key = own, foreign
	if c.proveCertificate(t.Context(), server.URL) || try(c) {
		t.Error("Ein fremder Server kann das nicht zeigen")
	}
	key = private
	a.missed(t.Context(), state, state)
	if !try(c) || c.pinned() != own {
		t.Error("Der eigene Server darf sein Zertifikat wechseln")
	}
	// Nach einem Neustart gilt es weiter.
	if again := (&config{dir: c.dir, ServerCertificateThumbprint: "cd"}); !try(again) {
		t.Error("nicht gemerkt")
	}
}
