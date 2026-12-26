//go:build unix

package checks

import (
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	crand "crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/binary"
	"math/big"
	"net"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

func TestLineReading(t *testing.T) {
	r := lineReading("192.0.2.1", []float64{10, 14, 12}, 4)
	if r.Message != "Ø 12,0 ms, Schwankung 3,0 ms, Verlust 25,0 %" || r.Values["jitter"] != 3 || r.Values["loss"] != 25 || r.Status != Ok {
		t.Errorf("%+v", r)
	}
	if r := lineReading("192.0.2.1", nil, 4); r.Status != Bad || r.Values["loss"] != 100 {
		t.Errorf("%+v", r)
	}
}

func TestExpired(t *testing.T) {
	ping := []byte{8, 0, 0, 0, 1, 2, 0, 7}
	m := append(append([]byte{11, 0, 0, 0, 0, 0, 0, 0, 0x45}, make([]byte, 19)...), ping...)
	if got := expired(m, false); len(got) != 8 || binary.BigEndian.Uint16(got[6:]) != 7 {
		t.Errorf("%v", got)
	}
	if expired([]byte{0, 0, 0, 0, 0, 0, 0, 0}, false) != nil || expired(m[:20], false) != nil {
		t.Error("keine Fehlermeldung")
	}
	six := append(append([]byte{3, 0, 0, 0, 0, 0, 0, 0}, make([]byte, 40)...), ping...)
	if len(expired(six, true)) != 8 {
		t.Error("IPv6")
	}
}

func TestService(t *testing.T) {
	site := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/weg" {
			w.WriteHeader(500)
			return
		}
		if r.URL.Path == "/login" {
			w.WriteHeader(401)
			return
		}
		_, _ = w.Write([]byte("Willkommen"))
	}))
	defer site.Close()
	host, port, _ := net.SplitHostPort(site.Listener.Addr().String())
	ask := func(more ...string) Reading {
		in := input{"address": host, "port": port, "kind": "http"}
		for i := 0; i < len(more); i += 2 {
			in[more[i]] = more[i+1]
		}
		return service(context.Background(), in)
	}
	for name, c := range map[string]struct {
		r    Reading
		want Status
		text string
	}{
		"da":          {ask(), Ok, "Status 200"},
		"Text":        {ask("expect", "Willkommen"), Ok, "Status 200"},
		"ohne Text":   {ask("expect", "anders"), Bad, "ohne den erwarteten Text"},
		"kaputt":      {ask("path", "weg"), Bad, "Status 500"},
		"Anmeldung":   {ask("path", "/login"), Ok, "Status 401"},
		"erwartet":    {ask("path", "/login", "status", "200"), Bad, "Status 401"},
		"nur Port":    {ask("kind", "tcp"), Ok, "erreichbar"},
		"kein SSH":    {ask("kind", "ssh", "timeout", "300"), Bad, "kein SSH"},
		"ohne Port":   {service(context.Background(), input{"address": host}), Unknown, "Port"},
		"geschützt":   {ask("kind", "https"), Bad, "antwortet nicht"},
		"kein Dienst": {service(context.Background(), input{"address": host, "port": "1"}), Bad, "Verbindung abgelehnt"},
	} {
		if c.r.Status != c.want || !strings.Contains(c.r.Message, c.text) {
			t.Errorf("%s: %+v", name, c.r)
		}
	}
}

