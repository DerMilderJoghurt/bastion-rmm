//go:build unix

package main

import (
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/tool"
)

// Zustand eines Netzwerkgeräts für die Checks am Server: Auslastung, Temperatur, Speicherplatz, Lüfter und Speicherverbünde.
// Was sich nicht messen lässt, bleibt leer, dann zeigt der Check „Nicht verfügbar“.

type deviceLoad struct {
	Cpu          *float64
	MemoryUsed   *int64
	MemoryTotal  *int64
	Temperature  *float64
	Volumes      []volume
	Parts        []devicePart
	FailedLogins *int
}

type volume struct {
	Name  string
	Total int64
	Free  int64
}

// devicePart ist ein Lüfter, ein Netzteil oder ein Speicherverbund. Level: ok, warn oder bad.
type devicePart struct {
	Kind, Name, State, Level string
}

func readDeviceLoad() *deviceLoad {
	l := &deviceLoad{Volumes: deviceVolumes(), FailedLogins: failedLogins()}
	before := readCounters()
	time.Sleep(time.Second)
	now := readCounters()
	if all := now.total - before.total; all > 0 {
		l.Cpu = tool.Ptr(round1(100 * float64(now.busy-before.busy) / float64(all)))
	}
	if total, used := memoryState(); total > 0 && used >= 0 {
		l.MemoryTotal, l.MemoryUsed = &total, &used
	}
	if t := hottest(temperatures()); t > 0 {
		l.Temperature = tool.Ptr(round1(t))
	}
	l.Parts = append(slices.Concat(readFans("/sys/class/hwmon"), mdArrays(tool.ReadLines("/proc/mdstat"))), poolStates()...)
	return l
}

// hottest lässt Werte weg, die kein echter Fühler liefert.
func hottest(list []float64) (highest float64) {
	for _, t := range list {
		if t > highest && t < 130 {
			highest = t
		}
	}
	return highest
}

func thermalZones(root string) (list []float64) {
	for _, pattern := range []string{"class/hwmon/hwmon*/temp*_input", "class/hwmon/hwmon*/device/temp*_input", "class/thermal/thermal_zone*/temp"} {
		files, _ := filepath.Glob(filepath.Join(root, pattern))
		for _, f := range files {
			if v, err := strconv.ParseFloat(strings.TrimSpace(tool.ReadText(f)), 64); err == nil {
				if v > 1000 {
					v /= 1000
				}
				list = append(list, v)
			}
		}
	}
	return list
}

// readFans meldet nur Lüfter, die der Treiber selbst als gestört kennzeichnet. Drehzahl 0 heißt oft nur, dass nichts angeschlossen ist.
func readFans(root string) (list []devicePart) {
	files, _ := filepath.Glob(filepath.Join(root, "hwmon*/fan*_input"))
	for _, f := range files {
		speed := tool.Number(tool.ReadText(f))
		base := strings.TrimSuffix(f, "_input")
		name := strings.TrimSpace(tool.ReadText(base + "_label"))
		if name == "" {
			name = "Lüfter " + strings.TrimPrefix(filepath.Base(base), "fan")
		}
		bad := strings.TrimSpace(tool.ReadText(base+"_fault")) == "1" || speed == 0 && strings.TrimSpace(tool.ReadText(base+"_alarm")) == "1"
		if speed == 0 && !bad {
			continue
		}
		p := devicePart{"fan", tool.Clip(name, 100), strconv.FormatInt(speed, 10) + " U/min", "ok"}
		if bad {
			p.State, p.Level = "gestört", "bad"
		}
		list = append(list, p)
	}
	return list
}

var (
	mdLine   = regexp.MustCompile(`^(md\S+)\s*:\s*(active|inactive)\b(.*)$`)
	mdDisks  = regexp.MustCompile(`\[(\d+)/(\d+)\]\s*\[[U_]+\]`)
	mdSmall  = regexp.MustCompile(`^\s*(\d+) blocks`)
	mdRepair = regexp.MustCompile(`(recovery|resync|reshape)\s*=\s*([\d.]+%)`)
)

// mdArrays liest /proc/mdstat, so wie es auch QNAP und Synology führen.
func mdArrays(lines []string) (list []devicePart) {
	for _, line := range lines {
		if m := mdLine.FindStringSubmatch(line); m != nil {
			p := devicePart{"raid", m[1], "in Ordnung", "ok"}
			if m[2] == "inactive" {
				p.State, p.Level = "nicht aktiv", "bad"
			}
			list = append(list, p)
			continue
		}
		if len(list) == 0 {
			continue
		}
		p := &list[len(list)-1]
		if m := mdDisks.FindStringSubmatch(line); m != nil && tool.Number(m[2]) < tool.Number(m[1]) {
			// QNAP legt kleine Verbünde für das System mit freien Plätzen für künftige Platten an.
			if small := mdSmall.FindStringSubmatch(line); small != nil && tool.Number(small[1]) < 20<<20 && tool.Number(m[1]) > 4 {
				continue
			}
			p.State, p.Level = m[2]+" von "+m[1]+" Festplatten", "bad"
		}
		if m := mdRepair.FindStringSubmatch(line); m != nil && p.Level != "ok" {
			p.State += ", wird wiederhergestellt (" + m[2] + ")"
		}
	}
	return list
}

func poolStates() (list []devicePart) {
	if !tool.Has("zpool") || !tool.Exists("/dev/zfs") {
		return nil
	}
	return parsePools(tool.OutputLines(10*time.Second, "zpool", "list", "-H", "-o", "name,health"))
}

func parsePools(lines []string) (list []devicePart) {
	for _, line := range lines {
		f := strings.Fields(line)
		if len(f) != 2 {
			continue
		}
		p := devicePart{"raid", f[0], "in Ordnung", "ok"}
		switch f[1] {
		case "ONLINE":
		case "DEGRADED":
			p.State, p.Level = "eingeschränkt", "bad"
		default:
			p.State, p.Level = f[1], "bad"
		}
		list = append(list, p)
	}
	return list
}

func deviceVolumes() (list []volume) {
	for _, d := range cap32(collectDrives()) {
		if d.TotalBytes > 0 {
			list = append(list, volume{d.Name, d.TotalBytes, d.FreeBytes})
		}
	}
	return list
}

// deviceAreas sind Bereiche des Inventars, die ein Check öfter braucht als alle paar Stunden.
func deviceAreas() map[string]string {
	list := map[string]string{}
	for _, a := range firewallAreas() {
		if a.kind != "opn.gateways" && a.kind != "opn.vpn" {
			continue
		}
		if text, err := a.json(); err == nil {
			list[a.kind] = text
		}
	}
	return list
}
