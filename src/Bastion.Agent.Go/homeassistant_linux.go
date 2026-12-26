package main

import (
	"strings"

	"golang.org/x/sys/unix"

	"bastion-agent/tool"
	"bastion-agent/unix/ha"
	"bastion-agent/unix/homeassistant"
)

func haDetails(d *systemDetails) {
	machine := ha.Info("/info").Get("machine").Text()
	d.Domain = nil
	if d.Model != nil {
		return
	}
	board := map[string]string{}
	for _, line := range tool.ReadLines("/proc/cpuinfo") {
		if key, v, ok := strings.Cut(line, ":"); ok {
			board[strings.TrimSpace(key)] = strings.TrimSpace(v)
		}
	}
	// Den Gerätebaum gibt Docker nicht weiter, der Raspberry Pi steht auch hier.
	d.Model = tool.Optional(tool.FirstOf(board["Model"], homeassistant.Machine(machine)))
	if serial := board["Serial"]; strings.Trim(serial, "0") != "" && serialPattern.MatchString(serial) {
		d.SerialNumber = &serial
	}
	switch {
	case strings.HasPrefix(machine, "raspberrypi"):
		d.Manufacturer = tool.Ptr("Raspberry Pi")
	case machine == "green" || machine == "yellow":
		d.Manufacturer = tool.Ptr("Nabu Casa")
	}
}

// haDrives: Home Assistant OS legt alles auf einen Datenträger, das übrige System ist fest. Im Container steht er unter /data.
func haDrives() []drive {
	var s unix.Statfs_t
	if unix.Statfs("/data", &s) != nil || s.Blocks == 0 {
		return []drive{}
	}
	size := int64(s.Frsize)
	if size == 0 {
		size = int64(s.Bsize)
	}
	d := drive{Name: "/", Label: tool.Ptr("Home Assistant"), TotalBytes: int64(s.Blocks) * size, FreeBytes: int64(s.Bavail) * size, IsSystem: true}
	for _, line := range tool.ReadLines("/proc/mounts") {
		if f := strings.Fields(line); len(f) > 2 && f[1] == "/data" {
			d.Format, d.Ssd = tool.Ptr(f[2]), isFlash(f[0])
		}
	}
	return []drive{d}
}
