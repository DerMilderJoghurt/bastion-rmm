package main

import (
	"net"
	"os"
	"strconv"
	"strings"

	"bastion-agent/tool"
)

const sysNet = "/sys/class/net/"

func readPorts() ([]netPort, error) { return readPortsIn(sysNet) }

func readPortsIn(root string) ([]netPort, error) {
	entries, err := os.ReadDir(root)
	if err != nil {
		return nil, err
	}
	var list []netPort
	for _, e := range entries {
		dir := root + e.Name() + "/"
		// Die Enden der Container-Leitungen kommen und gehen, ihr Verkehr läuft über die Bridge daneben.
		if strings.HasPrefix(e.Name(), "veth") || !tool.Exists(dir+"statistics") {
			continue
		}
		count := func(name string) int64 { return tool.Number(tool.ReadText(dir + "statistics/" + name)) }
		wide := func(name string) uint64 {
			n, _ := strconv.ParseUint(strings.TrimSpace(tool.ReadText(dir+"statistics/"+name)), 10, 64)
			return n
		}
		flags, _ := strconv.ParseUint(strings.TrimPrefix(strings.TrimSpace(tool.ReadText(dir+"flags")), "0x"), 16, 32)
		p := netPort{
			Name: e.Name(), Type: linuxPortType(dir, e.Name()), Enabled: flags&1 != 0, Status: "down",
			InBytes: wide("rx_bytes"), OutBytes: wide("tx_bytes"), InErrors: count("rx_errors"), OutErrors: count("tx_errors"), InDiscards: count("rx_dropped"), OutDiscards: count("tx_dropped"),
		}
		// Tunnel und Loopback melden „unknown“, da zählt, ob sie eingeschaltet sind.
		switch state := tool.ReadText(dir + "operstate"); state {
		case "up":
			p.Status = "up"
		case "unknown", "":
			if p.Enabled && tool.ReadText(dir+"carrier") != "0" {
				p.Status = "up"
			}
		case "dormant":
			p.Status = state
		}
		if mac, err := net.ParseMAC(tool.ReadText(dir + "address")); err == nil && len(mac) == 6 && mac.String() != "00:00:00:00:00:00" {
			p.Mac = tool.Optional(macText(mac))
		}
		if alias := tool.ReadText(dir + "ifalias"); alias != "" {
			p.Alias = tool.Ptr(tool.Clip(tool.Clean(alias), 255))
		}
		if p.Status == "up" && p.Type != portTunnel && p.Type != portLoopback {
			p.Speed = max(tool.Number(tool.ReadText(dir+"speed")), 0) * 1_000_000
			switch tool.ReadText(dir + "duplex") {
			case "full":
				p.FullDuplex = tool.Ptr(true)
			case "half":
				p.FullDuplex = tool.Ptr(false)
			}
		}
		list = append(list, p)
	}
	return list, nil
}

func linuxPortType(dir, name string) int {
	switch {
	case tool.IsDir(dir + "bridge"):
		return portBridge
	case tool.IsDir(dir + "bonding"):
		return portBond
	case tool.IsDir(dir+"wireless") || tool.IsDir(dir+"phy80211") || tool.Exists(dir+"phy80211"):
		return portWifi
	}
	switch strings.TrimSpace(tool.ReadText(dir + "type")) {
	case "772":
		return portLoopback
	case "512":
		return portPPP
	case "65534", "768", "769", "776", "778", "823":
		return portTunnel
	}
	if t := portType(name); t != portLoopback {
		return t
	}
	return portEthernet
}

func temperatures() []float64 { return thermalZones("/sys") }
