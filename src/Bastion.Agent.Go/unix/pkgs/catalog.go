//go:build unix

package pkgs

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"fmt"
	"net/url"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/sys"

	"github.com/andybalholm/brotli"
)

// Die Paketlisten der eingerichteten Repositorys, für den Katalog im Patchmanagement. Sie liegen schon am Gerät. Mit „fresh“
// lässt der Agent sie vorher von der Paketverwaltung auffrischen, sonst fehlt, was seit dem letzten Mal erschienen ist.

const (
	catalogTime    = 210 * time.Second // der Server wartet vier Minuten
	catalogFresh   = 90 * time.Second  // danach gelten die Listen, die da sind
	catalogRepos   = 200
	catalogText    = 40 << 20 // der Server packt höchstens 48 MB aus
	catalogMore    = 10       // Versionen je Paket
	catalogSummary = 300
)

type (
	// Feed ist ein Repository (PackageFeedDto).
	Feed struct {
		Id      string `json:"id"`
		Label   string `json:"label"`
		System  string `json:"system"`
		Foreign bool   `json:"foreign"`
		Stamp   string `json:"stamp"`

		files []string // apt: Listen am Gerät
		repo  string   // dnf: Kennung des Repositorys
	}
	listed struct {
		versions []string
		summary  string
	}
)

// Catalog nennt die Repositorys, mit „feed“ alle Pakete aus einem davon.
func Catalog(ctx context.Context, r sys.Request) sys.Result {
	manager := main()
	if small() != nil || manager != "apt" && manager != "dnf" {
		return sys.Fail("Paketlisten gibt es nur von APT und DNF.")
	}
	// Hierauf wartet der Server länger als auf andere Aufträge, deren Frist gilt also nicht.
	ctx, cancel := context.WithTimeout(context.WithoutCancel(ctx), catalogTime)
	defer cancel()
	if r.Args["fresh"] == "1" {
		freshen(ctx, manager)
	}
	feeds, err := feedsOf(ctx, manager)
	if err != nil {
		logs.Warn("pakete", "Repositorys nicht lesbar: %v", err)
		return sys.Fail("Die Repositorys sind nicht lesbar: " + err.Error())
	}
	want := r.Args["feed"]
	if want == "" {
		logs.Info("pakete", "Katalog: %d Repositorys gemeldet", len(feeds))
		return sys.Data(fmt.Sprintf("%d Repositorys", len(feeds)), sys.List(feeds))
	}
	i := slices.IndexFunc(feeds, func(f Feed) bool { return f.Id == want })
	if i < 0 {
		return sys.Fail("Dieses Repository gibt es auf dem Gerät nicht mehr.")
	}
	found, err := feeds[i].read(ctx)
	if err != nil {
		logs.Warn("pakete", "Katalog: „%s“ nicht lesbar: %v", feeds[i].Label, err)
		return sys.Fail("Die Paketliste ist nicht lesbar: " + err.Error())
	}
	text := catalogLines(found)
	logs.Info("pakete", "Katalog: „%s“ mit %d Paketen gelesen", feeds[i].Label, len(found))
	return sys.Text(fmt.Sprintf("%d Pakete", len(found)), base64.StdEncoding.EncodeToString(text))
}

// freshen holt die Listen neu. Klappt das nicht, geht es mit den vorhandenen weiter.
func freshen(ctx context.Context, manager string) {
	file, args := "apt-get", []string{"update", "-q"}
	if manager == "dnf" {
		file, args = "dnf", []string{"-q", "makecache", "--refresh"}
	}
	start := time.Now()
	if code, out := sys.Run(ctx, catalogFresh, file, args...); code != 0 {
		logs.Warn("pakete", "Katalog: Paketlisten nicht aufgefrischt, %s meldet %d: %s", file, code, sys.LastLine(out))
		return
	}
	logs.Info("pakete", "Katalog: Paketlisten aufgefrischt, %.0f Sekunden", time.Since(start).Seconds())
}

