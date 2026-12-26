package main

import (
	"errors"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Updates auf FreeBSD, OPNsense und pfSense. Gesucht wird in einer Kopie der Paketdatenbank, am Gerät selbst ändert sich nichts. Die eigene
// Suche der OPNsense taugt dafür nicht: Sie erneuert nebenbei die Paketverwaltung.

const pkgDatabase = "/var/db/pkg/local.sqlite"

type pkgUpdate struct{ name, from, to string }

type pkgFindings struct {
	at       time.Time
	packages []pkgUpdate
	major    string // nächste Hauptversion der OPNsense
}

// reboot sagt, ob ein neuer Kern oder ein neues Grundsystem dabei ist. So heißen auf der OPNsense keine Pakete.
func (f *pkgFindings) reboot() bool {
	for _, u := range f.packages {
		if system() == "opnsense" && isBaseSet(u.name) {
			return true
		}
	}
	return false
}

func isBaseSet(name string) bool { return name == "base" || name == "kernel" }

// pkgChecker sucht im Hintergrund, denn antwortet der Update-Server nicht, dauert das Minuten.
type pkgChecker struct {
	sync.Mutex
	tried   time.Time
	running bool
	found   *pkgFindings
	err     error
	done    func() // meldet das Ergebnis, gesetzt beim Start des Agents
}

var pkgUpdates pkgChecker

// state nennt das letzte Ergebnis, ob gerade gesucht wird und woran die letzte Suche gescheitert ist.
func (c *pkgChecker) state() (*pkgFindings, bool, error) {
	c.Lock()
	defer c.Unlock()
	return c.found, c.running, c.err
}

// start sucht neu, wenn der letzte Versuch älter ist als age.
func (c *pkgChecker) start(age time.Duration) {
	c.Lock()
	defer c.Unlock()
	if c.running || time.Since(c.tried) < age {
		return
	}
	c.running = true
	go func() {
		found, err := findPkgUpdates()
		if err != nil {
			logs.Warn("Updates", "Suche gescheitert: %v", err)
		} else {
			logs.Resolve("Updates")
		}
		c.Lock()
		c.running, c.tried, c.err = false, time.Now(), err
		if err == nil {
			c.found = found
		}
		done := c.done
		c.Unlock()
		if done != nil {
			done()
		}
	}()
}

func findPkgUpdates() (*pkgFindings, error) {
	dir, err := os.MkdirTemp("", "bastion-pkg-")
	if err != nil {
		return nil, err
	}
	defer os.RemoveAll(dir)
	if err := copyPlain(pkgDatabase, filepath.Join(dir, "local.sqlite")); err != nil {
		return nil, errors.New("Die Paketdatenbank ist nicht lesbar: " + err.Error())
	}
	// Dort steht, was noch nicht in die Datenbank übernommen ist.
	if err := copyPlain(pkgDatabase+"-wal", filepath.Join(dir, "local.sqlite-wal")); err != nil && !os.IsNotExist(err) {
		return nil, errors.New("Die Paketdatenbank ist nicht lesbar: " + err.Error())
	}
	pkg := func(args ...string) (string, error) {
		return tool.Output(5*time.Minute, "pkg", append([]string{"-o", "PKG_DBDIR=" + dir, "-o", "PKG_CACHEDIR=" + dir}, args...)...)
	}
	if text, err := pkg("update", "-f"); err != nil {
		return nil, errors.New(pkgProblem(text+"\n"+err.Error(), err))
	}
	text, err := pkg("version", "-U", "-vRL=")
	if err != nil && text == "" {
		return nil, errors.New("pkg: " + err.Error())
	}
	found := &pkgFindings{at: time.Now()}
	for _, u := range parsePkgVersion(text) {
		found.packages = append(found.packages, pkgUpdate{u[0], u[1], u[2]})
	}
	if system() == "opnsense" {
		value := func(args ...string) string {
			text, _ := tool.Output(time.Minute, "opnsense-update", args...)
			return strings.TrimSpace(text)
		}
		pending := found.packages
		if !slices.ContainsFunc(pending, func(u pkgUpdate) bool { return u.name == "opnsense-update" }) {
			// Die Pakete sind schon neu, Grundsystem und Kern vielleicht noch nicht: Ein Update kann dazwischen abbrechen.
			if _, err := tool.Output(time.Minute, "opnsense-update", "-bk", "-c"); err == nil {
				pending = []pkgUpdate{{name: "opnsense-update", to: value("-v")}}
			}
		}
		found.packages = append(baseSets(pending, value("-vb"), value("-vk")), found.packages...)
		// Eine Größe gibt es nur, wenn die nächste Hauptversion bereitsteht.
		if value("-SRp") != "" {
			found.major = value("-vR")
		}
	}
	return found, nil
}

// baseSets leitet Grundsystem und Kern ab wie die OPNsense selbst: Ihre neue Version ist die des Pakets opnsense-update ohne dessen Revision.
func baseSets(packages []pkgUpdate, base, kernel string) (sets []pkgUpdate) {
	for _, u := range packages {
		if u.name != "opnsense-update" {
			continue
		}
		from, _, _ := strings.Cut(u.from, "_")
		to, _, _ := strings.Cut(u.to, "_")
		if from == to || to == "" {
			continue
		}
		if base != "" && base != to {
			sets = append(sets, pkgUpdate{"base", base, to})
		}
		if kernel != "" && kernel != to {
			sets = append(sets, pkgUpdate{"kernel", kernel, to})
		}
	}
	return sets
}

var pkgError = regexp.MustCompile(`(?m)^pkg: (.+)$`)

// pkgProblem macht aus der Ausgabe von pkg einen Grund, mit dem jemand etwas anfangen kann.
func pkgProblem(text string, err error) string {
	low := strings.ToLower(text)
	for _, p := range [][2]string{
		{"does not resolve", "Der Name des Update-Servers lässt sich nicht auflösen"}, {"no address record", "Der Name des Update-Servers lässt sich nicht auflösen"},
		{"authentication error", "Der Update-Server hat die Anmeldung abgelehnt"}, {"forbidden", "Der Update-Server hat den Zugriff verweigert"},
		{"no trusted public keys", "Die Signatur der Paketquelle ist nicht vertrauenswürdig"}, {"no signature found", "Die Paketquelle ist nicht signiert"}, {"has been revoked", "Das Zertifikat der Paketquelle ist gesperrt"},
	} {
		if strings.Contains(low, p[0]) {
			return p[1]
		}
	}
	if all := pkgError.FindAllStringSubmatch(text, -1); len(all) > 0 {
		return "pkg: " + tool.Clip(all[len(all)-1][1], 200)
	}
	return "pkg: " + err.Error()
}

func copyPlain(from, to string) error {
	in, err := os.Open(from)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.OpenFile(to, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o600)
	if err != nil {
		return err
	}
	if _, err = io.Copy(out, in); err != nil {
		out.Close()
		return err
	}
	return out.Close()
}

func pkgUpdateState() *updateState {
	source := "pkg"
	if system() == "opnsense" {
		source = "OPNsense"
	}
	pkgUpdates.start(24 * time.Hour)
	found, running, failed := pkgUpdates.state()
	state := &updateState{Available: []update{}, History: []update{}, Source: tool.Ptr(source), Supported: true}
	if found != nil {
		state.ScannedUtc = tool.Ptr(found.at.UTC().Truncate(time.Second))
		add := func(id, title, from, to string, reboot bool) {
			state.Available = append(state.Available, update{ID: tool.Clip(id, 128), Title: tool.Clip(title, 300), Status: "available", Source: tool.Ptr(source), CurrentVersion: tool.Optional(from), NewVersion: tool.Optional(to), RebootRequired: reboot})
		}
		if found.major != "" {
			add("major", "Neue Hauptversion "+found.major, opnsenseProduct().Version, found.major, true)
		}
		for _, u := range found.packages {
			title := u.name
			if source == "OPNsense" {
				title = tool.FirstOf(map[string]string{"base": "Grundsystem (base)", "kernel": "Kern (kernel)"}[u.name], title)
			}
			add(u.name, title, u.from, u.to, source == "OPNsense" && isBaseSet(u.name))
		}
	}
	if running {
		state.Job, state.JobMessage = tool.Ptr("scan"), tool.Ptr("Suche nach Updates …")
	} else if failed != nil {
		state.LastError = tool.Ptr(tool.Clip(failed.Error(), 300))
	}
	pending, _ := rebootPending()
	state.RebootPending = pending != nil && *pending
	return state
}
