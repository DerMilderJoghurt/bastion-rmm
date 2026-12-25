package tool

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"time"
)

var (
	zonePattern  = regexp.MustCompile(`^[A-Za-z0-9_+\-]+(/[A-Za-z0-9_+\-]+){0,2}$`)
	configZone   = regexp.MustCompile(`<timezone>\s*([^<\s]+)\s*</timezone>`)
	openWrtZone  = regexp.MustCompile(`(?m)^\s*option\s+['"]?zonename['"]?\s+['"]?([^'"\n]+?)['"]?\s*$`)
	settingLines = map[string]*regexp.Regexp{
		"etc/config/uLinux.conf": regexp.MustCompile(`(?mi)^\s*Time Zone\s*=\s*"?([^"\r\n]+?)"?\s*$`), // QNAP
		"boot/config/ident.cfg":  regexp.MustCompile(`(?m)^timeZone="?([^"\r\n]+?)"?\s*$`),            // Unraid
		"etc/synoinfo.conf":      regexp.MustCompile(`(?m)^timezone="?([^"\r\n]+?)"?\s*$`),            // Synology, eigener Name
	}
)

// ZoneName ist der Name der eingestellten Zeitzone, etwa „Europe/Berlin“ (ab 0.86.2). Manche Geräte kopieren nur die Regeln nach /etc/localtime,
// der Name steht dann allein in ihren Einstellungen. Ohne Namen bleibt das Kürzel, etwa „CET“.
func ZoneName() string {
	if name := strings.TrimPrefix(os.Getenv("TZ"), ":"); strings.Contains(name, "/") && validZone(name) {
		return name
	}
	if name := zoneIn("/"); name != "" {
		return name
	}
	name, offset := time.Now().Zone()
	if offset == 0 {
		return "UTC"
	}
	return name
}

func zoneIn(root string) string {
	at := func(name string) string { return filepath.Join(root, name) }
	setting := func(name string) string {
		data, _ := os.ReadFile(at(name))
		if m := settingLines[name].FindSubmatch(data); m != nil {
			return string(m[1])
		}
		return ""
	}
	// Synology nennt nur die Stadt und führt die Namen in einer eigenen Tabelle.
	if own := setting("etc/synoinfo.conf"); own != "" {
		var table map[string]struct {
			Name string `json:"nameInTZDB"`
		}
		data, _ := os.ReadFile(at("usr/share/zoneinfo/Timezone/synotztable.json"))
		if json.Unmarshal(data, &table) == nil && validZone(table[own].Name) {
			return table[own].Name
		}
	}
	for _, name := range []string{setting("etc/config/uLinux.conf"), setting("boot/config/ident.cfg"), firstMatch(at("etc/config/system"), openWrtZone)} {
		if name = strings.ReplaceAll(name, " ", "_"); validZone(name) {
			return name
		}
	}
	if target, err := os.Readlink(at("etc/localtime")); err == nil {
		if name := zoneOf(target); validZone(name) {
			return name
		}
	}
	for _, name := range []string{ReadText(at("etc/timezone")), ReadText(at("var/db/zoneinfo"))} {
		if validZone(name) {
			return name
		}
	}
	// OPNsense und pfSense.
	if Exists(at("etc/inc")) {
		if name := firstMatch(at("conf/config.xml"), configZone); validZone(name) {
			return name
		}
	}
	return sameRules(root)
}

func validZone(name string) bool { return len(name) <= 64 && zonePattern.MatchString(name) }

func firstMatch(path string, pattern *regexp.Regexp) string {
	data, _ := os.ReadFile(path)
	if m := pattern.FindSubmatch(data); m != nil {
		return string(m[1])
	}
	return ""
}

func zoneOf(target string) string {
	const folder = "/zoneinfo/"
	at := strings.LastIndex(target, folder)
	if at < 0 {
		return ""
	}
	name := target[at+len(folder):]
	for _, tree := range []string{"posix/", "right/"} {
		name = strings.TrimPrefix(name, tree)
	}
	if strings.HasPrefix(name, "Timezone/") { // Synologys eigene Namen
		return ""
	}
	return name
}

// sameRules vergleicht /etc/localtime mit den Zonen des Systems. Gleichen mehrere, bleibt es offen: Geraten wird nicht.
func sameRules(root string) string {
	rules, err := os.ReadFile(filepath.Join(root, "etc/localtime"))
	if err != nil || len(rules) < 44 || !bytes.HasPrefix(rules, []byte("TZif")) {
		return ""
	}
	folder, found := filepath.Join(root, "usr/share/zoneinfo"), ""
	for _, table := range []string{"zone1970.tab", "zone.tab"} {
		for _, line := range ReadLines(filepath.Join(folder, table)) {
			f := strings.Split(line, "\t")
			if strings.HasPrefix(line, "#") || len(f) < 3 || !validZone(f[2]) {
				continue
			}
			if data, err := os.ReadFile(filepath.Join(folder, f[2])); err == nil && bytes.Equal(data, rules) && f[2] != found {
				if found != "" {
					return ""
				}
				found = f[2]
			}
		}
		if found != "" {
			return found
		}
	}
	if data, err := os.ReadFile(filepath.Join(folder, "UTC")); err == nil && bytes.Equal(data, rules) {
		return "UTC"
	}
	return ""
}
