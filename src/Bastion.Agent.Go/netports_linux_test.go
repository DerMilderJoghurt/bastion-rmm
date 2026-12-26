package main

import (
	"os"
	"path/filepath"
	"testing"
)

func TestLinuxPorts(t *testing.T) {
	root := t.TempDir() + "/"
	card := func(name string, files map[string]string) {
		for f, text := range files {
			p := filepath.Join(root, name, f)
			os.MkdirAll(filepath.Dir(p), 0o755)
			os.WriteFile(p, []byte(text+"\n"), 0o644)
		}
	}
	card("eth0", map[string]string{"type": "1", "flags": "0x1003", "operstate": "up", "speed": "1000", "duplex": "full", "address": "02:00:00:00:00:01", "statistics/rx_bytes": "18446744073709551615", "statistics/tx_bytes": "7", "statistics/rx_dropped": "4"})
	card("br0", map[string]string{"type": "1", "flags": "0x1003", "operstate": "down", "speed": "-1", "bridge/x": "", "statistics/rx_bytes": "1"})
	card("wg0", map[string]string{"type": "65534", "flags": "0x91", "operstate": "unknown", "speed": "10", "statistics/rx_bytes": "1"})
	card("lo", map[string]string{"type": "772", "flags": "0x9", "operstate": "unknown", "statistics/rx_bytes": "1"})
	card("veth12", map[string]string{"type": "1", "statistics/rx_bytes": "1"})
	list, err := readPortsIn(root)
	if err != nil || len(list) != 4 {
		t.Fatal(list, err)
	}
	by := map[string]netPort{}
	for _, p := range list {
		by[p.Name] = p
	}
	if e := by["eth0"]; e.InBytes != 18446744073709551615 || e.OutBytes != 7 || e.InDiscards != 4 || e.Speed != 1_000_000_000 || !*e.FullDuplex || e.Status != "up" || *e.Mac != "02:00:00:00:00:01" {
		t.Error("eth0:", e)
	}
	if by["br0"].Type != portBridge || by["br0"].Speed != 0 || by["br0"].Status != "down" {
		t.Error("br0:", by["br0"])
	}
	if by["wg0"].Type != portTunnel || by["wg0"].Speed != 0 || by["wg0"].Status != "up" || by["lo"].Type != portLoopback {
		t.Error("wg0, lo:", by["wg0"], by["lo"])
	}
}
