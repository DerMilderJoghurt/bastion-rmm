//go:build unix

package pkgs

import (
	"fmt"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/sys"
)

// runs führt mehrere Programme nacheinander: Stand je Programm, der gerade laufende Schritt und ein Balken, der nur so
// viel behauptet, wie bekannt ist. 0 heißt „Dauer unbekannt“, die Weboberfläche lässt den Balken dann laufen.
type runs struct {
	mu                sync.Mutex
	list              []RunState
	index             int // -1 = gerade nichts
	part              float64
	doing, tail, step string
}

const (
	downloading = "wird heruntergeladen"
	installing  = "wird installiert"
)

func (r *runs) states() []RunState {
	r.mu.Lock()
	defer r.mu.Unlock()
	return sys.List(slices.Clone(r.list))
}
func (r *runs) clear() { r.mu.Lock(); r.list, r.index = nil, -1; r.mu.Unlock() }

type target struct{ id, name string }

func (r *runs) plan(items []target) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.list, r.index = nil, -1
	for _, i := range items {
		r.list = append(r.list, RunState{Id: i.id, Name: i.name, State: "waiting"})
	}
}

// begin: doing ist ein ganzer Satz ohne Punkt, z. B. „Editor wird übernommen“.
func (r *runs) begin(index int, doing string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.index, r.doing, r.part, r.step, r.tail = index, doing, 0, "", ""
	r.list[index].State = "running"
}

func (r *runs) end(problem string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.index < 0 {
		return
	}
	r.list[r.index].State, r.list[r.index].Text = "done", sys.Str(problem)
	if problem != "" {
		r.list[r.index].State = "failed"
	}
	r.index = -1
}

// read liest aus der Ausgabe mit, was das Programm gerade macht. Gibt an, ob sich etwas geändert hat.
func (r *runs) read(text string) bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.index < 0 {
		return false
	}
	// Eine Zeile kann in mehreren Stücken ankommen.
	all := r.tail + text
	r.tail = all[strings.LastIndexAny(all, "\r\n")+1:]
	if len(r.tail) > 400 {
		r.tail = ""
	}
	// Beim Installieren meldet kein Paketprogramm einen Anteil. Bei mehreren Programmen gehören 70 % dem Herunterladen.
	single, scale := len(r.list) == 1, .7
	if single {
		scale = 1
	}
	changed := false
	for _, line := range strings.FieldsFunc(all, func(c rune) bool { return c == '\r' || c == '\n' }) {
		if step := stepOf(line); step != "" && step != r.step {
			r.step, changed = step, true
			if single {
				r.part = 0
			} else if step == installing {
				r.part = max(r.part, scale)
			}
		}
		if share := shareOf(line); r.step == downloading && share*scale > r.part {
			r.part, changed = share*scale, true
		}
	}
	if changed {
		r.list[r.index].Text = sys.Str(r.step)
	}
	return changed
}

// now nennt den Anteil am ganzen Auftrag in Prozent und den Satz daneben.
func (r *runs) now(share int) (int, string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.index < 0 {
		return 0, ""
	}
	text := r.doing
	if len(r.list) > 1 {
		text += fmt.Sprintf(" (%d von %d)", r.index+1, len(r.list))
	}
	if r.step == "" {
		text += " …"
	} else {
		text += ": " + r.step
		if r.step == downloading && len(r.list) == 1 && r.part > 0 {
			text += fmt.Sprintf(" (%d %%)", int(r.part*100))
		}
	}
	return int(float64(share) * (float64(r.index) + r.part) / float64(len(r.list))), text
}

var (
	stepDownload = regexp.MustCompile(`(?i)^\s*(==> )?(Downloading|Fetching|Wird heruntergeladen|Herunterladen)|wird heruntergeladen`)
	stepVerify   = regexp.MustCompile(`(?i)^\s*(==> )?(Verifying|Successfully verified|Der Installer-Hash wurde)`)
	stepInstall  = regexp.MustCompile(`(?i)^\s*(==> )?(Installing|Upgrading|Moving App|Purging|Removing App|Starting package install|Paketinstallation wird gestartet|Unpacking|Installation des Pakets)|wird installiert`)
	percent      = regexp.MustCompile(`(?:^|[^\d.,])(\d{1,3}(?:[.,]\d+)?)\s?%`)
	sizes        = regexp.MustCompile(`(\d+(?:[.,]\d+)?)\s?([KkMG]?B)\s*/\s*(\d+(?:[.,]\d+)?)\s?([KkMG]?B)`)
)

