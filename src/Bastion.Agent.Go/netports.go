package main

import (
	"context"
	"encoding/json"
	"fmt"
	"hash/fnv"
	"net"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/feature"
	"bastion-agent/tool"
)

// Schnittstellen mit ihren Zählern (ab 0.87.0), in derselben Form wie bei Geräten, die Bastion über SNMP liest. Der Server fragt sie nur bei Netzwerkgeräten mit Agent ab.

type netPort struct {
	Index                                        int
	Name                                         string
	Alias                                        *string
	Type                                         int   // ifType wie bei SNMP
	Speed                                        int64 // Bit pro Sekunde, 0 = unbekannt
	Mac                                          *string
	Enabled                                      bool
	Status                                       string
	InBytes, OutBytes                            uint64
	Wide                                         bool
	InErrors, OutErrors, InDiscards, OutDiscards int64
	FullDuplex                                   *bool
}

type netPorts struct {
	MeasuredUtc   time.Time
	UptimeSeconds int64
	Interfaces    []netPort
	Load          *deviceLoad       `json:",omitempty"`
	Areas         map[string]string `json:",omitempty"`
	Talkers       []talker          `json:",omitzero"`
}

const (
	portEthernet = 6
	portPPP      = 23
	portLoopback = 24
	portWifi     = 71
	portTunnel   = 131
	portVlan     = 135
	portBond     = 161
	portBridge   = 209
	maxPorts     = 512
)

func init() { feature.RegisterAction("net.ports", portsAction) }

func portsAction(context.Context, feature.Host, feature.Request) feature.Result {
	list, err := readPorts()
	if err != nil {
		return feature.Failed("Die Schnittstellen lassen sich nicht lesen: " + err.Error())
	}
	names := interfaceNames()
	for i := range list {
		p := &list[i]
		p.Index, p.Wide = portIndex(p.Name), true
		if label := names[p.Name]; label != "" && label != p.Name {
			p.Alias = tool.Ptr(tool.Clip(label, 255))
		}
	}
	slices.SortStableFunc(list, func(a, b netPort) int { return portRank(a) - portRank(b) })
	list = list[:min(len(list), maxPorts)]
	return feature.Answer(fmt.Sprintf("%d Schnittstellen", len(list)), netPorts{MeasuredUtc: time.Now().UTC(), UptimeSeconds: int64(uptime().Seconds()), Interfaces: list, Load: readDeviceLoad(), Areas: deviceAreas(), Talkers: readTalkers()})
}

// portIndex bleibt nach einem Neustart gleich, anders als die Nummer im Kern. Sonst gehörte der Verlauf danach zu einer anderen Schnittstelle.
func portIndex(name string) int {
	h := fnv.New32a()
	h.Write([]byte(name))
	return int(h.Sum32() & 0x7fffffff)
}

// portRank: erst was einen Namen hat, dann echte Karten, zuletzt Loopback.
func portRank(p netPort) int {
	switch {
	case p.Alias != nil:
		return 0
	case p.Type == portEthernet || p.Type == portWifi:
		return 1
	case p.Type == portLoopback:
		return 3
	}
	return 2
}

func portType(name string) int {
	switch adapterType(name) {
	case "VPN":
		return portTunnel
	case "WLAN":
		return portWifi
	case "Bridge":
		return portBridge
	case "Bond":
		return portBond
	case "VLAN":
		return portVlan
	case "PPP":
		return portPPP
	}
	if strings.HasPrefix(name, "lo") {
		return portLoopback
	}
	return portEthernet
}

var (
	// Diese Schnittstellen zählen nichts, was im Netz unterwegs ist.
	bsdInternal = regexp.MustCompile(`^(?:enc|pflog|pfsync|usbus|stf|gif|XHC|anpi|ap|awdl|llw)\d`)
	bsdBlock    = regexp.MustCompile(`^([^\s:]+): flags=[0-9a-f]+<([^>]*)>`)
	bsdCarrier  = regexp.MustCompile(`(?m)^\s+status: (.+)$`)
	bsdEther    = regexp.MustCompile(`(?m)^\s+ether ([0-9a-f:]{17})`)
)

