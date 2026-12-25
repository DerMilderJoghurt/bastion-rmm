//go:build unix

package pkgs

import (
	"bufio"
	"cmp"
	"context"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// ---------- Firmware über fwupd ----------

// firmware gibt es nur auf echten Geräten mit fwupd: In VMs und Containern gibt es keine eigene.
func firmware(ctx context.Context, notes *[]string) []Extra {
	if !sys.IsFile("/usr/bin/fwupdmgr") {
		return nil
	}
	if _, virt := sys.Stdout(ctx, 10*time.Second, "/usr/bin/systemd-detect-virt"); strings.TrimSpace(virt) != "none" {
		return nil
	}
	code, out := sys.Stdout(ctx, 2*time.Minute, "/usr/bin/fwupdmgr", "get-updates", "--json")
	// 2 = nichts zu tun, 3 = kein passendes Gerät.
	if code == 2 || code == 3 {
		return nil
	}
	list, err := parseFirmware(out)
	if err != nil {
		*notes = append(*notes, fmt.Sprintf("fwupd antwortet nicht verständlich (Code %d).", code))
	}
	return list
}

func parseFirmware(text string) ([]Extra, error) {
	var data struct {
		Devices []struct {
			Name, DeviceId, Version string
			Releases                []struct{ Version string }
		}
	}
	if err := sys.Unmarshal([]byte(text), &data); err != nil {
		return nil, err
	}
	var list []Extra
	for _, d := range data.Devices {
		if len(d.Releases) == 0 || d.Name == "" {
			continue
		}
		// fwupd nennt die neueste Fassung zuerst.
		list = append(list, Extra{Id: "firmware:" + or(d.DeviceId, fmt.Sprint(len(list))), Name: d.Name, Source: "firmware", Version: sys.Str(d.Version), Available: sys.Str(d.Releases[0].Version),
			Note: sys.Ptr("Firmware spielt Bastion nicht ein. Am Gerät geht das mit „fwupdmgr update“, meist mit Neustart."), RebootRequired: true})
	}
	return list, nil
}

// ---------- Dienste, die nach einem Update noch mit alten Dateien laufen ----------

var (
	deletedCode = regexp.MustCompile(`^\S+ \S*x\S* \S+ \S+ [1-9]\d* +(/.+) \(deleted\)$`)
	guestGroup  = regexp.MustCompile(`/(docker|lxc|lxc\.payload|lxc\.monitor|kubepods|libpod|machine\.slice|qemu\.slice)(/|\.|-|$)|docker-`)
	unitGroup   = regexp.MustCompile(`/system\.slice/(?:[^/]+\.slice/)*([A-Za-z0-9@_.:\\-]+\.service)`)
	// Der Neustart dieser Dienste trifft Sitzungen oder das ganze System. Sie brauchen einen Neustart des Geräts.
	rebootUnits = regexp.MustCompile(`^(dbus(-broker)?|systemd-logind|polkit|gdm3?|lightdm|sddm|display-manager|user@.*|getty@.*|serial-getty@.*|console-getty|container-getty@.*|NetworkManager|systemd-networkd|networking|wpa_supplicant|pve-cluster|corosync|watchdog-mux|pve-ha-(crm|lrm)|libvirtd|virtqemud|auditd)\.service$`)
)

// replacedFile liest aus einer Zeile von /proc/PID/maps den ausführbaren Teil einer Datei, die es so nicht mehr gibt. Nur
// Programme und Bibliotheken des Systems zählen, keine Zwischenspeicher in /tmp, /dev oder im Datenordner eines Programms.
func replacedFile(line string) string {
	path := sys.Find(deletedCode, line)
	for _, prefix := range []string{"/usr/", "/lib", "/bin/", "/sbin/"} {
		if strings.HasPrefix(path, prefix) {
			return path
		}
	}
	return ""
}

// unitOf nennt den Dienst aus /proc/PID/cgroup, leer bei Anmeldesitzungen, Containern und Gästen (deren Dateien gehören
// nicht zu diesem System).
func unitOf(cgroup string) string {
	for _, line := range sys.Lines(cgroup) {
		f := strings.SplitN(line, ":", 3)
		path := strings.TrimSpace(at(f, 2))
		if guestGroup.MatchString(path) {
			return ""
		}
		if unit := sys.Find(unitGroup, path); unit != "" {
			return unit
		}
	}
	return ""
}

func oldServices() []Extra {
	units := map[string]map[string]bool{}
	dirs, _ := filepath.Glob("/proc/[0-9]*")
	for _, dir := range dirs {
		unit := unitOf(sys.File(dir + "/cgroup"))
		// Der eigene Dienst startet beim nächsten Agent-Update neu; mitten im Auftrag wäre die Antwort weg.
		if unit == "" || unit == "bastion-agent.service" {
			continue
		}
		maps, err := os.Open(dir + "/maps")
		if err != nil {
			continue // Prozesse enden, während wir lesen.
		}
		for lines := bufio.NewScanner(maps); lines.Scan(); {
			if file := replacedFile(lines.Text()); file != "" {
				if units[unit] == nil {
					units[unit] = map[string]bool{}
				}
				units[unit][filepath.Base(file)] = true
			}
		}
		maps.Close()
	}
	var list []Extra
	for unit, found := range units {
		var files []string
		for file := range found {
			files = append(files, file)
		}
		slices.Sort(files)
		note := "Läuft noch mit ersetzten Dateien: " + strings.Join(files[:min(len(files), 3)], ", ")
		if len(files) > 3 {
			note += fmt.Sprintf(" und %d weitere", len(files)-3)
		}
		note += "."
		x := Extra{Id: "service:" + unit, Name: strings.TrimSuffix(unit, ".service"), Source: "service", RebootRequired: rebootUnits.MatchString(unit)}
		if x.RebootRequired {
			note += " Erst ein Neustart des Geräts bringt den neuen Stand."
		} else {
			x.Action = sys.Ptr("restart")
			if unit == "docker.service" || unit == "containerd.service" || unit == "podman.service" {
				note += " Ein Neustart kann laufende Container anhalten."
			}
		}
		x.Note = &note
		list = append(list, x)
	}
	slices.SortFunc(list, func(a, b Extra) int { return cmp.Compare(a.Id, b.Id) })
	return list
}

// RebootPending: Steht ein Neustart aus, und warum?
func RebootPending() (bool, []string) {
	if small() != nil && Reboot != nil {
		return Reboot()
	}
	if sys.Linux && sys.Exists("/var/run/reboot-required") {
		return true, []string{"Systemupdate"}
	}
	return false, []string{}
}
