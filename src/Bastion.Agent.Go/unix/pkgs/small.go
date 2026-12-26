//go:build unix

package pkgs

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/sys"
)

// Paketverwaltungen der kleinen Systeme: Alpine, OpenWrt, FreeBSD, OPNsense, TrueNAS, Unraid und Home Assistant. Jede hat höchstens eine davon. Die Liste der
// installierten Programme und das Inventar darum herum kommen vom Kern, hier steht nur, wie man sucht, installiert und aktualisiert.

// source ist eine davon. Was fehlt (nil), geht auf diesem System nicht.
type source struct {
	id string // steht vor dem Doppelpunkt: „apk:curl“
	// listed ist die Kennung in der Liste der Programme, wenn sie anders heißt.
	listed string
	// scan sucht Updates. asked: Jemand hat die Suche angestoßen, dann dürfen auch die Paketlisten neu geladen werden, wo das sonst unterbleibt.
	scan func(ctx context.Context, asked bool) ([]App, error)
	// ready: Darf der Agent von selbst suchen?
	ready  func() bool
	search func(ctx context.Context, q string) ([]App, error)
	verbs  map[string]func(name string) Command
	// removal nennt, was beim Entfernen alles weg wäre. Fehlt das Paket selbst darin, verhindert es ein anderes.
	removal func(ctx context.Context, name string) ([]string, error)
	keep    func(name string) bool // lässt sich nicht entfernen, weil das Gerät es zum Laufen braucht
	// bundle: Updates gibt es nur alle zusammen, unter der ersten Kennung daraus.
	bundle func(ids []string) []string
	apart  string // Kennung, die nicht zu „alle Updates“ gehört
	// noAll sagt, warum es hier kein „alle Updates“ gibt.
	noAll string
	busy  func(ctx context.Context) string
}

// Vom Kern:
var (
	// FindUpdates sucht auf FreeBSD und OPNsense in einer Kopie der Paketdatenbank.
	FindUpdates func() ([]App, error)
	// Listed sind die installierten Pakete mit ihrer Version.
	Listed func() map[string]string
	// Reboot sagt auf kleinen Systemen, ob ein Neustart aussteht.
	Reboot func() (bool, []string)
)

const (
	apkFile      = "/lib/apk/db/installed"
	apkFileUsr   = "/usr/lib/apk/db/installed"
	opkgLists    = "/var/opkg-lists"
	unraidFolder = "/boot/config/plugins"
)

var onlyStore struct {
	sync.Once
	is *source
}

func small() *source {
	onlyStore.Do(func() { onlyStore.is = findStore() })
	return onlyStore.is
}

func findStore() *source {
	switch {
	case sys.Mac:
		return nil
	case !sys.Linux:
		switch {
		// pfSense aktualisiert sich nur im Ganzen und über die eigene Oberfläche, TrueNAS CORE sperrt pkg.
		case !sys.IsFile("/usr/local/sbin/pkg"), sys.IsFile("/usr/local/sbin/pfSense-upgrade"), sys.IsFile("/usr/local/bin/midclt"):
			return nil
		case sys.IsFile("/usr/local/sbin/opnsense-version"):
			return opnsenseStore()
		}
		return pkgStore()
	case sys.HomeAssistant():
		return homeAssistantStore()
	case sys.IsFile("/usr/bin/midclt"):
		return truenasStore()
	case sys.IsFile("/etc/unraid-version"):
		return unraidStore()
	case sys.First("/etc/synoinfo.conf", "/etc/config/uLinux.conf") != "":
		return nil
	case sys.Exists("/etc/openwrt_release") && sys.IsFile("/bin/opkg"):
		return opkgStore()
	case sys.First(apkFile, apkFileUsr) != "" && sys.Which("apk"):
		return apkStore()
	}
	return nil
}

// Small sagt, ob hier eine dieser Paketverwaltungen gilt.
func Small() bool { return small() != nil }

// Removable sagt für die Liste der Programme, ob der Agent eines entfernen kann. source und name stehen so darin.
func Removable(source, name string) bool {
	s := small()
	return s != nil && s.verbs["uninstall"] != nil && source == cmp.Or(s.listed, s.id) && ValidName(name) && !(s.keep != nil && s.keep(name))
}

func (s *source) command(name, verb, version string) (Command, error) {
	make := s.verbs[verb]
	switch {
	case version != "":
		return Command{}, errors.New("Eine bestimmte Version lässt sich hier nicht auswählen, nur die neueste.")
	case make == nil && len(s.verbs) == 1:
		return Command{}, errors.New("Über diese Quelle kann Bastion nur aktualisieren.")
	case make == nil:
		return Command{}, errors.New("Das geht mit dieser Paketquelle nicht.")
	case verb == "uninstall" && s.keep != nil && s.keep(name):
		return Command{}, errors.New("„" + name + "“ braucht das Gerät selbst. Bastion entfernt es nicht.")
	}
	return make(name), nil
}