// parseIfconfig liest die Ausgabe von „ifconfig -a“ unter FreeBSD und macOS.
func parseIfconfig(text string) []netPort {
	var list []netPort
	var block strings.Builder
	done := func() {
		b := block.String()
		block.Reset()
		m := bsdBlock.FindStringSubmatch(b)
		if m == nil || bsdInternal.MatchString(m[1]) {
			return
		}
		flags := strings.Split(m[2], ",")
		p := netPort{Name: m[1], Type: portType(m[1]), Enabled: slices.Contains(flags, "UP"), Status: "down", Speed: mediaSpeed(b)}
		if slices.Contains(flags, "RUNNING") && p.Enabled {
			p.Status = "up"
		}
		if c := bsdCarrier.FindStringSubmatch(b); c != nil && c[1] != "active" && c[1] != "associated" && c[1] != "running" {
			p.Status = "down"
		}
		if e := bsdEther.FindStringSubmatch(b); e != nil && e[1] != "00:00:00:00:00:00" {
			if mac, err := net.ParseMAC(e[1]); err == nil {
				p.Mac = tool.Optional(macText(mac))
			}
		}
		if p.Status == "down" {
			p.Speed = 0
		} else if strings.Contains(b, "full-duplex") {
			p.FullDuplex = tool.Ptr(true)
		} else if strings.Contains(b, "half-duplex") {
			p.FullDuplex = tool.Ptr(false)
		}
		list = append(list, p)
	}
	for _, line := range strings.Split(text, "\n") {
		if line != "" && line[0] != ' ' && line[0] != '\t' {
			done()
		}
		block.WriteString(line + "\n")
	}
	done()
	return list
}

type portCount struct{ in, out, inErrors, outErrors, drops int64 }

// parseNetstatPorts liest „netstat -ibn --libxo json“ von FreeBSD, eine Zeile je Schnittstelle.
func parseNetstatPorts(data []byte) (map[string]portCount, error) {
	var doc struct {
		Statistics struct {
			Interface []struct {
				Name     string
				Network  string
				In       int64 `json:"received-bytes"`
				Out      int64 `json:"sent-bytes"`
				InError  int64 `json:"received-errors"`
				OutError int64 `json:"send-errors"`
				Dropped  int64 `json:"dropped-packets"`
			}
		}
	}
	if err := json.Unmarshal(data, &doc); err != nil {
		return nil, err
	}
	found := map[string]portCount{}
	for _, i := range doc.Statistics.Interface {
		if _, known := found[i.Name]; !known && strings.HasPrefix(i.Network, "<Link") {
			found[i.Name] = portCount{i.In, i.Out, i.InError, i.OutError, i.Dropped}
		}
	}
	return found, nil
}

// parseNetstatText liest „netstat -ibn“ von macOS. Die Spalte Address fehlt manchmal, deshalb zählen die Spalten von rechts.
func parseNetstatText(text string) map[string]portCount {
	found := map[string]portCount{}
	for _, line := range tool.SplitLines(text) {
		f := strings.Fields(line)
		if len(f) < 10 || !strings.HasPrefix(f[2], "<Link") {
			continue
		}
		name, n := strings.TrimSuffix(f[0], "*"), f[len(f)-7:]
		if _, known := found[name]; !known {
			found[name] = portCount{in: tool.Number(n[2]), out: tool.Number(n[5]), inErrors: tool.Number(n[1]), outErrors: tool.Number(n[4])}
		}
	}
	return found
}

func countPorts(list []netPort, counts map[string]portCount) []netPort {
	for i := range list {
		c := counts[list[i].Name]
		p := &list[i]
		p.InBytes, p.OutBytes, p.InErrors, p.OutErrors, p.InDiscards = uint64(max(c.in, 0)), uint64(max(c.out, 0)), c.inErrors, c.outErrors, c.drops
	}
	return list
}
