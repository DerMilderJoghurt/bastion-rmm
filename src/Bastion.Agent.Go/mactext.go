package main

import (
	"net/netip"
	"path"
	"regexp"
	"strconv"
	"strings"

	"bastion-agent/tool"
)

// Lesen der Ausgaben von macOS. Getrennt vom Aufruf, damit sich das auch unter Linux testen lässt.

// parseMacRoutes liest „netstat -rn -f inet“.
func parseMacRoutes(text string) []route {
	var list []route
	inside := false
	for _, line := range tool.SplitLines(text) {
		f := strings.Fields(line)
		if !inside || len(f) < 4 {
			inside = inside || len(f) > 0 && f[0] == "Destination"
			continue
		}
		// H = einzelner Rechner, m = Multicast.
		if strings.ContainsAny(f[2], "Hm") || strings.HasPrefix(f[0], "127") || strings.HasPrefix(f[0], "224.") || strings.HasPrefix(f[0], "255.") {
			continue
		}
		r := route{Target: macTarget(f[0]), Interface: tool.Optional(f[3])}
		if _, err := netip.ParseAddr(f[1]); err == nil {
			r.Gateway = tool.Ptr(f[1])
		}
		list = append(list, r)
	}
	return list
}

// macTarget: macOS kürzt. „192.168.1“ steht für 192.168.1.0/24, „10/8“ für 10.0.0.0/8.
func macTarget(text string) string {
	if text == "default" {
		return "0.0.0.0/0"
	}
	address, bits, ok := strings.Cut(text, "/")
	octets := strings.Split(address, ".")
	if !ok {
		bits = strconv.Itoa(8 * len(octets))
	}
	for len(octets) < 4 {
		octets = append(octets, "0")
	}
	return strings.Join(octets, ".") + "/" + bits
}

// parseLsof liest „lsof -F cn“: eine Zeile je Programm (c) und je Anschluss (n).
func parseLsof(text, protocol string) []openPort {
	var list []openPort
	var process *string
	for _, line := range tool.SplitLines(text) {
		if line[0] == 'c' {
			process = tool.Optional(line[1:])
			continue
		}
		at := strings.LastIndexByte(line, ':')
		if line[0] != 'n' || at < 1 || strings.Contains(line, "->") {
			continue
		}
		port, err := strconv.ParseUint(line[at+1:], 10, 16)
		if err != nil {
			continue
		}
		address := line[1:at]
		if address == "*" {
			address = "0.0.0.0"
		}
		list = append(list, openPort{Protocol: protocol, Port: int(port), Address: address, Local: isLocal(address), Process: process})
	}
	return list
}

// Nur echte Karten zählen, der Verkehr durch ein VPN oder eine Brücke liefe sonst doppelt.
var macCard = regexp.MustCompile(`^(en|ppp|pdp_ip)\d+\*?$`)

// parseMacBytes liest „netstat -ibn“. Fehlt die Hardware-Adresse, ist die Zeile kürzer, deshalb zählen die Spalten von hinten.
func parseMacBytes(text string) (receive, send int64, ok bool) {
	for _, line := range tool.SplitLines(text) {
		f := strings.Fields(line)
		if len(f) < 10 || !strings.HasPrefix(f[2], "<Link#") || !macCard.MatchString(f[0]) {
			continue
		}
		receive, send, ok = receive+tool.Number(f[len(f)-5]), send+tool.Number(f[len(f)-2]), true
	}
	return
}

var macDisk = regexp.MustCompile(`"Bytes \((Read|Write)\)"=(\d+)`)

// parseMacDisks zählt aus ioreg, was alle Laufwerke seit dem Start gelesen und geschrieben haben.
func parseMacDisks(text string) (read, write int64, ok bool) {
	for _, m := range macDisk.FindAllStringSubmatch(text, -1) {
		if ok = true; m[1] == "Read" {
			read += tool.Number(m[2])
		} else {
			write += tool.Number(m[2])
		}
	}
	return
}

var macProcess = regexp.MustCompile(`^\s*(\d+)\s+(\S.*?)\s+(\d+)\s+((?:\d+-)?[\d:]+[.,]\d+)\s+(\S.*)$`)

// parseMacProcesses liest „ps -o pid=,user=,rss=,time=,comm=“. Am Mac steht unter comm der ganze Pfad.
func parseMacProcesses(text string, times map[int]int64) []process {
	var list []process
	for _, line := range tool.SplitLines(text) {
		m := macProcess.FindStringSubmatch(line)
		if m == nil {
			continue
		}
		pid := int(tool.Number(m[1]))
		times[pid] = cpuTicks(m[4])
		list = append(list, process{Pid: pid, Name: path.Base(strings.TrimSpace(m[5])), Memory: tool.Number(m[3]) * 1024, User: tool.Ptr(m[2])})
	}
	return list
}

// macPages sind die Zähler aus vm_statistics64, soweit sie für den belegten Speicher nötig sind.
type macPages struct{ wired, purgeable, compressed, internal uint32 }

// used rechnet wie die Aktivitätsanzeige: Programme, reservierter und komprimierter Speicher. Zwischengespeicherte Dateien zählen nicht.
func (p macPages) used(page int64) int64 {
	return (int64(p.internal) - int64(p.purgeable) + int64(p.wired) + int64(p.compressed)) * page
}
