//go:build unix

package device

import (
	"cmp"
	"math"
	"net"
	"slices"
	"strings"

	"bastion-agent/unix/sys"
)

// Card ist NicDto. Type: ethernet, wireless, tunnel oder other.
type Card struct {
	Name        string   `json:"name"`
	Description *string  `json:"description"`
	Type        string   `json:"type"`
	Up          bool     `json:"up"`
	Mac         *string  `json:"mac"`
	Addresses   []string `json:"addresses"` // IPv6 zuerst
	Gateways    []string `json:"gateways"`
	Dns         []string `json:"dns"`
	SpeedBps    int64    `json:"speedBps"`
	Dhcp        *bool    `json:"dhcp"`
	Metric      *int     `json:"metric"`
	Primary     bool     `json:"primary"`
	Prefixes    []int    `json:"prefixes"`
}

type networkCard struct {
	Name string   `json:"name"`
	Mac  string   `json:"mac"`
	IPv4 []string `json:"iPv4"`
	Up   bool     `json:"up"`
}

func diagonal(width, height int) *float64 {
	return sys.Ptr(math.RoundToEven(math.Sqrt(float64(width*width+height*height))/2.54*10) / 10)
}

func macText(mac net.HardwareAddr) *string {
	if len(mac) != 6 || !slices.ContainsFunc(mac, func(b byte) bool { return b != 0 }) {
		return nil
	}
	return sys.Ptr(strings.ToUpper(mac.String()))
}

// cards sind alle Schnittstellen mit ihren Adressen. Gateways und DNS ergänzt das System.
func cards() []Card {
	interfaces, _ := net.Interfaces()
	var list []Card
	for _, i := range interfaces {
		if i.Flags&net.FlagLoopback != 0 || strings.HasPrefix(i.Name, "veth") || sys.Mac && internalCard.MatchString(i.Name) {
			continue
		}
		c := Card{Name: i.Name, Type: cardType(i.Name, len(i.HardwareAddr)), Up: i.Flags&net.FlagUp != 0 && i.Flags&net.FlagRunning != 0, Mac: macText(i.HardwareAddr), Addresses: []string{}, Gateways: []string{}, Dns: []string{}, Prefixes: []int{}}
		addresses, _ := i.Addrs()
		var v4, v6 []*net.IPNet
		for _, a := range addresses {
			if n, ok := a.(*net.IPNet); ok && n.IP.To4() != nil {
				v4 = append(v4, n)
			} else if ok {
				v6 = append(v6, n)
			}
		}
		for _, n := range append(v6, v4...) {
			if len(c.Addresses) == 8 && len(v4) > 0 && n != v4[0] {
				continue
			}
			ones, _ := n.Mask.Size()
			text := n.IP.String()
			if n.IP.To4() == nil && n.IP.IsLinkLocalUnicast() && sys.Mac {
				text += "%" + i.Name
			}
			c.Addresses, c.Prefixes = append(c.Addresses, text), append(c.Prefixes, ones)
		}
		list = append(list, c)
	}
	return list
}

// networkCards sind die Karten mit eigener Adresse, darüber geht auch Wake-on-LAN.
func networkCards(list []Card) []networkCard {
	out := []networkCard{}
	for _, c := range list {
		if c.Mac == nil || c.Type != "ethernet" && c.Type != "wireless" {
			continue
		}
		n := networkCard{Name: c.Name, Mac: *c.Mac, IPv4: []string{}, Up: c.Up}
		for _, a := range c.Addresses {
			if !strings.Contains(a, ":") {
				n.IPv4 = append(n.IPv4, a)
			}
		}
		out = append(out, n)
	}
	slices.SortStableFunc(out, func(a, b networkCard) int { return first(a.Up, b.Up) })
	return out[:min(len(out), 16)]
}

func first(a, b bool) int {
	switch {
	case a == b:
		return 0
	case a:
		return -1
	}
	return 1
}

// sorted stellt die Karte nach vorn, über die das Gerät ins Netz geht: verbunden, mit Gateway, kleinste Metrik.
func sorted(list []Card) []Card {
	primary, best := -1, math.MaxInt
	for i, c := range list {
		if metric := cmp.Or(sys.Val(c.Metric), 0); c.Up && len(c.Gateways) > 0 {
			if c.Metric == nil {
				metric = math.MaxInt - 1
			}
			if metric < best {
				primary, best = i, metric
			}
		}
	}
	if primary >= 0 {
		list[primary].Primary = true
	}
	slices.SortStableFunc(list, func(a, b Card) int {
		return cmp.Or(first(a.Primary, b.Primary), first(a.Up, b.Up), cmp.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)))
	})
	return sys.List(list[:min(len(list), 32)])
}
