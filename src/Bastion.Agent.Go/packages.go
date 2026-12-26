package main

import (
	"errors"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
	"time"

	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/pkgs"
)

// Installierte Programme und verfügbare Updates aus der Paketverwaltung des Systems.

func collectSoftware() []software {
	list := installedSoftware()
	for i := range list {
		list[i].CanUninstall = list[i].CanUninstall || pkgs.Removable(list[i].Source, list[i].Name)
	}
	return list
}

func installedSoftware() []software {
	list := []software{}
	switch system() {
	case "homeassistant":
		return haSoftware() // was im Container der App liegt, gehört nicht zum Gerät
	case "synology":
		for _, p := range synologyPackages("/var/packages") {
			list = append(list, packageRow("synopkg", p.name, p.title, p.version, p.maker))
		}
	case "qnap":
		names, sections := readSections("/etc/config/qpkg.conf")
		for _, name := range names {
			q := sections[name]
			row := packageRow("qpkg", name, tool.FirstOf(q["Display_Name"], q["Name"], name), q["Version"], q["Author"])
			row.Location = tool.Optional(q["Install_Path"])
			if d := strings.ReplaceAll(q["Date"], "/", "-"); isoDay.MatchString(d) {
				row.Installed = tool.Ptr(d)
			}
			list = append(list, row)
		}
	case "unraid":
		files, _ := filepath.Glob("/boot/config/plugins/*.plg")
		for _, file := range files {
			text := tool.ReadText(file)
			name := strings.TrimSuffix(filepath.Base(file), ".plg")
			row := packageRow("plugin", name, name, plgValue(text, "version"), plgValue(text, "author"))
			list = append(list, row)
		}
	}
	switch {
	case tool.Has("pkg") && osPlatform == "freebsd":
		text, err := tool.Output(60*time.Second, "pkg", "query", "%n\t%v\t%c\t%sb\t%t\t%m")
		if err != nil {
			logs.Warn("Inventar", "Programme nicht lesbar: %v", err)
		}
		list = append(list, parsePkg(text)...)
	case firstExisting("/lib/apk/db/installed", "/usr/lib/apk/db/installed") != "":
		list = append(list, parseApk(tool.ReadText(firstExisting("/lib/apk/db/installed", "/usr/lib/apk/db/installed")))...)
	case firstExisting("/usr/lib/opkg/status", "/opt/lib/opkg/status") != "":
		list = append(list, parseControl("opkg", tool.ReadText(firstExisting("/usr/lib/opkg/status", "/opt/lib/opkg/status")))...)
	case tool.Exists("/var/lib/dpkg/status") && system() != "synology":
		list = append(list, parseControl("apt", tool.ReadText("/var/lib/dpkg/status"))...)
	case tool.Has("rpm"):
		text, _ := tool.Output(60*time.Second, "rpm", "-qa", "--qf", `%{NAME}\t%{VERSION}-%{RELEASE}\t%{SUMMARY}\t%{SIZE}\t%{INSTALLTIME}\t%{VENDOR}\n`)
		for _, row := range parsePkg(text) {
			row.ID, row.Source = "rpm:"+strings.TrimPrefix(row.ID, "pkg:"), "rpm"
			list = append(list, row)
		}
	case firstExisting("/var/lib/pkgtools/packages", "/var/log/packages") != "":
		entries, _ := os.ReadDir(firstExisting("/var/lib/pkgtools/packages", "/var/log/packages"))
		for _, e := range entries {
			// Slackware nennt die Datei Name-Version-Architektur-Bau.
			if p := strings.Split(e.Name(), "-"); len(p) >= 4 {
				list = append(list, packageRow("slackpkg", strings.Join(p[:len(p)-3], "-"), strings.Join(p[:len(p)-3], "-"), p[len(p)-3], ""))
			}
		}
	}
	sort.SliceStable(list, func(a, b int) bool { return strings.ToLower(list[a].Name) < strings.ToLower(list[b].Name) })
	return list
}

var isoDay = regexp.MustCompile(`^\d{4}-\d{2}-\d{2}$`)

