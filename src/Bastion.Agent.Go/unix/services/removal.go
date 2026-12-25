//go:build unix

package services

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/backup"
	"bastion-agent/unix/sys"
)

// Dienste löschen und zurückholen. Gelöscht wird nur der Eintrag, das Programm bleibt liegen. Vorher sichert der Agent die Datei des Dienstes.
// Was zur Distribution, zu macOS oder zu Bastion gehört, ist gesperrt: Ohne solche Dienste startet das Gerät im Zweifel nicht mehr.

const kind, unitFolder = "services", "/etc/systemd/system"

// stored ist die Sicherung eines Dienstes. Files: Pfad und Inhalt, eine .plist kann binär sein.
type stored struct {
	Name      string            `json:"name"`
	Display   string            `json:"display"`
	Program   *string           `json:"program"`
	StartType string            `json:"startType"`
	Running   bool              `json:"running"`
	Tree      any               `json:"tree"` // nur unter Windows
	Files     map[string][]byte `json:"files"`
	Enabled   bool              `json:"enabled"`
}

type need struct {
	Name    string `json:"name"`
	Display string `json:"display"`
	Running bool   `json:"running"`
}

// info ist alles für die Rückfrage: Programm, abhängige Dienste und warum es nicht geht.
type info struct {
	Name    string  `json:"name"`
	Display string  `json:"display"`
	Program *string `json:"program"`
	Found   *bool   `json:"found"`
	Account *string `json:"account"`
	Running bool    `json:"running"`
	Needed  []need  `json:"needed"`
	Locked  *string `json:"locked"`
	path    string
}

type removed struct {
	Id      string    `json:"id"`
	Name    string    `json:"name"`
	Display string    `json:"display"`
	Program *string   `json:"program"`
	Utc     time.Time `json:"utc"`
	By      string    `json:"by"`
}

func deleted() sys.Result {
	list := []removed{}
	for _, b := range backup.List[stored](kind) {
		list = append(list, removed{b.Id, b.Data.Name, b.Data.Display, b.Data.Program, b.Utc, b.By})
	}
	return sys.Data(fmt.Sprint(len(list)), list)
}

const missing = "Diesen Dienst gibt es nicht mehr."

func inspect(ctx context.Context, name string) info {
	i := info{Name: name, Display: name, Needed: []need{}}
	if sys.Mac {
		j := findJob(name)
		if j == nil {
			i.Locked = sys.Ptr(missing)
			return i
		}
		i.Program, i.path, i.Running, i.Locked = sys.Str(j.program), j.path, Loaded(ctx)[name] > 0, sys.Str(locked(j.path))
		if i.Program != nil {
			i.Found = sys.Ptr(sys.IsFile(j.program))
		}
		return i
	}
	if !strings.HasSuffix(name, ".service") {
		name += ".service"
		i.Name, i.Display = name, name
	}
	i.path = unitFolder + "/" + name
	_, output := execute(ctx, "systemctl", "show", name, "-p", "LoadState,ActiveState,Description,FragmentPath,ExecStart,User")
	shown := map[string]string{}
	for _, line := range sys.Lines(output) {
		if k, v, ok := strings.Cut(line, "="); ok {
			shown[k] = strings.TrimSpace(v)
		}
	}
	if shown["LoadState"] == "not-found" {
		i.Locked = sys.Ptr(missing)
		return i
	}
	if shown["Description"] != "" {
		i.Display = shown["Description"]
	}
	if i.Program = sys.Str(execPath(shown["ExecStart"])); i.Program != nil {
		i.Found = sys.Ptr(sys.IsFile(*i.Program))
	}
	i.Account, i.Running, i.Locked = sys.Str(shown["User"]), shown["ActiveState"] == "active" || shown["ActiveState"] == "activating", sys.Str(locked(shown["FragmentPath"]))
	_, output = execute(ctx, "systemctl", "show", name, "-p", "RequiredBy,RequisiteOf,BoundBy")
	for _, line := range sys.Lines(output) {
		_, units, _ := strings.Cut(line, "=")
		for _, u := range strings.Fields(units) {
			if len(i.Needed) < 50 && strings.HasSuffix(u, ".service") && !slices.ContainsFunc(i.Needed, func(n need) bool { return n.Name == u }) {
				code, _ := execute(ctx, "systemctl", "is-active", u)
				i.Needed = append(i.Needed, need{u, u, code == 0})
			}
		}
	}
	return i
}

var execPattern = regexp.MustCompile(`path=(.*?) ;`)

// execPath liest „{ path=/usr/bin/x ; argv[]=… }“ aus systemctl show.
func execPath(exec string) string { return strings.TrimSpace(sys.Find(execPattern, exec)) }

