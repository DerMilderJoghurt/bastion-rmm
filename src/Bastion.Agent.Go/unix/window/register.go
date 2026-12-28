//go:build unix

package window

import (
	"context"
	"errors"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/desk"
	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/tools"
)

// Anmeldung beim Desktop: Zuständig für Bastion-Links ist „Bastion Connect“, das der Agent als Zusatzprogramm lädt. Ist es selbst installiert,
// bleibt es zuständig.

const (
	defaultName  = "Bastion Agent"
	linuxProgram = "/usr/bin/bastion-connect"
	macApp       = "/Applications/Bastion Connect.app"
	macSettings  = "/Library/Application Support/Bastion Connect/config.json"
	macMarker    = macApp + "/Contents/Resources/agent-version"
	// shortcutFile heißt auf jedem Desktop gleich.
	shortcutFile = "bastion-agent-window.desktop"
)

var (
	applications = "/usr/share/applications"
	linkFile     = func() string { return filepath.Join(applications, "bastion-agent-connect.desktop") }
	panelFile    = func() string { return filepath.Join(applications, shortcutFile) }
	shortcuts    = func() string { return filepath.Join(tools.Root(), tools.Connect, "shortcuts.json") }
)

func registerLoop(ctx context.Context) {
	for {
		if err := register(ctx); err != nil {
			logs.Warn(source, "Bastion-Links lassen sich nicht einrichten: %v", err)
		}
		if !pause(ctx, 15*time.Second) { // Das Programm kann später kommen oder erneuert werden.
			return
		}
	}
}

func register(ctx context.Context) error {
	program := tools.Find(tools.Connect, tools.ConnectFile)
	if program == "" {
		return nil
	}
	if sys.Mac {
		return registerMac(ctx, program)
	}
	if sys.IsFile(linuxProgram) {
		if sys.IsFile(linkFile()) {
			return removeLinks(ctx)
		}
		return nil
	}
	changed, err := write(linkFile(), linkEntry(program))
	if changed {
		refreshDesktop(ctx)
	}
	return err
}

// write schreibt nur, was sich geändert hat.
func write(path, text string) (changed bool, err error) {
	if known, err := os.ReadFile(path); err == nil && string(known) == text {
		return false, nil
	}
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return false, err
	}
	return true, os.WriteFile(path, []byte(text), 0o644)
}

func refreshDesktop(ctx context.Context) {
	if sys.Which("update-desktop-database") {
		sys.Run(ctx, 30*time.Second, "update-desktop-database", "-q", applications)
	}
}

func remove(path string) error {
	if err := os.Remove(path); err != nil && !errors.Is(err, os.ErrNotExist) {
		return err
	}
	return nil
}

func removeLinks(ctx context.Context) error {
	err := remove(linkFile())
	refreshDesktop(ctx)
	return err
}

func linkEntry(program string) string {
	return `[Desktop Entry]
Type=Application
Name=Bastion Connect
Comment=SSH, RDP und VPN zu Geräten in Bastion
Exec="` + program + `" agent-link %u
Icon=` + filepath.Join(filepath.Dir(program), "icon.png") + `
Terminal=false
Categories=Network;RemoteAccess;
MimeType=x-scheme-handler/bastion-connect;
StartupNotify=false
StartupWMClass=bastion-connect
`
}

func panelEntry(program string, name *string) string {
	return `[Desktop Entry]
Type=Application
Name=` + entryName(sys.Val(name)) + `
Comment=Dieser Computer in Bastion: Hardware, Software, Updates und Fernwartung
Comment[en]=This computer in Bastion: hardware, software, updates and remote support
Exec="` + program + `" panel
Icon=` + filepath.Join(filepath.Dir(program), "icon.png") + `
Terminal=false
Categories=System;
StartupNotify=false
StartupWMClass=bastion-agent
`
}

