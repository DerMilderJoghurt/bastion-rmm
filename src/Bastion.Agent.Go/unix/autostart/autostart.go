//go:build unix

package autostart

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

const maxItems = 2000

// Entry ist ein Eintrag, wie ihn der Server kennt (AutostartEntryDto). Was fehlt, steht nicht im Text.
type Entry struct {
	Id          string     `json:"id"`
	Task        bool       `json:"task,omitempty"` // läuft nach einem Zeitplan oder bei einem Ereignis
	Type        string     `json:"type"`           // timer, cron, crondir, desktop (Linux), agent, daemon (Mac)
	Name        string     `json:"name"`
	Enabled     bool       `json:"enabled,omitempty"`
	Command     string     `json:"command,omitempty"`
	User        string     `json:"user,omitempty"`
	Location    string     `json:"location,omitempty"`
	Schedule    string     `json:"schedule,omitempty"`
	Next        *time.Time `json:"next,omitempty"`
	Last        *time.Time `json:"last,omitempty"`
	Result      string     `json:"result,omitempty"`
	Failed      bool       `json:"failed,omitempty"`
	Running     bool       `json:"running,omitempty"`
	System      bool       `json:"system,omitempty"`
	CanToggle   bool       `json:"canToggle,omitempty"`
	CanRun      bool       `json:"canRun,omitempty"`
	Note        string     `json:"note,omitempty"`
	Description string     `json:"description,omitempty"`
	CanDelete   bool       `json:"canDelete,omitempty"`
	CanEdit     bool       `json:"canEdit,omitempty"`
}

// item ist ein Eintrag mit dem, was sich damit machen lässt. Ohne Aktion lässt er sich nur ansehen.
type item struct {
	Entry
	toggle func(ctx context.Context, on bool) error
	run    func(ctx context.Context) error // jetzt starten, ohne auf das Ende zu warten
	remove func(ctx context.Context) error
	plan   *Plan
	edit   func(ctx context.Context, next Plan) error
}

func (i item) entry() Entry {
	e := i.Entry
	e.CanToggle, e.CanRun, e.CanDelete, e.CanEdit = i.toggle != nil, i.run != nil, i.remove != nil, i.edit != nil
	return e
}

type state struct {
	Items []Entry  `json:"items"`
	Notes []string `json:"notes,omitempty"` // was sich nicht lesen ließ, mit Grund
	More  int      `json:"more,omitempty"`  // Einträge, die wegen der Menge fehlen
}

func init() {
	// NAS und OpenWrt legen ihre Aufgaben selbst fest und überschreiben, was jemand daneben einträgt.
	if sys.Appliance() {
		return
	}
	parts.Actions(sys.Actions{"auto.list": list, "auto.action": act}, "auto.list")
	parts.Area("auto.list", func(ctx context.Context) (any, error) { return sys.Val(list(ctx, sys.Request{}).Output), nil })
}

func read(ctx context.Context) (items []item, notes []string) {
	if sys.Mac {
		return readMac(ctx), nil
	}
	return readLinux(ctx)
}

// Entries sind alle Einträge und was sich nicht lesen ließ.
func Entries(ctx context.Context) ([]Entry, []string) {
	items, notes := read(ctx)
	all := make([]Entry, 0, len(items))
	for _, i := range items {
		all = append(all, i.entry())
	}
	// Fehlt etwas wegen der Menge, dann zuerst, was zum Betriebssystem gehört.
	slices.SortStableFunc(all, func(a, b Entry) int {
		if a.System != b.System {
			if b.System {
				return -1
			}
			return 1
		}
		return cmp.Compare(strings.ToUpper(a.Name), strings.ToUpper(b.Name))
	})
	return all, notes
}

func list(ctx context.Context, _ sys.Request) sys.Result { return answer(ctx, "") }

func answer(ctx context.Context, message string) sys.Result {
	all, notes := Entries(ctx)
	n := min(len(all), maxItems)
	if message == "" {
		message = fmt.Sprintf("%d Einträge", len(all))
	}
	return sys.Text(message, sys.Packed(state{all[:n], notes, len(all) - n}))
}

// one lässt immer nur eine Änderung zu.
var one = make(chan struct{}, 1)

func act(ctx context.Context, r sys.Request) sys.Result {
	select {
	case one <- struct{}{}:
		defer func() { <-one }()
	case <-time.After(time.Second):
		return sys.Fail("Am Autostart läuft gerade schon eine Änderung.")
	}
	// Ein abgebrochener Auftrag soll nichts Halbes hinterlassen.
	ctx = context.WithoutCancel(ctx)
	message, plan, err := change(ctx, r.Args)
	switch {
	case err != nil:
		return sys.Fail(err.Error())
	case plan != nil:
		return sys.Text("", sys.JSON(plan))
	}
	return answer(ctx, message)
}

func findItem(ctx context.Context, id string) *item {
	items, _ := read(ctx)
	if i := slices.IndexFunc(items, func(i item) bool { return i.Id == id }); i >= 0 {
		return &items[i]
	}
	return nil
}

