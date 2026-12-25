//go:build unix

// Package vuln ist der Teil des Schwachstellen-Scans am Gerät: Es sucht Programme, die ohne Installation da sind, und alte Setup-Dateien und sieht
// nach, ob ein Treffer des Servers wirklich zutrifft. Gelesen werden nur Name und Version, ausgeführt wird nichts.
package vuln

import (
	"cmp"
	"context"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"runtime/debug"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
)

const (
	maxTime    = 30 * time.Minute
	maxDepth   = 24
	maxFound   = 5000
	maxSkipped = 200
	maxOthers  = 100
)

func init() {
	// Auf NAS und OpenWrt hielte die Suche die Festplatten wach, und die Programme dort kennt keine Schwachstellenliste.
	if !sys.Appliance() {
		parts.Actions(sys.Actions{"vuln.scan": action})
	}
}

type progress struct {
	Step        string  `json:"step"` // software oder folders
	Part        float64 `json:"part"`
	About       bool    `json:"about"` // geschätzt, es gibt noch keinen früheren Scan
	Drive       *string `json:"drive"`
	FolderCount int     `json:"folderCount"`
}

type scan struct {
	Running     bool            `json:"running"`
	Files       int             `json:"files"`
	FinishedUtc *time.Time      `json:"finishedUtc"`
	Software    []pkgs.Software `json:"software"`
	Found       []Found         `json:"found"`
	Note        *string         `json:"note"`
	Progress    *progress       `json:"progress"`
	Skipped     []string        `json:"skipped"`
}

var now struct {
	sync.Mutex
	state scan
	last  *scan
	stop  context.CancelFunc
}

func action(ctx context.Context, r sys.Request) sys.Result {
	switch r.Args["op"] {
	case "state":
		now.Lock()
		defer now.Unlock()
		if now.state.Running || now.last == nil {
			return sys.Data("", now.state)
		}
		return sys.Data("", now.last)
	case "start":
		now.Lock()
		defer now.Unlock()
		if now.state.Running {
			return sys.Ok("Der Scan läuft schon.")
		}
		ctx, stop := context.WithCancel(context.Background())
		now.state, now.last, now.stop = scan{Running: true, Progress: &progress{Step: "software"}}, nil, stop
		go run(ctx, r.Args["files"] == "1", patterns(r.Args["skip"]))
		return sys.Ok("Scan gestartet.")
	case "cancel":
		// Danach steht der Agent wieder wie vor dem Scan da, das Ergebnis bis hierhin zählt nicht.
		now.Lock()
		defer now.Unlock()
		if !now.state.Running {
			return sys.Ok("Es läuft kein Scan.")
		}
		now.stop()
		return sys.Ok("Scan abgebrochen.")
	case "check":
		var items []request
		if json.Unmarshal([]byte(cmp.Or(r.Args["items"], "[]")), &items) != nil {
			return sys.Fail("Unbekannter Auftrag.")
		}
		return sys.Data("", check(ctx, items))
	}
	return sys.Fail("Unbekannter Auftrag.")
}

// patterns liest die Ordner, die der Server ausnimmt. Was sich nicht lesen lässt, wird lieber durchsucht als übergangen.
func patterns(text string) (list []*regexp.Regexp) {
	var given []string
	_ = json.Unmarshal([]byte(text), &given)
	for _, one := range given {
		if one = cleanPattern(one); one != "" {
			list = append(list, pattern(one, sys.Mac))
		}
	}
	return list
}

