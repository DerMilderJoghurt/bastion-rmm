package main

import (
	"fmt"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"path/filepath"
	"strings"

	"golang.zx2c4.com/wireguard/tun"
)

const (
	resolverDir  = "/etc/resolver"
	resolverMark = "# Bastion Connect "
)

// useNames: macOS nimmt für eine Domäne den DNS-Server aus /etc/resolver/<Domäne>.
func useNames(_ tun.Device, slot int, server netip.Addr, domains []string) (used []string, forget func()) {
	dropStaleNames(slot)
	mark := fmt.Sprintf("%s%d\n", resolverMark, slot)
	if len(domains) > 0 {
		_ = os.MkdirAll(resolverDir, 0o755)
	}
	for _, d := range domains {
		// Eigene Dateien des Benutzers und die eines anderen offenen VPNs bleiben, wie sie sind.
		f, err := os.OpenFile(filepath.Join(resolverDir, d), os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
		if err != nil {
			continue
		}
		_, err = f.WriteString(mark + "nameserver " + server.String() + "\n")
		if f.Close() == nil && err == nil {
			used = append(used, d)
		}
	}
	reloadNames()
	return used, func() {
		dropNames(func(s int) bool { return s == slot })
		reloadNames()
	}
}

// dropStaleNames räumt auf, was ein abgestürztes VPN oder ein Neustart hinterlassen hat.
func dropStaleNames(own int) {
	ifaces, _ := net.Interfaces()
	dropNames(func(slot int) bool { return slot == own || !slotTaken(ifaces, slot) })
}

func dropNames(match func(slot int) bool) {
	files, _ := os.ReadDir(resolverDir)
	for _, f := range files {
		path := filepath.Join(resolverDir, f.Name())
		text, err := os.ReadFile(path)
		if err != nil {
			continue
		}
		var slot int
		if rest, ok := strings.CutPrefix(string(text), resolverMark); ok {
			if _, err := fmt.Sscan(rest, &slot); err == nil && match(slot) {
				_ = os.Remove(path)
			}
		}
	}
}

func reloadNames() {
	_ = exec.Command("/usr/bin/dscacheutil", "-flushcache").Run()
	_ = exec.Command("/usr/bin/killall", "-HUP", "mDNSResponder").Run()
}
