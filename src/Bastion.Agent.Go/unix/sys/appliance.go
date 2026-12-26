//go:build unix

package sys

import "os"

// Appliance: Synology, QNAP, Unraid und TrueNAS verwalten Pakete, Benutzer und Freigaben selbst, OpenWrt und Home Assistant ebenso. Was der Agent daran vorbei
// ändert, ist beim nächsten Start weg oder bringt die Oberfläche des Geräts durcheinander. Um diese Geräte kümmert sich der Kern.
func Appliance() bool {
	return HomeAssistant() || First("/etc/synoinfo.conf", "/etc/config/uLinux.conf", "/etc/unraid-version", "/usr/bin/midclt", "/usr/local/bin/midclt", "/etc/openwrt_release") != ""
}

// HomeAssistant: Der Agent läuft als App unter Home Assistant OS, also in einem eigenen Container. Beides gibt der Supervisor jeder App mit.
func HomeAssistant() bool {
	return Linux && os.Getenv("SUPERVISOR_TOKEN") != "" && IsFile("/data/options.json")
}