func run(ctx context.Context, files bool, ignore []*regexp.Regexp) {
	begun := time.Now()
	result := scan{Software: pkgs.Installed(ctx), Skipped: []string{}}
	if result.Software == nil {
		result.Software = []pkgs.Software{}
	}
	if files && ctx.Err() == nil {
		count := filepath.Join(sys.DataDir(), "vuln-scan-folders")
		known, _ := strconv.Atoi(strings.TrimSpace(sys.File(count)))
		s := search{software: result.Software, limit: maxTime, ignore: ignore, skip: skipPaths(), known: known, report: func(files int, p progress) {
			now.Lock()
			defer now.Unlock()
			now.state.Files, now.state.Progress = files, &p
		}}
		var err error
		if result.Found, err = s.run(ctx, "/"); err != nil {
			result.Note = sys.Ptr(err.Error())
		} else if ctx.Err() == nil {
			_ = os.WriteFile(count, []byte(strconv.Itoa(s.folders)), 0o600)
		}
		result.Files, result.Skipped = s.files, append(result.Skipped, s.skipped...)
	}
	took := time.Since(begun).Round(time.Second)
	now.Lock()
	now.state = scan{}
	if ctx.Err() == nil {
		result.FinishedUtc = sys.Ptr(time.Now().UTC())
		now.last = &result
	}
	now.stop()
	now.Unlock()
	if result.FinishedUtc == nil {
		logs.Info("Schwachstellen", "Schwachstellen-Scan abgebrochen nach %s", took)
	} else {
		setups := 0
		for _, f := range result.Found {
			if f.Kind == "setup" {
				setups++
			}
		}
		logs.Info("Schwachstellen", "Schwachstellen-Scan fertig: %d installierte Programme, %d Dateien geprüft, %d Programme ohne Installation und %d Setup-Dateien gefunden, Dauer %s", len(result.Software), result.Files, len(result.Found)-setups, setups, took)
	}
	debug.FreeOSMemory()
}

// ---- Wo gesucht wird ----

// Papierkorb und Zwischenspeicher. Dort liegt nichts, was jemand selbst abgelegt hat oder startet.
var skipNames = set("$recycle.bin", "system volume information", "windowsapps", "package cache", ".git", ".cache", "inetcache", "caches", "trash", ".trash", "$winreagent", "windows.old", "recovery", "installer cache")

// Dateisysteme auf eigenen Datenträgern. Alles andere (Netzlaufwerke, /proc, Speicher, Snap-Abbilder) lässt die Suche aus.
var localFileSystems = set("ext2", "ext3", "ext4", "xfs", "btrfs", "zfs", "f2fs", "jfs", "reiserfs", "bcachefs", "vfat", "exfat", "ntfs", "ntfs3", "fuseblk")

func set(names ...string) map[string]bool {
	m := map[string]bool{}
	for _, n := range names {
		m[n] = true
	}
	return m
}

func skipPaths() map[string]bool {
	if sys.Mac {
		return set("/system", "/volumes", "/dev", "/cores", "/net", "/home", "/private/var/vm", "/private/var/folders", "/private/var/db")
	}
	// Container haben ihre eigenen Programme, ihre Schichten gehören nicht zum Gerät. In /var/cache liegen die Pakete der Paketverwaltung.
	skip := set("/proc", "/sys", "/dev", "/run", "/snap", "/var/cache", "/var/lib/docker", "/var/lib/containerd", "/var/lib/containers", "/var/lib/lxc", "/var/lib/lxd", "/var/lib/snapd", "/var/lib/flatpak", "/var/lib/kubelet")
	for _, path := range foreignMounts(sys.File("/proc/self/mounts")) {
		skip[path] = true
	}
	return skip
}

var octal = regexp.MustCompile(`\\[0-7]{3}`)

// foreignMounts sind eingehängte Ordner, die nicht auf einem eigenen Datenträger liegen. „/“ zählt immer, auch wenn der Agent selbst in einem
// Container läuft.
func foreignMounts(mounts string) (list []string) {
	for _, line := range sys.Lines(mounts) {
		if f := strings.Split(line, " "); len(f) > 2 && f[1] != "/" && !localFileSystems[f[2]] {
			list = append(list, octal.ReplaceAllStringFunc(f[1], func(s string) string {
				n, _ := strconv.ParseUint(s[1:], 8, 16)
				return string([]byte{byte(n)})
			}))
		}
	}
	return list
}

