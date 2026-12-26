package main

import (
	"os"
	"regexp"
	"strings"
	"sync"
	"time"

	"bastion-agent/tool"
)

// system erkennt, worauf der Agent läuft. Davon hängt ab, wie er Dienste, Programme und Versionen liest.
var system = sync.OnceValue(func() string { return detectSystem("/") })

func detectSystem(root string) string {
	if osPlatform == "macos" {
		return osPlatform
	}
	if root == "/" && onHomeAssistant() {
		return "homeassistant"
	}
	at := func(path string) bool { return tool.Exists(root + strings.TrimPrefix(path, "/")) }
	switch {
	case at("/usr/local/opnsense/version/core") || at("/usr/local/sbin/opnsense-version"):
		return "opnsense"
	case at("/etc/platform") && at("/etc/inc/globals.inc"), at("/usr/local/sbin/pfSsh.php"):
		return "pfsense"
	case at("/etc/openwrt_release"):
		return "openwrt"
	case at("/etc/synoinfo.conf"):
		return "synology"
	case at("/etc/config/uLinux.conf"):
		return "qnap"
	case at("/etc/unraid-version"):
		return "unraid"
	case at("/usr/bin/midclt"), at("/usr/local/bin/midclt"):
		return "truenas"
	case at("/etc/alpine-release"):
		return "alpine"
	}
	return osPlatform
}

// serviceManager nennt, womit das System seine Dienste verwaltet.
var serviceManager = sync.OnceValue(func() string {
	switch s := system(); {
	case s == "opnsense" || s == "pfsense" || s == "homeassistant":
		return s
	case osPlatform == "freebsd":
		return "freebsd"
	case osPlatform == "macos":
		return "launchd"
	case tool.IsDir("/run/systemd/system"):
		return "systemd"
	case s == "openwrt":
		return "procd"
	case s == "qnap" || s == "synology":
		return s
	case tool.IsDir("/run/openrc") || tool.IsExecutable("/sbin/openrc"):
		return "openrc"
	}
	return "sysv"
})

var quoted = regexp.MustCompile(`^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*["']?(.*?)["']?\s*$`)

// readPairs liest Dateien aus Zeilen der Form NAME="Wert".
func readPairs(path string) map[string]string {
	pairs := map[string]string{}
	for _, line := range tool.ReadLines(path) {
		if m := quoted.FindStringSubmatch(line); m != nil {
			pairs[m[1]] = m[2]
		}
	}
	return pairs
}

// readSections liest Dateien mit [Abschnitten], so wie QNAP seine Programme verzeichnet.
func readSections(path string) (names []string, sections map[string]map[string]string) {
	sections = map[string]map[string]string{}
	var current map[string]string
	for _, line := range tool.ReadLines(path) {
		line = strings.TrimSpace(line)
		if strings.HasPrefix(line, "[") && strings.HasSuffix(line, "]") {
			name := line[1 : len(line)-1]
			current = map[string]string{}
			names = append(names, name)
			sections[name] = current
		} else if key, v, ok := strings.Cut(line, "="); ok && current != nil {
			current[strings.TrimSpace(key)] = strings.Trim(strings.TrimSpace(v), `"`)
		}
	}
	return
}

// hostName ist der Name des Geräts. Im Container von Home Assistant ist es nicht der eigene.
func hostName() string {
	if system() == "homeassistant" {
		if name := haHost(); name != "" {
			return name
		}
	}
	name, _ := os.Hostname()
	return name
}

// osDescription nennt das System so, wie es sich selbst nennt.
func osDescription() string {
	if system() == "homeassistant" {
		return haDescription()
	}
	return ownDescription()
}

