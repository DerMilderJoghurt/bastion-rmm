//go:build unix

package services

import (
	"cmp"
	"context"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

// Systemdienste des Macs (launchd): alle Dienste mit einer Datei in LaunchDaemons. Was gerade läuft, sagt „launchctl list“, was abgeschaltet
// ist, „launchctl print-disabled system“. Dienste einzelner Benutzer sind nicht dabei.

// Launchctl steuert launchd.
const Launchctl = "/bin/launchctl"

const daemonFolder = "/Library/LaunchDaemons"

var (
	labelPattern = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9._@+-]{0,199}$`)
	disabledLine = regexp.MustCompile(`(?m)^\s*"([^"]+)"\s*=>\s*(\w+)`)
)

// job ist ein Dienst aus seiner Datei. auto: startet mit dem System (RunAtLoad oder KeepAlive), sonst erst bei Bedarf.
type job struct {
	label, path, program string
	auto, disabled       bool
}

func fromPlist(path string, d plist.Dict) *job {
	label := d.Text("Label")
	if !labelPattern.MatchString(label) {
		return nil
	}
	program := d.Text("Program")
	if all := d.List("ProgramArguments"); program == "" && len(all) > 0 {
		program, _ = all[0].(string)
	}
	// KeepAlive mit Bedingungen hängt vom Einzelfall ab und zählt nicht als Autostart.
	return &job{label, path, program, d.On("RunAtLoad") || d.On("KeepAlive"), d.On("Disabled")}
}

// ParseLoaded liest „launchctl list“: Prozess (oder -), letzter Rückgabewert, Name. Enthalten sind nur geladene Dienste.
func ParseLoaded(output string) map[string]int {
	loaded := map[string]int{}
	for _, line := range sys.Lines(output) {
		f := strings.Split(strings.TrimSpace(line), "\t")
		if len(f) < 3 {
			continue
		}
		if pid, err := strconv.Atoi(f[0]); err == nil || f[0] == "-" {
			loaded[f[2]] = pid
		}
	}
	return loaded
}

// Loaded sind die geladenen Dienste des Systems mit ihrem Prozess, 0 = läuft gerade nicht.
func Loaded(ctx context.Context) map[string]int {
	return ParseLoaded(sys.Read(ctx, toolLimit, Launchctl, "list"))
}

// parseDisabled liest „launchctl print-disabled system“: Ältere Systeme schreiben true und false, neuere disabled und enabled.
func parseDisabled(output string) map[string]bool {
	off := map[string]bool{}
	for _, m := range disabledLine.FindAllStringSubmatch(output, -1) {
		off[m[1]] = m[2] == "true" || m[2] == "disabled"
	}
	return off
}

func jobs() []job {
	var list []job
	for _, folder := range []string{daemonFolder, "/System/Library/LaunchDaemons"} {
		files, _ := filepath.Glob(folder + "/*.plist")
		for _, file := range files {
			if j := fromPlist(file, plist.ReadFile(file)); j != nil {
				list = append(list, *j)
			}
		}
	}
	return list
}

func findJob(label string) *job {
	all := jobs()
	if i := slices.IndexFunc(all, func(j job) bool { return j.label == label }); i >= 0 {
		return &all[i]
	}
	return nil
}

func listMac(ctx context.Context) []Service {
	list := build(jobs(), Loaded(ctx), parseDisabled(sys.Read(ctx, toolLimit, Launchctl, "print-disabled", "system")))
	for i, s := range list {
		if j := findPath(s.Name); j != "" {
			list[i].Own = locked(j) == ""
		}
	}
	return list
}

// findPath ist die Datei eines eigenen Dienstes. Nur die lassen sich löschen, deshalb reicht ein Blick in deren Ordner.
func findPath(label string) string {
	if path := daemonFolder + "/" + label + ".plist"; sys.IsFile(path) {
		return path
	}
	return ""
}

