//go:build unix

package pkgs

import (
	"context"
	"fmt"
	"math"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync/atomic"
	"time"

	"bastion-agent/unix/sys"
)

// Flatpak für alle Benutzer oder nur für einen. Die Kennung „org.example.App@max“ meint die Installation des Benutzers
// max, ohne Zusatz gilt sie für alle.

const (
	flatpakExe = "/usr/bin/flatpak"
	flathub    = "flathub"
	// Adresse laut Einrichtungsanleitung von Flathub.
	flathubRepo = "https://dl.flathub.org/repo/flathub.flatpakrepo"
)

var (
	flatpakState atomic.Pointer[FlatpakState]
	personName   = regexp.MustCompile(`^[A-Za-z0-9_][A-Za-z0-9._@-]{0,63}$`)
	remoteName   = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`)
	sizeText     = regexp.MustCompile(`^([0-9]+(?:[.,][0-9]+)?)\s*([kKMGT]?)B$`)
	utf8Env      = map[string]string{"LC_ALL": "C.UTF-8", "LANG": "C.UTF-8"}
)

func FlatpakInstalled() bool { return sys.Linux && sys.IsFile(flatpakExe) }

type person struct{ Name, Uid, Home string }

// people sind echte Benutzer aus der passwd: keine Dienstkonten, mit Anmeldung und vorhandenem Ordner.
func people(passwd []string, exists func(string) bool) []person {
	var list []person
	for _, line := range passwd {
		f := strings.Split(line, ":")
		if len(f) < 7 {
			continue
		}
		uid, ok := atoi(f[2])
		if !ok || uid < 1000 || uid == 65534 || uid == 65535 || !personName.MatchString(f[0]) || !strings.HasPrefix(f[5], "/") || f[5] == "/" ||
			strings.HasSuffix(f[6], "/nologin") || strings.HasSuffix(f[6], "/false") || !exists(f[5]) ||
			slices.ContainsFunc(list, func(p person) bool { return p.Name == f[0] }) {
			continue
		}
		list = append(list, person{f[0], f[2], f[5]})
	}
	return list
}

func flatpakUsers(ctx context.Context) []person {
	lines := sys.Lines(sys.File("/etc/passwd"))
	// Benutzer aus einer Domäne stehen nicht in der passwd, haben aber einen Ordner unter /home.
	known := map[string]bool{}
	for _, l := range lines {
		if f := strings.Split(l, ":"); len(f) > 5 {
			known[f[5]] = true
		}
	}
	args := []string{"passwd"}
	entries, _ := os.ReadDir("/home")
	for _, e := range entries {
		if e.IsDir() && !known["/home/"+e.Name()] && personName.MatchString(e.Name()) && len(args) <= 50 {
			args = append(args, e.Name())
		}
	}
	if len(args) > 1 {
		_, out := sys.Stdout(ctx, 10*time.Second, "/usr/bin/getent", args...)
		lines = append(lines, sys.Lines(out)...)
	}
	return people(lines, sys.IsDir)
}

// flatpakScopes sind alle Benutzer zusammen (nil) und jeder, der eigene Flatpaks hat. Für die übrigen muss niemand
// flatpak in deren Namen starten.
func flatpakScopes(ctx context.Context) []*person {
	list := []*person{nil}
	for _, p := range flatpakUsers(ctx) {
		if entries, err := os.ReadDir(filepath.Join(p.Home, ".local/share/flatpak/app")); err == nil && len(entries) > 0 {
			list = append(list, &p)
		}
	}
	return list
}

// flatpakCall: für alle als root, für einen Benutzer in dessen Namen und mit dessen Umgebung statt der des Agents.
func flatpakCall(user *person, exists func(string) bool, getenv func(string) string, args ...string) (string, []string) {
	if user == nil {
		return flatpakExe, args
	}
	runtime := "/run/user/" + user.Uid
	env := []string{"HOME=" + user.Home, "USER=" + user.Name, "LOGNAME=" + user.Name, "PATH=/usr/local/bin:/usr/bin:/bin", "LC_ALL=C.UTF-8", "LANG=C.UTF-8"}
	if exists(runtime) {
		env = append(env, "XDG_RUNTIME_DIR="+runtime)
	}
	if exists(runtime + "/bus") {
		env = append(env, "DBUS_SESSION_BUS_ADDRESS=unix:path="+runtime+"/bus")
	}
	for _, name := range []string{"http_proxy", "https_proxy", "no_proxy"} {
		if v := getenv(name); v != "" {
			env = append(env, name+"="+v)
		}
	}
	runuser := "/sbin/runuser"
	if exists("/usr/sbin/runuser") {
		runuser = "/usr/sbin/runuser"
	}
	return runuser, slices.Concat([]string{"-u", user.Name, "--", "/usr/bin/env", "-i"}, env, []string{flatpakExe}, args)
}

func flatpak(ctx context.Context, user *person, timeout time.Duration, stdoutOnly bool, args ...string) (int, string) {
	file, all := flatpakCall(user, sys.Exists, os.Getenv, args...)
	return sys.Command{File: file, Args: all, Timeout: timeout, Env: utf8Env, StdoutOnly: stdoutOnly}.Run(ctx)
}

func scope(user *person) string {
	if user == nil {
		return "--system"
	}
	return "--user"
}

func flatpakRemotes(ctx context.Context, user *person) []string {
	_, out := flatpak(ctx, user, 20*time.Second, true, "remotes", scope(user), "--columns=name")
	list := []string{}
	for _, l := range sys.Lines(out) {
		if l = strings.TrimSpace(l); remoteName.MatchString(l) && !slices.Contains(list, l) {
			list = append(list, l)
		}
	}
	return list
}

// RefreshFlatpak liest Quellen und Benutzer für den Dialog neu.
func RefreshFlatpak(ctx context.Context) {
	if !FlatpakInstalled() {
		flatpakState.Store(nil)
		return
	}
	state := FlatpakState{Remotes: flatpakRemotes(ctx, nil), Users: []string{}}
	for _, p := range flatpakUsers(ctx) {
		state.Users = append(state.Users, p.Name)
	}
	flatpakState.Store(&state)
}

func splitUser(name string) (string, string) {
	if at := strings.IndexByte(name, '@'); at > 0 {
		return name[:at], name[at+1:]
	}
	return name, ""
}

func joinUser(app string, user *person) string {
	if user == nil {
		return app
	}
	return app + "@" + user.Name
}

// rows sind Zeilen mit Tabulatoren, deren erste Spalte eine Flatpak-Kennung ist.
func rows(output string, least int) [][]string {
	var list [][]string
	for _, line := range sys.Lines(output) {
		f := strings.Split(line, "\t")
		for i := range f {
			f[i] = strings.TrimSpace(f[i])
		}
		if len(f) >= least && strings.Contains(f[0], ".") && !strings.Contains(f[0], "@") && ValidName(f[0]) &&
			!slices.ContainsFunc(list, func(x []string) bool { return x[0] == f[0] }) {
			list = append(list, f)
		}
	}
	return list
}

func at(f []string, i int) string {
	if i < len(f) {
		return f[i]
	}
	return ""
}

func or(s, other string) string {
	if s == "" {
		return other
	}
	return s
}

// store ist der Anzeigename der Quelle.
func store(origin string) string {
	switch origin {
	case flathub:
		return "Flathub"
	case "flathub-beta":
		return "Flathub Beta"
	case "":
		return "Flatpak"
	}
	return origin
}

// „512.3 MB“. Zwischen Zahl und Einheit steht oft ein geschütztes Leerzeichen.
func flatpakBytes(text string) *int64 {
	m := sizeText.FindStringSubmatch(strings.ReplaceAll(text, "\u00a0", " "))
	if m == nil {
		return nil
	}
	n, err := strconv.ParseFloat(strings.Replace(m[1], ",", ".", 1), 64)
	if err != nil {
		return nil
	}
	power := 0
	if m[2] != "" {
		power = strings.Index("KMGT", strings.ToUpper(m[2])) + 1
	}
	return sys.Ptr(int64(math.RoundToEven(n * math.Pow(1000, float64(power)))))
}

// parseFlatpakList: „Kennung, Version, Name, Quelle, Größe“.
func parseFlatpakList(output string, user *person) []Software {
	var list []Software
	for _, f := range rows(output, 2) {
		s := Software{Id: "flatpak|" + joinUser(f[0], user), Name: or(at(f, 2), f[0]), Version: sys.Str(at(f, 1)), Publisher: sys.Ptr(store(at(f, 3))), Source: "flatpak", Scope: "machine",
			SizeBytes: flatpakBytes(at(f, 4)), CanUninstall: true, Detail: &f[0]}
		if user != nil {
			s.Scope, s.User = "user", &user.Name
		}
		list = append(list, s)
	}
	return list
}

// flatpakList sind die installierten Programme ohne Laufzeiten, für alle und je Benutzer.
func flatpakList(ctx context.Context) []Software {
	if !FlatpakInstalled() {
		return nil
	}
	var list []Software
	for _, user := range flatpakScopes(ctx) {
		code, out := flatpak(ctx, user, 30*time.Second, true, "list", scope(user), "--app", "--columns=application,version,name,origin,size")
		if code != 0 {
			sys.Note(ctx)
		}
		list = append(list, parseFlatpakList(out, user)...)
	}
	return list
}

// parseFlatpakSearch: „Kennung, Name, Beschreibung, Version, Quellen (durch Komma getrennt)“.
func parseFlatpakSearch(output string) []App {
	var list []App
	for _, f := range rows(output, 2) {
		var remotes []string
		for r := range strings.SplitSeq(at(f, 4), ",") {
			if r = strings.TrimSpace(r); remoteName.MatchString(r) {
				remotes = append(remotes, r)
			}
		}
		list = append(list, App{Name: or(at(f, 1), f[0]), Id: f[0], Version: at(f, 3), Source: "flatpak", Installed: sys.Ptr(false), Description: sys.Str(at(f, 2)), Origin: sys.Ptr(strings.Join(remotes, ","))})
	}
	return list
}

func flatpakSearch(ctx context.Context, q string) []App {
	_, out := flatpak(ctx, nil, 40*time.Second, true, "search", "--columns=application,name,description,version,remotes", "--", q)
	hits := parseFlatpakSearch(out)
	// Nichts gefunden liegt oft an der fehlenden Quelle, die soll der Dialog dann anbieten.
	if len(hits) == 0 {
		RefreshFlatpak(ctx)
		return hits
	}
	_, local := flatpak(ctx, nil, 20*time.Second, true, "list", "--system", "--app", "--columns=application,version,name")
	installed := map[string]string{}
	for _, f := range rows(local, 1) {
		installed[f[0]] = at(f, 1)
	}
	markInstalled(hits, installed)
	return hits
}

// flatpakUpdates sind die ausstehenden Updates, für alle und je Benutzer.
func flatpakUpdates(ctx context.Context) []App {
	var list []App
	for _, user := range flatpakScopes(ctx) {
		_, out := flatpak(ctx, user, 3*time.Minute, true, "remote-ls", scope(user), "--updates", "--columns=application,version,name")
		updates := rows(out, 1)
		if len(updates) == 0 {
			continue
		}
		_, out = flatpak(ctx, user, 30*time.Second, true, "list", scope(user), "--columns=application,version,name")
		local := map[string]string{}
		for _, f := range rows(out, 1) {
			local[f[0]] = at(f, 1)
		}
		for _, f := range updates {
			a := app(or(at(f, 2), f[0]), local[f[0]], "flatpak")
			a.Id = joinUser(f[0], user)
			if user != nil {
				a.Name += " (" + user.Name + ")"
			}
			// Laufzeiten bekommen neue Stände oft ohne neue Versionsnummer.
			if v := at(f, 1); v == "" || v == local[f[0]] {
				a.Available = sys.Ptr("neuer Stand")
			} else {
				a.Available = &v
			}
			list = append(list, a)
		}
	}
	return list
}

func flatpakCommand(ctx context.Context, name, verb string, extra []string) (Command, error) {
	id, owner := splitUser(name)
	var user *person
	if owner != "" {
		all := flatpakUsers(ctx)
		i := slices.IndexFunc(all, func(p person) bool { return p.Name == owner })
		if i < 0 {
			return Command{}, fmt.Errorf("Den Benutzer „%s“ gibt es auf diesem Gerät nicht.", owner)
		}
		user = &all[i]
	}
	args := []string{"update", scope(user), "-y", "--noninteractive", id}
	switch verb {
	case "uninstall":
		args[0] = "uninstall"
	case "install":
		// „--from=flathub“ kommt aus dem Dialog.
		remote := ""
		if len(extra) > 0 {
			var ok bool
			if remote, ok = strings.CutPrefix(extra[0], "--from="); !ok || len(extra) > 1 || !remoteName.MatchString(remote) {
				return Command{}, fmt.Errorf("Ungültige Quelle.")
			}
		}
		remotes := flatpakRemotes(ctx, nil)
		if remote == "" {
			if remote = flathub; len(remotes) > 0 && !slices.Contains(remotes, flathub) {
				remote = remotes[0]
			}
		}
		if user == nil && !slices.Contains(remotes, remote) {
			if remote != flathub {
				return Command{}, fmt.Errorf("Die Quelle „%s“ gibt es auf diesem Gerät nicht.", remote)
			}
			// Ab 0.107.0 wie bei einem einzelnen Benutzer: Wer ein Programm aus Flathub verteilt, muss die Quelle nicht erst an jedem Gerät einrichten.
			if err := addFlathub(ctx, nil); err != nil {
				return Command{}, err
			}
		}
		// Für einen Benutzer zählen nur dessen eigene Quellen.
		if user != nil && !slices.Contains(flatpakRemotes(ctx, user), remote) {
			if remote != flathub {
				return Command{}, fmt.Errorf("Die Quelle „%s“ ist nur für alle Benutzer eingerichtet, nicht für „%s“.", remote, user.Name)
			}
			if err := addFlathub(ctx, user); err != nil {
				return Command{}, err
			}
		}
		args = []string{"install", scope(user), "-y", "--noninteractive", "--or-update", remote, id}
	}
	file, all := flatpakCall(user, sys.Exists, os.Getenv, args...)
	return Command{File: file, Args: all, Tool: "flatpak", Env: utf8Env}, nil
}

// addFlathub richtet Flathub als Quelle ein, für alle oder für einen Benutzer.
func addFlathub(ctx context.Context, user *person) error {
	if !FlatpakInstalled() {
		return fmt.Errorf("Flatpak ist auf diesem Gerät nicht installiert.")
	}
	code, out := flatpak(ctx, user, 2*time.Minute, false, "remote-add", scope(user), "--if-not-exists", flathub, flathubRepo)
	if user == nil {
		RefreshFlatpak(ctx)
	}
	if code != 0 {
		return fmt.Errorf("Flathub ließ sich nicht einrichten: %s", or(sys.LastLine(out), fmt.Sprintf("Code %d", code)))
	}
	return nil
}
