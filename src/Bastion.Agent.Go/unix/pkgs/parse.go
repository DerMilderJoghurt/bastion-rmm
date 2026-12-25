//go:build unix

package pkgs

import (
	"cmp"
	"encoding/json"
	"errors"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

var (
	packageName = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9.+_@-]{0,127}$`)
	versionText = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9.+:~_-]{0,63}$`)
	safeId      = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9.+:_@-]{0,127}$`)

	aptUpgradable = regexp.MustCompile(`^([^/\s]+)/(\S+)\s+(\S+)\s+\S+\s+\[upgradable from: ([^\]]+)\]`)
	aptSearch     = regexp.MustCompile(`^(\S+) - (.*)$`)
	aptDate       = regexp.MustCompile(`Start-Date: (\d{4}-\d\d-\d\d)\s+(\d\d:\d\d:\d\d)`)
	aptError      = regexp.MustCompile(`(?m)^Error: `)
	aptChange     = regexp.MustCompile(`(?m)^(Upgrade|Install): (.+)$`)
	aptPackage    = regexp.MustCompile(`([^\s,:]+)(?::\w+)? \(([^)]*)\)`)
	dnfSearch     = regexp.MustCompile(`^\s*([A-Za-z0-9][A-Za-z0-9.+_-]*)\.(noarch|x86_64|aarch64|i686|armv7hl|ppc64le|s390x|src)\s*(?::\s*|\t\s*|\s{2,})(.*)$`)
	pacmanUpdate  = regexp.MustCompile(`^(\S+)\s+(\S+)\s+->\s+(\S+)`)
	pacmanSearch  = regexp.MustCompile(`^[^/\s]+/(\S+)\s+(\S+)(.*)$`)
)

func ValidName(name string) bool { return packageName.MatchString(name) }
func ValidVersion(v string) bool { return v == "" || versionText.MatchString(v) }
func app(name, version, source string) App {
	return App{Name: name, Id: name, Version: version, Source: source}
}

func upgrade(name, old, new, source string) App {
	a := app(name, old, source)
	a.Available = &new
	return a
}

// „paket/quelle 1.2-3 amd64 [upgradable from: 1.2-2]“
func parseAptUpgradable(output string) []Update {
	var list []Update
	for _, line := range sys.Lines(output) {
		m := aptUpgradable.FindStringSubmatch(strings.TrimSpace(line))
		if m == nil {
			continue
		}
		u := Update{Id: m[1], Title: m[1] + " " + m[4] + " → " + m[3], Category: sys.Ptr("Updates"), Status: "available"}
		if strings.Contains(m[2], "security") {
			u.Category, u.Severity = sys.Ptr("Sicherheitsupdates"), sys.Ptr("Important")
		}
		list = append(list, u)
	}
	return list
}

func parseAptApps(output string) []App {
	var list []App
	for _, line := range sys.Lines(output) {
		if m := aptUpgradable.FindStringSubmatch(strings.TrimSpace(line)); m != nil {
			list = append(list, upgrade(m[1], m[4], m[3], "apt"))
		}
	}
	return list
}

// Blöcke aus /var/log/apt/history.log mit Upgrade- oder Install-Zeile.
func parseAptHistory(log string) []Update {
	var list []Update
	for block := range strings.SplitSeq(log, "\n\n") {
		var when *time.Time
		if m := aptDate.FindStringSubmatch(block); m != nil {
			if t, err := time.ParseInLocation("2006-01-02 15:04:05", m[1]+" "+m[2], time.Local); err == nil {
				when = sys.Ptr(t.UTC())
			}
		}
		// „Error:“ steht im Block, wenn dpkg abgebrochen hat.
		status := "installed"
		if aptError.MatchString(block) {
			status = "failed"
		}
		for _, m := range aptChange.FindAllStringSubmatch(block, -1) {
			category := "Installation"
			if m[1] == "Upgrade" {
				category = "Update"
			}
			for _, p := range aptPackage.FindAllStringSubmatch(m[2], -1) {
				list = append(list, Update{Id: p[1], Title: p[1] + " " + strings.ReplaceAll(p[2], ", ", " → "), Category: &category, Status: status, Date: when})
			}
		}
	}
	return newest(list, 200)
}

// newest sortiert neueste zuerst, Einträge ohne Datum ans Ende.
func newest(list []Update, max int) []Update {
	slices.SortStableFunc(list, func(a, b Update) int {
		switch {
		case a.Date == nil && b.Date == nil:
			return 0
		case a.Date == nil:
			return 1
		case b.Date == nil:
			return -1
		}
		return b.Date.Compare(*a.Date)
	})
	return list[:min(len(list), max)]
}

// „paket.arch  version  repo“ aus dnf check-update.
func parseDnf(output string) []Update {
	var list []Update
	for _, line := range sys.Lines(output) {
		f := strings.Fields(line)
		if len(f) != 3 || !strings.Contains(f[0], ".") {
			continue
		}
		name := f[0][:strings.LastIndexByte(f[0], '.')]
		list = append(list, Update{Id: name, Title: name + " → " + f[1], Category: sys.Ptr("Updates"), Status: "available"})
	}
	return list
}

// Pakete nach Installationszeit („Zeit Name Version“). Was in der ersten Stunde nach dem ältesten Paket kam, gehört zur
// Installation des Systems.
func parseRpmHistory(output string) []Update {
	var list []Update
	first := int64(1<<62 - 1)
	for _, line := range sys.Lines(output) {
		f := strings.Fields(line)
		if len(f) != 3 || f[1] == "gpg-pubkey" {
			continue
		}
		at, ok := sys.Int(f[0])
		if !ok {
			continue
		}
		first = min(first, at)
		list = append(list, Update{Id: f[1], Title: f[1] + " " + f[2], Category: sys.Ptr("Update"), Status: "installed", Date: sys.Ptr(time.Unix(at, 0).UTC())})
	}
	list = slices.DeleteFunc(list, func(u Update) bool { return u.Date.Unix() <= first+3600 })
	return newest(list, 200)
}

func rpmVersions(output string) map[string]string {
	found := map[string]string{}
	for _, line := range sys.Lines(output) {
		if f := strings.Split(strings.TrimSpace(line), " "); len(f) == 2 && f[0] != "package" {
			found[f[0]] = f[1]
		}
	}
	return found
}

func table(output string) [][]string {
	var rows [][]string
	for _, line := range sys.Lines(output) {
		f := strings.Split(line, "|")
		for i := range f {
			f[i] = strings.TrimSpace(f[i])
		}
		rows = append(rows, f)
	}
	return rows
}

// Tabelle „S | Repository | Name | Current Version | Available Version | Arch“.
func parseZypperUpdates(output string) []App {
	var list []App
	for _, f := range table(output) {
		if len(f) >= 6 && f[0] == "v" && ValidName(f[2]) {
			list = append(list, upgrade(f[2], f[3], f[4], "zypper"))
		}
	}
	return list
}

// „paket 1.0-1 -> 1.1-1“
func parsePacmanUpdates(output string) []App {
	var list []App
	for _, line := range sys.Lines(output) {
		if m := pacmanUpdate.FindStringSubmatch(strings.TrimSpace(line)); m != nil && ValidName(m[1]) {
			list = append(list, upgrade(m[1], m[2], m[3], "pacman"))
		}
	}
	return list
}

// „brew outdated --json=v2“: Formeln und Casks mit installierter und neuer Version.
func parseBrewOutdated(output string) ([]App, error) {
	start := strings.IndexByte(output, '{')
	if start < 0 {
		return nil, nil
	}
	type item struct {
		Name      string          `json:"name"`
		Installed json.RawMessage `json:"installed_versions"`
		Current   *string         `json:"current_version"`
	}
	var data struct{ Formulae, Casks []item }
	var raw json.RawMessage // danach können noch Hinweise von Homebrew stehen
	err := json.NewDecoder(strings.NewReader(output[start:])).Decode(&raw)
	if err == nil {
		err = sys.Unmarshal(raw, &data)
	}
	if err != nil {
		return nil, errors.New("Homebrew antwortet nicht verständlich: " + err.Error())
	}
	var list []App
	add := func(items []item, source string) {
		for _, i := range items {
			if !ValidName(i.Name) {
				continue
			}
			var many []string
			var one string
			if sys.Unmarshal(i.Installed, &many) == nil && len(many) > 0 {
				one = many[len(many)-1]
			} else {
				_ = sys.Unmarshal(i.Installed, &one)
			}
			a := app(i.Name, one, source)
			a.Available = i.Current
			list = append(list, a)
		}
	}
	add(data.Formulae, "brew")
	add(data.Casks, "cask")
	return list, nil
}

// „paket - Beschreibung“
func parseAptSearch(output string) []App {
	var list []App
	for _, line := range sys.Lines(output) {
		if m := aptSearch.FindStringSubmatch(line); m != nil && ValidName(m[1]) {
			a := app(m[1], "", "apt")
			a.Description = &m[2]
			list = append(list, a)
		}
	}
	return list
}

// dnf 4: „paket.arch : Beschreibung“, dnf 5: „ paket.arch<Tab>Beschreibung“. Überschriften fallen weg.
func parseDnfSearch(output string) []App {
	var list []App
	for _, line := range sys.Lines(output) {
		if m := dnfSearch.FindStringSubmatch(line); m != nil {
			a := app(m[1], "", "dnf")
			a.Description = sys.Ptr(strings.TrimSpace(m[3]))
			list = append(list, a)
		}
	}
	return list
}

// Tabelle „S | Name | Summary | Type“; i oder i+ heißt installiert.
func parseZypperSearch(output string) []App {
	var list []App
	for _, f := range table(output) {
		if len(f) >= 4 && f[3] == "package" && ValidName(f[1]) {
			a := app(f[1], "", "zypper")
			a.Installed, a.Description = sys.Ptr(strings.HasPrefix(f[0], "i")), &f[2]
			list = append(list, a)
		}
	}
	return list
}

// „repo/paket 1.0-1 [installed]“, darunter eingerückt die Beschreibung.
func parsePacmanSearch(output string) []App {
	var list []App
	lines := strings.Split(strings.ReplaceAll(output, "\r", ""), "\n")
	for i, line := range lines {
		m := pacmanSearch.FindStringSubmatch(line)
		if m == nil || !ValidName(m[1]) {
			continue
		}
		a := app(m[1], m[2], "pacman")
		a.Installed = sys.Ptr(strings.Contains(m[3], "[installed"))
		if i+1 < len(lines) && strings.HasPrefix(lines[i+1], " ") {
			a.Description = sys.Ptr(strings.TrimSpace(lines[i+1]))
		}
		list = append(list, a)
	}
	return list
}

// rank ordnet Treffer: genaue zuerst, dann Namen, die mit dem Suchbegriff beginnen; höchstens 40.
func rank(hits []App, q string) []App {
	q = strings.ToLower(q)
	class := func(a App) int {
		id, name := strings.ToLower(a.Id), strings.ToLower(a.Name)
		switch {
		case id == q || name == q:
			return 0
		case strings.HasPrefix(id, q) || strings.HasPrefix(name, q):
			return 1
		}
		return 2
	}
	seen := map[string]bool{}
	hits = slices.DeleteFunc(hits, func(a App) bool { was := seen[a.Id]; seen[a.Id] = true; return was })
	slices.SortStableFunc(hits, func(a, b App) int {
		return cmp.Or(cmp.Compare(class(a), class(b)), cmp.Compare(len(a.Id), len(b.Id)), cmp.Compare(a.Id, b.Id))
	})
	return hits[:min(len(hits), 40)]
}

// Tabelle von „snap list“ und „snap refresh --list“: Name und Version stehen in den ersten beiden Spalten.
func parseSnaps(output string) map[string]string {
	found := map[string]string{}
	head := false
	for _, line := range sys.Lines(output) {
		f := strings.Fields(line)
		if len(f) < 4 {
			continue
		}
		if !head {
			head = f[0] == "Name" && f[1] == "Version"
		} else if _, known := found[f[0]]; !known && ValidName(f[0]) {
			found[f[0]] = f[1]
		}
	}
	return found
}

// „Remv curl [8.5.0-2ubuntu10.6]“ aus dem Probelauf von apt-get.
func aptRemovals(output string) []string {
	var list []string
	for _, line := range sys.Lines(output) {
		if f := strings.Fields(line); len(f) > 1 && (f[0] == "Remv" || f[0] == "Purg") && !slices.Contains(list, f[1]) {
			list = append(list, f[1])
		}
	}
	return list
}

// SplitArguments teilt an Leerzeichen, "…" hält zusammen. false bei Zeichen, die auch der Dialog ablehnt, oder offenem
// Anführungszeichen.
func SplitArguments(text string) ([]string, bool) {
	if strings.TrimSpace(text) == "" {
		return nil, true
	}
	if sys.HasControl(text) || strings.ContainsAny(text, "&|<>^%!") {
		return nil, false
	}
	var list []string
	var current strings.Builder
	quoted, any := false, false
	for _, c := range text {
		switch {
		case c == '"':
			quoted, any = !quoted, true
		case c == ' ' && !quoted:
			if any {
				list = append(list, current.String())
			}
			current.Reset()
			any = false
		default:
			current.WriteRune(c)
			any = true
		}
	}
	if any {
		list = append(list, current.String())
	}
	return list, !quoted
}

func atoi(s string) (int, bool) { n, err := strconv.Atoi(strings.TrimSpace(s)); return n, err == nil }
