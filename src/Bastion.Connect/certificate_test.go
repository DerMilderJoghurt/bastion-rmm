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

func TestNewCertificate(t *testing.T) {
	public, private, _ := ed25519.GenerateKey(nil)
	_, foreign, _ := ed25519.GenerateKey(nil)
	sum, key := "", private
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write([]byte(base64.StdEncoding.EncodeToString(ed25519.Sign(key, []byte("bastion-server-certificate:v1\n"+r.URL.Query().Get("nonce")+"\n"+sum)))))
	}))
	defer server.Close()
	hash := sha256.Sum256(server.Certificate().Raw)
	own := hex.EncodeToString(hash[:])
	sign := base64.StdEncoding.EncodeToString(public)
	try := func(s Server) bool {
		s.URL = server.URL
		client := http.Client{Transport: &http.Transport{TLSClientConfig: tlsConfig(s), DisableKeepAlives: true}}
		response, err := client.Get(server.URL)
		if err == nil {
			response.Body.Close()
		}
		return err == nil
	}
	sum = own
	if !try(Server{Thumbprint: own}) || try(Server{Thumbprint: "ab"}) || try(Server{}) {
		t.Error("Ohne Schlüssel zählt nur der Fingerabdruck")
	}
	if !try(Server{Thumbprint: "ab", Sign: sign}) || !try(Server{Sign: sign}) {
		t.Error("Der eigene Server darf sein Zertifikat wechseln")
	}
	sum = "ab"
	if try(Server{Thumbprint: "cd", Sign: sign}) {
		t.Error("Die Unterschrift gilt für ein anderes Zertifikat")
	}
	sum, key = own, foreign
	if try(Server{Thumbprint: "cd", Sign: sign}) {
		t.Error("Ein fremder Server kann das nicht zeigen")
	}
}