type search struct {
	software []pkgs.Software
	limit    time.Duration
	ignore   []*regexp.Regexp
	skip     map[string]bool
	known    int // so viele Ordner hatte der letzte Scan, 0 = unbekannt. Dann verteilt die Suche den Anteil jedes Ordners auf seine Unterordner.
	report   func(files int, p progress)

	files, folders int
	skipped        []string
}

func (s *search) ignored(path string) bool {
	if !slices.ContainsFunc(s.ignore, func(r *regexp.Regexp) bool { return r.MatchString(path) }) {
		return false
	}
	if len(s.skipped) < maxSkipped {
		s.skipped = append(s.skipped, path)
	}
	return true
}

func (s *search) skips(path, name string) bool {
	if sys.Mac {
		path = strings.ToLower(path)
	}
	return skipNames[strings.ToLower(name)] || s.skip[path] || strings.EqualFold(filepath.Ext(name), ".app")
}

// run gibt auch dann zurück, was es bis dahin fand, wenn die Zeit nicht reichte.
func (s *search) run(ctx context.Context, root string) ([]Found, error) {
	type folder struct {
		path   string
		depth  int
		weight float64
	}
	installed := map[[2]string]bool{}
	for _, p := range s.software {
		installed[[2]string{plainName(p.Name), sys.Val(p.Version)}] = true
	}
	found := map[[3]string]*Found{}
	done, part, begun := 0.0, 0.0, time.Now()
	report := func() {
		// Nie rückwärts, und ganz fertig ist die Suche erst am Ende.
		at := done
		if s.known > 0 {
			at = float64(s.folders) / float64(s.known)
		}
		part = min(max(at, part), 0.99)
		s.report(s.files, progress{"folders", part, s.known == 0, &root, s.folders})
	}
	var problem error
	open := []folder{{root, 0, 1}}
	if s.ignored(root) {
		open = nil
	}
	for len(open) > 0 && ctx.Err() == nil {
		if time.Since(begun) > s.limit {
			problem = fmt.Errorf("Die Suche nach Programmen ohne Installation endete nach %d Minuten, bevor alle Ordner an der Reihe waren.", int(s.limit.Minutes()))
			break
		}
		here := open[len(open)-1]
		open = open[:len(open)-1]
		if s.folders++; s.folders%100 == 1 {
			report()
		}
		entries, err := os.ReadDir(here.path)
		if err != nil && len(entries) == 0 {
			done += here.weight
			continue
		}
		var inside []string
		for _, e := range entries {
			path := filepath.Join(here.path, e.Name())
			if e.IsDir() {
				if here.depth < maxDepth && !s.skips(path, e.Name()) && !s.ignored(path) {
					inside = append(inside, path)
				}
				continue
			}
			if !e.Type().IsRegular() {
				continue
			}
			if s.files++; s.files%2000 == 0 {
				report()
			}
			p := describe(path, e.Info)
			// Dieselbe Fassung steht vielleicht schon als installiertes Programm in der Liste.
			if p == nil || p.Kind != "setup" && installed[[2]string{plainName(p.Name), p.Version}] {
				continue
			}
			key := [3]string{p.Kind, p.Name, p.Version}
			if first := found[key]; first != nil {
				if first.Copies++; len(first.Others) < maxOthers {
					first.Others = append(first.Others, path)
				}
			} else if len(found) < maxFound {
				found[key] = p
			}
		}
		for _, path := range inside {
			open = append(open, folder{path, here.depth + 1, here.weight / float64(len(inside))})
		}
		if len(inside) == 0 {
			done += here.weight
		}
	}
	s.report(s.files, progress{Step: "folders", Part: 1, FolderCount: s.folders})
	list := make([]Found, 0, len(found))
	for _, f := range found {
		list = append(list, *f)
	}
	slices.SortFunc(list, func(a, b Found) int {
		return cmp.Or(cmp.Compare(strings.ToUpper(a.Path), strings.ToUpper(b.Path)), cmp.Compare(a.Path, b.Path))
	})
	return list, problem
}
