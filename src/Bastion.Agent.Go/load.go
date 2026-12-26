package main

import (
	"encoding/json"
	"runtime"
	"sort"
	"strings"
	"sync"
	"time"

	"bastion-agent/tool"
)

const maxProcesses = 500

var loadState struct {
	sync.Mutex
	last *counters
}

// processes misst Auslastung und Prozesse. Fragt der Taskmanager regelmäßig, zählt die Zeit seit der vorigen Frage, sonst eine halbe Sekunde.
func processes() processSnapshot {
	loadState.Lock()
	defer loadState.Unlock()
	before := loadState.last
	if before == nil || time.Since(before.at) > 15*time.Second || time.Since(before.at) < 300*time.Millisecond {
		c := readCounters()
		readProcesses(&c)
		before = &c
		time.Sleep(500 * time.Millisecond)
	}
	now := readCounters()
	list := readProcesses(&now)
	loadState.last = &now
	if system() == "homeassistant" {
		// Die Prozesse des Geräts sieht der Container nicht, die Last schon.
		all := snapshot(before, &now, nil)
		all.Processes = haProcesses()
		all.Total = len(all.Processes)
		return all
	}
	return snapshot(before, &now, list)
}

func snapshot(before, now *counters, list []process) processSnapshot {
	seconds := max(now.at.Sub(before.at).Seconds(), 0.001)
	rate := func(a, b int64, known bool) int64 {
		if !known {
			return -1
		}
		return int64(float64(max(b-a, 0)) / seconds)
	}
	total, used := memoryState()
	s := processSnapshot{Processes: []process{}, Total: len(list), Load: systemLoad{MemoryTotal: total, MemoryUsed: used,
		DiskRead: rate(before.read, now.read, now.diskKnown), DiskWrite: rate(before.write, now.write, now.diskKnown),
		NetReceive: rate(before.receive, now.receive, now.netKnow), NetSend: rate(before.send, now.send, now.netKnow)}}
	all := now.total - before.total
	if all > 0 {
		s.Load.CPU = round1(100 * float64(now.busy-before.busy) / float64(all))
	}
	cores := runtime.NumCPU()
	for i := range list {
		if old, ok := before.processes[list[i].Pid]; ok {
			// Anteil am ganzen Gerät, wie im Taskmanager von Windows.
			list[i].CPU = round1(min(100*float64(max(now.processes[list[i].Pid]-old, 0))/now.ticks/seconds/float64(cores), 100))
		}
	}
	sort.SliceStable(list, func(a, b int) bool {
		if list[a].CPU != list[b].CPU {
			return list[a].CPU > list[b].CPU
		}
		return list[a].Memory > list[b].Memory
	})
	s.Processes = append(s.Processes, list[:min(len(list), maxProcesses)]...)
	return s
}

func round1(v float64) float64 { return float64(int64(max(v, 0)*10+0.5)) / 10 }

func (s processSnapshot) text() string { data, _ := json.Marshal(s); return string(data) }

func userNames() map[string]string {
	names := map[string]string{}
	for _, line := range tool.ReadLines("/etc/passwd") {
		if p := strings.Split(line, ":"); len(p) > 2 && names[p[2]] == "" {
			names[p[2]] = p[0]
		}
	}
	return names
}

// lockedAccounts liest nur, ob ein Kennwort gesperrt ist. Die Kennwörter selbst verlassen diese Funktion nicht.
func lockedAccounts() map[string]bool {
	locked := map[string]bool{}
	for _, file := range []string{"/etc/shadow", "/etc/master.passwd"} {
		for _, line := range tool.ReadLines(file) {
			if p := strings.Split(line, ":"); len(p) > 1 && (strings.HasPrefix(p[1], "!") && len(p[1]) > 1 || strings.HasPrefix(p[1], "*LOCKED*")) {
				locked[p[0]] = true
			}
		}
	}
	return locked
}
