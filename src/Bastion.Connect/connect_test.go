package main

import (
	"crypto/sha256"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func prefixes(list ...string) (out []netip.Prefix) {
	for _, s := range list {
		out = append(out, netip.MustParsePrefix(s))
	}
	return
}

func TestNetworksWithoutConflictKeepTheirAddresses(t *testing.T) {
	p := planNetworks("geraet-a", []string{"192.168.10.0/24"}, prefixes("192.168.1.0/24"))
	if got := p.Routes(); len(got) != 1 || got[0].Local != "192.168.10.0/24" {
		t.Fatal(got)
	}
}

func TestOverlappingNetworksGetSubstituteAddresses(t *testing.T) {
	p := planNetworks("geraet-a", []string{"192.168.1.0/24", "10.0.0.0/16", "10.0.0.0/8", "unsinn"}, prefixes("192.168.0.0/16", "10.0.5.7/32"))
	if len(p.mappings) != 2 || len(p.Skipped) != 2 {
		t.Fatalf("%+v", p)
	}
	seen := p.Prefixes()
	if seen[0].Overlaps(seen[1]) || !virtualRange.Overlaps(seen[0]) || !virtualRange.Overlaps(seen[1]) || seen[0].Contains(ownAddress(0)) {
		t.Fatal(seen)
	}
	remote := netip.MustParseAddr("192.168.1.20")
	local, ok := p.Local(remote)
	if !ok || local.As4()[3] != 20 {
		t.Fatal(local)
	}
	if back, ok := p.Remote(local); !ok || back != remote {
		t.Fatal(back)
	}
	if _, ok := p.Remote(netip.MustParseAddr("192.168.1.20")); ok {
		t.Fatal("die echte Adresse gehört zum eigenen Netz")
	}
}

func TestSeveralNetworksSideBySide(t *testing.T) {
	home := prefixes("192.168.178.0/24")
	same := []string{"192.168.1.0/24"}
	a := planNetworks("geraet-a", same, home)
	busy := append(home, a.Prefixes()...)
	b := planNetworks("geraet-b", same, busy)
	c := planNetworks("geraet-c", same, append(busy, b.Prefixes()...))
	if a.Routes()[0].Local != "192.168.1.0/24" || !smallNetworks.Overlaps(b.Prefixes()[0]) || b.Prefixes()[0].Overlaps(c.Prefixes()[0]) {
		t.Fatal(a.Routes(), b.Routes(), c.Routes())
	}
	// Ohne c davor bekommt b wieder dieselben Ersatzadressen.
	if again := planNetworks("geraet-b", same, busy); again.Prefixes()[0] != b.Prefixes()[0] {
		t.Fatal(again.Routes())
	}
	// Alle Plätze belegt: melden statt überschneiden.
	if full := planNetworks("geraet-b", same, append(busy, smallNetworks)); len(full.mappings) != 0 || len(full.Skipped) != 1 {
		t.Fatal(full)
	}
}

func TestDevicesNeverShareAnAddress(t *testing.T) {
	first := planDevice("a", nil)
	busy := first.Prefixes()
	for range 600 {
		next := planDevice("a", busy)
		if overlapsAny(next.Prefixes()[0], busy) || next.device.As4()[2] == 0 || next.device.As4()[3] == 0 || next.device.As4()[3] == 255 || smallNetworks.Contains(next.device) {
			t.Fatal(next.device)
		}
		busy = append(busy, next.Prefixes()...)
	}
	last := netip.MustParsePrefix("198.18.126.254/32")
	if a := ownAddress(maxVPNs - 1); overlapsAny(last, busy) || a.As4()[2] != 0 {
		t.Fatal(a)
	}
}

func TestDeviceAddressIsStableAndOutsideOwnAddress(t *testing.T) {
	for _, id := range []string{"a", "b", "00000000-0000-0000-0000-000000001004"} {
		a := deviceAddress(id)
		if a != deviceAddress(id) || !virtualRange.Contains(a) || a == ownAddress(0) || a.As4()[2] == 0 {
			t.Fatal(id, a)
		}
	}
	p := planDevice("a", nil)
	if r, ok := p.Remote(deviceAddress("a")); !ok || !r.IsUnspecified() {
		t.Fatal(r)
	}
	if _, ok := p.Remote(netip.MustParseAddr("192.168.1.1")); ok {
		t.Fatal("nur das Gerät")
	}
}

func TestLinks(t *testing.T) {
	ticket := strings.Repeat("a1", 32)
	r, err := parseLink("bastion-connect://open?server=https%3A%2F%2Frmm.example.com&mode=device&ticket=" + ticket)
	if err != nil || r.Server != "https://rmm.example.com" || !r.isVPN() {
		t.Fatal(r, err)
	}
	for _, bad := range []string{
		"https://open?mode=ssh&ticket=" + ticket, "bastion-connect://open?mode=x&ticket=" + ticket,
		"bastion-connect://open?mode=ssh&ticket=kurz", "bastion-connect://install?mode=ssh&ticket=" + ticket,
	} {
		if _, err := parseLink(bad); err == nil {
			t.Error(bad)
		}
	}
}

func TestSecondAddress(t *testing.T) {
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/api/connect/knows" {
			t.Errorf("unerwartet: %s", r.URL.Path)
		}
		answer := "no"
		if r.URL.Query().Get("address") == "https://zweite.example" {
			answer = "yes"
		}
		_, _ = w.Write([]byte(answer))
	}))
	defer server.Close()
	file := filepath.Join(t.TempDir(), "config.json")
	t.Setenv("BASTION_CONNECT_CONFIG", file)
	sum := fmt.Sprintf("%x", sha256.Sum256(server.Certificate().Raw))
	data, _ := json.Marshal(settings{Servers: []Server{{URL: server.URL, Thumbprint: sum, Key: "k"}}})
	if err := os.WriteFile(file, data, 0o600); err != nil {
		t.Fatal(err)
	}
	if _, err := findServer("https://boese.example"); err == nil {
		t.Error("fremde Adresse angenommen")
	}
	if _, err := findServer("http://zweite.example"); err == nil {
		t.Error("Adresse ohne Verschlüsselung angenommen")
	}
	if s, err := findServer("https://zweite.example"); err != nil || s.Thumbprint != sum || s.Key != "k" {
		t.Errorf("zweite Adresse: %+v, %v", s, err)
	}
	server.Close()
	if _, err := findServer("https://zweite.example"); err != nil || len(loadSettings().Servers) != 2 {
		t.Errorf("nicht gemerkt: %v", err)
	}
}