// find antwortet auf apps.search.
func (s *source) find(ctx context.Context, q string) sys.Result {
	hits, err := s.search(ctx, q)
	if err != nil {
		return sys.Fail("Die Suche ist gescheitert: " + err.Error())
	}
	if hits = rank(hits, q); len(hits) > 0 && Listed != nil {
		markInstalled(hits, Listed())
	}
	return sys.Data(fmt.Sprintf("%d Treffer", len(hits)), sys.List(hits))
}

// checkRemoval ist checkUninstall für diese Systeme.
func (s *source) checkRemoval(ctx context.Context, name, agreed string) *sys.Result {
	if _, err := s.command(name, "uninstall", ""); err != nil {
		return sys.Ptr(sys.Fail(err.Error()))
	}
	if s.removal == nil {
		return nil
	}
	gone, err := s.removal(ctx, name)
	if err != nil {
		return sys.Ptr(sys.Fail("„" + name + "“ lässt sich nicht entfernen: " + err.Error()))
	}
	if !slices.Contains(gone, name) {
		return sys.Ptr(sys.Fail("„" + name + "“ lässt sich nicht entfernen, andere Pakete brauchen es."))
	}
	if s.keep != nil && slices.ContainsFunc(gone, s.keep) {
		return sys.Ptr(sys.Fail("Mit „" + name + "“ ginge auch etwas weg, das das Gerät selbst braucht. Bastion entfernt es nicht."))
	}
	return agree(name, slices.DeleteFunc(gone, func(n string) bool { return n == name }), agreed)
}

// agree fragt nach, wenn beim Entfernen weitere Pakete mitgehen.
func agree(name string, others []string, agreed string) *sys.Result {
	if len(others) > maxRemovals {
		return sys.Ptr(sys.Fail(fmt.Sprintf("Ohne „%s“ müssten %d weitere Pakete weg. So viel entfernt Bastion nicht auf einmal, bitte am Gerät erledigen.", name, len(others))))
	}
	known := strings.Split(agreed, ",")
	if slices.ContainsFunc(others, func(n string) bool { return !slices.Contains(known, n) }) {
		return &sys.Result{Message: fmt.Sprintf("Dabei würden auch %d weitere Pakete entfernt: %s", len(others), strings.Join(others, ", ")), Output: sys.Ptr(strings.Join(others, ","))}
	}
	return nil
}

func tool(file, name string, args ...string) func(string) Command {
	return func(pkg string) Command {
		return Command{File: file, Args: append(slices.Clone(args), pkg), Tool: name}
	}
}

// ---------- apk: Alpine und OpenWrt ab 25.12 ----------

var (
	apkOutdated = regexp.MustCompile(`^(\S+)-(\d[^\s-]*-r\d+)\s+<\s+(\S+)`)
	apkPackage  = regexp.MustCompile(`^(\S+)-(\d[^\s-]*-r\d+)(?:\s+-\s+(.*))?$`)
	apkPurge    = regexp.MustCompile(`^\(\d+/\d+\) Purging (\S+) \(`)
	apkNeeded   = regexp.MustCompile(`^(alpine-(base|baselayout.*|keys|release|conf)|apk-(tools|mbedtls|openssl)|busybox.*|musl|libc|libapk.*|openrc|linux-.*|mkinitfs|base-files|kernel|procd.*|netifd|ubus.*|uci|ubox|fstools|dropbear|openssh-server.*|firewall4|mtd|openwrt-keyring)$`)
)

func apkStore() *source {
	router := sys.Exists("/etc/openwrt_release")
	ready := func() bool { found, _ := filepath.Glob("/var/cache/apk/APKINDEX*"); return len(found) > 0 }
	s := &source{id: "apk", removal: apkRemoval, keep: apkNeeded.MatchString,
		verbs: map[string]func(string) Command{"install": tool("apk", "apk", "add", "-U"), "upgrade": tool("apk", "apk", "upgrade", "-U"), "uninstall": tool("apk", "apk", "del")},
		scan: func(ctx context.Context, asked bool) ([]App, error) {
			if !asked && router && !ready() {
				return nil, errNoLists
			} else if asked || !router {
				if code, out := sys.Run(ctx, 5*time.Minute, "apk", "update"); code != 0 {
					return nil, errors.New("apk: " + apkProblem(out))
				}
			}
			_, out := sys.Stdout(ctx, 2*time.Minute, "apk", "version", "-l", "<")
			return parseApkOutdated(out), nil
		},
		search: func(ctx context.Context, q string) ([]App, error) {
			// Der Zwischenspeicher darf einen Tag alt sein, sonst lädt jede Suche alle Listen.
			code, out := sys.Stdout(ctx, 40*time.Second, "apk", "search", "--cache-max-age", "1440", "-v", q)
			if code != 0 {
				return nil, errors.New(apkProblem(out))
			}
			return parseApkSearch(out), nil
		}}
	if router {
		s.noAll = routerNote
		s.ready = ready
	}
	return s
}

