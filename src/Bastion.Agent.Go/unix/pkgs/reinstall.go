//go:build unix

package pkgs

import (
	"context"
	"errors"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// „Neu installieren“: über das vorhandene Programm darüber oder erst deinstallieren und dann neu. Beim zweiten Weg wird das
// neue Paket zuerst geladen und geprüft. Klappt das nicht oder scheitert die Deinstallation, bleibt alles, wie es ist.

const (
	modeOver  = "over"
	modeClean = "clean"
)

// reinstallPlan ist, was nacheinander läuft. fetch lädt das neue Paket, solange das alte Programm noch da ist, remove fehlt
// beim Darüberinstallieren.
type reinstallPlan struct {
	fetch, remove *Command
	install       Command
}

// reinstallModes: Snap kann ein vorhandenes Programm nicht noch einmal darüber installieren, „snap install“ tut dann nichts.
func reinstallModes(manager string) []string {
	switch manager {
	case "apt", "dnf", "zypper", "pacman", "brew", "cask", "flatpak":
		return []string{modeOver, modeClean}
	case "mau", "", "truenas", "plugin", "opnsense", "pkg", "opkg", "apk", "homeassistant":
		return nil
	}
	return []string{modeClean}
}

func reinstallAllowed(id, mode string) bool {
	manager, name, _ := strings.Cut(id, ":")
	return name != "" && slices.Contains(reinstallModes(manager), mode)
}

func planReinstall(ctx context.Context, id string, clean bool, folder string) (*reinstallPlan, error) {
	manager, name, _ := strings.Cut(id, ":")
	mode := modeOver
	if clean {
		mode = modeClean
	}
	if !reinstallAllowed(id, mode) {
		if len(reinstallModes(manager)) == 0 {
			return nil, errors.New("Über diese Quelle kann Bastion nur aktualisieren.")
		}
		return nil, errors.New("Diese Paketverwaltung kann ein vorhandenes Programm nicht darüber installieren. Möglich ist hier nur, es erst zu deinstallieren.")
	}
	install, err := PackageCommand(ctx, id, "install", "", "")
	if err != nil {
		return nil, err
	}
	var remove *Command
	if clean {
		c, err := PackageCommand(ctx, id, "uninstall", "", "")
		if err != nil {
			return nil, err
		}
		remove = &c
		// pacman, Homebrew, Flatpak und Snap entfernen nichts, was noch gebraucht wird. Bei den anderen käme das Programm nicht vollständig zurück.
		if source := map[string]string{"apt": "dpkg|", "dnf": "rpm|", "zypper": "rpm|"}[manager]; source != "" {
			if refusal, _ := checkUninstall(ctx, sys.Args{"id": source + name}); refusal != nil {
				return nil, errors.New(strings.TrimSuffix(refusal.Message, ".") + ". Deshalb deinstalliert Bastion es nicht. „Darüber installieren“ geht trotzdem.")
			}
		}
	}
	switch manager {
	case "flatpak":
		return flatpakReinstall(ctx, name, remove)
	case "snap":
		list, err := snapd(ctx, 20*time.Second, "/v2/snaps")
		if err != nil {
			return nil, errors.New("Snap antwortet nicht: " + err.Error())
		}
		for _, s := range slices.Backward(list) {
			if s.Name == name {
				return snapReinstall(s, install, remove, folder), nil
			}
		}
		return nil, errors.New("Snap findet dieses Programm auf dem Gerät nicht.")
	}
	// dnf spielt mit „reinstall“ nur dieselbe Version noch einmal ein. Gibt es eine neuere, steht die alte oft gar nicht mehr in der Quelle.
	newer := false
	if manager == "dnf" {
		code, _ := sys.Run(ctx, 5*time.Minute, "/usr/bin/dnf", "-q", "check-update", "--", name)
		newer = code == 100
	}
	fetch, over := reinstallArgs(manager, name, install.Args, newer)
	plan := &reinstallPlan{remove: remove, install: install}
	if remove == nil {
		plan.install.Args = over
		return plan, nil
	}
	first := install
	first.Args = fetch
	plan.fetch = &first
	return plan, nil
}

// reinstallArgs leitet die Argumente zum Herunterladen und zum Darüberinstallieren aus denen zum Installieren ab.
func reinstallArgs(manager, name string, install []string, newer bool) (fetch, over []string) {
	// Steht „install“ mittendrin, bleibt davor alles, wie es ist (bei apt die Regeln für geänderte Konfigurationsdateien, bei Homebrew
	// der Aufruf als Besitzer).
	at := 0
	for i, a := range install {
		if a == "install" {
			at = i
		}
	}
	swap := func(with ...string) []string { return slices.Concat(install[:at], with, install[at+1:]) }
	again := "reinstall"
	if newer {
		again = "upgrade"
	}
	switch manager {
	case "apt":
		return swap("install", "--reinstall", "--download-only"), swap("install", "--reinstall")
	case "dnf":
		return swap(again, "--downloadonly"), swap(again)
	case "zypper":
		return swap("install", "--force", "--download-only"), swap("install", "--force")
	case "pacman":
		// Ohne „--needed“ spielt pacman auch ein, was schon aktuell ist.
		return []string{"-Sw", "--noconfirm", "--", name}, []string{"-S", "--noconfirm", "--", name}
	case "cask":
		return swap("fetch"), swap("reinstall", "--force")
	}
	return swap("fetch"), swap("reinstall")
}

// flatpakReinstall nimmt die Quelle, aus der das Programm kommt. Vorab laden kann Flatpak nichts, aber nachsehen, ob es das Programm dort noch gibt.
func flatpakReinstall(ctx context.Context, name string, remove *Command) (*reinstallPlan, error) {
	id, owner := splitUser(name)
	var user *person
	if owner != "" {
		for _, p := range flatpakUsers(ctx) {
			if p.Name == owner {
				user = &p
			}
		}
	}
	_, out := flatpak(ctx, user, 30*time.Second, true, "list", scope(user), "--columns=application,version,name,origin,size")
	for _, f := range rows(out, 4) {
		if f[0] != id || !remoteName.MatchString(f[3]) {
			continue
		}
		build := func(args ...string) Command {
			file, all := flatpakCall(user, sys.Exists, os.Getenv, args...)
			return Command{File: file, Args: all, Tool: "flatpak", Env: utf8Env}
		}
		if remove == nil {
			return &reinstallPlan{install: build("install", scope(user), "-y", "--noninteractive", "--reinstall", f[3], id)}, nil
		}
		fetch := build("remote-info", scope(user), f[3], id)
		return &reinstallPlan{fetch: &fetch, remove: remove, install: build("install", scope(user), "-y", "--noninteractive", "--or-update", f[3], id)}, nil
	}
	return nil, errors.New("Flatpak findet dieses Programm auf dem Gerät nicht.")
}

var channelName = regexp.MustCompile(`^[A-Za-z0-9./_-]+$`)

// snapReinstall bleibt im selben Kanal. „snap download“ prüft die Signatur, bevor das alte Programm geht.
func snapReinstall(s snap, install Command, remove *Command, folder string) *reinstallPlan {
	var channel, classic []string
	if channelName.MatchString(s.TrackingChannel) {
		channel = []string{"--channel=" + s.TrackingChannel}
	}
	if s.Confinement == "classic" {
		classic = []string{"--classic"}
	}
	fetch := install
	fetch.Args = slices.Concat([]string{"download"}, channel, []string{"--target-directory=" + folder, s.Name})
	install.Args = slices.Concat([]string{"install"}, classic, channel, []string{s.Name})
	return &reinstallPlan{fetch: &fetch, remove: remove, install: install}
}

var aptSkipped = regexp.MustCompile(`(?m)^(?:Reinstallation of \S+ is not possible|Skipping \S+, it is not installed)`)

// skippedBy: apt meldet Erfolg, auch wenn es das Paket nirgends mehr gibt und deshalb nichts tut.
func skippedBy(c Command) func(string) string {
	return func(output string) string {
		if c.Tool == "apt-get" && aptSkipped.MatchString(output) {
			return "Die Paketquellen des Geräts bieten dieses Paket nicht mehr an."
		}
		return ""
	}
}

func downloads() string { return filepath.Join(sys.DataDir(), "reinstall") }

func purgeDownloads() {
	entries, _ := os.ReadDir(downloads())
	for _, e := range entries {
		if info, err := e.Info(); err == nil && time.Since(info.ModTime()) > 24*time.Hour {
			_ = os.RemoveAll(filepath.Join(downloads(), e.Name()))
		}
	}
}

func (q *jobs) reinstall(ctx context.Context, x *job) (*int, string, error) {
	folder := filepath.Join(downloads(), x.Id)
	purgeDownloads()
	defer os.RemoveAll(folder)
	if err := q.free(ctx, x); err != nil {
		return nil, "", err
	}
	x.log.Line("[hinweis] Prüft, wie sich das Programm neu installieren lässt …")
	plan, err := q.plan(ctx, x.key(), x.args["mode"] == modeClean, folder)
	if err != nil {
		return nil, err.Error(), nil
	}
	step := func(c Command) (*int, string, error) { return q.step(ctx, x, c, skippedBy(c)) }
	if plan.remove == nil {
		return step(plan.install)
	}
	if plan.fetch != nil {
		x.log.Line("[schritt] 1 von 3: Neues Paket herunterladen und prüfen. Das alte Programm bleibt so lange da.")
		if slices.ContainsFunc(plan.fetch.Args, func(a string) bool { return strings.HasSuffix(a, "="+folder) }) {
			_ = os.MkdirAll(folder, 0o700)
		}
		if code, problem, err := step(*plan.fetch); err != nil || problem != "" {
			if problem != "" {
				problem = "Das neue Paket ließ sich nicht laden: " + problem + " Das Programm ist unverändert installiert."
			}
			return code, problem, err
		}
	}
	x.log.Line("[schritt] 2 von 3: Altes Programm deinstallieren")
	if code, problem, err := step(*plan.remove); err != nil || problem != "" {
		if problem != "" {
			problem = "Die Deinstallation hat nicht geklappt, deshalb hat Bastion nichts neu installiert: " + problem
		}
		return code, problem, err
	}
	setGone := func(gone bool) { q.mu.Lock(); x.gone = gone; q.mu.Unlock() }
	setGone(true)
	q.save()
	x.log.Line("[schritt] 3 von 3: Neu installieren")
	install := func() (*int, string) {
		code, problem, err := step(plan.install)
		if err != nil {
			problem = err.Error()
		}
		return code, problem
	}
	code, problem := install()
	if problem != "" {
		// Jetzt fehlt das Programm. Ein zweiter Anlauf lohnt sich, oft war nur die Leitung kurz weg.
		x.log.Line("[hinweis] Das Programm fehlt jetzt auf dem Gerät. Zweiter Versuch in Kürze.")
		sleep(ctx, q.pause(1))
		code, problem = install()
	}
	if problem == "" {
		setGone(false)
		return code, "", nil
	}
	return code, "„" + x.Name + "“ ist jetzt nicht mehr installiert. Die Deinstallation hat geklappt, die Installation danach nicht: " + problem, nil
}