func build(jobs []job, loaded map[string]int, disabled map[string]bool) []Service {
	list, seen := []Service{}, map[string]bool{}
	for _, j := range jobs {
		if seen[j.label] {
			continue
		}
		seen[j.label] = true
		s := Service{Name: j.label, DisplayName: cmp.Or(j.program[strings.LastIndexByte(j.program, '/')+1:], j.label), Status: "stopped", StartType: "manual", Pid: loaded[j.label], Description: sys.Str(j.program)}
		if s.Pid > 0 {
			s.Status = "running"
		}
		off, known := disabled[j.label]
		if !known {
			off = j.disabled
		}
		switch {
		case off:
			s.StartType = "disabled"
		case j.auto:
			s.StartType = "auto"
		}
		list = append(list, s)
	}
	apple := func(s Service) int {
		if strings.HasPrefix(s.Name, "com.apple.") {
			return 1
		}
		return 0
	}
	slices.SortStableFunc(list, func(a, b Service) int {
		return cmp.Or(cmp.Compare(apple(a), apple(b)), cmp.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)))
	})
	return list
}

// Commands sind die Befehle nacheinander. Stoppen heißt bei launchd entladen: Nur beendet, würde ein Dienst mit KeepAlive sofort wieder starten.
// Entladene Dienste sind nach dem nächsten Neustart wieder da, solange sie nicht deaktiviert sind.
func Commands(op, label, path string, loaded bool) [][]string {
	target := "system/" + label
	switch {
	case op == "stop":
		return [][]string{{"bootout", target}}
	case op == "start" && loaded:
		return [][]string{{"kickstart", target}}
	case op == "restart" && loaded:
		return [][]string{{"kickstart", "-k", target}}
	case op == "start" || op == "restart":
		return [][]string{{"bootstrap", "system", path}, {"kickstart", target}}
	}
	return nil
}

func doMac(ctx context.Context, name, op string) sys.Result {
	j := findJob(name)
	if j == nil {
		return sys.Fail("Der Dienst „" + name + "“ ist nicht installiert.")
	}
	_, loaded := Loaded(ctx)[name]
	if op == "stop" && !loaded {
		return sys.Ok("„" + name + "“ ist schon gestoppt.")
	}
	for _, command := range Commands(op, name, j.path, loaded) {
		if code, output := execute(ctx, Launchctl, command...); code != 0 {
			return sys.Fail(map[string]string{"start": "Starten", "stop": "Stoppen", "restart": "Neustart"}[op] + " von „" + name + "“ fehlgeschlagen: " + explain(code, output))
		}
	}
	return sys.Ok("„" + name + "“ " + done[op] + ".")
}

func startTypeMac(ctx context.Context, name, kind string) sys.Result {
	command, text := "enable", "ist aktiviert und startet, wie der Dienst es vorsieht."
	switch kind {
	case "auto":
	case "disabled":
		command, text = "disable", "ist deaktiviert und startet nach dem nächsten Neustart nicht mehr."
	default:
		return sys.Fail("Diesen Starttyp gibt es hier nicht.")
	}
	if !labelPattern.MatchString(name) {
		return sys.Fail("Ungültiger Dienstname.")
	}
	if code, output := execute(ctx, Launchctl, command, "system/"+name); code != 0 {
		return sys.Fail("Starttyp von „" + name + "“ nicht geändert: " + explain(code, output))
	}
	return sys.Ok("„" + name + "“ " + text)
}

// explain: Den Systemschutz von macOS (SIP) kann auch der Agent nicht umgehen.
func explain(code int, output string) string {
	if code == 150 || strings.Contains(strings.ToLower(output), "system integrity protection") {
		return "macOS schützt diesen Dienst (System Integrity Protection)."
	}
	return cmp.Or(clip(output), fmt.Sprintf("launchctl meldet %d.", code))
}

func isLink(path string) bool {
	info, err := os.Lstat(path)
	return err == nil && info.Mode()&os.ModeSymlink != 0
}