// Auf Routern ist der Speicher knapp, und manche Pakete passen nur zum Kern, mit dem die Firmware gebaut ist.
const routerNote = "OpenWrt rät davon ab, alle Pakete auf einmal zu aktualisieren: Der Router kann danach nicht mehr starten. Wähle einzelne Pakete aus oder spiele eine neue Firmware ein."

var errNoLists = errors.New("Auf dem Gerät fehlen die Paketlisten, sie sind nach jedem Neustart weg. Eine Suche von Hand holt sie.")

func apkProblem(out string) string {
	for _, l := range slices.Backward(sys.Lines(out)) {
		if _, text, ok := strings.Cut(l, "ERROR: "); ok {
			return strings.TrimSpace(text)
		}
	}
	return or(sys.LastLine(out), "keine Antwort")
}

func parseApkOutdated(out string) []App {
	var list []App
	for _, l := range sys.Lines(out) {
		if m := apkOutdated.FindStringSubmatch(strings.TrimSpace(l)); m != nil {
			list = append(list, upgrade(m[1], m[2], m[3], "apk"))
		}
	}
	return list
}

func parseApkSearch(out string) []App {
	var list []App
	for _, l := range sys.Lines(out) {
		if m := apkPackage.FindStringSubmatch(strings.TrimSpace(l)); m != nil {
			a := app(m[1], m[2], "apk")
			a.Description = sys.Str(m[3])
			list = append(list, a)
		}
	}
	return list
}

func apkRemoval(ctx context.Context, name string) ([]string, error) {
	code, out := sys.Run(ctx, 30*time.Second, "apk", "del", "-s", name)
	if code != 0 {
		return nil, errors.New(apkProblem(out))
	}
	return parseApkPurge(out), nil
}

func parseApkPurge(out string) (gone []string) {
	for _, l := range sys.Lines(out) {
		if m := apkPurge.FindStringSubmatch(strings.TrimSpace(l)); m != nil {
			gone = append(gone, m[1])
		}
	}
	return gone
}

// explainSmall macht aus der Ausgabe einen Grund, wenn die letzte Zeile keiner ist.
func explainSmall(tool, output string) string {
	low := strings.ToLower(output)
	switch tool {
	case "configctl", "ha": // Der Grund steht dort schon in Worten am Ende.
		return sys.LastLine(output)
	case "apk", "opkg", "pkg":
	default:
		return ""
	}
	switch {
	case strings.Contains(low, "(no such package)"), strings.Contains(low, "unknown package '"), strings.Contains(low, "no packages available to install matching"):
		return "Dieses Paket gibt es in den Paketquellen des Geräts nicht."
	case strings.Contains(low, "no space left"), strings.Contains(low, "available on filesystem"), strings.Contains(low, "not enough space"):
		return "Auf dem Gerät ist zu wenig Speicherplatz frei."
	case tool == "opkg":
		return "opkg: " + opkgProblem(output)
	case tool == "apk" && strings.Contains(output, "ERROR: "):
		return "apk: " + apkProblem(output)
	}
	return ""
}

// ---------- opkg: OpenWrt bis 24.10 ----------

var opkgNeeded = regexp.MustCompile(`^(base-files|busybox.*|libc|libgcc\d*|kernel|kmod-.*|opkg|procd.*|netifd|ubus.*|ubusd|uci|ubox|fstools|dropbear|openssh-server.*|firewall4?|mtd|openwrt-keyring|usign|libubox.*|libuci.*|libubus.*|uclient-fetch|jshn|jsonfilter|logd)$`)

