package tool

import (
	"crypto/sha256"
	"encoding/hex"
	"slices"
	"strings"
)

// MachineID ist die Kennung, an der Bastion ein Gerät nach einer Neuinstallation des Agents wiedererkennt: die UUID aus dem BIOS. Hat es keine, etwa ein Container unter
// Proxmox oder ein Raspberry Pi, steht dort eine, die nur für Bastion aus /etc/machine-id entsteht. Die selbst soll laut machine-id(5) niemand weitergeben.
func MachineID(uuid, virtualKind string) string {
	return machineID(uuid, virtualKind, ReadText("/etc/machine-id"))
}

func machineID(uuid, virtualKind, installed string) string {
	if genuine(strings.ReplaceAll(uuid, "-", "")) {
		return uuid
	}
	installed = strings.TrimSpace(installed)
	// Bei Docker und Podman steckt sie im Abbild und wäre überall gleich.
	if slices.Contains([]string{"docker", "podman", "container"}, virtualKind) || !genuine(installed) {
		return uuid
	}
	sum := sha256.Sum256([]byte("Bastion RMM\n" + strings.ToLower(installed)))
	h := hex.EncodeToString(sum[:16])
	return h[:8] + "-" + h[8:12] + "-" + h[12:16] + "-" + h[16:20] + "-" + h[20:]
}

// genuine: 32 Ziffern, die nicht nach Platzhalter aussehen. Eine bekannte Attrappe von Mainboards zählt nur hoch.
func genuine(id string) bool {
	id = strings.ToLower(id)
	if _, err := hex.DecodeString(id); err != nil || len(id) != 32 || id == "03000200040005000006000700080009" {
		return false
	}
	digits := map[rune]bool{}
	for _, d := range id {
		digits[d] = true
	}
	return len(digits) > 4
}