func feedsOf(ctx context.Context, manager string) ([]Feed, error) {
	system := systemName(sys.File("/etc/os-release"))
	if manager == "apt" {
		_, arch := sys.Stdout(ctx, 10*time.Second, "dpkg", "--print-architecture")
		code, out := sys.Stdout(ctx, 30*time.Second, "apt-get", "indextargets", "--format", aptFormat, "Created-By: Packages")
		if code != 0 {
			return nil, fmt.Errorf("apt-get meldet %d", code)
		}
		return aptFeeds(out, strings.TrimSpace(arch), system, fileTime), nil
	}
	code, out := sys.Stdout(ctx, 2*time.Minute, "dnf", "-q", "repolist", "--enabled")
	if code != 0 {
		return nil, fmt.Errorf("dnf meldet %d", code)
	}
	return dnfFeeds(out, system, dnfCache), nil
}

func (f Feed) read(ctx context.Context) (map[string]*listed, error) {
	found := map[string]*listed{}
	if f.repo != "" {
		var rest string
		take := func(line string) {
			if p := strings.SplitN(line, "\t", 3); len(p) == 3 {
				addListed(found, p[0], p[1], p[2])
			}
		}
		code, out := sys.Command{File: "dnf", Args: []string{"-q", "repoquery", "--repo", f.repo, "--available", "--qf", "%{name}\t%{version}-%{release}\t%{summary}\n"}}.Stream(ctx, func(s string) { rest = eachLine(rest+s, take) })
		take(rest)
		if code != 0 {
			return nil, fmt.Errorf("dnf meldet %d: %s", code, sys.LastLine(out))
		}
		return found, nil
	}
	for _, file := range f.files {
		var name, version, summary, rest string
		take := func(line string) {
			switch {
			case strings.TrimRight(line, "\r") == "":
				addListed(found, name, version, summary)
				name, version, summary = "", "", ""
			case strings.HasPrefix(line, "Package: "):
				name = line[9:]
			case strings.HasPrefix(line, "Version: "):
				version = line[9:]
			case strings.HasPrefix(line, "Description: "):
				summary = line[13:]
			}
		}
		// Die Listen sind je nach Gerät gepackt, apt-helper packt alle Arten aus.
		code, out := sys.Command{File: "/usr/lib/apt/apt-helper", Args: []string{"cat-file", file}}.Stream(ctx, func(s string) { rest = eachLine(rest+s, take) })
		take(rest)
		take("")
		if code != 0 {
			return nil, fmt.Errorf("apt-helper meldet %d: %s", code, sys.LastLine(out))
		}
	}
	return found, nil
}

// eachLine gibt ganze Zeilen weiter und behält den angefangenen Rest.
func eachLine(text string, take func(string)) (rest string) {
	for {
		line, after, ok := strings.Cut(text, "\n")
		if !ok {
			return text
		}
		take(line)
		text = after
	}
}

func addListed(found map[string]*listed, name, version, summary string) {
	name, version = strings.TrimSpace(name), strings.TrimSpace(version)
	if !ValidName(name) || version == "" || !ValidVersion(version) {
		return
	}
	p := found[name]
	if p == nil {
		p = &listed{}
		found[name] = p
	}
	if s := strings.Join(strings.Fields(summary), " "); s != "" {
		if r := []rune(s); len(r) > catalogSummary {
			s = string(r[:catalogSummary])
		}
		p.summary = s
	}
	if !slices.Contains(p.versions, version) {
		p.versions = append(p.versions, version)
	}
}

// catalogLines: ein Paket je Zeile mit Name, Versionen und Beschreibung, gepackt mit Brotli.
func catalogLines(found map[string]*listed) []byte {
	keys := make([]string, 0, len(found))
	for k := range found {
		keys = append(keys, k)
	}
	slices.Sort(keys)
	var packed bytes.Buffer
	w := brotli.NewWriterLevel(&packed, 5)
	size := 0
	for _, k := range keys {
		p := found[k]
		slices.SortFunc(p.versions, func(a, b string) int { return comparePackages(b, a) })
		line := k + "\t" + strings.Join(p.versions[:min(len(p.versions), catalogMore)], " ") + "\t" + p.summary + "\n"
		if size += len(line); size > catalogText {
			break
		}
		_, _ = w.Write([]byte(line))
	}
	_ = w.Close()
	return packed.Bytes()
}

