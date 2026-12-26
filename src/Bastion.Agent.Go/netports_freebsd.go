package main

import (
	"strconv"
	"strings"
	"time"

	"bastion-agent/tool"
)

func readPorts() ([]netPort, error) {
	text, err := tool.Output(10*time.Second, "ifconfig", "-a")
	if err != nil {
		return nil, err
	}
	stats, err := tool.Output(10*time.Second, "netstat", "-ibn", "--libxo", "json")
	if err != nil {
		return nil, err
	}
	counts, err := parseNetstatPorts([]byte(stats))
	if err != nil {
		return nil, err
	}
	return countPorts(parseIfconfig(text), counts), nil
}

// temperatures liest die Fühler der Prozessorkerne („45.0C“) und des Mainboards.
func temperatures() (list []float64) {
	for _, line := range tool.OutputLines(5*time.Second, "sysctl", "-n", "-i", "dev.cpu.0.temperature", "dev.cpu.1.temperature", "dev.cpu.2.temperature", "dev.cpu.3.temperature", "hw.acpi.thermal.tz0.temperature", "hw.acpi.thermal.tz1.temperature") {
		if t, err := strconv.ParseFloat(strings.TrimSuffix(strings.TrimSpace(line), "C"), 64); err == nil {
			list = append(list, t)
		}
	}
	return list
}