var ownDescription = sync.OnceValue(func() string {
	switch system() {
	case "opnsense":
		p := opnsenseProduct()
		return strings.TrimSpace(tool.FirstOf(p.Name, "OPNsense") + " " + p.Version)
	case "pfsense":
		return strings.TrimSpace(tool.FirstOf(tool.ReadText("/etc/product_label"), "pfSense") + " " + tool.ReadText("/etc/version"))
	case "synology":
		v := readPairs("/etc/VERSION")
		text := "Synology DSM " + tool.FirstOf(v["productversion"], v["majorversion"]+"."+v["minorversion"])
		if u := v["smallfixnumber"]; u != "" && u != "0" {
			text += " Update " + u
		}
		return text
	case "qnap":
		_, s := readSections("/etc/config/uLinux.conf")
		return strings.TrimSpace("QNAP QTS " + s["System"]["Version"])
	case "unraid":
		return "Unraid " + readPairs("/etc/unraid-version")["version"]
	case "truenas":
		if v := tool.FirstOf(tool.ReadText("/etc/version")); v != "" {
			return "TrueNAS " + strings.TrimPrefix(strings.TrimPrefix(v, "TrueNAS-"), "SCALE-")
		}
	}
	if osPlatform == "macos" {
		return "macOS " + kernelVersion()
	}
	release := readPairs("/etc/os-release")
	if name := tool.FirstOf(release["PRETTY_NAME"], release["NAME"]); name != "" {
		return name
	}
	if name := tool.FirstOf(readPairs("/etc/openwrt_release")["DISTRIB_DESCRIPTION"], tool.ReadText("/etc/redhat-release")); name != "" {
		return name
	}
	if v := tool.ReadText("/etc/debian_version"); v != "" {
		return "Debian " + v
	}
	return strings.TrimSpace(map[string]string{"freebsd": "FreeBSD", "linux": "Linux"}[osPlatform] + " " + kernelVersion())
})

// Systeme aus der Zeit vor /etc/os-release schreiben ihre Version in einen Satz.
var olderRelease = regexp.MustCompile(`\d+(\.\d+)*`)

// osVersions liefert Version und Build für die Spalten der Geräteliste.
func osVersions() (display, build string) {
	switch system() {
	case "homeassistant":
		return haVersion(), kernelVersion()
	case "opnsense":
		p := opnsenseProduct()
		return p.Version, kernelVersion()
	case "pfsense":
		return tool.ReadText("/etc/version"), tool.ReadText("/etc/version.buildtime")
	case "synology":
		v := readPairs("/etc/VERSION")
		return tool.FirstOf(v["productversion"], v["majorversion"]+"."+v["minorversion"]), v["buildnumber"]
	case "qnap":
		_, s := readSections("/etc/config/uLinux.conf")
		version, number := s["System"]["Version"], s["System"]["Number"]
		// Erst mit der vierten Stelle steht fest, welche Schwachstellen behoben sind.
		if number != "" && strings.Count(version, ".") == 2 {
			version += "." + number
		}
		return version, s["System"]["Build Number"]
	case "unraid":
		return readPairs("/etc/unraid-version")["version"], ""
	case "openwrt":
		v := readPairs("/etc/openwrt_release")
		return v["DISTRIB_RELEASE"], v["DISTRIB_REVISION"]
	case "alpine":
		return tool.ReadText("/etc/alpine-release"), ""
	}
	v := readPairs("/etc/os-release")
	older := olderRelease.FindString(tool.FirstOf(tool.ReadText("/etc/redhat-release"), tool.ReadText("/etc/debian_version")))
	return tool.FirstOf(v["VERSION_ID"], older, kernelVersion()), v["BUILD_ID"]
}

func domainOf(host string) *string {
	if _, domain, ok := strings.Cut(host, "."); ok {
		return tool.Optional(domain)
	}
	if s := resolver().Suffixes; len(s) == 1 && s[0] != "." {
		return tool.Optional(s[0])
	}
	return nil
}

func rebootPending() (*bool, []string) {
	switch {
	case system() == "homeassistant":
		return haReboot()
	case tool.Exists("/var/run/reboot-required"):
		return tool.Ptr(true), []string{"Paketverwaltung"}
	case osPlatform == "freebsd":
		// Der Kern auf der Platte und der laufende.
		installed, err := tool.Output(10*time.Second, "freebsd-version", "-k")
		if installed = strings.TrimSpace(installed); err == nil && installed != "" && installed != kernelVersion() {
			return tool.Ptr(true), []string{"Neuer Kern " + installed}
		}
	case system() == "alpine":
		// Fehlt der Ordner zum laufenden Kern, hat ein Update ihn ersetzt.
		if entries, err := os.ReadDir("/lib/modules"); err == nil && len(entries) > 0 && !tool.IsDir("/lib/modules/"+kernelVersion()) {
			return tool.Ptr(true), []string{"Neuer Kern"}
		}
	}
	return tool.Ptr(false), nil
}
