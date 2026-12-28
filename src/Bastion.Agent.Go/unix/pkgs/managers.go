//go:build unix

package pkgs

import (
	"context"
	"errors"
	"fmt"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

var (
	brewPaths = []string{"/opt/homebrew/bin/brew", "/usr/local/bin/brew"}
	aptConf   = []string{"-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold"}
	aptEnv    = map[string]string{"DEBIAN_FRONTEND": "noninteractive"}
)

func BrewPath() string {
	if !sys.Mac {
		return ""
	}
	return sys.First(brewPaths...)
}

// Managers ist die Paketverwaltung des Systems: unter Linux die erste vorhandene, auf dem Mac Homebrew (Formeln und Casks).
func Managers() []string {
	if s := small(); s != nil {
		return []string{s.id}
	}
	switch {
	case sys.Mac:
		if BrewPath() != "" {
			return []string{"brew", "cask"}
		}
	case !sys.Linux:
	case sys.IsFile("/usr/bin/apt-get") && sys.IsFile("/usr/bin/dpkg-query"):
		return []string{"apt"}
	case sys.IsFile("/usr/bin/dnf"):
		return []string{"dnf"}
	case sys.IsFile("/usr/bin/zypper"):
		return []string{"zypper"}
	case sys.IsFile("/usr/bin/pacman"):
		return []string{"pacman"}
	}
	return []string{}
}

func main() string {
	if m := Managers(); len(m) > 0 {
		return m[0]
	}
	return ""
}

// AdditionalManagers sind Quellen neben der Paketverwaltung. mau (Microsoft AutoUpdate) kann nur aktualisieren.
func AdditionalManagers() []string {
	var list []string
	if FlatpakInstalled() {
		list = append(list, "flatpak")
	}
	if SnapInstalled() {
		list = append(list, "snap")
	}
	if mauInstalled() {
		list = append(list, "mau")
	}
	return list
}

// DialogManagers sind die Reiter im Dialog „Software installieren“.
func DialogManagers() []string {
	if s := small(); s != nil && s.search == nil {
		return []string{}
	}
	return append(Managers(), slices.DeleteFunc(AdditionalManagers(), func(m string) bool { return m == "mau" })...)
}

// Installable: Homebrew auf dem Mac, Flathub als Quelle für ein vorhandenes Flatpak.
func Installable() []string {
	if sys.Mac && BrewPath() == "" {
		return []string{"brew"}
	}
	if s := flatpakState.Load(); s != nil && !slices.Contains(s.Remotes, flathub) {
		return []string{flathub}
	}
	return []string{}
}

// ---------- Updates einlesen ----------

// ScanAll liest die ausstehenden Updates aller Quellen.
func ScanAll(ctx context.Context) ([]App, error) {
	list, err := scanMain(ctx)
	if err != nil {
		return nil, err
	}
	return append(list, scanAdditional(ctx)...), nil
}

// Snap, Flatpak und Microsoft AutoUpdate. Antwortet eine Quelle nicht, bleiben die anderen.
func scanAdditional(ctx context.Context) []App {
	var list []App
	for _, manager := range AdditionalManagers() {
		switch manager {
		case "snap":
			list = append(list, snapUpdates(ctx)...)
		case "flatpak":
			list = append(list, flatpakUpdates(ctx)...)
			RefreshFlatpak(ctx)
		case "mau":
			list = append(list, mauScan(ctx)...)
		}
	}
	return list
}

func scanMain(ctx context.Context) ([]App, error) {
	if s := small(); s != nil {
		now, _ := ctx.Value(workKey{}).(*work)
		return s.scan(ctx, now != nil && now.asked)
	}
	switch main() {
	case "":
		return nil, nil
	case "apt":
		sys.Run(ctx, 10*time.Minute, "apt-get", "update", "-q")
		_, list := sys.Run(ctx, 2*time.Minute, "apt", "list", "--upgradable")
		return parseAptApps(list), nil
	case "dnf":
		updates, err := dnfUpdates(ctx)
		if err != nil || len(updates) == 0 {
			return nil, err
		}
		args := []string{"-q", "--qf", `%{NAME} %{VERSION}-%{RELEASE}\n`}
		for _, u := range updates {
			args = append(args, u.Id)
		}
		_, out := sys.Run(ctx, time.Minute, "rpm", args...)
		current := rpmVersions(out)
		var list []App
		for _, u := range updates {
			list = append(list, upgrade(u.Id, current[u.Id], u.Title[strings.LastIndex(u.Title, " → ")+len(" → "):], "dnf"))
		}
		return list, nil
	case "zypper":
		sys.Run(ctx, 10*time.Minute, "zypper", "-q", "-n", "refresh")
		_, out := sys.Run(ctx, 5*time.Minute, "zypper", "-q", "-n", "list-updates")
		return parseZypperUpdates(out), nil
	case "pacman":
		// checkupdates (pacman-contrib) synchronisiert in eine eigene Datenbank, ohne Teil-Upgrade-Gefahr.
		if sys.IsFile("/usr/bin/checkupdates") {
			_, out := sys.Run(ctx, 10*time.Minute, "checkupdates")
			return parsePacmanUpdates(out), nil
		}
		_, out := sys.Run(ctx, 2*time.Minute, "pacman", "-Qu")
		return parsePacmanUpdates(out), nil
	}
	runBrew(ctx, 10*time.Minute, false, "update", "--quiet")
	code, out := runBrew(ctx, 5*time.Minute, true, "outdated", "--json=v2")
	if code != 0 {
		return nil, fmt.Errorf("brew outdated meldet Fehler %d: %s", code, sys.LastLine(out))
	}
	return parseBrewOutdated(out)
}

func dnfUpdates(ctx context.Context) ([]Update, error) {
	code, out := sys.Run(ctx, 10*time.Minute, "dnf", "-q", "check-update")
	if code != 0 && code != 100 {
		return nil, fmt.Errorf("dnf check-update meldet Fehler %d.", code)
	}
	return parseDnf(out), nil
}

// ---------- Suche ----------

func validSearch(q string) bool {
	n := len([]rune(q))
	return n >= 2 && n <= 64 && !sys.HasControl(q) && !strings.ContainsAny(q, `"|&<>^%`)
}

// Search durchsucht eine Paketquelle, höchstens 40 Treffer.
func Search(ctx context.Context, r sys.Request) sys.Result {
	manager, q := r.Args["manager"], strings.TrimSpace(r.Args["q"])
	if !validSearch(q) {
		return sys.Fail("Ungültiger Suchbegriff.")
	}
	if !slices.Contains(DialogManagers(), manager) {
		return sys.Fail("Diese Paketquelle gibt es auf dem Gerät nicht.")
	}
	var hits []App
	if s := small(); s != nil && s.id == manager {
		return s.find(ctx, q)
	}
	switch manager {
	case "flatpak":
		hits = rank(flatpakSearch(ctx, q), q)
	case "snap":
		// Der Store ordnet selbst nach Bedeutung.
		found, err := snapSearch(ctx, q)
		if err != nil {
			return sys.Fail("Der Snap Store antwortet nicht: " + err.Error())
		}
		slices.SortStableFunc(found, func(a, b App) int {
			switch x, y := strings.EqualFold(a.Id, q), strings.EqualFold(b.Id, q); {
			case x == y:
				return 0
			case x:
				return -1
			}
			return 1
		})
		hits = found[:min(len(found), 40)]
	case "apt":
		_, out := sys.Run(ctx, 30*time.Second, "apt-cache", "search", "--names-only", "--", q)
		if hits = rank(parseAptSearch(out), q); len(hits) > 0 {
			_, status := sys.Run(ctx, 20*time.Second, "dpkg-query", append([]string{"-W", `-f=${Package} ${Version} ${db:Status-Status}\n`}, ids(hits)...)...)
			installed := map[string]string{}
			for _, line := range sys.Lines(status) {
				if f := strings.Split(strings.TrimSpace(line), " "); len(f) == 3 && f[2] == "installed" {
					installed[f[0]] = f[1]
				}
			}
			markInstalled(hits, installed)
		}
	case "dnf":
		_, out := sys.Run(ctx, 38*time.Second, "dnf", "-q", "search", "--", q)
		if hits = rank(parseDnfSearch(out), q); len(hits) > 0 {
			_, found := sys.Run(ctx, 20*time.Second, "rpm", append([]string{"-q", "--qf", `%{NAME} %{VERSION}-%{RELEASE}\n`}, ids(hits)...)...)
			markInstalled(hits, rpmVersions(found))
		}
	case "zypper":
		_, out := sys.Run(ctx, 38*time.Second, "zypper", "-q", "-n", "search", "--", q)
		hits = rank(parseZypperSearch(out), q)
	case "pacman":
		_, out := sys.Run(ctx, 30*time.Second, "pacman", "-Ss", "--", q)
		hits = rank(parsePacmanSearch(out), q)
	default:
		kind := "--formula"
		if manager == "cask" {
			kind = "--cask"
		}
		_, out := runBrew(ctx, 38*time.Second, true, "search", kind, "--", q)
		_, local := runBrew(ctx, 20*time.Second, true, "list", kind, "-1")
		installed := map[string]bool{}
		for _, l := range sys.Lines(local) {
			installed[strings.TrimSpace(l)] = true
		}
		for _, l := range sys.Lines(out) {
			if name := strings.TrimSpace(l); ValidName(name) {
				a := app(name, "", manager)
				a.Installed = sys.Ptr(installed[name])
				hits = append(hits, a)
			}
		}
		hits = rank(hits, q)
	}
	return sys.Data(fmt.Sprintf("%d Treffer", len(hits)), sys.List(hits))
}

func ids(list []App) []string {
	names := make([]string, len(list))
	for i, a := range list {
		names[i] = a.Id
	}
	return names
}

func markInstalled(hits []App, versions map[string]string) {
	for i := range hits {
		v, ok := versions[hits[i].Id]
		hits[i].Installed = &ok
		if ok {
			hits[i].Version = v
		}
	}
}

// Versions nennt die verfügbaren Versionen, neueste zuerst (apt, dnf, zypper); sonst leer = nur „Neueste“.
func Versions(ctx context.Context, r sys.Request) sys.Result {
	manager, name := r.Args["manager"], r.Args["id"]
	if !ValidId(manager + ":" + name) {
		return sys.Fail("Ungültige Kennung.")
	}
	var list []string
	if slices.Contains(Managers(), manager) {
		switch manager {
		case "apt":
			_, out := sys.Run(ctx, 20*time.Second, "apt-cache", "madison", "--", name)
			for _, f := range table(out) {
				if len(f) >= 3 && f[0] == name {
					list = append(list, f[1])
				}
			}
		case "dnf":
			_, out := sys.Run(ctx, 38*time.Second, "dnf", "-q", "--showduplicates", "list", "--available", "--", name)
			for _, l := range sys.Lines(out) {
				if f := strings.Fields(l); len(f) >= 3 && strings.HasPrefix(f[0], name+".") {
					list = append(list, f[1][strings.IndexByte(f[1], ':')+1:])
				}
			}
			slices.Reverse(list)
		case "zypper":
			_, out := sys.Run(ctx, 38*time.Second, "zypper", "-q", "-n", "search", "-s", "--match-exact", "--", name)
			for _, f := range table(out) {
				if len(f) >= 6 && f[1] == name && f[2] == "package" {
					list = append(list, f[3])
				}
			}
		}
	}
	seen := map[string]bool{}
	list = slices.DeleteFunc(list, func(v string) bool { was := seen[v]; seen[v] = true; return was })
	list = sys.List(list[:min(len(list), 50)])
	return sys.Data(fmt.Sprintf("%d Versionen", len(list)), list)
}

var names = []string{"apt", "dnf", "zypper", "pacman", "brew", "cask", "snap", "flatpak", "mau", "apk", "opkg", "pkg", "opnsense", "truenas", "plugin", "homeassistant"}

// ValidId prüft „quelle:paket“.
func ValidId(id string) bool {
	manager, name, ok := strings.Cut(id, ":")
	return ok && slices.Contains(names, manager) && ValidName(name)
}

// ---------- Installieren, aktualisieren, entfernen ----------

// PackageCommand baut den Befehl für install, upgrade oder uninstall. version ist eine bestimmte Version (apt, dnf,
// zypper), sonst die neueste.
func PackageCommand(ctx context.Context, id, verb, version, extra string) (Command, error) {
	manager, name, _ := strings.Cut(id, ":")
	if !ValidVersion(version) {
		return Command{}, errors.New("Ungültige Version.")
	}
	more, ok := SplitArguments(extra)
	if !ok {
		return Command{}, errors.New("Die weiteren Parameter enthalten unerlaubte Zeichen oder ein offenes Anführungszeichen.")
	}
	if len(more) > 0 {
		if err := extraAllowed(manager, verb, more); err != nil {
			return Command{}, err
		}
	}
	c, err := command(ctx, manager, name, verb, version, more)
	c.Extra = more
	return c, err
}

// Weitere Parameter für APT und DNF. Beide laufen als root und könnten über manche davon beliebige Befehle starten oder die Prüfung der
// Signatur abschalten, deshalb sind nur diese erlaubt.
var extraOptions = map[string][]string{
	"apt": {"--no-install-recommends", "--install-recommends", "--install-suggests", "--allow-downgrades", "--allow-change-held-packages", "--reinstall", "--fix-missing", "-t=", "--target-release="},
	"dnf": {"--best", "--nobest", "--allowerasing", "--skip-broken", "--refresh", "--enablerepo=", "--disablerepo=", "--exclude=", "--setopt=install_weak_deps=False", "--setopt=install_weak_deps=True"},
}

func extraAllowed(manager, verb string, more []string) error {
	switch {
	case verb == "uninstall", !slices.Contains([]string{"apt", "dnf", "brew", "cask"}, manager) && (verb != "install" || manager != "flatpak" && manager != "snap"):
		return errors.New("Weitere Parameter gibt es hier nicht.")
	case manager == "brew" || manager == "cask":
		if i := slices.IndexFunc(more, func(a string) bool { return !strings.HasPrefix(a, "-") }); i >= 0 {
			return fmt.Errorf("Der weitere Parameter „%s“ geht hier nicht, er muss mit einem Strich beginnen.", more[i])
		}
	case extraOptions[manager] != nil:
		for _, a := range more {
			if !slices.ContainsFunc(extraOptions[manager], func(o string) bool {
				return a == o && !strings.HasSuffix(o, "=") || strings.HasSuffix(o, "=") && strings.HasPrefix(a, o) && ValidName(a[len(o):])
			}) {
				return fmt.Errorf("Der weitere Parameter „%s“ geht hier nicht. Erlaubt sind: %s", a, strings.Join(extraOptions[manager], ", "))
			}
		}
	}
	return nil
}

func command(ctx context.Context, manager, name, verb, version string, extra []string) (Command, error) {
	if !ValidName(name) {
		return Command{}, errors.New("Ungültiger Paketname.")
	}
	if slices.Contains(AdditionalManagers(), manager) {
		switch {
		case manager == "snap":
			return snapCommand(name, verb, extra)
		case manager == "flatpak":
			return flatpakCommand(ctx, name, verb, extra)
		case verb != "upgrade":
			return Command{}, errors.New("Über diese Quelle kann Bastion nur aktualisieren.")
		}
		return mauUpgrade(ctx, name)
	}
	if !slices.Contains(Managers(), manager) {
		return Command{}, errors.New("Diese Paketquelle gibt es auf dem Gerät nicht.")
	}
	if s := small(); s != nil {
		return s.command(name, verb, version)
	}
	if verb == "uninstall" {
		version = ""
	}
	pinned := func(sep string) string {
		if version == "" {
			return name
		}
		return name + sep + version
	}
	pick := func(uninstall, upgrade, install string) string {
		switch verb {
		case "uninstall":
			return uninstall
		case "upgrade":
			return upgrade
		}
		return install
	}
	switch manager {
	case "apt":
		args := append(append(append([]string{"-y"}, aptConf...), "install"), append(slices.Clone(extra), "--", pinned("="))...)
		if verb == "uninstall" {
			args = []string{"-y", "-o", "DPkg::Lock::Timeout=30", "remove", "--", name}
		} else if verb == "upgrade" && version == "" {
			args = append(append(append([]string{"-y"}, aptConf...), "install", "--only-upgrade"), append(slices.Clone(extra), "--", name)...)
		}
		return Command{File: "/usr/bin/apt-get", Args: args, Tool: "apt-get", Env: aptEnv}, nil
	case "dnf":
		return Command{File: "/usr/bin/dnf", Args: append(append([]string{pick("remove", "upgrade", "install"), "-y"}, extra...), "--", pinned("-")), Tool: "dnf"}, nil
	case "zypper":
		return Command{File: "/usr/bin/zypper", Args: []string{"-n", pick("remove", "update", "install"), "--", pinned("=")}, Tool: "zypper"}, nil
	case "pacman":
		// Arch kennt keine Einzel-Updates ohne Teil-Upgrade: Aktualisieren heißt dort das ganze System (-Syu).
		args := []string{"-S", "--noconfirm", "--needed", "--", name}
		if verb == "uninstall" {
			args = []string{"-R", "--noconfirm", "--", name}
		} else if verb == "upgrade" {
			args = []string{"-Syu", "--noconfirm"}
		}
		return Command{File: "/usr/bin/pacman", Args: args, Tool: "pacman"}, nil
	}
	args := []string{pick("uninstall", "upgrade", "install")}
	if manager == "cask" {
		args = append(args, "--cask")
	}
	file, all, err := brewCall(ctx, append(append(args, extra...), name)...)
	return Command{File: file, Args: all, Tool: "brew"}, err
}

// failure ist die Meldung zu einem Exit-Code, leer = in Ordnung.
func failure(c Command, code int, output string) string {
	if code == 0 {
		return ""
	}
	if c.Tool == "brew" {
		if text := explainMac(output); text != "" {
			return text
		}
	}
	if text := explainSmall(c.Tool, output); text != "" {
		return text
	}
	return fmt.Sprintf("%s meldet %d: %s", c.Tool, code, sys.LastLine(output))
}