func testCertificate(t *testing.T, from, to time.Time) ([]byte, *ecdsa.PrivateKey) {
	key, err := ecdsa.GenerateKey(elliptic.P256(), crand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	c := &x509.Certificate{SerialNumber: big.NewInt(1), Subject: pkix.Name{CommonName: "router.example.com"}, DNSNames: []string{"router.example.com"}, NotBefore: from, NotAfter: to}
	raw, err := x509.CreateCertificate(crand.Reader, c, c, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	return raw, key
}

func TestCertificate(t *testing.T) {
	now := time.Now()
	raw, key := testCertificate(t, now.Add(-time.Hour), now.Add(10*24*time.Hour+time.Hour))
	l, err := tls.Listen("tcp", "127.0.0.1:0", &tls.Config{Certificates: []tls.Certificate{{Certificate: [][]byte{raw}, PrivateKey: key}}})
	if err != nil {
		t.Fatal(err)
	}
	defer l.Close()
	go func() {
		for {
			c, err := l.Accept()
			if err != nil {
				return
			}
			_ = c.(*tls.Conn).Handshake()
			c.Close()
		}
	}()
	host, port, _ := net.SplitHostPort(l.Addr().String())
	r := certificate(context.Background(), input{"address": host, "port": port})
	if r.Status != Ok || r.Values["days"] != 10 || !strings.HasSuffix(r.Message, "noch 10 Tage") {
		t.Errorf("%+v", r)
	}
	if r := certificate(context.Background(), input{"address": host, "port": port, "trusted": "true", "name": "router.example.com"}); r.Status != Bad || !strings.Contains(r.Message, "vertraut") {
		t.Errorf("%+v", r)
	}
	if r := certificate(context.Background(), input{"address": host, "port": port, "trusted": "true", "name": "andere.example.com"}); !strings.Contains(r.Message, "gilt nicht für") {
		t.Errorf("%+v", r)
	}
	old, _ := testCertificate(t, now.Add(-48*time.Hour), now.Add(-24*time.Hour))
	c, _ := x509.ParseCertificate(old)
	if r := certificateReading([]*x509.Certificate{c}, "", false, now); r.Status != Bad || r.Values["days"] >= 0 {
		t.Errorf("%+v", r)
	}
}

func TestDns(t *testing.T) {
	q, err := dnsQuestion(7, "www.example.com")
	if err != nil {
		t.Fatal(err)
	}
	if _, err := dnsQuestion(7, "a..b"); err == nil {
		t.Error("leerer Teil")
	}
	answer := append([]byte{}, q...)
	answer[2], answer[3], answer[7] = 0x81, 0x80, 1
	answer = append(answer, 0xc0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 192, 0, 2, 10)
	if r := dnsReading("192.0.2.53", "www.example.com", "", answer, 3.2); r.Status != Ok || r.Message != "www.example.com ist 192.0.2.10, 3,2 ms" {
		t.Errorf("%+v", r)
	}
	if r := dnsReading("192.0.2.53", "www.example.com", "192.0.2.11", answer, 3); r.Status != Bad {
		t.Errorf("%+v", r)
	}
	answer[3] = 0x83
	if r := dnsReading("192.0.2.53", "www.example.com", "", answer, 3); !strings.Contains(r.Message, "kennt") {
		t.Errorf("%+v", r)
	}
	// Eine kaputte Antwort darf nur nichts ergeben.
	for i := 12; i < len(answer); i++ {
		dnsAddresses(answer[:i])
	}
}

func TestDhcp(t *testing.T) {
	m := dhcpDiscover(99, net.HardwareAddr{2, 0, 0, 0, 0, 1})
	if len(m) != 300 || dhcpOffer(m, 99) != "" {
		t.Error("eine Suche ist kein Angebot")
	}
	m[0] = 2
	copy(m[240:], []byte{53, 1, 2, 54, 4, 192, 0, 2, 1, 255})
	if got := dhcpOffer(m, 99); got != "192.0.2.1" {
		t.Error(got)
	}
	if dhcpOffer(m, 98) != "" {
		t.Error("fremde Nummer")
	}
	for i := range m {
		dhcpOffer(m[:i], 99)
	}
	for text, c := range map[string]struct {
		r Reading
		s Status
	}{
		"Fremder DHCP-Server: 192.0.2.66":                    {dhcpReading([]string{"192.0.2.66", "192.0.2.1"}, "192.0.2.1", true), Bad},
		"Mehrere DHCP-Server im Netz: 192.0.2.1, 192.0.2.66": {dhcpReading([]string{"192.0.2.66", "192.0.2.1"}, "", true), Warning},
		"DHCP-Server 192.0.2.1 antwortet":                    {dhcpReading([]string{"192.0.2.1"}, "", true), Ok},
		"Kein DHCP-Server antwortet":                         {dhcpReading(nil, "", true), Bad},
		"Kein DHCP-Server im Netz":                           {dhcpReading(nil, "", false), Ok},
	} {
		if c.r.Message != text || c.r.Status != c.s {
			t.Errorf("%+v", c.r)
		}
	}
}
