//go:build linux || darwin

package main

import (
	"encoding/json"
	"testing"

	"bastion-agent/tool"
)

func TestNetzwerkWieImNetAgent(t *testing.T) {
	name := tool.Ptr("sshd")
	ports, _ := json.Marshal(joinPorts([]openPort{{"UDP", 5353, "[::]", false, nil}, {"TCP", 22, "[::]", false, name}, {"TCP", 22, "0.0.0.0", false, name}, {"UDP", 50000, "0.0.0.0", false, nil},
		{"TCP", 80, "192.0.2.7", false, nil}, {"TCP", 80, "127.0.0.1", true, nil}, {"TCP", 631, "[::1]", true, nil}}))
	if string(ports) != `[{"protocol":"TCP","port":22,"address":"Alle","local":false,"process":"sshd"},{"protocol":"TCP","port":80,"address":"127.0.0.1, 192.0.2.7","local":false,"process":null},{"protocol":"TCP","port":631,"address":"::1","local":true,"process":null},{"protocol":"UDP","port":5353,"address":"Alle","local":false,"process":null}]` {
		t.Error(string(ports))
	}
	hosts, _ := json.Marshal(parseHosts("127.0.0.1 localhost\n127.0.1.1 pc01\n::1 ip6-localhost ip6-loopback\nff02::1 ip6-allnodes\n192.0.2.9 nas.example.com nas # Lager\n127.0.0.1 test.example.com\n", "pc01"))
	if string(hosts) != `[{"address":"192.0.2.9","names":"nas.example.com nas"},{"address":"127.0.0.1","names":"test.example.com"}]` {
		t.Error(string(hosts))
	}
	dns, suffixes := parseResolver("# x\nnameserver 192.0.2.1\nnameserver 192.0.2.1\nsearch example.com example.org\n")
	if len(dns) != 1 || len(suffixes) != 1 || suffixes[0] != "example.com example.org" {
		t.Error(dns, suffixes)
	}
	routes := orderRoutes([]route{{Target: "192.0.2.0/24"}, {Target: "0.0.0.0/0", Metric: tool.Ptr(100)}, {Target: "10.0.0.0/8"}, {Target: "10.0.0.0/8"}})
	if len(routes) != 3 || routes[0].Target != "0.0.0.0/0" || routes[1].Target != "10.0.0.0/8" {
		t.Error(routes)
	}
	for release, want := range map[string]string{"6.8.0-45-generic": "6.8.0.45", "6.1.0-13-amd64": "6.1.0.13", "6.12.7": "6.12.7.0", "5.15": "5.15.0.0"} {
		if got := dottedVersion(release); got != want {
			t.Error(got, want)
		}
	}
}
