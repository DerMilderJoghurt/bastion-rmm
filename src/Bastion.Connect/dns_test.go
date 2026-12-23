package main

import (
	"context"
	"errors"
	"net/netip"
	"slices"
	"testing"

	"golang.org/x/net/dns/dnsmessage"
)

func testResolver(t *testing.T) *resolver {
	t.Helper()
	busy := []netip.Prefix{netip.MustParsePrefix("192.0.2.0/24")}
	link := &Link{Config: Config{Mode: "network", DeviceID: "a", Zone: "muster.bastion.internal", Names: map[string][]string{
		"server01": {"203.0.113.9", "192.0.2.10"}, "weit-weg": {"203.0.113.9"}, "böse": {"192.0.2.11"}, "a.b": {"192.0.2.12"}}},
		Hello: Hello{Networks: []string{"192.0.2.0/24", "198.51.100.0/24"}, DNS: []string{"192.0.2.1", "::1", "192.0.2.2"}, Domains: []string{"Kunde.Local.", "com", "co.uk", "lan", "sonst was"}}}
	r := newResolver(link, planNetworks("a", link.Hello.Networks, busy), Server{URL: "https://127.0.0.1"}, 0)
	r.self, r.selfIPs = "rmm.kunde.local", []netip.Addr{netip.MustParseAddr("203.0.113.1")}
	return r
}

func query(t *testing.T, name string, kind dnsmessage.Type) []byte {
	t.Helper()
	m := dnsmessage.Message{Header: dnsmessage.Header{ID: 77, RecursionDesired: true},
		Questions: []dnsmessage.Question{{Name: dnsmessage.MustNewName(name + "."), Type: kind, Class: dnsmessage.ClassINET}}}
	out, err := m.Pack()
	if err != nil {
		t.Fatal(err)
	}
	return out
}

func answered(t *testing.T, r *resolver, name string, kind dnsmessage.Type) (dnsmessage.Message, []string) {
	t.Helper()
	var m dnsmessage.Message
	if err := m.Unpack(r.answer(context.Background(), query(t, name, kind))); err != nil {
		t.Fatal(name, err)
	}
	var ips []string
	for _, a := range m.Answers {
		if x, ok := a.Body.(*dnsmessage.AResource); ok {
			ips = append(ips, netip.AddrFrom4(x.A).String())
		}
	}
	return m, ips
}

func TestNamesWanted(t *testing.T) {
	r := testResolver(t)
	if got := r.wanted(); !slices.Equal(got, []string{"muster.bastion.internal", "kunde.local", "lan"}) {
		t.Fatal(got)
	}
	if len(r.hosts) != 1 || len(r.servers) != 2 {
		t.Fatal(r.hosts, r.servers)
	}
	for d, want := range map[string]bool{"kunde.de": true, "ad.kunde.de": true, "fritz.box": true, "home.arpa": true, "localdomain": true,
		"de": false, "com": false, "local": false, "": false, "a..b": false, "192.0.2.1": false, "x.bastion.internal": false, "a b.de": false, "../etc": false} {
		if _, ok := usableDomain(d); ok != want {
			t.Error(d, ok)
		}
	}
}

func TestBastionNames(t *testing.T) {
	r := testResolver(t)
	local, _ := r.plan.Local(netip.MustParseAddr("192.0.2.10"))
	if local.String() == "192.0.2.10" {
		t.Fatal("Netz müsste Ersatzadressen haben")
	}
	if m, ips := answered(t, r, "Server01.Muster.bastion.internal", dnsmessage.TypeA); m.RCode != 0 || !slices.Equal(ips, []string{local.String()}) || m.ID != 77 {
		t.Fatal(m.RCode, ips)
	}
	if m, ips := answered(t, r, "server01.muster.bastion.internal", dnsmessage.TypeAAAA); m.RCode != 0 || ips != nil {
		t.Fatal(m.RCode, ips)
	}
	for name, code := range map[string]dnsmessage.RCode{"weit-weg.muster.bastion.internal": dnsmessage.RCodeNameError, "example.org": dnsmessage.RCodeRefused} {
		if m, _ := answered(t, r, name, dnsmessage.TypeA); m.RCode != code {
			t.Error(name, m.RCode)
		}
	}
	if _, ips := answered(t, r, "rmm.kunde.local", dnsmessage.TypeA); !slices.Equal(ips, []string{"203.0.113.1"}) {
		t.Fatal("Bastion-Server", ips)
	}
	if r.answer(context.Background(), []byte("kaputt")) != nil {
		t.Fatal("keine Anfrage")
	}
}

func TestCustomerNames(t *testing.T) {
	r := testResolver(t)
	var asked []string
	r.send = func(_ context.Context, server netip.Addr, proto byte, q []byte) ([]byte, error) {
		asked = append(asked, server.String())
		if server.String() == "192.0.2.1" {
			return nil, errors.New("aus")
		}
		var m dnsmessage.Message
		_ = m.Unpack(q)
		m.Response = true
		if proto == protoUDP {
			m.Truncated = true
			return m.Pack()
		}
		h := dnsmessage.ResourceHeader{Name: m.Questions[0].Name, Class: dnsmessage.ClassINET, TTL: 3600}
		m.Answers = []dnsmessage.Resource{{Header: h, Body: &dnsmessage.AResource{A: [4]byte{192, 0, 2, 20}}}, {Header: h, Body: &dnsmessage.AResource{A: [4]byte{203, 0, 113, 7}}},
			{Header: h, Body: &dnsmessage.AAAAResource{}}}
		return m.Pack()
	}
	local, _ := r.plan.Local(netip.MustParseAddr("192.0.2.20"))
	m, ips := answered(t, r, "dc01.kunde.local", dnsmessage.TypeA)
	if !slices.Equal(ips, []string{local.String(), "203.0.113.7"}) || len(m.Answers) != 2 || m.Answers[0].Header.TTL != dnsTTL || m.Truncated {
		t.Fatal(m)
	}
	answered(t, r, "dc01.kunde.local", dnsmessage.TypeA)
	if !slices.Equal(asked, []string{"192.0.2.1", "192.0.2.2", "192.0.2.2", "192.0.2.2", "192.0.2.2"}) { // der erste fiel aus, danach gleich der zweite
		t.Fatal(asked)
	}
	r.send = func(context.Context, netip.Addr, byte, []byte) ([]byte, error) { return nil, errors.New("aus") }
	if m, _ := answered(t, r, "dc01.kunde.local", dnsmessage.TypeA); m.RCode != dnsmessage.RCodeServerFailure {
		t.Fatal(m.RCode)
	}
}

func TestDeviceVPNKeepsCustomerDNSOut(t *testing.T) {
	link := &Link{Config: Config{Mode: "device", DeviceID: "a", Zone: "muster.bastion.internal", Names: map[string][]string{"server01": {"192.0.2.10"}}},
		Hello: Hello{DNS: []string{"192.0.2.1"}, Domains: []string{"kunde.local"}}}
	plan := planDevice("a", nil)
	r := newResolver(link, plan, Server{URL: "https://127.0.0.1"}, 0)
	if !slices.Equal(r.wanted(), []string{"muster.bastion.internal"}) {
		t.Fatal(r.wanted())
	}
	if _, ips := answered(t, r, "server01.muster.bastion.internal", dnsmessage.TypeA); !slices.Equal(ips, []string{plan.device.String()}) {
		t.Fatal(ips)
	}
}