// locked sagt, warum ein Dienst sich nicht löschen lässt. Es entscheidet der Ort der Datei: Nur was jemand selbst dort abgelegt hat, geht.
func locked(path string) string {
	folder, foreign := unitFolder, "Dieser Dienst gehört zur Distribution oder zu einem installierten Paket. Lösche dafür das Paket."
	if sys.Mac {
		folder, foreign = daemonFolder, "Dieser Dienst gehört zu macOS und lässt sich nicht löschen."
	}
	file := filepath.Base(path)
	switch {
	case filepath.Dir(path) != folder, sys.Mac && strings.HasPrefix(file, "com.apple."):
		return foreign
	case protected(strings.TrimSuffix(file, filepath.Ext(file))):
		return "Der Bastion-Agent lässt sich hier nicht löschen."
	case strings.HasPrefix(file, "snap.") || strings.HasPrefix(file, "snap-"):
		return "Diesen Dienst verwaltet Snap. Lösche dafür das Snap."
	case !sys.IsFile(path) || isLink(path):
		return "Dieser Dienst ist nur eine Verknüpfung auf einen anderen."
	}
	return ""
}

func remove(ctx context.Context, name, by string) sys.Result {
	i := inspect(ctx, name)
	if i.Locked != nil {
		return sys.Fail(*i.Locked)
	}
	for _, n := range i.Needed {
		if n.Running {
			if got := do(ctx, n.Name, "stop"); !got.Ok {
				return sys.Fail("Fehlgeschlagen: " + got.Message)
			}
		}
	}
	if got := do(ctx, i.Name, "stop"); !got.Ok {
		return sys.Fail("Fehlgeschlagen: " + got.Message)
	}
	s := stored{Name: i.Name, Display: i.Display, Program: i.Program, StartType: "manual", Running: i.Running, Files: map[string][]byte{}, Enabled: sys.Mac}
	extra, _ := filepath.Glob(i.path + ".d/*")
	for _, file := range append([]string{i.path}, extra...) {
		data, err := os.ReadFile(file)
		if err != nil {
			return sys.Fail("Fehlgeschlagen: " + err.Error())
		}
		s.Files[file] = data
	}
	if !sys.Mac {
		_, state := execute(ctx, "systemctl", "is-enabled", i.Name)
		s.Enabled = state == "enabled"
	}
	if s.Enabled {
		s.StartType = "auto"
	}
	if err := backup.Add(kind, by, s); err != nil {
		return sys.Fail("Fehlgeschlagen: " + err.Error())
	}
	if !sys.Mac {
		_, _ = execute(ctx, "systemctl", "disable", i.Name)
	}
	if err := os.Remove(i.path); err != nil {
		return sys.Fail("Fehlgeschlagen: " + err.Error())
	}
	if !sys.Mac {
		_ = os.RemoveAll(i.path + ".d")
		_, _ = execute(ctx, "systemctl", "daemon-reload")
		_, _ = execute(ctx, "systemctl", "reset-failed", i.Name)
	}
	return sys.Ok("Dienst „" + i.Display + "“ gelöscht. Das Programm liegt noch auf dem Gerät, zurückholen lässt er sich unter „Gelöschte Dienste“.")
}

func restore(ctx context.Context, id string) sys.Result {
	s := backup.Find[stored](kind, id)
	if s == nil {
		return sys.Fail("Diese Sicherung gibt es nicht mehr.")
	}
	if err := putBack(ctx, s.Data); err != nil {
		return sys.Fail("„" + s.Data.Display + "“ ließ sich nicht wiederherstellen: " + err.Error())
	}
	backup.Remove(kind, id)
	return sys.Ok("„" + s.Data.Display + "“ ist wieder da.")
}

func putBack(ctx context.Context, s stored) error {
	folder := unitFolder
	if sys.Mac {
		folder = daemonFolder
	}
	main := ""
	for path := range s.Files {
		if filepath.Dir(path) == folder {
			main = path
		}
	}
	if main == "" {
		return errors.New("Die Sicherung ist unvollständig.")
	}
	if sys.Exists(main) {
		return errors.New("Einen Dienst mit diesem Namen gibt es inzwischen wieder.")
	}
	for path, data := range s.Files {
		if !strings.HasPrefix(filepath.Clean(path), folder+"/") {
			continue
		}
		if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
			return err
		}
		if err := os.WriteFile(path, data, 0o644); err != nil {
			return err
		}
	}
	if sys.Mac {
		if code, output := execute(ctx, Launchctl, "bootstrap", "system", main); code != 0 {
			return errors.New(explain(code, output))
		}
		return nil
	}
	if err := must(execute(ctx, "systemctl", "daemon-reload")); err != nil {
		return err
	}
	if s.Enabled {
		_, _ = execute(ctx, "systemctl", "enable", s.Name)
	}
	if s.Running {
		_, _ = execute(ctx, "systemctl", "start", "--no-block", s.Name)
	}
	return nil
}