func change(ctx context.Context, args sys.Args) (string, *Plan, error) {
	if args["op"] == "create" {
		plan, err := checked(args["plan"], false)
		if err != nil {
			return "", nil, err
		}
		if sys.Mac {
			err = createMac(ctx, plan)
		} else {
			err = createLinux(ctx, plan)
		}
		return fmt.Sprintf("„%s“ angelegt.", plan.Name), nil, err
	}
	it := findItem(ctx, args["id"])
	if it == nil {
		return "", nil, errors.New("Diesen Eintrag gibt es am Gerät nicht mehr. Bitte neu abfragen.")
	}
	not := func(what string) error {
		return errors.New(cmp.Or(it.Note, "Dieser Eintrag lässt sich hier nicht "+what+"."))
	}
	switch args["op"] {
	case "toggle":
		if it.toggle == nil {
			return "", nil, not("ein- oder ausschalten")
		}
		on := args["on"] == "1"
		if err := it.toggle(ctx, on); err != nil {
			return "", nil, err
		}
		if now := findItem(ctx, it.Id); now != nil && now.Enabled != on {
			return "", nil, fmt.Errorf("„%s“ ist unverändert, das System hat die Änderung nicht übernommen.", it.Name)
		}
		if on {
			return fmt.Sprintf("„%s“ eingeschaltet.", it.Name), nil, nil
		}
		return fmt.Sprintf("„%s“ ausgeschaltet.", it.Name), nil, nil
	case "run":
		if it.run == nil {
			return "", nil, not("starten")
		}
		return fmt.Sprintf("„%s“ gestartet.", it.Name), nil, it.run(ctx)
	case "delete":
		if it.remove == nil {
			return "", nil, not("löschen")
		}
		if err := it.remove(ctx); err != nil {
			return "", nil, err
		}
		if findItem(ctx, it.Id) != nil {
			return "", nil, fmt.Errorf("„%s“ ist noch da, das System hat das Löschen nicht übernommen.", it.Name)
		}
		return fmt.Sprintf("„%s“ gelöscht.", it.Name), nil, nil
	case "plan":
		if it.plan == nil || it.edit == nil {
			return "", nil, not("bearbeiten")
		}
		return "", it.plan, nil
	case "edit":
		if it.edit == nil {
			return "", nil, not("bearbeiten")
		}
		plan, err := checked(args["plan"], true)
		if err != nil {
			return "", nil, err
		}
		return fmt.Sprintf("„%s“ gespeichert.", it.Name), nil, it.edit(ctx, plan)
	}
	return "", nil, errors.New("Unbekannte Aktion.")
}

func checked(text string, existing bool) (Plan, error) {
	p := parsePlan(text)
	if p == nil {
		return Plan{}, errors.New("Die Angaben zur Aufgabe sind unlesbar.")
	}
	plan := p.clean()
	if problem := plan.problem(existing); problem != "" {
		return Plan{}, errors.New(problem)
	}
	return plan, nil
}

// ---- Hilfen ----

func clip(s string, max int) string {
	s = strings.TrimSpace(sys.Clean(s))
	if r := []rune(s); len(r) > max {
		return string(r[:max])
	}
	return s
}

// execute startet ein Programm und wartet höchstens 30 Sekunden.
func execute(ctx context.Context, env map[string]string, file string, args ...string) (string, error) {
	name := filepath.Base(file)
	code, out, errText := sys.Command{File: file, Args: args, Env: env, Timeout: 30 * time.Second}.Split(ctx)
	switch {
	case code == -1 && errText == sys.Timeout:
		return "", fmt.Errorf("%s hat nicht rechtzeitig geantwortet.", name)
	case code == -1:
		return "", fmt.Errorf("%s ließ sich nicht starten.", name)
	case code != 0:
		return "", errors.New(cmp.Or(clip(errText, 300), fmt.Sprintf("%s meldet Fehler %d.", name, code)))
	}
	return out, nil
}

func run(ctx context.Context, file string, args ...string) error {
	_, err := execute(ctx, nil, file, args...)
	return err
}

// replace schreibt eine Datei des Systems neu. Dateien mit Punkt am Anfang übergehen cron und systemd, die halbfertige gilt also nie.
func replace(file, text string) error {
	mode := os.FileMode(0o644)
	if info, err := os.Stat(file); err == nil {
		mode = info.Mode().Perm()
	}
	next := filepath.Join(filepath.Dir(file), "."+filepath.Base(file)+".bastion")
	if err := os.WriteFile(next, []byte(text), 0o600); err != nil {
		return err
	}
	if err := errors.Join(os.Chmod(next, mode), os.Rename(next, file)); err != nil {
		_ = os.Remove(next)
		return err
	}
	return nil
}

func isLink(file string) bool {
	info, err := os.Lstat(file)
	return err == nil && info.Mode()&os.ModeSymlink != 0
}

// Files sind die Dateien eines Ordners ohne versteckte, nach Namen sortiert. Verknüpfungen auf Dateien zählen mit.
func Files(dir string) []string {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return nil
	}
	var list []string
	for _, e := range entries {
		file := filepath.Join(dir, e.Name())
		if e.Name()[0] != '.' && !strings.HasSuffix(file, ".placeholder") && !sys.IsDir(file) {
			list = append(list, file)
		}
	}
	return list
}

func gone(name string) error {
	return fmt.Errorf("Den Benutzer „%s“ kennt das Gerät nicht.", name)
}

func exists(name string) error {
	return fmt.Errorf("Eine Aufgabe mit dem Namen „%s“ gibt es schon.", name)
}

// detach startet ein Programm, das den Auftrag und möglichst auch den Agent überlebt.
func detach(cmd *exec.Cmd) error {
	cmd.SysProcAttr = session()
	if err := cmd.Start(); err != nil {
		return err
	}
	go func() { _ = cmd.Wait() }()
	return nil
}
