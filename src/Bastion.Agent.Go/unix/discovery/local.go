//go:build unix

package discovery

import (
	"encoding/hex"
	"net"
	"net/netip"
	"regexp"
	"runtime"
	"slices"
	"strings"
	"time"

	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// found ist eine eigene Adresse in einem Netz, gateway sagt, dass es über dieses Netz weitergeht.
type found struct {
	ip      netip.Addr
	bits    int
	gateway bool
}

// Virtuelle Netze auf dem Gerät selbst (Container, VMs mit NAT, andere VPNs) gehören nicht zum Kundennetz. „br-“ mit zwölf Zeichen ist ein
// Netz von Docker, „br-lan“ dagegen unter OpenWrt das Netz des Kunden.
var virtualCard = regexp.MustCompile(`^(?i:docker|br-[0-9a-f]{12}$|veth|virbr|cni|flannel|lxc|tun|tap|utun|ovpn|ipsec|gif|gre|wg|tailscale|zt|bastion)`)

type address struct {
	ip   netip.Addr
	bits int
}

func ip4s(card net.Interface) []address {
	var list []address
	addresses, _ := card.Addrs()
	for _, a := range addresses {
		if n, ok := a.(*net.IPNet); ok {
			if ip, ok := netip.AddrFromSlice(n.IP); ok && ip.Unmap().Is4() {
				bits, _ := n.Mask.Size()
				list = append(list, address{ip.Unmap(), bits})
			}
		}
	}
	return list
}

// localAddresses sind die Adressen der Karten, die am Netz des Kunden hängen.
func localAddresses(gateways map[string][]netip.Addr) []found {
	var list []found
	cards, _ := net.Interfaces()
	for _, card := range cards {
		if card.Flags&net.FlagUp == 0 || card.Flags&(net.FlagLoopback|net.FlagPointToPoint) != 0 || virtualCard.MatchString(card.Name) {
			continue
		}
		for _, a := range ip4s(card) {
			// Eine Firewall hängt auch am Netz des Anbieters. Dort hat ein Scan nichts verloren.
			if a.ip.IsLoopback() || a.ip.IsLinkLocalUnicast() || runtime.GOOS == "freebsd" && !a.ip.IsPrivate() {
				continue
			}
			list = append(list, found{a.ip, a.bits, len(gateways[card.Name]) > 0})
		}
	}
	return list
}

// ownAddresses sind alle eigenen Adressen mit der MAC-Adresse ihrer Karte.
func ownAddresses() map[netip.Addr]*string {
	own := map[netip.Addr]*string{}
	cards, _ := net.Interfaces()
	for _, card := range cards {
		for _, a := range ip4s(card) {
			own[a.ip] = macText(card.HardwareAddr)
		}
	}
	return own
}

// gateways nennt je Karte die Wege nach draußen.
func gateways() map[string][]netip.Addr {
	if sys.Linux {
		return parseLinuxRoutes(tool.ReadLines("/proc/net/route"))
	}
	return parseBsdRoutes(tool.OutputLines(10*time.Second, "netstat", "-rn", "-f", "inet"))
}

// parseLinuxRoutes: „eth0 00000000 010200C0 0003 …“, die Adressen stehen verkehrt herum.
func parseLinuxRoutes(lines []string) map[string][]netip.Addr {
	list := map[string][]netip.Addr{}
	for _, line := range lines {
		f := strings.Fields(line)
		if len(f) < 8 || f[1] != "00000000" || f[7] != "00000000" {
			continue
		}
		if b, err := hex.DecodeString(f[2]); err == nil && len(b) == 4 {
			slices.Reverse(b)
			if ip, _ := netip.AddrFromSlice(b); !ip.IsUnspecified() {
				list[f[0]] = append(list[f[0]], ip)
			}
		}
	}
	return list
}

// parseBsdRoutes: „default  192.0.2.1  UGScg  en0“. Dahinter kann noch stehen, wann der Eintrag abläuft.
func parseBsdRoutes(lines []string) map[string][]netip.Addr {
	list := map[string][]netip.Addr{}
	for _, line := range lines {
		f := strings.Fields(line)
		if len(f) < 4 || f[0] != "default" {
			continue
		}
		if ip, err := netip.ParseAddr(f[1]); err == nil && ip.Is4() {
			list[f[3]] = append(list[f[3]], ip)
		}
	}
	return list
}
