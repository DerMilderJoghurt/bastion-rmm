package main

import (
	"encoding/binary"
	"hash/fnv"
	"net/netip"
)

// Adressen auf diesem PC liegen in 198.18.0.0/15. Der Bereich ist für Messungen reserviert (RFC 2544)
// und kommt weder im Internet noch üblicherweise in Firmennetzen vor.
var (
	virtualRange = netip.MustParsePrefix("198.18.0.0/15")
	ownAddress   = netip.MustParseAddr("198.18.0.1")
)

type mapping struct{ local, remote netip.Prefix }

// Plan legt fest, welche Adressen in den Tunnel gehen und wofür sie beim Agent stehen.
type Plan struct {
	device   netip.Addr // nur VPN zum Gerät
	mappings []mapping
	Skipped  []string
}

func toUint(a netip.Addr) uint32 { b := a.As4(); return binary.BigEndian.Uint32(b[:]) }
func fromUint(n uint32) netip.Addr {
	return netip.AddrFrom4([4]byte{byte(n >> 24), byte(n >> 16), byte(n >> 8), byte(n)})
}

// deviceAddress ist für ein Gerät immer gleich, damit gespeicherte Verbindungen weiter passen.
func deviceAddress(deviceID string) netip.Addr {
	h := fnv.New32a()
	h.Write([]byte(deviceID))
	// 198.18.1.1 bis 198.18.254.254, ohne .0 und .255
	n := h.Sum32()
	return netip.AddrFrom4([4]byte{198, 18, byte(1 + n%254), byte(1 + n/254%254)})
}

func planDevice(deviceID string) Plan { return Plan{device: deviceAddress(deviceID)} }

// planNetworks übernimmt die Netze des Agents. Überschneidet sich eins mit einem Netz dieses PCs (busy),
// bekommt es Ersatzadressen: 192.168.1.20 wird dann z. B. zu 198.18.1.20.
func planNetworks(networks []string, busy []netip.Prefix) Plan {
	var p Plan
	next := toUint(virtualRange.Addr()) + 256
	end := toUint(virtualRange.Addr()) + 1<<17
	for _, text := range networks {
		remote, err := netip.ParsePrefix(text)
		if err != nil || !remote.Addr().Is4() || remote.Bits() < 16 || remote != remote.Masked() {
			p.Skipped = append(p.Skipped, text)
			continue
		}
		conflict := virtualRange.Overlaps(remote)
		for _, b := range busy {
			conflict = conflict || b.Overlaps(remote)
		}
		for _, m := range p.mappings {
			conflict = conflict || m.local.Overlaps(remote)
		}
		if !conflict {
			p.mappings = append(p.mappings, mapping{remote, remote})
			continue
		}
		size := uint32(1) << (32 - remote.Bits())
		start := (next + size - 1) / size * size
		if start+size > end {
			p.Skipped = append(p.Skipped, text)
			continue
		}
		next = start + size
		p.mappings = append(p.mappings, mapping{netip.PrefixFrom(fromUint(start), remote.Bits()), remote})
	}
	return p
}

// Prefixes sind die Routen für die virtuelle Netzwerkkarte.
func (p Plan) Prefixes() []netip.Prefix {
	if p.device.IsValid() {
		return []netip.Prefix{netip.PrefixFrom(p.device, 32)}
	}
	var out []netip.Prefix
	for _, m := range p.mappings {
		out = append(out, m.local)
	}
	return out
}

func (p Plan) Routes() []Route {
	var out []Route
	for _, m := range p.mappings {
		out = append(out, Route{m.remote.String(), m.local.String()})
	}
	return out
}

// Remote übersetzt eine Zieladresse dieses PCs in die Adresse beim Agent.
func (p Plan) Remote(local netip.Addr) (netip.Addr, bool) {
	if p.device.IsValid() {
		return netip.IPv4Unspecified(), local == p.device
	}
	for _, m := range p.mappings {
		if m.local.Contains(local) {
			return fromUint(toUint(m.remote.Addr()) + toUint(local) - toUint(m.local.Addr())), true
		}
	}
	return netip.Addr{}, false
}

// Local ist die Umkehrung, für die Adresse des Geräts selbst.
func (p Plan) Local(remote netip.Addr) (netip.Addr, bool) {
	if p.device.IsValid() {
		return p.device, true
	}
	for _, m := range p.mappings {
		if m.remote.Contains(remote) {
			return fromUint(toUint(m.local.Addr()) + toUint(remote) - toUint(m.remote.Addr())), true
		}
	}
	return netip.Addr{}, false
}
