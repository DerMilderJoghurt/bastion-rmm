//go:build unix

package pkgs

import (
	"cmp"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

var (
	copyrightNoise = regexp.MustCompile(`(?i)copyright|\(c\)|©|all rights reserved\.?|alle rechte vorbehalten\.?|\b(?:19|20)\d\d\b(?:\s*[-–,]\s*(?:\b(?:19|20)\d\d\b|present|heute))*`)
	spaces         = regexp.MustCompile(`\s+`)
	keepsDot       = regexp.MustCompile(`(?i)\b(?:Inc|Ltd|Corp|Co|e\.V|B\.V|S\.A)\.$`)
)

func macSoftware() []Software {
	return collectMac("/Applications", "/Users", []string{"/opt/homebrew", "/usr/local"})
}

// collectMac liest Apps aus /Applications und den Programmordnern der Benutzer sowie alles aus Homebrew. Apps, die zu
// macOS selbst gehören (/System/Applications), sind nicht dabei. Gelesen werden nur Dateien, kein brew-Aufruf.
func collectMac(applications, users string, prefixes []string) []Software {
	list := macBundles(applications, nil)
	for _, home := range folders(users) {
		if name := filepath.Base(home); name != "Shared" && name != "Guest" {
			list = append(list, macBundles(filepath.Join(home, "Applications"), &name)...)
		}
	}
	for _, prefix := range prefixes {
		for _, formula := range folders(filepath.Join(prefix, "Cellar")) {
			if version := newestFolder(formula); version != "" {
				list = append(list, brewSoftware("brew", filepath.Base(formula), version))
			}
		}
		for _, cask := range folders(filepath.Join(prefix, "Caskroom")) {
			version, token := newestFolder(cask), filepath.Base(cask)
			if version == "" {
				continue
			}
			// Homebrew lässt an der alten Stelle einen Verweis auf die App stehen: dann ist es dieselbe App und kein zweiter Eintrag.
			var apps []string
			entries, _ := os.ReadDir(version)
			for _, e := range entries {
				if isApp(e.Name()) {
					apps = append(apps, strings.ToLower(e.Name()))
				}
			}
			i := slices.IndexFunc(list, func(s Software) bool {
				return s.Source == "app" && s.Location != nil && slices.Contains(apps, strings.ToLower(filepath.Base(*s.Location)))
			})
			if i >= 0 {
				list[i].Id, list[i].Source = "cask|"+token, "cask"
			} else {
				list = append(list, brewSoftware("cask", token, version))
			}
		}
	}
	seen := map[[2]string]bool{}
	list = slices.DeleteFunc(list, func(s Software) bool {
		key := [2]string{s.Id, sys.Val(s.User)}
		was := seen[key]
		seen[key] = true
		return was
	})
	slices.SortStableFunc(list, func(a, b Software) int { return cmp.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)) })
	return list
}

func brewSoftware(source, name, version string) Software {
	return Software{Id: source + "|" + name, Name: name, Version: sys.Ptr(filepath.Base(version)), Location: &version, Source: source, Scope: "machine", Installed: created(version)}
}

func macBundles(folder string, user *string) []Software {
	var list []Software
	add := func(bundle string) {
		if s := appSoftware(bundle, plist.ReadFile(filepath.Join(bundle, "Contents", "Info.plist")), user); s != nil && len(list) < 2000 {
			s.Installed = created(bundle)
			list = append(list, *s)
		}
	}
	for _, f := range folders(folder) {
		if isApp(f) {
			add(f)
			continue
		}
		// Auch eine Ebene tiefer, z. B. Dienstprogramme oder ein Ordner des Herstellers.
		for _, inner := range folders(f) {
			if isApp(inner) {
				add(inner)
			}
		}
	}
	return list
}

func appSoftware(bundle string, info plist.Dict, user *string) *Software {
	if info == nil {
		return nil
	}
	// Der Finder zeigt den Dateinamen, also gilt er auch hier.
	name, id := strings.TrimSuffix(filepath.Base(bundle), filepath.Ext(bundle)), info.Text("CFBundleIdentifier")
	s := &Software{Id: "app|" + or(id, name), Name: name, Version: sys.Str(or(info.Text("CFBundleShortVersionString"), info.Text("CFBundleVersion"))), Publisher: publisher(info.Text("NSHumanReadableCopyright")),
		Location: &bundle, Source: "app", Scope: "machine", User: user}
	if strings.HasPrefix(id, "com.apple.") {
		s.Publisher = sys.Ptr("Apple")
	}
	if user != nil {
		s.Scope = "user"
	}
	return s
}

// publisher liest den Hersteller aus der Copyright-Zeile, einen eigenen Eintrag dafür gibt es bei Apps nicht.
func publisher(copyright string) *string {
	first, _, _ := strings.Cut(copyright, "\n")
	text := strings.Trim(spaces.ReplaceAllString(copyrightNoise.ReplaceAllString(first, " "), " "), " ,-–;:")
	if len(text) > 3 && strings.EqualFold(text[:3], "by ") {
		text = text[3:]
	}
	// „Beispiel GmbH.“ wird ohne Punkt gezeigt, „Beispiel Inc.“ behält ihn.
	if strings.HasSuffix(text, ".") && !keepsDot.MatchString(text) {
		text = strings.TrimRight(text, ". ")
	}
	if text == "" || len([]rune(text)) > 80 {
		return nil
	}
	return &text
}

func isApp(path string) bool { return strings.EqualFold(filepath.Ext(path), ".app") }

func folders(path string) []string {
	entries, _ := os.ReadDir(path)
	var list []string
	for _, e := range entries {
		if full := filepath.Join(path, e.Name()); e.IsDir() || e.Type()&os.ModeSymlink != 0 && sys.IsDir(full) {
			list = append(list, full)
		}
	}
	return list
}

// newestFolder ist die zuletzt installierte Version; Ordner wie .metadata gehören nicht dazu.
func newestFolder(folder string) string {
	best, when := "", time.Time{}
	for _, f := range folders(folder) {
		if info, err := os.Stat(f); err == nil && !strings.HasPrefix(filepath.Base(f), ".") && (best == "" || info.ModTime().After(when)) {
			best, when = f, info.ModTime()
		}
	}
	return best
}

func created(path string) *string {
	if t, ok := sys.Created(path); ok && t.Year() > 1990 {
		return sys.Ptr(t.Local().Format(time.DateOnly))
	}
	return nil
}
