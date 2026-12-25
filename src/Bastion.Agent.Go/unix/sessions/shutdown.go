//go:build unix

package sessions

import (
	"context"
	"regexp"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/sys"
)

// launchd beendet den Agent beim Ausschalten genauso wie beim Stoppen des Dienstes. Den Unterschied zeigen zwei Quellen: Das Anmeldefenster
// meldet „Neustart …“ und „Ausschalten …“ über notify(3), und jeder Weg über den Befehl shutdown oder reboot schreibt vorher einen Eintrag
// ins Anmeldeprotokoll (last).

const (
	restart  = "restart"
	shutdown = "shutdown"
)

type power struct {
	sync.Mutex
	kind    string
	ordered string
	at      time.Time
}

var signals power

// apply übernimmt, was seit der letzten Abfrage gemeldet wurde.
func (p *power) apply(off, again, cancelled bool) {
	p.Lock()
	defer p.Unlock()
	switch {
	case cancelled:
		p.kind = ""
	case again:
		p.kind = restart
	case off:
		p.kind = shutdown
	}
}

// Ordered merkt sich ein vom Agent selbst ausgelöstes Ausschalten: Der Eintrag im Anmeldeprotokoll kommt bei „sofort“ zu spät.
func Ordered(kind string, at time.Time) {
	signals.Lock()
	defer signals.Unlock()
	signals.ordered, signals.at = kind, at
}

// due: Endet der Agent um diese Zeit, liegt es am Ausschalten. shutdown rechnet in ganzen Minuten.
func due(at, now time.Time) bool {
	return now.After(at.Add(-75*time.Second)) && now.Before(at.Add(5*time.Minute))
}

// MacShutdown ist die Art des Herunterfahrens, leer, wenn nur der Agent endet.
func MacShutdown(ctx context.Context) string {
	poll()
	now := time.Now()
	signals.Lock()
	kind := signals.kind
	if kind == "" && signals.ordered != "" && due(signals.at, now) {
		kind = signals.ordered
	}
	signals.Unlock()
	if kind != "" {
		return kind
	}
	_, last := sys.Stdout(ctx, 2*time.Second, "/usr/bin/last", "-5", "shutdown")
	if !shuttingDown(last, now, BootTime()) {
		return ""
	}
	// Der Eintrag sieht bei Neustart und Ausschalten gleich aus. Welcher Befehl es war, zeigt die Prozessliste.
	if _, processes := sys.Stdout(ctx, 2*time.Second, "/bin/ps", "-axo", "command="); restartCommand.MatchString(processes) {
		return restart
	}
	return shutdown
}

var (
	restartCommand = regexp.MustCompile(`(?m)^(?:\S*/)?(?:reboot(?:\s|$)|shutdown\s+(?:-\w+\s+)*-\w*r)`)
	lastLine       = regexp.MustCompile(`^shutdown\s+\S*\s+\w{3}\s+(\w{3})\s+(\d{1,2})\s+(\d{1,2}):(\d{2})`)
)

// shuttingDown: Steht ein Ausschalten aus den letzten Minuten im Protokoll, das nach dem letzten Start liegt? Die Zeilen nennen weder Jahr noch
// Sekunden: „shutdown  ~    Tue Dec 22 10:20“.
func shuttingDown(last string, now, boot time.Time) bool {
	for _, line := range strings.Split(last, "\n") {
		m := lastLine.FindStringSubmatch(line)
		if m == nil {
			continue
		}
		at, err := time.ParseInLocation("2006 Jan 2 15:4", now.Format("2006 ")+strings.Join(m[1:4], " ")+":"+m[4], now.Location())
		if err != nil {
			continue
		}
		if at.After(now) {
			at = at.AddDate(-1, 0, 0)
		}
		if now.Sub(at) < 4*time.Minute && (boot.IsZero() || at.After(boot)) {
			return true
		}
	}
	return false
}
