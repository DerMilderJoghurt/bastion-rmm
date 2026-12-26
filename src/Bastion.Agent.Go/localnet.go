package main

import (
	"encoding/binary"
	"net"
	"net/netip"
	"regexp"
	"slices"
	"strings"
)

// Netze des Geräts für VPN und Netzwerkscan.

const (
	netMinBits     = 16
	netMaxNetworks = 16
	netMaxExtra    = 32
	netMaxDNS      = 4
	netMaxDomains  = 16
)

// localNetwork nennt die eigene Adresse und die Netze dahinter. offered steht auf Firewalls und Routern für das, was sich ausdrücklich auswählen lässt.
type localNetwork struct {
	address  netip.Addr
	networks []netip.Prefix
	offered  []netip.Prefix
	dns      []netip.Addr
	domains  []string
}

type foundAddress struct {
	ip      netip.Addr
	bits    int
	gateway bool
}

// virtualCard erkennt Netze, die es nur auf dem Gerät selbst gibt (Container, VMs mit NAT, andere VPNs). „br-lan“ ist auf OpenWrt das echte Netz.
var virtualCard = regexp.MustCompile(`^(docker|hassio|br-[0-9a-f]{12}$|veth|virbr|cni|flannel|lxc|lxd|tun|tap|wg|ovpn|ipsec|enc\d|tailscale|zt|bastion|pflog|pfsync|podman)`)

// separatesNetworks trifft auf Geräte zu, die Netze voneinander trennen. Dort gehört keines von selbst zum VPN,
// sonst verbände Bastion, was die Regeln der Firewall auseinanderhalten.
func separatesNetworks() bool { return isFirewall() || system() == "openwrt" }

func defaultCards() map[string]bool {
	cards := map[string]bool{}
	for _, r := range routes() {
		if r.Interface != nil && (r.Target == "0.0.0.0/0" || r.Target == "default") {
			cards[*r.Interface] = true
		}
	}
	return cards
}

func localAddresses(gateways map[string]bool) (list []foundAddress) {
	interfaces, _ := net.Interfaces()
	for _, i := range interfaces {
		if i.Flags&net.FlagUp == 0 || i.Flags&(net.FlagLoopback|net.FlagPointToPoint) != 0 || virtualCard.MatchString(strings.ToLower(i.Name)) {
			continue
		}
		addresses, _ := i.Addrs()
		for _, a := range addresses {
			p, err := netip.ParsePrefix(a.String())
			if err == nil && p.Addr().Is4() && !p.Addr().IsLoopback() && !p.Addr().IsLinkLocalUnicast() {
				list = append(list, foundAddress{p.Addr(), p.Bits(), gateways[i.Name]})
			}
		}
	}
	return
}

func readLocalNetwork() localNetwork {
	gateways := defaultCards()
	var n localNetwork
	if separatesNetworks() {
		for _, i := range firewallInterfaces() {
			if i.outside {
				gateways[i.device] = true
			}
		}
		n = chooseInside(localAddresses(gateways))
	} else {
		n = chooseNetworks(localAddresses(gateways))
	}
	r := resolver()
	n.dns, n.domains = chooseDNS(r.DNS), chooseDomains(r.Suffixes)
	return n
}

// chooseNetworks stellt die Adresse mit Gateway voran. Zu große Netze werden auf das /16 um die eigene Adresse begrenzt.
func chooseNetworks(found []foundAddress) (n localNetwork) {
	slices.SortStableFunc(found, func(a, b foundAddress) int { return b.rank() - a.rank() })
	for _, f := range found {
		if !n.address.IsValid() {
			n.address = f.ip
		}
		if f.bits < 1 || f.bits > 30 || len(n.networks) == netMaxNetworks {
			continue
		}
		if p := netip.PrefixFrom(f.ip, max(f.bits, netMinBits)).Masked(); !slices.Contains(n.networks, p) {
			n.networks = append(n.networks, p)
		}
	}
	return
}

// chooseInside gilt für Firewalls und Router: Die Seite zum Internet scheidet aus, die übrigen Netze stehen nur zur Auswahl.
func chooseInside(found []foundAddress) localNetwork {
	inside := slices.DeleteFunc(slices.Clone(found), func(f foundAddress) bool { return f.gateway })
	n := chooseNetworks(inside)
	n.offered, n.networks = n.networks, nil
	if !n.address.IsValid() && len(found) > 0 {
		n.address = found[0].ip
	}
	return n
}