func opkgStore() *source {
	lists := func() bool { entries, _ := os.ReadDir(opkgLists); return len(entries) > 0 }
	refresh := func(ctx context.Context) error {
		if code, out := sys.Run(ctx, 3*time.Minute, "opkg", "update"); code != 0 {
			return errors.New("opkg: " + opkgProblem(out))
		}
		return nil
	}
	// Ohne Listen kennt opkg kein Paket.
	prepared := func(verb string) func(string) Command {
		return func(name string) Command {
			c := tool("opkg", "opkg", verb)(name)
			c.do = func(ctx context.Context, write func(string)) (int, string) {
				if !lists() {
					write("[hinweis] Die Paketlisten fehlen und werden geholt.\n")
					if err := refresh(ctx); err != nil {
						write(err.Error() + "\n")
						return 1, err.Error()
					}
				}
				return sys.Command{File: c.File, Args: c.Args, Timeout: 30 * time.Minute}.Stream(ctx, write)
			}
			return c
		}
	}
	return &source{id: "opkg", keep: opkgNeeded.MatchString, noAll: routerNote, ready: lists,
		verbs: map[string]func(string) Command{"install": prepared("install"), "upgrade": prepared("upgrade"), "uninstall": tool("opkg", "opkg", "remove")},
		// Die Listen liegen im Arbeitsspeicher und fehlen nach jedem Neustart. Von selbst holt der Agent sie nicht, das kostet Platz auf kleinen Geräten.
		scan: func(ctx context.Context, asked bool) ([]App, error) {
			if asked {
				if err := refresh(ctx); err != nil {
					return nil, err
				}
			} else if !lists() {
				return nil, errNoLists
			}
			_, out := sys.Stdout(ctx, time.Minute, "opkg", "list-upgradable")
			return parseOpkg(out, true), nil
		},
		search: func(ctx context.Context, q string) ([]App, error) {
			if !lists() {
				if err := refresh(ctx); err != nil {
					return nil, err
				}
			}
			_, out := sys.Stdout(ctx, 30*time.Second, "opkg", "list", "*"+q+"*")
			return parseOpkg(out, false), nil
		},
		removal: func(ctx context.Context, name string) ([]string, error) {
			_, out := sys.Run(ctx, 30*time.Second, "opkg", "--noaction", "remove", name)
			if strings.Contains(out, "is depended upon by packages") {
				return nil, nil
			}
			return []string{name}, nil
		}}
}

func opkgProblem(out string) string {
	for _, l := range sys.Lines(out) {
		if text, ok := strings.CutPrefix(strings.TrimSpace(l), "* "); ok {
			return strings.TrimSpace(text)
		}
	}
	return or(sys.LastLine(out), "keine Antwort")
}

// parseOpkg liest „name - 1.0 - 1.1“ und „name - 1.0 - Beschreibung“.
func parseOpkg(out string, updates bool) []App {
	var list []App
	for _, l := range sys.Lines(out) {
		f := strings.SplitN(strings.TrimSpace(l), " - ", 3)
		if len(f) < 2 || !ValidName(f[0]) || updates && len(f) < 3 {
			continue
		}
		if updates {
			list = append(list, upgrade(f[0], f[1], f[2], "opkg"))
			continue
		}
		a := app(f[0], f[1], "opkg")
		a.Description = sys.Str(at(f, 2))
		list = append(list, a)
	}
	return list
}

// ---------- pkg: FreeBSD ----------

var (
	pkgNeeded  = regexp.MustCompile(`^(pkg|FreeBSD-.*)$`)
	pkgRemoved = regexp.MustCompile(`^\t(\S+): \S+`)
	// Ohne Rückfragen, die Antwort steht im Befehl.
	pkgEnv = map[string]string{"BATCH": "yes"}
)

const pkgTool = "/usr/local/sbin/pkg"

func pkgStore() *source {
	command := func(args ...string) func(string) Command {
		return func(name string) Command {
			c := tool(pkgTool, "pkg", args...)(name)
			c.Env = pkgEnv
			return c
		}
	}
	return &source{id: "pkg", keep: pkgNeeded.MatchString, removal: pkgRemoval, scan: func(context.Context, bool) ([]App, error) { return foundUpdates("pkg") }, search: func(ctx context.Context, q string) ([]App, error) { return pkgSearch(ctx, "*"+q+"*") },
		verbs: map[string]func(string) Command{"install": command("install", "-y"), "upgrade": command("upgrade", "-y"), "uninstall": command("delete", "-y")}}
}

func foundUpdates(id string) ([]App, error) {
	if FindUpdates == nil {
		return nil, errors.New("Die Suche ist noch nicht bereit.")
	}
	list, err := FindUpdates()
	for i := range list {
		list[i].Source = id
	}
	return list, err
}

// globText: was in einem Muster von pkg nichts Eigenes bedeutet.
var globText = regexp.MustCompile(`^[A-Za-z0-9.+_-]+$`)

