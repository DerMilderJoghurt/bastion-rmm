package main

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"regexp"
	"slices"
	"strings"
	"sync"
	"syscall"
	"time"

	"bastion-agent/feature"
	"bastion-agent/tool"
)

// Erreicht dieses Gerät ein weiteres Netz? Es spricht darin ein paar übliche Adressen an, wie NetworkCheck.cs im .NET-Agent.
// Schweigen sagt nichts: Viele Firewalls verwerfen Pings einfach.

type netCheckAnswer struct {
	Own     []string         `json:"own"`
	Results []netCheckResult `json:"results"`
	Routes  []netCheckRoute  `json:"routes"`
}

type netCheckResult struct {
	Net    string `json:"net"`
	State  string `json:"state"`
	Reason string `json:"reason"`
}

type netCheckRoute struct {
	Net       string  `json:"net"`
	Gateway   *string `json:"gateway"`
	Interface *string `json:"interface"`
}

type netWay struct {
	net              netip.Prefix
	gateway, through string
}

const netCheckWait = 2 * time.Second

var (
	netCheckPorts  = []uint16{443, 445, 80, 22, 3389, 53}
	netCheckPlaces = []uint32{1, 2, 3, 4, 5, 10, 11, 20, 50, 100, 200, 250, 253}
	// Container und VMs mit NAT auf dem Gerät selbst sind kein Vorschlag. Andere VPNs schon: Hinter ihnen liegt oft genau das gesuchte Netz.
	insideCard = regexp.MustCompile(`^(lo|docker|br-[0-9a-f]{12}$|veth|virbr|cni|flannel|lxc|bastion|podman)`)
)

func checkNetworks(ctx context.Context, wanted string) feature.Result {
	var list []netip.Prefix
	for _, text := range strings.Split(wanted, ",") {
		if p, ok := extraNetwork(strings.TrimSpace(text)); ok && !slices.Contains(list, p) && len(list) < netMaxExtra {
			list = append(list, p)
		}
	}
	local := readLocalNetwork()
	own, ways := slices.Concat(local.networks, local.offered), waysOf(routes())
	answer := netCheckAnswer{Own: texts(own), Results: make([]netCheckResult, len(list)), Routes: suggestedRoutes(ways, own)}
	slots := make(chan struct{}, 64)
	var all sync.WaitGroup
	for i, p := range list {
		all.Go(func() { answer.Results[i] = checkNetwork(ctx, p, own, ways, slots) })
	}
	all.Wait()
	return feature.Answer("", answer)
}

func waysOf(list []route) (ways []netWay) {
	for _, r := range list {
		if p, err := netip.ParsePrefix(r.Target); err == nil && p.Addr().Is4() {
			ways = append(ways, netWay{p.Masked(), tool.Value(r.Gateway), tool.Value(r.Interface)})
		}
	}
	return
}

// suggestedRoutes nennt private Netze aus der Routing-Tabelle, in denen das Gerät nicht selbst hängt.
func suggestedRoutes(ways []netWay, own []netip.Prefix) []netCheckRoute {
	ways = slices.Clone(ways)
	slices.SortStableFunc(ways, func(a, b netWay) int { return a.net.Addr().Compare(b.net.Addr()) })
	list, seen := []netCheckRoute{}, map[netip.Prefix]bool{}
	for _, w := range ways {
		_, private := extraNetwork(w.net.String())
		if !private || seen[w.net] || insideCard.MatchString(strings.ToLower(w.through)) || w.net.Bits() == 32 && w.gateway == "" ||
			slices.ContainsFunc(own, func(o netip.Prefix) bool { return covers(o, w.net) }) || len(list) == netMaxExtra {
			continue
		}
		seen[w.net] = true
		list = append(list, netCheckRoute{w.net.String(), tool.Optional(w.gateway), tool.Optional(w.through)})
	}
	return list
}

