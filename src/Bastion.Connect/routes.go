package main

import (
	"encoding/binary"
	"hash/fnv"
	"net/netip"
	"slices"
	"strconv"
)

// Adressen auf diesem PC liegen in 198.18.0.0/15. Der Bereich ist für Messungen reserviert (RFC 2544)
// und kommt weder im Internet noch üblicherweise in Firmennetzen vor. Aufgeteilt, damit sie sich nicht in die Quere
// kommen: 198.18.0.x für die Karten dieses PCs, bis 198.18.126 für einzelne Geräte, danach Ersatzadressen für ganze Netze.
var (
	virtualRange  = netip.MustParsePrefix("198.18.0.0/15")
	smallNetworks = netip.MustParsePrefix("198.18.128.0/17") // bis /20
	largeNetworks = netip.MustParsePrefix("198.19.0.0/16")
)

// maxVPNs gleichzeitig, jedes mit eigener Netzwerkkarte.
const maxVPNs = 15

// ownAddress ist die Adresse dieses PCs auf der Karte Nummer slot (ab 0).
func ownAddress(slot int) netip.Addr { return netip.AddrFrom4([4]byte{198, 18, 0, byte(1 + slot)}) }

func adapterLabel(slot int) string {
	if slot == 0 {
		return adapterName
	}
	return adapterName + " " + strconv.Itoa(slot+1)
}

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
	return devicePlace(h.Sum32())
}

const devicePlaces = 126 * 254

// devicePlace: 198.18.1.1 bis 198.18.126.254, ohne .0 und .255
func devicePlace(n uint32) netip.Addr {
	n %= devicePlaces
	return netip.AddrFrom4([4]byte{198, 18, byte(1 + n/254), byte(1 + n%254)})
}

// planDevice weicht aus, wenn ein anderes offenes VPN die Adresse schon benutzt.
func planDevice(deviceID string, busy []netip.Prefix) Plan {
	a := deviceAddress(deviceID)
	for overlapsAny(netip.PrefixFrom(a, 32), busy) {
		a = devicePlace((uint32(a.As4()[2])-1)*254 + uint32(a.As4()[3])) // der nächste, hinter dem letzten wieder der erste
	}
	return Plan{device: a}
}

func overlapsAny(p netip.Prefix, list []netip.Prefix) bool {
	return slices.ContainsFunc(list, p.Overlaps)
}

// planNetworks übernimmt die Netze des Agents. Überschneidet sich eins mit einem Netz dieses PCs oder eines anderen
// offenen VPNs (busy), bekommt es Ersatzadressen: 192.168.1.20 wird dann z. B. zu 198.18.140.20. Welche das sind, hängt
// vom Gerät ab und nicht von der Reihenfolge, damit eine gespeicherte Verbindung nicht beim falschen Kunden landet.
func planNetworks(deviceID string, networks []string, busy []netip.Prefix) Plan {
	var p Plan
	busy = slices.Clone(busy)
	for _, text := range networks {
		remote, err := netip.ParsePrefix(text)
		if err != nil || !remote.Addr().Is4() || remote.Bits() < 16 || remote != remote.Masked() {
			p.Skipped = append(p.Skipped, text)
			continue
		}
		local := remote
		if virtualRange.Overlaps(remote) || overlapsAny(remote, busy) {
			var ok bool
			if local, ok = substitute(deviceID, remote, busy); !ok {
				p.Skipped = append(p.Skipped, text)
				continue
			}
		}
		busy = append(busy, local)
		p.mappings = append(p.mappings, mapping{local, remote})
	}
	return p
}

func substitute(deviceID string, remote netip.Prefix, busy []netip.Prefix) (netip.Prefix, bool) {
	h := fnv.New32a()
	h.Write([]byte(deviceID + " " + remote.String()))
	size := uint32(1) << (32 - remote.Bits())
	from := largeNetworks
	if remote.Bits() >= 20 {
		from = smallNetworks
	}
	places := uint32(1) << (remote.Bits() - from.Bits())
	first := h.Sum32() % places
	for i := range places {
		p := netip.PrefixFrom(fromUint(toUint(from.Addr())+(first+i)%places*size), remote.Bits())
		if !overlapsAny(p, busy) {
			return p, true
		}
	}
	return netip.Prefix{}, false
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
