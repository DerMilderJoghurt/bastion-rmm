package main

import (
	"time"

	"bastion-agent/tool"
)

func readPorts() ([]netPort, error) {
	text, err := tool.Output(10*time.Second, "/sbin/ifconfig", "-a")
	if err != nil {
		return nil, err
	}
	stats, err := tool.Output(10*time.Second, "/usr/sbin/netstat", "-ibn")
	if err != nil {
		return nil, err
	}
	return countPorts(parseIfconfig(text), parseNetstatText(stats)), nil
}

// Ohne Treiber von Apple verrät ein Mac seine Temperatur nicht.
func temperatures() []float64 { return nil }