func stepOf(line string) string {
	switch {
	case strings.Contains(line, "wird wieder gestartet"):
		return "wird wieder gestartet"
	case strings.Contains(line, "wird beendet …"):
		return "wird beendet"
	case strings.Contains(line, "Katalog von Homebrew wird geprüft"):
		return "Katalog wird geprüft"
	case stepDownload.MatchString(line):
		return downloading
	case stepVerify.MatchString(line):
		return "Download wird geprüft"
	case stepInstall.MatchString(line):
		return installing
	}
	return ""
}

// shareOf liest „45 %“ oder „12.0 MB / 34.0 MB“ als Anteil von 0 bis 1.
func shareOf(line string) float64 {
	number := func(s string) float64 {
		n, _ := strconv.ParseFloat(strings.Replace(s, ",", ".", 1), 64)
		return n
	}
	if all := percent.FindAllStringSubmatch(line, -1); all != nil {
		if p := number(all[len(all)-1][1]); p <= 100 {
			return p / 100
		}
	}
	m := sizes.FindStringSubmatch(line)
	if m == nil {
		return 0
	}
	bytes := func(value, unit string) float64 {
		return number(value) * map[byte]float64{'K': 1e3, 'k': 1e3, 'M': 1e6, 'G': 1e9, 'B': 1}[unit[0]]
	}
	if done, all := bytes(m[1], m[2]), bytes(m[3], m[4]); all > 0 && done <= all {
		return done / all
	}
	return 0
}

// ---------- Was der Agent sich über einen Neustart hinweg merkt ----------

// kept ist eine Liste in einer Datei, neueste zuerst.
type kept[T any] struct {
	mu     sync.Mutex
	file   func() string
	list   []T
	loaded bool
}

func (k *kept[T]) load() {
	if !k.loaded {
		k.loaded = true
		sys.Load(k.file(), &k.list)
	}
}

func (k *kept[T]) all() []T { k.mu.Lock(); defer k.mu.Unlock(); k.load(); return slices.Clone(k.list) }

// add setzt neu an den Anfang, wirft Überholtes heraus und behält höchstens max Einträge. Dass sich die Liste nicht
// speichern ließ, macht kein Update zum Fehler.
func (k *kept[T]) add(fresh []T, max int, gone func(T) bool) {
	k.mu.Lock()
	defer k.mu.Unlock()
	k.load()
	before := len(k.list)
	k.list = slices.DeleteFunc(k.list, gone)
	if len(fresh) == 0 && len(k.list) == before {
		return
	}
	k.list = append(fresh, k.list...)
	k.list = k.list[:min(len(k.list), max)]
	_ = sys.Save(k.file(), k.list)
}

func inData(name string) func() string {
	return func() string { return sys.DataDir() + "/" + name }
}

const (
	allPackages = "packages:all" // apt oder dnf für alle Pakete zusammen, ein einzelnes lässt sich dann nicht nennen
	maxFailures = 100
	maxDone     = 200
)

// recordFailure merkt sich ein fehlgeschlagenes Update. Klappt es später (problem leer), fällt es heraus.
func recordFailure(k *kept[Failure], id, title, source, version, problem string) {
	var fresh []Failure
	if problem != "" {
		fresh = []Failure{{Id: id, Title: title, Source: sys.Str(source), Version: sys.Str(version), Date: sys.Ptr(time.Now().UTC()), Reason: sys.Ptr(sys.Short(problem, 400))}}
	}
	old := time.Now().Add(-90 * 24 * time.Hour)
	k.add(fresh, maxFailures, func(f Failure) bool { return strings.EqualFold(f.Id, id) || f.Date != nil && f.Date.Before(old) })
}

// labelOf ist der Name einer Quelle in der Spalte „Kategorie“.
func labelOf(source string) string {
	switch source {
	case "snap":
		return "Snap"
	case "flatpak":
		return "Flatpak"
	case "mau":
		return "Microsoft AutoUpdate"
	case "macos":
		return "macOS"
	case "brew":
		return "Homebrew (Terminal)"
	case "cask":
		return "Homebrew (App)"
	case "opnsense":
		return "OPNsense"
	case "homeassistant":
		return "Home Assistant"
	case "truenas":
		return "App"
	case "plugin":
		return "Plugin"
	}
	return source
}
