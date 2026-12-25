package main

import (
	"encoding/json"
	"path/filepath"
	"regexp"
	"strings"

	"bastion-agent/tool"
)

// Lesen der Ausgaben von FreeBSD. Getrennt vom Aufruf, damit sich das auch unter Linux testen lässt.

func parseNetstatRoutes(data []byte) []route {
	var doc struct {
		Statistics struct {
			RouteInformation struct {
				RouteTable struct {
					Family []struct {
						Entry []struct {
							Destination, Gateway, Flags string
							Interface                   string `json:"interface-name"`
						} `json:"rt-entry"`
					} `json:"rt-family"`
				} `json:"route-table"`
			} `json:"route-information"`
		}
	}
	if json.Unmarshal(data, &doc) != nil {
		return nil
	}
	var list []route
	for _, family := range doc.Statistics.RouteInformation.RouteTable.Family {
		v6 := false
		for _, e := range family.Entry {
			v6 = v6 || strings.Contains(e.Destination, ":")
		}
		for _, e := range family.Entry {
			// Einzelne eigene Adressen, Loopback und die lokalen Netze von IPv6 bleiben weg.
			if strings.Contains(e.Flags, "H") && !strings.Contains(e.Flags, "G") || strings.HasPrefix(e.Interface, "lo") || strings.HasPrefix(e.Destination, "fe80") || strings.HasPrefix(e.Destination, "ff") {
				continue
			}
			r := route{Target: e.Destination, Interface: tool.Optional(e.Interface)}
			if r.Target == "default" {
				r.Target = "0.0.0.0/0"
				if v6 {
					r.Target = "::/0"
				}
			}
			if gateway, _, _ := strings.Cut(e.Gateway, "%"); strings.Contains(e.Flags, "G") {
				r.Gateway = tool.Optional(gateway)
			}
			list = append(list, r)
		}
	}
	return list
}

// parseNetstatBytes zählt den Verkehr der echten Netzwerkkarten.
func parseNetstatBytes(data []byte) (receive, send int64, ok bool) {
	var doc struct {
		Statistics struct {
			Interface []struct {
				Name     string
				Network  string
				Received int64 `json:"received-bytes"`
				Sent     int64 `json:"sent-bytes"`
			}
		}
	}
	if json.Unmarshal(data, &doc) != nil {
		return
	}
	seen := map[string]bool{}
	for _, i := range doc.Statistics.Interface {
		if seen[i.Name] || !strings.HasPrefix(i.Network, "<Link") || bsdVirtual.MatchString(i.Name) {
			continue
		}
		seen[i.Name] = true
		receive, send, ok = receive+i.Received, send+i.Sent, true
	}
	return
}

// Der Verkehr dieser Schnittstellen zählt schon über eine Karte.
var bsdVirtual = regexp.MustCompile(`^(?:lo|lagg|vlan|bridge|enc|pflog|pfsync|wg|ovpnc|ovpns|tun|tap|gif|gre|ipsec|epair|vxlan|stf|zt)\d|[._]`)

// parseIostat liest „iostat -Ix“: gelesene und geschriebene KiB seit dem Start je Laufwerk.
func parseIostat(text string) (read, write int64, ok bool) {
	columns := map[string]int{}
	for _, line := range tool.SplitLines(text) {
		f := strings.Fields(line)
		if f[0] == "device" {
			for i, name := range f {
				columns[name] = i
			}
			continue
		}
		r, hasRead := columns["kr/i"]
		w, hasWrite := columns["kw/i"]
		if !hasRead || !hasWrite || len(f) <= max(r, w) || strings.HasPrefix(f[0], "pass") || strings.HasPrefix(f[0], "cd") || strings.HasPrefix(f[0], "md") {
			continue
		}
		read, write, ok = read+tool.Number(f[r])*1024, write+tool.Number(f[w])*1024, true
	}
	return
}

func parseSockstat(text string) []openPort {
	list := []openPort{}
	for _, line := range tool.SplitLines(text) {
		f := strings.Fields(line)
		if len(f) < 6 || f[0] == "USER" {
			continue
		}
		// Programmnamen können Leerzeichen enthalten, deshalb wird die Spalte mit dem Protokoll gesucht.
		at := -1
		for i := 3; i < len(f)-1; i++ {
			if strings.HasPrefix(f[i], "tcp") || strings.HasPrefix(f[i], "udp") {
				at = i
				break
			}
		}
		if at < 0 {
			continue
		}
		address := f[at+1]
		colon := strings.LastIndexByte(address, ':')
		if colon < 0 || address[colon+1:] == "*" {
			continue
		}
		// Neuere Versionen schreiben IPv6 schon in Klammern. Ohne -w ist die Spalte schmal, dann fehlt am Ende die Klammer samt Port.
		ip := strings.TrimPrefix(address[:colon], "[")
		if ip != address[:colon] && !strings.HasSuffix(ip, "]") {
			continue
		}
		ip = strings.TrimSuffix(ip, "]")
		if ip == "*" {
			ip = "0.0.0.0"
			if strings.Contains(f[at], "6") {
				ip = "[::]"
			}
		} else if strings.Contains(ip, ":") {
			ip = "[" + ip + "]"
		}
		list = append(list, openPort{Protocol: strings.ToUpper(f[at][:3]), Port: int(tool.Number(address[colon+1:])), Address: ip, Local: isLocal(ip), Process: tool.Optional(strings.Join(f[1:at-2], " "))})
	}
	return list
}

// cpuTicks rechnet die Zeit von ps („12:34.56“ oder „1-02:03:04“) in Hundertstelsekunden um.
func cpuTicks(text string) int64 {
	days := int64(0)
	if d, rest, ok := strings.Cut(text, "-"); ok {
		days, text = tool.Number(d), rest
	}
	whole, part, _ := strings.Cut(strings.ReplaceAll(text, ",", "."), ".")
	var seconds int64
	for _, p := range strings.Split(whole, ":") {
		seconds = seconds*60 + tool.Number(p)
	}
	return (days*86400+seconds)*100 + tool.Number((part + "00")[:2])
}

var media = regexp.MustCompile(`media:.*?\((\d+)(G?)[Bb]ase`)

func mediaSpeed(ifconfig string) int64 {
	m := media.FindStringSubmatch(ifconfig)
	if m == nil {
		return 0
	}
	speed := tool.Number(m[1]) * 1_000_000
	if m[2] == "G" {
		speed *= 1000
	}
	return speed
}

// shutdownFrom sucht in den laufenden Befehlen, wer das System gerade beendet.
func shutdownFrom(commands []string) string {
	for _, c := range commands {
		f := strings.Fields(c)
		if len(f) == 0 {
			continue
		}
		name := filepath.Base(strings.TrimLeft(f[0], "-"))
		if name == "busybox" && len(f) > 1 {
			f = f[1:]
			name = f[0]
		}
		switch name {
		case "reboot", "rc.reboot":
			return "restart"
		case "poweroff", "halt", "rc.halt":
			return "shutdown"
		case "openrc":
			if len(f) > 1 && f[1] == "reboot" {
				return "restart"
			}
		case "shutdown", "shutdown:":
			for _, option := range f[1:] {
				switch option {
				case "-r":
					return "restart"
				case "-h", "-p", "-P":
					return "shutdown"
				}
			}
		}
	}
	return ""
}
