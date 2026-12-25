//go:build unix

package discovery

import (
	"encoding/binary"
	"fmt"
	"net/netip"
	"slices"
	"strconv"
	"strings"
)

const (
	maxRanges    = 16
	maxAddresses = 2048
)

func toNumber(ip netip.Addr) uint32 {
	b := ip.Unmap().As4()
	return binary.BigEndian.Uint32(b[:])
}

func fromNumber(n uint32) netip.Addr {
	return netip.AddrFrom4([4]byte{byte(n >> 24), byte(n >> 16), byte(n >> 8), byte(n)})
}

// network ist das Netz um eine Adresse.
func network(ip netip.Addr, bits int) netip.Prefix {
	return netip.PrefixFrom(ip.Unmap(), bits).Masked()
}

// ends sind erste und letzte Rechneradresse, ohne Netz- und Broadcast-Adresse.
func ends(net netip.Prefix) (first, last uint32) {
	first = toNumber(net.Addr())
	last = first + uint32(uint64(1)<<(32-net.Bits())-1)
	if net.Bits() < 31 {
		first, last = first+1, last-1
	}
	return
}

func isHost(net netip.Prefix, ip netip.Addr) bool {
	first, last := ends(net)
	n := toNumber(ip)
	return n >= first && n <= last
}

// span ist ein Bereich von Adressen, text seine Schreibweise für die Anzeige.
type span struct {
	first, last uint32
	text        string
}

func (s span) hosts() []netip.Addr {
	list := make([]netip.Addr, 0, s.last-s.first+1)
	for n := uint64(s.first); n <= uint64(s.last); n++ {
		list = append(list, fromNumber(uint32(n)))
	}
	return list
}

// parseRanges liest eigene IP-Bereiche: Netz (192.0.2.0/24), Bereich (192.0.2.10-50 oder 192.0.2.10-192.0.2.50) und einzelne Adressen,
// getrennt durch Komma, Strichpunkt oder Zeilenumbruch. problem ist ein Text für den Benutzer.
func parseRanges(text string) (ranges []span, problem string) {
	var parts []string
	for _, p := range strings.FieldsFunc(text, func(r rune) bool { return strings.ContainsRune(",;\n\r", r) }) {
		if p = strings.TrimSpace(p); p != "" {
			parts = append(parts, p)
		}
	}
	if len(parts) > maxRanges {
		return nil, fmt.Sprintf("Höchstens %d IP-Bereiche auf einmal.", maxRanges)
	}
	var total uint64
	for _, part := range parts {
		s, ok := parseRange(part)
		if !ok {
			if r := []rune(part); len(r) > 40 {
				part = string(r[:40]) + "…"
			}
			return nil, fmt.Sprintf("„%s“ ist kein IP-Bereich. Möglich sind zum Beispiel 192.0.2.0/24, 192.0.2.10-50 oder 192.0.2.7.", part)
		}
		if !slices.Contains(ranges, s) {
			ranges = append(ranges, s)
			total += uint64(s.last-s.first) + 1
		}
	}
	if total > maxAddresses {
		return nil, fmt.Sprintf("Das sind %d Adressen. Möglich sind höchstens %d auf einmal, das ist etwas weniger als acht Netze mit /24.", total, maxAddresses)
	}
	return ranges, ""
}

func parseRange(part string) (span, bool) {
	if inside, bits, ok := strings.Cut(part, "/"); ok {
		ip, good := fullAddress(strings.TrimSpace(inside))
		n, err := strconv.ParseUint(strings.TrimSpace(bits), 10, 8)
		if !good || err != nil || n < 1 || n > 32 {
			return span{}, false
		}
		net := network(ip, int(n))
		first, last := ends(net)
		return usable(first, last, net.String())
	}
	limits := strings.Split(strings.ReplaceAll(part, "–", "-"), "-")
	if len(limits) > 2 {
		return span{}, false
	}
	from, ok := fullAddress(strings.TrimSpace(limits[0]))
	if !ok {
		return span{}, false
	}
	first := toNumber(from)
	if len(limits) == 1 {
		return usable(first, first, from.String())
	}
	var last uint32
	end := strings.TrimSpace(limits[1])
	if tail, err := strconv.ParseUint(end, 10, 8); err == nil {
		last = first&0xFFFFFF00 | uint32(tail)
	} else if to, ok := fullAddress(end); ok {
		last = toNumber(to)
	} else {
		return span{}, false
	}
	if last < first {
		return span{}, false
	}
	shown := fromNumber(last).String()
	if first^last < 256 {
		shown = strconv.Itoa(int(last & 255))
	}
	return usable(first, last, from.String()+"-"+shown)
}

// usable: 0.x, 127.x und ab 224 (Multicast, reserviert) gehören zu keinem Gerät im Netz.
func usable(first, last uint32, text string) (span, bool) {
	ok := first>>24 != 0 && last>>24 < 224 && (first>>24 > 127 || last>>24 < 127)
	return span{first, last, text}, ok
}

func fullAddress(text string) (netip.Addr, bool) {
	ip, err := netip.ParseAddr(text)
	return ip, err == nil && ip.Is4()
}