func TestOnlyKnownServers(t *testing.T) {
	t.Setenv("BASTION_CONNECT_CONFIG", t.TempDir()+"/fehlt.json")
	if _, err := findServer("https://boese.example"); err == nil {
		t.Fatal("unbekannter Server angenommen")
	}
	s := settings{}.with(Server{URL: "https://a.example"}).with(Server{URL: "https://b.example"}).with(Server{URL: "https://a.example", Thumbprint: "x"})
	if len(s.Servers) != 2 || s.Servers[0].Thumbprint != "x" {
		t.Fatal(s)
	}
}

func TestSetupCarriesServer(t *testing.T) {
	js := `{"url":"https://RMM.example.com/","thumbprint":""}`
	exe := append([]byte("MZ programm"), js...)
	exe = binary.LittleEndian.AppendUint32(exe, uint32(len(js)))
	s, err := setupServer(append(exe, setupMagic...))
	if err != nil || s.URL != "https://rmm.example.com" {
		t.Fatal(s, err)
	}
	for _, bad := range [][]byte{nil, []byte("MZ"), setupMagic, append([]byte{255, 255, 255, 255}, setupMagic...)} {
		if _, err := setupServer(bad); err == nil {
			t.Error(bad)
		}
	}
}

func TestUserNamesCannotBecomeOptions(t *testing.T) {
	for name, ok := range map[string]bool{"root": true, `FIRMA\max`: true, "max@example.com": true, "-oProxyCommand=x": false, "a b": false, "": false, `a"b`: false} {
		if userPattern.MatchString(name) != ok {
			t.Error(name)
		}
	}
}