func firstExisting(paths ...string) string {
	for _, p := range paths {
		if tool.Exists(p) {
			return p
		}
	}
	return ""
}

func packageRow(source, id, name, version, publisher string) software {
	return software{ID: tool.Clip(source+":"+id, 300), Name: tool.Clip(name, 300), Version: tool.Optional(version), Publisher: tool.Optional(publisher), Source: source, Scope: "machine"}
}

func parsePkg(text string) []software {
	var list []software
	for _, line := range tool.SplitLines(text) {
		f := strings.Split(line, "\t")
		if len(f) < 6 {
			continue
		}
		row := packageRow("pkg", f[0], f[0], f[1], f[5])
		if size := tool.Number(f[3]); size > 0 {
			row.SizeBytes = tool.Ptr(size)
		}
		if at := tool.Number(f[4]); at > 0 {
			row.Installed = tool.Ptr(time.Unix(at, 0).Format("2006-01-02"))
		}
		list = append(list, row)
	}
	return list
}

// parseApk liest die Datenbank von apk: je Paket Zeilen mit einem Buchstaben, dazwischen eine Leerzeile.
func parseApk(text string) []software {
	var list []software
	for _, block := range strings.Split(text, "\n\n") {
		v := map[byte]string{}
		for _, line := range strings.Split(block, "\n") {
			if len(line) > 2 && line[1] == ':' && v[line[0]] == "" {
				v[line[0]] = line[2:]
			}
		}
		if v['P'] == "" {
			continue
		}
		row := packageRow("apk", v['P'], v['P'], v['V'], "")
		if v['o'] != "" && v['o'] != v['P'] {
			row.FromSource = tool.Ptr(tool.Clip(v['o'], 200))
		}
		if size := tool.Number(v['I']); size > 0 {
			row.SizeBytes = tool.Ptr(size)
		}
		list = append(list, row)
	}
	return list
}

// parseControl liest die Liste von dpkg und opkg.
func parseControl(source, text string) []software {
	var list []software
	for _, block := range strings.Split(text, "\n\n") {
		v := map[string]string{}
		for _, line := range strings.Split(block, "\n") {
			if key, value, ok := strings.Cut(line, ":"); ok && line[0] != ' ' {
				v[key] = strings.TrimSpace(value)
			}
		}
		if v["Package"] == "" || !strings.HasSuffix(v["Status"], " installed") {
			continue
		}
		row := packageRow(source, v["Package"], v["Package"], v["Version"], v["Maintainer"])
		if size := tool.Number(v["Installed-Size"]); size > 0 {
			if source == "apt" {
				size *= 1024
			}
			row.SizeBytes = tool.Ptr(size)
		}
		if at := tool.Number(v["Installed-Time"]); at > 0 {
			row.Installed = tool.Ptr(time.Unix(at, 0).Format("2006-01-02"))
		}
		list = append(list, row)
	}
	return list
}

func plgValue(text, name string) string {
	// Der Wert steht als Entität oben in der Datei, im Kopf nur der Verweis darauf.
	for _, pattern := range []string{`<!ENTITY\s+` + name + `\s+"([^"]*)"`, `\b` + name + `="([^"&]*)"`} {
		if m := regexp.MustCompile(pattern).FindStringSubmatch(text); m != nil {
			return m[1]
		}
	}
	return ""
}

type synologyPackage struct{ name, title, version, maker, description string }

func synologyPackages(dir string) []synologyPackage {
	entries, _ := os.ReadDir(dir)
	var list []synologyPackage
	for _, e := range entries {
		v := readPairs(filepath.Join(dir, e.Name(), "INFO"))
		if v["package"] == "" {
			continue
		}
		list = append(list, synologyPackage{e.Name(), tool.FirstOf(v["displayname_ger"], v["displayname"], v["package"]), v["version"], v["maintainer"], tool.FirstOf(v["description_ger"], v["description"])})
	}
	return list
}

// ---- Updates ----

