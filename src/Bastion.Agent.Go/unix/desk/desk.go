//go:build unix

// Package desk weiß, wer am Bildschirm arbeitet, und startet dort Programme mit seinen Rechten.
package desk

import (
	"context"
	"errors"
	"os/exec"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// User ist jemand, der am Bildschirm angemeldet ist. Key ist die Nummer des Benutzers.
type User struct {
	Key     uint32
	Account string
}

const readLimit = 5 * time.Second

// At ist der Benutzer am Bildschirm des Geräts, nil, wenn dort niemand angemeldet ist.
func At(ctx context.Context) *User {
	if sys.Mac {
		if uid, ok := MacUser(ctx); ok {
			return named(ctx, uid)
		}
		return nil
	}
	if s := activeSession(ctx); s != nil {
		if s.class == "greeter" {
			return nil
		}
		return &User{s.user, s.name}
	}
	// Ohne systemd, etwa bei einem Bildschirm nur über VNC: Der Desktop gehört dem, der daran arbeitet.
	if uid := waylandUser(); uid != 0 {
		return named(ctx, uid)
	}
	if x := chooseX(xServers(), activeVt()); x != nil && x.user >= 1000 && x.user < 60000 {
		return named(ctx, x.user)
	}
	return nil
}

func named(ctx context.Context, uid uint32) *User {
	if name := AccountOf(ctx, uid); name != "" {
		return &User{uid, name}
	}
	return &User{uid, strconv.FormatUint(uint64(uid), 10)}
}

// AccountOf ist der Name zu einer Benutzernummer, auch aus einer Domäne, leer, wenn es sie nicht gibt.
func AccountOf(ctx context.Context, uid uint32) string {
	code, out := quiet(ctx, "id", "-un", strconv.FormatUint(uint64(uid), 10))
	if code != 0 {
		return ""
	}
	return strings.TrimSpace(out)
}

// NameOf ist der volle Name („Erika Beispiel“), leer, wenn das Konto keinen eigenen hat.
func NameOf(ctx context.Context, account string) string {
	var name string
	if sys.Mac {
		if code, out := quiet(ctx, "/usr/bin/id", "-F", account); code == 0 {
			name = strings.TrimSpace(out)
		}
	} else if code, out := quiet(ctx, "getent", "passwd", account); code == 0 {
		name = gecos(out)
	}
	if strings.EqualFold(name, account[strings.LastIndexByte(account, '\\')+1:]) {
		return ""
	}
	return sys.UserText(name, 100)
}

// gecos liest „erika:x:1000:1000:Erika Beispiel,,,:/home/erika:/bin/bash“.
func gecos(line string) string {
	parts := strings.Split(strings.TrimSpace(line), ":")
	if len(parts) < 7 {
		return ""
	}
	name, _, _ := strings.Cut(parts[4], ",")
	return strings.TrimSpace(name)
}

// quiet: Das alles läuft alle paar Sekunden und gehört nicht ins ausführliche Log.
func quiet(ctx context.Context, file string, args ...string) (int, string) {
	return sys.Command{File: file, Args: args, Timeout: readLimit, StdoutOnly: true, Quiet: true}.Run(ctx)
}

// ---- Sitzungen von systemd ----

type session struct {
	id, name, kind, class string
	user                  uint32
	active                bool
}

func parseSession(id, properties string) *session {
	p := map[string]string{}
	for _, line := range strings.Split(properties, "\n") {
		if key, value, ok := strings.Cut(line, "="); ok {
			if _, twice := p[key]; !twice {
				p[key] = strings.TrimSpace(value)
			}
		}
	}
	user, err := strconv.ParseUint(p["User"], 10, 32)
	if _, ok := p["Type"]; !ok || err != nil {
		return nil
	}
	return &session{id: id, name: p["Name"], kind: p["Type"], class: p["Class"], user: uint32(user), active: p["Active"] == "yes"}
}

// activeSession ist die sichtbare grafische Sitzung am Bildschirm.
func activeSession(ctx context.Context) *session {
	if !sys.Which("loginctl") {
		return nil
	}
	code, out := quiet(ctx, "loginctl", "list-sessions", "--no-legend")
	if code != 0 {
		return nil
	}
	var list []session
	for _, line := range sys.Lines(out) {
		fields := strings.Fields(line)
		if len(fields) == 0 {
			continue
		}
		code, text := quiet(ctx, "loginctl", "show-session", fields[0], "-p", "User", "-p", "Name", "-p", "Type", "-p", "Class", "-p", "Active")
		if s := parseSession(fields[0], text); code == 0 && s != nil {
			list = append(list, *s)
		}
	}
	return chooseSession(list)
}

func chooseSession(list []session) *session {
	rank := func(s session) int {
		n := 0
		if !s.active {
			n += 2
		}
		if s.class == "greeter" {
			n++
		}
		return n
	}
	var best *session
	for _, s := range list {
		if (s.kind == "x11" || s.kind == "wayland") && (best == nil || rank(s) < rank(*best)) {
			best = &s
		}
	}
	return best
}

// ---- Programme ----

var wanted = []string{"DISPLAY", "XAUTHORITY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR", "DBUS_SESSION_BUS_ADDRESS", "XDG_CURRENT_DESKTOP", "XDG_SESSION_TYPE", "LANG", "LANGUAGE", "LC_ALL", "LC_MESSAGES", "GDK_SCALE",
	"XDG_DATA_DIRS", "XDG_CONFIG_DIRS", "XDG_CONFIG_HOME", "XDG_SESSION_ID", "XDG_SESSION_DESKTOP", "DESKTOP_SESSION", "KDE_FULL_SESSION", "KDE_SESSION_VERSION", "QT_QPA_PLATFORMTHEME"}

// Command ist ein Aufruf, an den nur noch das Programm und seine Angaben kommen: mit den Rechten des Benutzers und an seinem Bildschirm.
// Leer, wenn er keinen hat.
func Command(u User) (command []string, home string) {
	if sys.Mac {
		uid := strconv.FormatUint(uint64(u.Key), 10)
		return []string{"/bin/launchctl", "asuser", uid, "/usr/bin/sudo", "-n", "-u", "#" + uid}, ""
	}
	env := bestEnvironment(u.Key)
	if env == nil {
		return nil, ""
	}
	if home = env["HOME"]; home == "" {
		home = "/home/" + u.Account
	}
	command = []string{"runuser", "-u", u.Account, "--", "env", "-i", "HOME=" + home, "USER=" + u.Account, "LOGNAME=" + u.Account, "PATH=/usr/local/bin:/usr/bin:/bin"}
	for _, key := range wanted {
		if value, ok := env[key]; ok {
			command = append(command, key+"="+value)
		}
	}
	return command, home
}

func count(env map[string]string) int {
	n := 0
	for _, key := range wanted {
		if _, ok := env[key]; ok {
			n++
		}
	}
	return n
}

func bestEnvironment(uid uint32) (best map[string]string) {
	for _, pid := range processes() {
		if owner(pid) != uid {
			continue
		}
		env := environment(pid)
		// Programme der Sitzung kennen auch den Bus, eine Anmeldung per SSH mit weitergeleitetem Bildschirm nicht.
		if _, remote := env["SSH_CONNECTION"]; remote || env["DISPLAY"] == "" {
			continue
		}
		if best == nil || count(env) > count(best) {
			best = env
		}
	}
	return best
}

var errNoScreen = errors.New("Der Benutzer hat gerade keinen Bildschirm.")

// Start startet ein Programm am Bildschirm des Benutzers und wartet nicht auf sein Ende.
func Start(u User, program string, args ...string) error {
	command, _ := Command(u)
	if command == nil {
		return errNoScreen
	}
	command = append(append(command, program), args...)
	logs.Debug("Programme", "starte %s %s bei %s", filepath.Base(program), args[0], u.Account)
	cmd := exec.Command(command[0], command[1:]...)
	cmd.Dir = "/"
	if err := cmd.Start(); err != nil {
		return err
	}
	go func() { _ = cmd.Wait() }()
	return nil
}

// Run startet ein Programm am Bildschirm des Benutzers und wartet auf sein Ende. -1 heißt: nicht gestartet oder abgebrochen.
func Run(ctx context.Context, u User, limit time.Duration, program string, args ...string) (int, string) {
	command, _ := Command(u)
	if command == nil {
		return -1, errNoScreen.Error()
	}
	return sys.Command{File: command[0], Args: slices.Concat(command[1:], []string{program}, args), Timeout: limit, StdoutOnly: true, Dir: "/"}.Run(ctx)
}

// ---- Mac ----

// MacUser ist der Benutzer, der am Mac arbeitet. Am Anmeldefenster gehört die Konsole root, dann ist niemand da.
func MacUser(ctx context.Context) (uint32, bool) {
	_, out := quiet(ctx, "/usr/bin/stat", "-f", "%u", "/dev/console")
	return parseMacUser(out)
}

func parseMacUser(text string) (uint32, bool) {
	uid, err := strconv.ParseUint(strings.TrimSpace(text), 10, 32)
	return uint32(uid), err == nil && uid >= 500
}
