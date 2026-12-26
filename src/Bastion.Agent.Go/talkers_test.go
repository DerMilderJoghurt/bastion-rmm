//go:build unix

package main

import (
	"net/netip"
	"strings"
	"testing"
	"time"
)

func testNetworks() networks {
	return networks{own: map[netip.Addr]bool{netip.MustParseAddr("10.0.0.1"): true, netip.MustParseAddr("198.51.100.2"): true}, wide6: []netip.Prefix{netip.MustParsePrefix("2001:db8:1::/64")}}
}

func collect(run func(func(flow) bool)) map[string][2]uint64 {
	list := map[string][2]uint64{}
	run(func(f flow) bool {
		s := list[f.local.String()]
		list[f.local.String()] = [2]uint64{s[0] + f.down, s[1] + f.up}
		return true
	})
	return list
}

func TestStatesOfTheFirewall(t *testing.T) {
	const text = `all tcp 203.0.113.7:443 <- 10.0.0.20:51000       ESTABLISHED:ESTABLISHED
   [1 + 2] wscale 7  [3 + 4] wscale 7
   age 00:01:00, expires in 23:59:59, 10:20 pkts, 1000:90000 bytes, rule 80
all tcp 198.51.100.2:40000 (10.0.0.20:51000) -> 203.0.113.7:443       ESTABLISHED:ESTABLISHED
   age 00:01:00, expires in 23:59:59, 10:20 pkts, 1000:90000 bytes, rule 81
all tcp 10.0.0.30:80 (198.51.100.2:80) <- 203.0.113.9:4000       ESTABLISHED:ESTABLISHED
   age 00:01:00, expires in 23:59:59, 5:6 pkts, 300:7000 bytes, rule 82
all udp 10.0.0.1:53 <- 10.0.0.20:5000       SINGLE:MULTIPLE
   age 00:00:01, expires in 00:00:29, 1:1 pkts, 60:120 bytes, rule 70
all udp 10.0.1.9:161 <- 10.0.0.20:5001       SINGLE:MULTIPLE
   age 00:00:01, expires in 00:00:29, 1:1 pkts, 600:1200 bytes, rule 70
all tcp 2001:db8:9::1[443] <- 2001:db8:1::20[5000]       ESTABLISHED:ESTABLISHED
   age 00:01:00, expires in 23:59:59, 5:6 pkts, 10:20 bytes, rule 82
`
	got := collect(func(add func(flow) bool) { parseStates(strings.NewReader(text), testNetworks(), add) })
	want := map[string][2]uint64{"10.0.0.20": {90000, 1000}, "10.0.0.30": {300, 7000}, "2001:db8:1::20": {20, 10}}
	if len(got) != len(want) {
		t.Fatal(got)
	}
	for ip, w := range want {
		if got[ip] != w {
			t.Errorf("%s: %v", ip, got[ip])
		}
	}
}

func TestConntrack(t *testing.T) {
	const text = `ipv4     2 tcp      6 431999 ESTABLISHED src=10.0.0.20 dst=203.0.113.7 sport=51000 dport=443 packets=10 bytes=1000 src=203.0.113.7 dst=198.51.100.2 sport=443 dport=51000 packets=20 bytes=90000 [ASSURED] mark=0 zone=0 use=2
ipv4     2 tcp      6 431999 ESTABLISHED src=203.0.113.9 dst=198.51.100.2 sport=4000 dport=80 packets=5 bytes=300 src=10.0.0.30 dst=203.0.113.9 sport=80 dport=4000 packets=6 bytes=7000 [ASSURED] mark=0 zone=0 use=2
ipv4     2 udp      17 20 src=10.0.0.20 dst=10.0.0.1 sport=5000 dport=53 packets=1 bytes=60 src=10.0.0.1 dst=10.0.0.20 sport=53 dport=5000 packets=1 bytes=120 mark=0 zone=0 use=2
ipv4     2 tcp      6 30 SYN_SENT src=10.0.0.20 dst=203.0.113.8 sport=1 dport=2 [UNREPLIED] src=203.0.113.8 dst=198.51.100.2 sport=2 dport=1 use=2
`
	got := collect(func(add func(flow) bool) { parseConntrack(strings.NewReader(text), testNetworks(), add) })
	if len(got) != 2 || got["10.0.0.20"] != [2]uint64{90000, 1000} || got["10.0.0.30"] != [2]uint64{300, 7000} {
		t.Fatal(got)
	}
}

func TestTalkersAreRanked(t *testing.T) {
	list := rankTalkers(map[netip.Addr][2]uint64{netip.MustParseAddr("10.0.0.2"): {1000, 1000}, netip.MustParseAddr("10.0.0.3"): {9_000_000, 0}, netip.MustParseAddr("10.0.0.4"): {5, 5}}, 10)
	if len(list) != 2 || list[0] != (talker{"10.0.0.3", 7_200_000, 0}) || list[1] != (talker{"10.0.0.2", 800, 800}) {
		t.Fatal(list)
	}
}

func TestFailedLogins(t *testing.T) {
	now := time.Date(2026, 1, 1, 0, 30, 0, 0, time.UTC)
	lines := []string{
		"<38>1 2025-12-31T23:50:00+00:00 fw.example sshd 1 - [meta] Failed password for root from 192.0.2.1 port 1 ssh2",
		"<37>1 2026-01-01T00:20:00.123456+00:00 fw.example audit 1 - [meta] user admin could not authenticate for WebGui",
		"<38>1 2025-12-31T22:00:00+00:00 fw.example sshd 1 - [meta] Failed password for root from 192.0.2.1 port 1 ssh2",
		"Dec 31 23:55:01 web sshd[12]: Failed password for invalid user bob from 192.0.2.1 port 1 ssh2",
		"Dec 31 23:55:00 web sshd[12]: Invalid user bob from 192.0.2.1 port 1",
		"Jan  1 00:10:00 web sshd[12]: Accepted publickey for root from 192.0.2.1 port 1 ssh2",
	}
	if n := countFailed(lines, now.Add(-time.Hour), now); n != 3 {
		t.Fatal(n)
	}
}
