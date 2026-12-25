//go:build unix

package sys

// Appliance: Synology, QNAP, Unraid und TrueNAS verwalten Pakete, Benutzer und Freigaben selbst, OpenWrt ebenso. Was der Agent daran vorbei
// ändert, ist beim nächsten Start weg oder bringt die Oberfläche des Geräts durcheinander. Um diese Geräte kümmert sich der Kern.
func Appliance() bool {
	return First("/etc/synoinfo.conf", "/etc/config/uLinux.conf", "/etc/unraid-version", "/usr/bin/midclt", "/usr/local/bin/midclt", "/etc/openwrt_release") != ""
}