func pkgSearch(ctx context.Context, pattern string) ([]App, error) {
	if !globText.MatchString(strings.ReplaceAll(pattern, "*", "")) {
		return nil, errors.New("Erlaubt sind nur Buchstaben, Ziffern und . + _ -")
	}
	c := sys.Command{File: pkgTool, Args: []string{"rquery", "-i", "-g", `%n\t%v\t%c`, pattern}, Env: pkgEnv, Timeout: 40 * time.Second, StdoutOnly: true}
	code, out := c.Run(ctx)
	if code < 0 {
		return nil, errors.New("pkg antwortet nicht rechtzeitig.")
	}
	return parsePkgSearch(out), nil
}

func parsePkgSearch(out string) []App {
	var list []App
	for _, l := range sys.Lines(out) {
		if f := strings.Split(l, "\t"); len(f) >= 2 && ValidName(f[0]) {
			a := app(f[0], f[1], "pkg")
			a.Description = sys.Str(at(f, 2))
			list = append(list, a)
		}
	}
	return list
}

func pkgInstalled(ctx context.Context) map[string]string {
	_, out := sys.Stdout(ctx, 20*time.Second, pkgTool, "query", `%n\t%v`)
	found := map[string]string{}
	for _, l := range sys.Lines(out) {
		if name, version, ok := strings.Cut(l, "\t"); ok {
			found[name] = version
		}
	}
	return found
}

func pkgRemoval(ctx context.Context, name string) ([]string, error) {
	// Der Probelauf endet mit einem Fehlercode, weil er nichts tut. Es zählt, was er aufzählt.
	_, out := sys.Run(ctx, 30*time.Second, pkgTool, "delete", "-n", name)
	gone := parsePkgRemoval(out)
	if len(gone) == 0 {
		return nil, errors.New(or(sys.LastLine(out), "pkg antwortet nicht"))
	}
	return gone, nil
}

func parsePkgRemoval(out string) (gone []string) {
	for _, l := range sys.Lines(out) {
		if m := pkgRemoved.FindStringSubmatch(l); m != nil {
			gone = append(gone, m[1])
		}
	}
	return gone
}

// ---------- TrueNAS SCALE: Apps ----------

func truenasStore() *source {
	return &source{id: "truenas", verbs: map[string]func(string) Command{"upgrade": tool("/usr/bin/midclt", "midclt", "call", "-j", "app.upgrade")},
		scan: func(ctx context.Context, _ bool) ([]App, error) {
			code, out := sys.Stdout(ctx, time.Minute, "/usr/bin/midclt", "call", "app.query")
			list, err := parseTruenas(out)
			if code != 0 || err != nil {
				return nil, errors.New("TrueNAS nennt keine Apps: " + sys.LastLine(out))
			}
			return list, nil
		}}
}

func parseTruenas(text string) ([]App, error) {
	all, err := sys.Parse(text)
	if err != nil || !all.IsList() {
		return nil, cmp.Or(err, errors.New("unerwartete Antwort"))
	}
	list := []App{}
	for _, n := range all.Items() {
		a := app(n.Get("name").Text(), cmp.Or(n.Get("human_version").Text(), n.Get("version").Text()), "truenas")
		if !ValidName(a.Id) {
			continue
		}
		a.Name = cmp.Or(n.Get("metadata", "title").Text(), a.Id)
		if n.Get("upgrade_available").Bool() {
			a.Available = sys.Ptr(cmp.Or(n.Get("latest_version").Text(), "neuere Version"))
		}
		list = append(list, a)
	}
	return list, nil
}

// ---------- Unraid: Plugins ----------

func unraidStore() *source {
	const file = "/usr/local/sbin/plugin"
	return &source{id: "plugin", verbs: map[string]func(string) Command{"upgrade": func(name string) Command {
		return Command{File: file, Args: []string{"update", name + ".plg"}, Tool: "plugin"}
	}},
		scan: func(ctx context.Context, _ bool) ([]App, error) {
			files, _ := filepath.Glob(unraidFolder + "/*.plg")
			list := []App{}
			for _, f := range files {
				name := strings.TrimSuffix(filepath.Base(f), ".plg")
				code, now := sys.Stdout(ctx, 10*time.Second, file, "version", f)
				if code != 0 || !ValidName(name) {
					continue
				}
				a := app(name, sys.LastLine(now), "plugin")
				// Nicht jedes Plugin nennt eine Adresse für Updates, dann bleibt es bei der installierten Version.
				if code, latest := sys.Stdout(ctx, 30*time.Second, file, "check", name+".plg"); code == 0 {
					if v := sys.LastLine(latest); v > a.Version && ValidVersion(v) {
						a.Available = &v
					}
				}
				list = append(list, a)
			}
			return list, nil
		}}
}