func (f foundAddress) rank() int {
	if f.gateway {
		return 1
	}
	return 0
}

// chooseDNS nimmt nur IPv4, das VPN kann nichts anderes. ::1 ist ein DNS-Server auf dem Gerät selbst.
func chooseDNS(servers []string) (list []netip.Addr) {
	for _, s := range servers {
		ip, err := netip.ParseAddr(s)
		if err != nil {
			continue
		}
		if ip = ip.Unmap(); ip == netip.IPv6Loopback() {
			ip = netip.AddrFrom4([4]byte{127, 0, 0, 1})
		}
		if ip.Is4() && !ip.IsUnspecified() && !slices.Contains(list, ip) && len(list) < netMaxDNS {
			list = append(list, ip)
		}
	}
	return
}

// ---- Weitere Netze ----

var privateNetworks = []netip.Prefix{netip.MustParsePrefix("10.0.0.0/8"), netip.MustParsePrefix("172.16.0.0/12"), netip.MustParsePrefix("192.168.0.0/16"), netip.MustParsePrefix("100.64.0.0/10")}

// extraNetwork prüft ein in Bastion eingetragenes Netz: nur private Bereiche und höchstens /16, wie ExtraNetworks.cs am Server.
// Sonst ließe sich über ein VPN der ganze Verkehr eines PCs umleiten.
func extraNetwork(text string) (netip.Prefix, bool) {
	p, err := netip.ParsePrefix(text)
	if err != nil || !p.Addr().Is4() || p.Bits() < netMinBits {
		return netip.Prefix{}, false
	}
	p = p.Masked()
	return p, slices.ContainsFunc(privateNetworks, func(o netip.Prefix) bool { return covers(o, p) })
}

func covers(outer, inner netip.Prefix) bool {
	return outer.Bits() <= inner.Bits() && outer.Contains(inner.Addr())
}

// combineNetworks lässt weg, was schon in einem anderen Netz steckt, sonst bekäme der PC zwei Wege zum selben Ziel.
func combineNetworks(list []netip.Prefix) (result []netip.Prefix) {
	for _, p := range list {
		if !slices.Contains(result, p) && !slices.ContainsFunc(list, func(o netip.Prefix) bool { return o != p && covers(o, p) }) {
			result = append(result, p)
		}
	}
	return
}

// chosen liest eine Auswahl wie „=10.10.0.0/24,+10.20.0.0/24“. „=“ steht für ein eigenes Netz und gilt nur, wenn das Gerät wirklich darin
// hängt, allein für alle eigenen. „+“ steht für ein eingetragenes.
func (n localNetwork) chosen(text string) []netip.Prefix {
	var list []netip.Prefix
	for _, part := range strings.Split(text, ",") {
		switch {
		case part == "=":
			list = append(list, n.networks...)
		case strings.HasPrefix(part, "="):
			for _, own := range slices.Concat(n.networks, n.offered) {
				if own.String() == part[1:] {
					list = append(list, own)
				}
			}
		case strings.HasPrefix(part, "+"):
			if extra, ok := extraNetwork(part[1:]); ok {
				list = append(list, extra)
			}
		}
	}
	list = combineNetworks(list)
	return list[:min(len(list), netMaxNetworks+netMaxExtra)]
}

func chooseDomains(found []string) []string {
	list := []string{}
	for _, d := range found {
		d = strings.ToLower(strings.Trim(strings.TrimSpace(d), "."))
		if d != "" && len(d) <= 253 && d != "(none)" && !slices.Contains(list, d) && len(list) < netMaxDomains {
			list = append(list, d)
		}
	}
	return list
}

// containsHost lässt Netz- und Broadcast-Adresse aus.
func containsHost(p netip.Prefix, ip netip.Addr) bool {
	if !p.Contains(ip) {
		return false
	}
	if p.Bits() >= 31 {
		return true
	}
	a := ip.As4()
	n, hosts := binary.BigEndian.Uint32(a[:]), uint32(1)<<(32-p.Bits())-1
	return n&hosts != 0 && n&hosts != hosts
}