// comparePackages vergleicht Versionen von APT und DNF nach den Regeln von dpkg: Zahlen als Zahlen, „~“ vor allem anderen.
func comparePackages(a, b string) int {
	epoch := func(v string) (int, string) {
		if e, rest, ok := strings.Cut(v, ":"); ok {
			n, _ := strconv.Atoi(e)
			return n, rest
		}
		return 0, v
	}
	ea, a := epoch(a)
	eb, b := epoch(b)
	if ea != eb {
		return ea - eb
	}
	digit := func(c byte) bool { return c >= '0' && c <= '9' }
	order := func(s string, i int) int {
		switch {
		case i >= len(s) || digit(s[i]):
			return 0
		case s[i] == '~':
			return -1
		case s[i] == '-': // trennt die Fassung des Pakets ab und zählt wie das Ende
			return 0
		case s[i]|0x20 >= 'a' && s[i]|0x20 <= 'z':
			return int(s[i])
		}
		return int(s[i]) + 256
	}
	for i, j := 0, 0; i < len(a) || j < len(b); {
		for i < len(a) && !digit(a[i]) || j < len(b) && !digit(b[j]) {
			if x, y := order(a, i), order(b, j); x != y {
				return x - y
			}
			if i < len(a) && !digit(a[i]) {
				i++
			}
			if j < len(b) && !digit(b[j]) {
				j++
			}
		}
		for i < len(a) && a[i] == '0' {
			i++
		}
		for j < len(b) && b[j] == '0' {
			j++
		}
		first := 0
		for i < len(a) && digit(a[i]) && j < len(b) && digit(b[j]) {
			if first == 0 {
				first = int(a[i]) - int(b[j])
			}
			i, j = i+1, j+1
		}
		switch {
		case i < len(a) && digit(a[i]):
			return 1
		case j < len(b) && digit(b[j]):
			return -1
		case first != 0:
			return first
		}
	}
	return 0
}

// ---------- Repositorys ----------

const aptFormat = "$(ORIGIN)|$(REPO_URI)|$(RELEASE)|$(CODENAME)|$(SUITE)|$(COMPONENT)|$(ARCHITECTURE)|$(FILENAME)"

// distributions stellen ihre Repositorys selbst bereit, alles andere kommt von einem Hersteller.
var distributions = []string{"debian", "debian backports", "ubuntu", "ubuntuesm", "ubuntuesmapps", "linuxmint", "raspbian", "raspberry pi foundation", "kali"}

// aptFeeds fasst zusammen, was für das Gerät ein Repository ist: Ubuntu verteilt „main“ auf noble, noble-updates und noble-security.
func aptFeeds(out, arch, system string, changed func(string) time.Time) []Feed {
	var list []Feed
	newest := map[string]time.Time{}
	for _, line := range sys.Lines(out) {
		f := strings.Split(strings.TrimSpace(line), "|")
		if len(f) != 8 || f[7] == "" || arch != "" && f[6] != arch && f[6] != "all" {
			continue
		}
		for i := range f { // eine Angabe, die das Repository nicht macht, lässt apt stehen
			if strings.HasPrefix(f[i], "$(") {
				f[i] = ""
			}
		}
		origin, address, release, component := f[0], f[1], or(f[3], f[2]), f[5]
		// Daraus installiert apt nur auf ausdrücklichen Wunsch.
		if strings.HasSuffix(f[2]+f[4], "-backports") || strings.HasSuffix(f[2]+f[4], "-proposed") {
			continue
		}
		release = strings.Trim(release, "/")
		feed := Feed{System: system, Foreign: !slices.Contains(distributions, strings.ToLower(origin))}
		where := strings.Trim(release+"/"+component, "/")
		if feed.Foreign {
			host, mark := place(address)
			feed.Id, feed.Label = "apt|"+host+"|"+mark+"|"+release+"|"+component, strings.TrimSpace(host+" "+where)
		} else {
			feed.Id, feed.Label = "apt|"+origin+"|"+release+"|"+component, origin+" "+where
		}
		if arch != "" && arch != "amd64" {
			feed.Id += "|" + arch
		}
		at := changed(f[7])
		if at.IsZero() || len(feed.Id) > 300 {
			continue
		}
		i := slices.IndexFunc(list, func(x Feed) bool { return x.Id == feed.Id })
		if i < 0 {
			if len(list) == catalogRepos {
				break
			}
			i, list = len(list), append(list, feed)
		}
		list[i].files = append(list[i].files, f[7])
		if at.After(newest[feed.Id]) {
			newest[feed.Id] = at
		}
		list[i].Stamp = stamp(newest[feed.Id])
	}
	return list
}

