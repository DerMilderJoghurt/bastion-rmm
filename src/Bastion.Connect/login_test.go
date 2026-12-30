package main

import (
	"net"
	"strings"
	"testing"
)

func TestLoginArguments(t *testing.T) {
	c := Config{Mode: "rdp", User: "admin", Domain: "firma.example", Password: "Geheim!1"}
	addr := &net.TCPAddr{IP: net.IPv4(127, 1, 2, 3), Port: 40000}
	args := strings.Join(freeRDPArgs(c, addr), " ")
	if strings.Contains(args, c.Password) || !strings.Contains(args, `/u:firma.example\admin`) {
		t.Fatal(args)
	}
	c.User = "admin@firma.example"
	if c.account() != "admin@firma.example" {
		t.Fatal(c.account())
	}
	c.Password = ""
	if c.hasLogin() {
		t.Fatal("ohne Kennwort ist es kein Zugang")
	}
}