// usualHosts nennt Adressen, die in Netzen üblicherweise vergeben sind.
func usualHosts(p netip.Prefix) (list []netip.Addr) {
	a := p.Masked().Addr().As4()
	base := binary.BigEndian.Uint32(a[:])
	at := func(n uint32) netip.Addr {
		return netip.AddrFrom4([4]byte(binary.BigEndian.AppendUint32(nil, base+n)))
	}
	if p.Bits() >= 31 {
		for n := range uint32(1) << (32 - p.Bits()) {
			list = append(list, at(n))
		}
		return
	}
	last := uint32(1)<<(32-p.Bits()) - 2
	for _, n := range append(slices.Clone(netCheckPlaces), min(last, 254), last) {
		if n <= last && !slices.Contains(list, at(n)) {
			list = append(list, at(n))
		}
	}
	return
}

func checkNetwork(ctx context.Context, p netip.Prefix, own []netip.Prefix, ways []netWay, slots chan struct{}) netCheckResult {
	if slices.ContainsFunc(own, func(o netip.Prefix) bool { return covers(o, p) }) {
		return netCheckResult{p.String(), "ok", "Das Gerät hängt selbst in diesem Netz."}
	}
	hosts := usualHosts(p)
	// Ein UDP-Socket sendet beim Verbinden nichts, das System sucht aber schon den Weg.
	if c, err := net.Dial("udp4", netip.AddrPortFrom(hosts[0], 9).String()); err != nil {
		return netCheckResult{p.String(), "unreachable", "Das Gerät kennt keinen Weg in dieses Netz. Ihm fehlt eine Route."}
	} else {
		c.Close()
	}
	var way *netWay
	for _, w := range ways {
		if covers(w.net, p) && (way == nil || w.net.Bits() > way.net.Bits()) {
			way = &w
		}
	}
	var mu sync.Mutex
	var open netip.Addr
	var answers []echoResult
	var all sync.WaitGroup
	try := func(do func()) {
		all.Go(func() {
			slots <- struct{}{}
			defer func() { <-slots }()
			do()
		})
	}
	for _, host := range hosts {
		try(func() {
			if r := echo(host, netCheckWait); r.status != echoSilent {
				mu.Lock()
				answers = append(answers, r)
				mu.Unlock()
			}
		})
	}
	for _, host := range slices.Compact([]netip.Addr{hosts[0], hosts[len(hosts)-1]}) {
		for _, port := range netCheckPorts {
			try(func() {
				d := net.Dialer{Timeout: netCheckWait}
				c, err := d.DialContext(ctx, "tcp4", netip.AddrPortFrom(host, port).String())
				if err == nil {
					c.Close()
				}
				// Auch „Port zu“ ist eine Antwort: Dort ist jemand.
				if err == nil || errors.Is(err, syscall.ECONNREFUSED) {
					mu.Lock()
					open = host
					mu.Unlock()
				}
			})
		}
	}
	all.Wait()
	return judgeNetwork(p, way, answers, open)
}

func judgeNetwork(p netip.Prefix, way *netWay, answers []echoResult, open netip.Addr) netCheckResult {
	first := func(status echoStatus) *echoResult {
		if i := slices.IndexFunc(answers, func(r echoResult) bool { return r.status == status }); i >= 0 {
			return &answers[i]
		}
		return nil
	}
	if r := first(echoAnswered); r != nil && !open.IsValid() {
		open = r.to
	}
	result := func(state, text string, args ...any) netCheckResult {
		return netCheckResult{p.String(), state, fmt.Sprintf(text, args...)}
	}
	if open.IsValid() {
		return result("ok", "%s hat geantwortet.", open)
	}
	if r := first(echoNoRoute); r != nil {
		return result("unreachable", "%s meldet, dass es keinen Weg in dieses Netz gibt. Dort fehlt eine Route.", r.from)
	}
	if r := first(echoProhibited); r != nil {
		return result("unreachable", "%s lässt den Zugriff nicht zu. Dort sperrt eine Firewall.", r.from)
	}
	if way != nil && way.net.Bits() > 0 {
		through := ""
		if way.gateway != "" {
			through = ", über " + way.gateway
		}
		return result("unknown", "Niemand hat geantwortet. Eine Route gibt es%s. Das Netz kann also trotzdem erreichbar sein.", through)
	}
	return result("unknown", "Niemand hat geantwortet, und eine eigene Route gibt es nicht. Der Verkehr geht zum Standardgateway. Das Netz kann trotzdem erreichbar sein, wenn der Router es kennt.")
}
