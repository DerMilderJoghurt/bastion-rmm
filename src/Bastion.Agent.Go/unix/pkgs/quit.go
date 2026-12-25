//go:build unix

package pkgs

import (
	"context"
	"errors"
	"fmt"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// „Beenden, aktualisieren, starten“: schließt das Programm, wartet, bis es wirklich zu ist, aktualisiert und öffnet es beim
// selben Benutzer wieder, auch wenn das Update nicht geklappt hat. Lief es vorher nicht, bleibt es zu.

type quitMode int

const (
	quitLeave quitMode = iota
	quitAsk
	quitForce
)

type runningApp struct {
	pid  int
	user string // Benutzer-Nummer, dort wird es auch wieder gestartet
	main bool   // false = Hilfsprozess, den das Programm selbst mitbringt
}

type appControl interface {
	running(ctx context.Context) []runningApp
	// askToQuit bittet das Programm, sich zu schließen, so wie es der Benutzer selbst täte.
	askToQuit(ctx context.Context, apps []runningApp)
	kill(ctx context.Context, apps []runningApp)
	start(ctx context.Context, user string) error
}

var quitPatience = 30 * time.Second

func withQuit(ctx context.Context, name string, control appControl, mode quitMode, update func() error, log func(string)) error {
	if mode == quitLeave {
		return update()
	}
	before := control.running(ctx)
	if len(before) == 0 {
		log(name + " ist nicht geöffnet.")
		return update()
	}
	log(name + " wird beendet …")
	control.askToQuit(ctx, before)
	left := waitForQuit(ctx, control, quitPatience)
	if len(left) > 0 && mode == quitForce {
		log(name + " reagiert nicht und wird jetzt erzwungen beendet.")
		control.kill(ctx, left)
		left = waitForQuit(ctx, control, min(5*time.Second, quitPatience))
	}
	// Ein Programm je Sitzung. Was noch läuft, braucht keinen neuen Start.
	var closed []string
	for _, a := range before {
		if a.main && !slices.Contains(closed, a.user) && !slices.ContainsFunc(left, func(l runningApp) bool { return l.user == a.user }) {
			closed = append(closed, a.user)
		}
	}
	defer func() {
		for _, user := range closed {
			// Ein Programm, das zu bleibt, macht ein gelungenes Update nicht zum Fehler.
			if err := control.start(ctx, user); err != nil {
				log(fmt.Sprintf("[hinweis] %s ließ sich nicht wieder starten: %v", name, err))
			} else {
				log(name + " wird wieder gestartet.")
			}
		}
	}()
	if len(left) > 0 {
		if mode == quitForce {
			return errors.New(name + " ließ sich nicht beenden. Es wurde nichts geändert.")
		}
		return errors.New(name + " hat sich nicht beenden lassen, vielleicht wartet dort noch eine Rückfrage oder ein ungespeichertes Dokument. Es wurde nichts geändert.")
	}
	log(name + " ist beendet.")
	return update()
}

func waitForQuit(ctx context.Context, control appControl, limit time.Duration) []runningApp {
	begun := time.Now()
	for {
		left := control.running(ctx)
		if len(left) == 0 || time.Since(begun) >= limit || ctx.Err() != nil {
			return left
		}
		time.Sleep(min(time.Second, limit/10))
	}
}

// controlFor findet das Programm zu einem Update; nil = unbekannt, dann rührt Bastion es nicht an.
func controlFor(id string) appControl {
	if !sys.Mac {
		return nil
	}
	source, name, _ := strings.Cut(id, ":")
	switch source {
	case "cask":
		for _, a := range macApps() {
			if a.cask == name {
				return macControl(a.path)
			}
		}
	case "mau":
		if bundle := mauBundle(name); bundle != "" {
			return macControl(bundle)
		}
	}
	return nil
}

// macControl ist eine App am Mac. Beendet und gestartet wird sie in der Sitzung des Benutzers, bei dem sie läuft.
type macControl string

// Wie „Beenden“ im Dock. Die App darf dabei nach ungespeicherten Dokumenten fragen.
const macQuit = `ObjC.import('AppKit');
function run(argv) {
    const apps = $.NSWorkspace.sharedWorkspace.runningApplications;
    for (let i = apps.count - 1; i >= 0; i--) {
        const app = apps.objectAtIndex(i);
        const url = app.bundleURL;
        const path = url && url.path ? ObjC.unwrap(url.path) : '';
        if (path && (path === argv[0] || path.startsWith(argv[0] + '/'))) app.terminate;
    }
}`

var macProcess = regexp.MustCompile(`^\s*(\d+)\s+(\d+)\s+(.+?)\s*$`)

func (m macControl) running(ctx context.Context) []runningApp {
	_, out := sys.Run(ctx, 15*time.Second, "/bin/ps", "-ax", "-o", "pid=", "-o", "uid=", "-o", "comm=")
	return selectApps(out, string(m))
}

// selectApps: Hilfsprogramme aus dem Inneren der App startet diese selbst wieder. Dienste von macOS (Benutzer unter 500) zählen nicht.
func selectApps(ps, bundle string) []runningApp {
	var list []runningApp
	for _, line := range sys.Lines(ps) {
		m := macProcess.FindStringSubmatch(line)
		if m == nil || !strings.HasPrefix(m[3], bundle+"/") {
			continue
		}
		if uid, _ := strconv.Atoi(m[2]); uid >= 500 {
			pid, _ := strconv.Atoi(m[1])
			list = append(list, runningApp{pid, m[2], strings.HasPrefix(m[3], bundle+"/Contents/MacOS/")})
		}
	}
	return list
}

func (m macControl) askToQuit(ctx context.Context, apps []runningApp) {
	asked := map[string]bool{}
	for _, a := range apps {
		if !asked[a.user] {
			asked[a.user] = true
			asMacUser(ctx, a.user, "/usr/bin/osascript", "-l", "JavaScript", "-e", macQuit, string(m))
		}
	}
}

func (m macControl) kill(ctx context.Context, apps []runningApp) {
	args := []string{"-9"}
	for _, a := range apps {
		args = append(args, strconv.Itoa(a.pid))
	}
	sys.Run(ctx, 10*time.Second, "/bin/kill", args...)
}

func (m macControl) start(ctx context.Context, user string) error {
	if !sys.IsDir(string(m)) {
		return errors.New("Die App ist nicht mehr da.")
	}
	// -g: Die App drängt sich nicht vor das, woran der Benutzer gerade arbeitet.
	if code, out := asMacUser(ctx, user, "/usr/bin/open", "-g", string(m)); code != 0 {
		return errors.New(or(strings.TrimSpace(out), fmt.Sprintf("open meldet %d.", code)))
	}
	return nil
}

func asMacUser(ctx context.Context, uid string, command ...string) (int, string) {
	return sys.Run(ctx, 30*time.Second, "/bin/launchctl", append([]string{"asuser", uid, "/usr/bin/sudo", "-u", "#" + uid, "-H"}, command...)...)
}
