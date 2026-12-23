package main

import (
	"net/netip"
	"os"
	"os/exec"
	"strings"

	"golang.zx2c4.com/wireguard/tun"
)

// useNames: systemd-resolved kennt je Netzwerkkarte eigene DNS-Server und Domänen. Mit der Karte verschwindet die Einstellung,
// auch wenn dieses Programm abstürzt. Ohne systemd-resolved bleibt es bei den Adressen.
func useNames(dev tun.Device, _ int, server netip.Addr, domains []string) ([]string, func()) {
	nothing := func() {}
	name, err := dev.Name()
	if err != nil || len(domains) == 0 || !usesResolved() {
		return nil, nothing
	}
	args := []string{"domain", name}
	for _, d := range domains {
		args = append(args, "~"+d) // nur weiterleiten, nicht an kurze Namen anhängen
	}
	for _, c := range [][]string{{"dns", name, server.String()}, args, {"default-route", name, "no"}} {
		if exec.Command("resolvectl", c...).Run() != nil {
			_ = exec.Command("resolvectl", "revert", name).Run()
			return nil, nothing
		}
	}
	return domains, func() { _ = exec.Command("resolvectl", "revert", name).Run() }
}

func usesResolved() bool {
	if _, err := exec.LookPath("resolvectl"); err != nil {
		return false
	}
	conf, _ := os.ReadFile("/etc/resolv.conf")
	if strings.Contains(string(conf), "127.0.0.53") {
		return true
	}
	order, _ := os.ReadFile("/etc/nsswitch.conf")
	for _, line := range strings.Split(string(order), "\n") {
		if rest, ok := strings.CutPrefix(line, "hosts:"); ok && strings.Contains(rest, "resolve") {
			return true
		}
	}
	return false
}