// updatesPossible sagt, ob collectUpdates hier eine Paketverwaltung kennt.
func updatesPossible() bool {
	switch system() {
	case "opnsense":
		return true
	case "homeassistant":
		return false // das macht das Paket pkgs
	case "openwrt":
		return tool.Has("opkg") || tool.Has("apk")
	case "synology", "truenas":
		return osPlatform != "freebsd" && tool.Has("apk")
	}
	return osPlatform == "freebsd" && tool.Has("pkg") || tool.Has("apk") || tool.Has("apt-get")
}

func collectUpdates() (*updateState, error) {
	state := &updateState{Available: []update{}, History: []update{}}
	now := time.Now().UTC().Truncate(time.Second)
	add := func(source, id, title, from, to string) {
		state.Available = append(state.Available, update{ID: tool.Clip(id, 128), Title: tool.Clip(title, 300), Status: "available", Source: tool.Ptr(source), CurrentVersion: tool.Optional(from), NewVersion: tool.Optional(to)})
	}
	switch {
	case system() == "homeassistant":
		return nil, nil
	case osPlatform == "freebsd" && tool.Has("pkg"):
		return pkgUpdateState(), nil
	case system() == "openwrt" && tool.Has("opkg"):
		// Die Listen liegen im Arbeitsspeicher und fehlen nach jedem Neustart. Selbst holt der Agent sie nicht, das kostet Platz auf kleinen Geräten.
		if lists, _ := os.ReadDir("/var/opkg-lists"); len(lists) == 0 {
			return nil, nil
		}
		text, err := tool.Output(time.Minute, "opkg", "list-upgradable")
		if err != nil {
			return nil, errors.New("opkg: " + err.Error())
		}
		state.Source = tool.Ptr("opkg")
		for _, line := range tool.SplitLines(text) {
			if p := strings.Split(line, " - "); len(p) == 3 {
				add("opkg", p[0], p[0], p[1], p[2])
			}
		}
	case tool.Has("apk"):
		text, err := tool.Output(2*time.Minute, "apk", "--no-interactive", "version", "-l", "<")
		if err != nil {
			text, err = tool.Output(2*time.Minute, "apk", "version", "-l", "<")
		}
		if err != nil {
			return nil, errors.New("apk: " + err.Error())
		}
		state.Source = tool.Ptr("apk")
		for _, u := range parseApkVersion(text) {
			add("apk", u[0], u[0], u[1], u[2])
		}
	case tool.Has("apt-get") && system() != "synology" && system() != "truenas":
		text, err := tool.Output(2*time.Minute, "apt-get", "-s", "-q", "-o", "Debug::NoLocking=true", "dist-upgrade")
		if err != nil {
			return nil, errors.New("apt: " + err.Error())
		}
		state.Source = tool.Ptr("apt")
		for _, u := range parseApt(text) {
			add("apt", u[0], u[0], u[1], u[2])
		}
	default:
		return nil, nil
	}
	state.ScannedUtc = &now
	state.Supported = true
	pending, _ := rebootPending()
	state.RebootPending = pending != nil && *pending
	return state, nil
}

var (
	pkgVersion = regexp.MustCompile(`^(\S+)-([^-\s]+)\s+<\s+needs updating \(\S+ has ([^)\s]+)\)`)
	apkVersion = regexp.MustCompile(`^(\S+)-(\d[^\s-]*-r\d+)\s+<\s+(\S+)`)
	aptInstall = regexp.MustCompile(`^Inst (\S+) (?:\[([^\]]+)\] )?\((\S+)`)
)

func parseUpdates(text string, shape *regexp.Regexp) [][3]string {
	var list [][3]string
	for _, line := range tool.SplitLines(text) {
		if m := shape.FindStringSubmatch(strings.TrimSpace(line)); m != nil {
			list = append(list, [3]string{m[1], m[2], m[3]})
		}
	}
	return list
}

func parsePkgVersion(text string) [][3]string { return parseUpdates(text, pkgVersion) }
func parseApkVersion(text string) [][3]string { return parseUpdates(text, apkVersion) }

// parseApt lässt neu dazukommende Pakete weg, sie sind kein Update.
func parseApt(text string) [][3]string {
	var list [][3]string
	for _, u := range parseUpdates(text, aptInstall) {
		if u[1] != "" {
			list = append(list, u)
		}
	}
	return list
}
