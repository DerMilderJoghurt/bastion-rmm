//go:build unix

package virt

import (
	"cmp"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"os"
	"regexp"
	"slices"
	"strings"

	"bastion-agent/unix/sys"
)

// VMs und Container aus dem Cluster-Dateisystem von Proxmox VE. Es liegt im Arbeitsspeicher, das kostet fast nichts, während jeder Aufruf
// von pvesh erst Perl startet. Jeder Knoten sieht dort alle Gäste des Clusters. „.vmlist“ und „.rrd“ sind laut Proxmox zur Fehlersuche
// gedacht, ihr Aufbau kann sich also ändern: Passt er nicht, fragt der Abgleich seltener über pvesh.

const cluster = "/etc/pve"

// entry ist ein Gast aus „.vmlist“. version steigt mit jeder Änderung an der Konfiguration, auch durch einen Snapshot.
type entry struct {
	id, node, status string
	version          int64
}

func readFiles() []entry {
	list, err := os.ReadFile(cluster + "/.vmlist")
	if err != nil {
		return nil
	}
	states, err := os.ReadFile(cluster + "/.rrd")
	if err != nil {
		return nil
	}
	return parseFiles(string(list), string(states))
}

var stateLine = regexp.MustCompile(`(?m)^(?:pve2(?:\.\d+)?-vm|pve-vm-[\d.]+)/(\d{1,9}):([^:\n]*):([^:\n]*):([a-z]+):`)

// parseFiles gibt nil zurück, wenn der Aufbau nicht passt oder zu keinem Gast ein Zustand dasteht, sonst eine Liste, auch eine leere.
func parseFiles(list, states string) []entry {
	var all struct {
		Ids map[string]struct {
			Type, Node *string
			Version    int64
		}
	}
	if json.Unmarshal([]byte(list), &all) != nil || all.Ids == nil {
		return nil
	}
	status := map[string]string{}
	for _, m := range stateLine.FindAllStringSubmatch(states, -1) {
		status[m[1]] = cmp.Or(status[m[1]], m[4])
	}
	guests, known := []entry{}, false
	for number, g := range all.Ids {
		if g.Type == nil || g.Node == nil {
			return nil
		}
		if *g.Type == "qemu" || *g.Type == "lxc" {
			guests = append(guests, entry{*g.Type + "/" + number, *g.Node, status[number], g.Version})
			known = known || status[number] != ""
		}
	}
	if len(guests) > 0 && !known {
		return nil
	}
	slices.SortFunc(guests, func(a, b entry) int { return cmp.Compare(a.id, b.id) })
	return guests
}

// config liest Zahl der Snapshots und Prüfsumme der Konfiguration. Der Inhalt selbst verlässt das Gerät nicht.
func config(node, id string) (snapshots *int, sum string) {
	m := guestId.FindStringSubmatch(id)
	if m == nil || !nodeName.MatchString(node) {
		return nil, ""
	}
	folder := "lxc"
	if m[1] == "qemu" {
		folder = "qemu-server"
	}
	data, err := os.ReadFile(cluster + "/nodes/" + node + "/" + folder + "/" + m[2] + ".conf")
	if err != nil {
		return nil, ""
	}
	n, sum := parseConfig(string(data))
	return &n, sum
}

var confSection = regexp.MustCompile(`^\[([A-Za-z][A-Za-z0-9_\-]*)\]\s*$`)

// parseConfig: Jeder Snapshot ist ein Abschnitt „[name]“. „[PENDING]“ sind noch nicht übernommene Änderungen, „[special:…]“ gehört Proxmox,
// „[vzdump]“ legt eine Sicherung kurz an. Die Prüfsumme lässt weg, was eine Sicherung nur vorübergehend einträgt.
func parseConfig(text string) (snapshots int, sum string) {
	skip := false
	var rest strings.Builder
	for _, line := range strings.Split(text, "\n") {
		if strings.HasPrefix(line, "[") {
			name := sys.Find(confSection, line)
			skip = name == "vzdump"
			if name != "" && name != "PENDING" && name != "vzdump" {
				snapshots++
			}
		}
		if !skip && line != "" && !strings.HasPrefix(line, "lock:") {
			rest.WriteString(line + "\n")
		}
	}
	hash := sha256.Sum256([]byte(rest.String()))
	return snapshots, hex.EncodeToString(hash[:12])
}