// place ist der Name des Servers und ein Kürzel für die ganze Adresse. Die Adresse selbst geht nicht zum Server: Darin können
// Zugangsdaten stehen, bei manchen Anbietern auch im Pfad.
func place(address string) (host, mark string) {
	u, err := url.Parse(address)
	if err != nil {
		u = &url.URL{Host: "unbekannt"}
	}
	sum := sha256.Sum256([]byte(u.Host + strings.TrimRight(u.Path, "/")))
	return or(u.Hostname(), "lokal"), hex.EncodeToString(sum[:4])
}

func stamp(t time.Time) string { return t.UTC().Format("2006-01-02T15:04:05Z") }

func fileTime(path string) time.Time {
	if info, err := os.Stat(path); err == nil {
		return info.ModTime()
	}
	return time.Time{}
}

// Kennungen der Repositorys, die Fedora, Red Hat und die Nachbauten selbst bereitstellen.
var dnfOwn = []string{"fedora", "updates", "baseos", "appstream", "extras", "extras-common", "crb", "powertools", "ol", "rhel", "amazonlinux"}

// dnfFeeds liest „dnf repolist“: Kennung, dann der Name.
func dnfFeeds(out, system string, cache func(repo string) (mark, stamp string)) []Feed {
	var list []Feed
	for _, line := range sys.Lines(out) {
		id, name, _ := strings.Cut(strings.TrimSpace(line), " ")
		if id == "" || id == "repo" || !ValidName(id) || len(list) == catalogRepos {
			continue
		}
		mark, at := cache(id)
		f := Feed{Id: "dnf|" + system + "|" + id, Label: or(strings.TrimSpace(name), id), System: system, repo: id, Stamp: at,
			Foreign: !slices.ContainsFunc(dnfOwn, func(o string) bool {
				l := strings.ToLower(id)
				return l == o || strings.HasPrefix(l, o+"-") || strings.HasPrefix(l, o+"_")
			})}
		if f.Foreign && mark != "" {
			f.Id += "|" + mark
		}
		if len(f.Id) <= 300 {
			list = append(list, f)
		}
	}
	return list
}

// dnfCache sucht die Beschreibung des Repositorys. Der Ordner heißt „Kennung-Prüfsumme der Adresse“. Fehlt er, holt dnf die Liste
// beim Lesen, dann gilt sie als von heute.
func dnfCache(repo string) (mark, at string) {
	at = time.Now().UTC().Format("2006-01-02")
	var newest time.Time
	for _, root := range []string{"/var/cache/libdnf5/", "/var/cache/dnf/"} {
		found, _ := filepath.Glob(root + repo + "-*/repodata/repomd.xml")
		for _, file := range found {
			dir := strings.Split(strings.TrimPrefix(file, root), "/")[0]
			sum := strings.TrimPrefix(dir, repo+"-")
			if t := fileTime(file); len(sum) == 16 && !strings.Contains(sum, "-") && t.After(newest) {
				newest, mark, at = t, sum, stamp(t)
				if made := revision(sys.File(file)); !made.IsZero() {
					at = stamp(made)
				}
			}
		}
	}
	return mark, at
}

// revision ist meist der Zeitpunkt, zu dem das Repository entstanden ist.
func revision(repomd string) time.Time {
	_, rest, _ := strings.Cut(repomd, "<revision>")
	text, _, ok := strings.Cut(rest, "</revision>")
	if n, err := strconv.ParseInt(strings.TrimSpace(text), 10, 64); ok && err == nil && n > 1_000_000_000 && n < 10_000_000_000 {
		return time.Unix(n, 0)
	}
	return time.Time{}
}

// systemName ist das System mit Version, zum Beispiel „Ubuntu 24.04“.
func systemName(release string) string {
	v := map[string]string{}
	for _, line := range sys.Lines(release) {
		if k, x, ok := strings.Cut(strings.TrimSpace(line), "="); ok {
			v[k] = strings.Trim(x, `"'`)
		}
	}
	name := strings.TrimSuffix(or(v["NAME"], "Linux"), " GNU/Linux")
	name = strings.TrimSuffix(name, " Linux")
	return strings.TrimSpace(name + " " + v["VERSION_ID"])
}
