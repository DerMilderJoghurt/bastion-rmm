//go:build linux || darwin

package main

import (
	"cmp"
	"fmt"
	"net/netip"
	"os"
	"regexp"
	"slices"
	"strings"

	"bastion-agent/feature"
	"bastion-agent/tool"
)

// Laufwerke, Netzwerk und offene Ports eines vollständigen Agents. Sie sehen genauso aus wie beim .NET-Agent, sonst stünde nach dem Wechsel bei jedem
// Gerät eine Änderung im Verlauf, die es nicht gab.

const maxRows = 500

func likeOldAgent() {
	if osPlatform == "linux" {
		reportedVersion = func() string { return dottedVersion(kernelVersion()) }
		feature.RegisterSection(feature.Section{Field: "drives", Sum: "drives", Collect: func() (any, error) {
			list := slices.DeleteFunc(collectDrives(), func(d drive) bool {
				return d.TotalBytes < 512<<20 || strings.HasPrefix(d.Name, "/boot") || strings.HasPrefix(d.Name, "/snap")
			})
			return cap32(list), nil
		}})
	}
	feature.RegisterArea("sys.ports", func() (any, error) {
		list, err := collectPorts()
		if ports, ok := list.([]openPort); ok && err == nil {
			return joinPorts(ports), nil
		}
		return nil, err
	})
	feature.RegisterArea("sys.network", func() (any, error) {
		resolv, _ := os.ReadFile("/etc/resolv.conf")
		hosts, _ := os.ReadFile("/etc/hosts")
		name, _ := os.Hostname()
		n := systemNetwork{Routes: orderRoutes(routes()), Hosts: parseHosts(tool.Clean(string(hosts)), name)}
		n.DNS, n.Suffixes = parseResolver(tool.Clean(string(resolv)))
		n.DNS = tool.UpstreamDNS(n.DNS)
		return n, nil
	})
}

var digits = regexp.MustCompile(`\d+`)

// dottedVersion nennt den Kern wie .NET mit immer vier Zahlen: „6.8.0-45-generic“ wird zu „6.8.0.45“.
func dottedVersion(release string) string {
	found := digits.FindAllString(release, 4)
	for len(found) < 4 {
		found = append(found, "0")
	}
	return strings.Join(found, ".")
}

// joinPorts fasst IPv4 und IPv6 desselben Programms zusammen. Anschlüsse, die das System ausgehenden UDP-Gesprächen gibt, sind keine Dienste.
func joinPorts(ports []openPort) []openPort {
	type key struct {
		protocol, process string
		port              int
	}
	type group struct {
		openPort
		addresses []string
	}
	groups, order := map[key]*group{}, []key{}
	for _, p := range ports {
		if p.Protocol == "UDP" && p.Port >= 49152 {
			continue
		}
		address := strings.Trim(p.Address, "[]")
		if ip, err := netip.ParseAddr(address); err == nil {
			ip = ip.Unmap().WithZone("")
			if address = ip.String(); ip.IsUnspecified() {
				address = "Alle"
			}
		}
		k := key{p.Protocol, tool.Value(p.Process), p.Port}
		g := groups[k]
		if g == nil {
			g = &group{openPort: p}
			groups[k], order = g, append(order, k)
		}
		g.Local = g.Local && p.Local
		if !slices.Contains(g.addresses, address) {
			g.addresses = append(g.addresses, address)
		}
	}
	result := []openPort{}
	for _, k := range order {
		g := groups[k]
		slices.Sort(g.addresses)
		switch n := len(g.addresses); {
		case slices.Contains(g.addresses, "Alle"):
			g.Address = "Alle"
		case n > 4:
			g.Address = fmt.Sprintf("%s und %d weitere", strings.Join(g.addresses[:4], ", "), n-4)
		default:
			g.Address = strings.Join(g.addresses, ", ")
		}
		result = append(result, g.openPort)
	}
	slices.SortStableFunc(result, func(a, b openPort) int { return cmp.Or(a.Port-b.Port, strings.Compare(a.Protocol, b.Protocol)) })
	return result[:min(len(result), maxRows)]
}

// orderRoutes: die Standardroute zuerst, jede nur einmal.
func orderRoutes(list []route) []route {
	result, seen := []route{}, map[string]bool{}
	for _, r := range list {
		if key := fmt.Sprint(r.Target, "|", tool.Value(r.Gateway), "|", tool.Value(r.Interface), "|", metric(r)); !seen[key] {
			seen[key] = true
			result = append(result, r)
		}
	}
	rank := func(r route) int {
		if r.Target == "0.0.0.0/0" || r.Target == "::/0" {
			return 0
		}
		return 1
	}
	slices.SortStableFunc(result, func(a, b route) int {
		return cmp.Or(rank(a)-rank(b), strings.Compare(a.Target, b.Target), metric(a)-metric(b))
	})
	return result[:min(len(result), maxRows)]
}

func metric(r route) int {
	if r.Metric == nil {
		return -1
	}
	return *r.Metric
}

func parseResolver(text string) (servers, suffixes []string) {
	servers, suffixes = []string{}, []string{}
	for _, line := range tool.SplitLines(text) {
		f := strings.Fields(line)
		if len(f) < 2 {
			continue
		}
		address, _, _ := strings.Cut(f[1], "%")
		switch {
		case f[0] == "nameserver" && len(servers) < 16 && !slices.Contains(servers, address):
			servers = append(servers, address)
		case f[0] == "search" && len(suffixes) == 0:
			suffixes = append(suffixes, strings.Join(f[1:], " "))
		}
	}
	return
}

// parseHosts lässt die üblichen Einträge für das Gerät selbst weg.
func parseHosts(text, machine string) []hostEntry {
	list := []hostEntry{}
	for _, line := range tool.SplitLines(text) {
		line, _, _ = strings.Cut(line, "#")
		f := strings.Fields(line)
		if len(f) < 2 || len(list) == 200 {
			continue
		}
		ip, err := netip.ParseAddr(f[0])
		if err != nil || strings.HasPrefix(strings.ToLower(f[0]), "ff0") || strings.HasPrefix(strings.ToLower(f[0]), "fe00") || f[0] == "255.255.255.255" {
			continue
		}
		own := !slices.ContainsFunc(f[1:], func(n string) bool {
			return !strings.HasPrefix(strings.ToLower(n), "localhost") && !strings.HasPrefix(n, "ip6-") && !strings.EqualFold(n, machine)
		})
		if ip.IsLoopback() && own {
			continue
		}
		list = append(list, hostEntry{f[0], strings.Join(f[1:], " ")})
	}
	return list
}
