//go:build unix

package bmc

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"strings"
	"sync/atomic"
	"testing"
)

// Bei einem anderen Zertifikat als bisher geht nichts an die Karte, weder über Redfish noch über die Schnittstelle älterer iLO.
func TestOtherCertificate(t *testing.T) {
	var asked atomic.Int32
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) { asked.Add(1); w.WriteHeader(http.StatusNotFound) }))
	defer server.Close()
	sum := sha256.Sum256(server.Certificate().Raw)
	shown := strings.ToUpper(hex.EncodeToString(sum[:]))
	to := netip.MustParseAddrPort(server.Listener.Addr().String())
	ask := func(json bool, certificate string) error {
		_, err := overWeb(t.Context(), to, map[string]string{"user": "bastion", "password": "geheim", "certificate": certificate}, json, true)
		return err
	}
	for _, json := range []bool{true, false} {
		err := ask(json, strings.Repeat("A", 64))
		if asked.Load() != 0 || !refused(err) {
			t.Fatalf("Redfish %v: %d Anfragen, %v", json, asked.Load(), err)
		}
		r := failed(err)
		if r.Status != Warning || r.Detail != "Zertifikat: "+shown || r.Message != "Die Karte zeigt ein anderes Zertifikat als bisher. Bastion meldet sich erst wieder an, wenn es im Check bestätigt ist." {
			t.Errorf("Redfish %v: %+v", json, r)
		}
	}
	// Beim ersten Mal und mit dem bekannten geht es weiter.
	for _, known := range []string{"", shown, strings.ToLower(shown)} {
		before := asked.Load()
		var other cardError
		if err := ask(true, known); !errors.As(err, &other) || other.certificate != "" || asked.Load() == before {
			t.Errorf("%q: %v", known, err)
		}
	}
}
