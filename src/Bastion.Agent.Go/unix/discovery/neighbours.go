//go:build unix

package discovery

import (
	"net"
	"net/netip"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// neighbours liest die IPv4-Nachbarn mit MAC-Adresse aus der ARP-Tabelle des Systems.
func neighbours() map[netip.Addr]string {
	if sys.Linux {
		return parseLinuxArp(tool.ReadLines("/proc/net/arp"))
	}
	return parseBsdArp(tool.OutputLines(10*time.Second, "arp", "-an"))
}

func addNeighbour(table map[netip.Addr]string, ip, mac string) {
	address, err := netip.ParseAddr(ip)
	bytes := macBytes(mac)
	// Rundsendungen und Multicast sind keine Geräte.
	if err != nil || !address.Is4() || bytes == nil || bytes[0]&1 != 0 {
		return
	}
	if text := macText(bytes); text != nil {
		table[address] = *text
	}
}

// parseLinuxArp: „192.0.2.1  0x1  0x2  00:00:5e:00:53:01  *  eth0“. Bit 2 der zweiten Zahl heißt: Adresse bekannt.
func parseLinuxArp(lines []string) map[netip.Addr]string {
	table := map[netip.Addr]string{}
	for _, line := range lines {
		f := strings.Fields(line)
		if len(f) < 4 {
			continue
		}
		if flags, err := strconv.ParseUint(strings.TrimPrefix(f[2], "0x"), 16, 32); err == nil && flags&2 != 0 {
			addNeighbour(table, f[0], f[3])
		}
	}
	return table
}

var bsdArpLine = regexp.MustCompile(`\(([0-9.]+)\) at ([0-9a-f:]+) on `)

// parseBsdArp: „? (192.0.2.1) at 0:0:5e:0:53:1 on en0 ifscope [ethernet]“. Beim Mac fehlen führende Nullen, FreeBSD schreibt sie aus.
func parseBsdArp(lines []string) map[netip.Addr]string {
	table := map[netip.Addr]string{}
	for _, line := range lines {
		if m := bsdArpLine.FindStringSubmatch(line); m != nil {
			addNeighbour(table, m[1], m[2])
		}
	}
	return table
}

func macBytes(text string) net.HardwareAddr {
	parts := strings.Split(text, ":")
	if len(parts) != 6 {
		return nil
	}
	mac := make(net.HardwareAddr, 6)
	for i, p := range parts {
		n, err := strconv.ParseUint(p, 16, 8)
		if err != nil {
			return nil
		}
		mac[i] = byte(n)
	}
	return mac
}

// macText schreibt eine MAC-Adresse so, wie der Server sie vergleicht. Nur Nullen sind keine.
func macText(mac net.HardwareAddr) *string {
	if len(mac) != 6 || !slices.ContainsFunc(mac, func(b byte) bool { return b != 0 }) {
		return nil
	}
	return sys.Ptr(strings.ToUpper(mac.String()))
}