func entryName(name string) string {
	name = strings.TrimSpace(strings.Map(func(r rune) rune {
		if r < ' ' {
			return -1
		}
		return r
	}, name))
	if name == "" {
		return defaultName
	}
	return strings.ReplaceAll(name, `\`, `\\`)
}

// offerPanel hält den Eintrag im Startmenü. Ohne Programm ist das Fenster ausgeschaltet, und der Eintrag verschwindet.
func offerPanel(program string, name *string) error {
	if program == "" {
		return remove(panelFile())
	}
	_, err := write(panelFile(), panelEntry(program, name))
	return err
}

// ---- Verknüpfung auf dem Desktop ----

// placed merkt sich, was der Agent angelegt hat: Nur das ändert und entfernt er. Die Datei liegt neben dem Programm, damit auch das Entfernen
// des Agents aus einem anderen Prozess sie findet.
type placed struct {
	Files  []string `json:"files"`
	Target string   `json:"target"`
}

const shortcutScript = `printf '%s' "$2" > "$1.new" && chmod 755 "$1.new" && mv -f "$1.new" "$1" || exit 1
if command -v gio > /dev/null 2>&1; then
    gio set "$1" metadata::trusted true
    gio set "$1" metadata::xfce-exe-checksum "$(sha256sum "$1" | cut -d' ' -f1)"
fi 2> /dev/null
exit 0
`

// keepShortcut: Einen gemeinsamen Desktop gibt es nicht, also bekommt ihn jeder, sobald er am Bildschirm angemeldet ist.
func keepShortcut(ctx context.Context, tool string, wanted bool, name *string) error {
	if tool == "" || !wanted {
		return removeShortcuts()
	}
	u := who(ctx)
	if u == nil || u.Key == 0 {
		return nil
	}
	command, home := desk.Command(*u)
	folder := desktopFolder(home)
	if command == nil || folder == "" || !sys.IsDir(folder) {
		return nil
	}
	path, entry := filepath.Join(folder, shortcutFile), panelEntry(tool, name)
	// Der Ordner gehört dem Benutzer: Gelesen wird nur eine gewöhnliche Datei.
	if info, err := os.Lstat(path); err == nil && info.Mode().IsRegular() && info.Size() == int64(len(entry)) && sys.File(path) == entry {
		return nil
	}
	var state placed
	sys.Load(shortcuts(), &state)
	if !slices.Contains(state.Files, path) {
		if err := sys.Save(shortcuts(), placed{append(state.Files, path), tool}); err != nil {
			return err
		}
	}
	// Mit den Rechten des Benutzers: Ein untergeschobener Verweis brächte hier nichts. Das Vertrauen gilt für GNOME und XFCE.
	if code, out := desk.Run(ctx, *u, 20*time.Second, "/bin/sh", "-c", shortcutScript, "sh", path, entry); code != 0 {
		return errors.New("Verknüpfung nicht angelegt: " + sys.Short(sys.LastLine(out), 200))
	}
	return nil
}

func removeShortcuts() error {
	var state placed
	if !sys.Load(shortcuts(), &state) {
		return nil
	}
	for _, path := range state.Files {
		if filepath.Base(path) == shortcutFile {
			_ = os.Remove(path)
		}
	}
	return remove(shortcuts())
}

var desktopLine = regexp.MustCompile(`(?m)^\s*XDG_DESKTOP_DIR="([^"]*)"`)

// desktopFolder ist der Ordner des Desktops, wie ihn die Sitzung kennt („Schreibtisch“, „Desktop“ …). Leer = Der Benutzer hat keinen.
func desktopFolder(home string) string {
	if home == "" {
		return ""
	}
	folder := filepath.Join(home, "Desktop")
	if settings := filepath.Join(home, ".config/user-dirs.dirs"); regular(settings) {
		if m := desktopLine.FindStringSubmatch(sys.File(settings)); m != nil {
			folder = strings.TrimRight(strings.ReplaceAll(m[1], "$HOME", home), "/")
		}
	}
	if folder == strings.TrimRight(home, "/") || !filepath.IsAbs(folder) {
		return ""
	}
	return folder
}

// regular: Eine Pipe an dieser Stelle hielte den Agent sonst fest.
func regular(path string) bool {
	info, err := os.Stat(path)
	return err == nil && info.Mode().IsRegular()
}

// ---- Mac ----

// selfInstalled: Jemand hat „Bastion Connect“ selbst installiert. Landet nur die App im Papierkorb, bleiben die Einstellungen liegen: Dann
// übernimmt der Agent.
func selfInstalled() bool {
	return sys.IsFile(macSettings) && sys.IsDir(macApp) && !sys.IsFile(macMarker)
}

// registerMac: macOS öffnet Links nur mit Programmen, die als Paket im Programme-Ordner liegen.
func registerMac(ctx context.Context, program string) error {
	if selfInstalled() {
		return nil
	}
	version := tools.Version(tools.Connect)
	if sys.IsDir(macApp) && (!sys.IsFile(macMarker) || strings.TrimSpace(sys.File(macMarker)) == version) {
		return nil
	}
	bundle, _, _ := strings.Cut(program, ".app/")
	bundle += ".app"
	err := pkgs.SwapApp(macApp, func() error {
		if code, out := sys.Run(ctx, time.Minute, "/bin/cp", "-R", bundle, macApp); code != 0 || !sys.IsFile(macApp+"/Contents/Info.plist") {
			return errors.New("unvollständig: " + sys.Short(sys.LastLine(out), 200))
		}
		return nil
	}, func(text string) { logs.Info(source, "%s", text) })
	if err != nil {
		return err
	}
	if err := os.WriteFile(macMarker, []byte(version), 0o644); err != nil {
		return err
	}
	sys.Run(ctx, 30*time.Second, "/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister", "-f", macApp)
	return nil
}

var bundleVersion = regexp.MustCompile(`<key>CFBundleShortVersionString</key>\s*<string>([\d.]+)</string>`)

// macAppVersion ist die Version des Programms, das auf dem Mac Links und Symbol übernimmt, egal wer es installiert hat.
func macAppVersion() string { return versionIn(sys.File(macApp + "/Contents/Info.plist")) }

func versionIn(plist string) string {
	if m := bundleVersion.FindStringSubmatch(plist); m != nil {
		return m[1]
	}
	return ""
}

// Unregister räumt beim Entfernen des Agents auf, aber nur, was er selbst angelegt hat.
func Unregister() {
	ctx := context.Background()
	if sys.IsFile(linkFile()) {
		_ = removeLinks(ctx)
	}
	_ = remove(panelFile())
	_ = removeShortcuts()
	if sys.Mac && sys.IsFile(macMarker) && !selfInstalled() {
		_ = os.RemoveAll(macApp)
	}
}
