//go:build unix

package window

import (
	"context"
	"math"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/desk"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/tools"
)

// Das Symbol neben der Uhr, in der Menüleiste oder in der Leiste des Desktops. Läuft es nicht, startet der Agent es.

type attempts map[uint32]struct {
	tries int
	next  time.Time
}

// startPause: Meldet sich das Fenster nicht, folgt der nächste Versuch immer später, höchstens nach zehn Minuten.
func startPause(tries int) time.Duration {
	return time.Duration(min(600, 20*math.Pow(2, float64(min(tries, 6))))) * time.Second
}

// due: Soll jetzt ein Versuch laufen? Zählt ihn gleich mit.
func (a attempts) due(who uint32) bool {
	for k := range a {
		if k != who {
			delete(a, k)
		}
	}
	if panelHere(who) {
		delete(a, who)
		return false
	}
	now, known := clock(), a[who]
	if now.Before(known.next) {
		return false
	}
	known.next = now.Add(startPause(known.tries))
	known.tries++
	a[who] = known
	return true
}

func panelLoop(ctx context.Context) {
	started, told := attempts{}, ""
	for {
		var err error
		if sys.Mac {
			err = keepMacPanel(ctx, started)
		} else {
			err = keepLinuxPanel(ctx, started)
		}
		// Geprüft wird alle paar Sekunden, ins Log kommt derselbe Fehler nur einmal.
		if err != nil && err.Error() != told {
			told = err.Error()
			logs.Warn(source, "Agent-Fenster nicht eingerichtet: %v", err)
		}
		if !pause(ctx, 5*time.Second) {
			return
		}
	}
}

// keepMacPanel: Läuft das Programm schon, etwa wegen eines VPNs, ändert „open“ nichts: Es fragt dann selbst beim Agent nach.
func keepMacPanel(ctx context.Context, started attempts) error {
	if !enabled() || !tools.AtLeast(macAppVersion(), 1, 5, 0) {
		return nil
	}
	if uid, ok := desk.MacUser(ctx); ok && started.due(uid) {
		if code, out := desk.Run(ctx, desk.User{Key: uid}, 20*time.Second, "/usr/bin/open", "-g", macApp); code != 0 {
			logs.Info(source, "Agent-Fenster nicht gestartet: %s", sys.Short(sys.LastLine(out), 200))
		}
	}
	return nil
}

// keepLinuxPanel: Nicht jeder Desktop zeigt Symbole (GNOME nur mit einer Erweiterung), darum steht das Fenster auch im Startmenü.
func keepLinuxPanel(ctx context.Context, started attempts) error {
	tool := ""
	if enabled() {
		tool = tools.ConnectAt(1, 6, 0)
	}
	if err := offerPanel(tool, rule().Title); err != nil {
		return err
	}
	if err := keepShortcut(ctx, tool, rule().Desktop, rule().Title); err != nil {
		return err
	}
	if tool == "" {
		return nil
	}
	if u := who(ctx); u != nil && started.due(u.Key) {
		if err := start(*u, tool, "tray"); err != nil {
			logs.Debug(source, "Agent-Fenster nicht gestartet: %v", err)
		}
	}
	return nil
}
