//go:build unix

package pkgs

import (
	"context"
	"os"
	"path"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// Installiert am Gerät gerade jemand anderes? apt, dnf, zypper, pacman, Homebrew und das Installationsprogramm des Mac
// lassen immer nur einen Vorgang zu, ein zweiter scheitert sofort.

type program struct {
	id, parent    int
	name, command string
}

func foreignInstall(ctx context.Context) string {
	if s := small(); s != nil && s.busy != nil {
		if who := s.busy(ctx); who != "" {
			return who
		}
	}
	if !sys.Linux {
		_, out := sys.Stdout(ctx, 20*time.Second, "/bin/ps", "-axww", "-o", "pid=", "-o", "ppid=", "-o", "command=")
		return findInstall(parsePs(out), os.Getpid())
	}
	list := linuxPrograms()
	if found := findInstall(list, os.Getpid()); found != "" {
		return found
	}
	for _, id := range lockers(sys.File("/proc/locks")) {
		if own(list, id, os.Getpid()) {
			continue
		}
		folder := "/proc/" + strconv.Itoa(id) + "/fd/"
		entries, _ := os.ReadDir(folder)
		for _, e := range entries {
			if target, err := os.Readlink(folder + e.Name()); err == nil && slices.Contains(packageLocks, target) {
				if i := slices.IndexFunc(list, func(p program) bool { return p.id == id }); i >= 0 {
					return list[i].name
				}
				return "Paketverwaltung"
			}
		}
	}
	return ""
}

// Wer eine dieser Dateien sperrt, ändert gerade Pakete. „apt update“ sperrt nur die Paketlisten und stört nicht.
var packageLocks = []string{"/var/lib/dpkg/lock-frontend", "/var/lib/dpkg/lock", "/var/cache/apt/archives/lock", "/var/lib/rpm/.rpm.lock", "/usr/lib/sysimage/rpm/.rpm.lock"}

// lockers liest „1: POSIX  ADVISORY  WRITE 1234 fd:01:131 0 EOF“.
func lockers(text string) []int {
	var list []int
	for _, line := range sys.Lines(text) {
		f := strings.Fields(line)
		if len(f) > 5 && f[3] == "WRITE" && f[1] != "->" {
			if id, ok := atoi(f[4]); ok && id > 0 && !slices.Contains(list, id) {
				list = append(list, id)
			}
		}
	}
	return list
}

func linuxPrograms() []program {
	entries, _ := os.ReadDir("/proc")
	var list []program
	for _, e := range entries {
		id, ok := atoi(e.Name())
		if !ok {
			continue
		}
		// „1234 (apt-get) S 1200 …“: Der Name darf selbst Klammern und Leerzeichen enthalten.
		stat, _ := os.ReadFile("/proc/" + e.Name() + "/stat")
		text := string(stat)
		from, to := strings.IndexByte(text, '('), strings.LastIndexByte(text, ')')
		if from < 0 || to < from {
			continue
		}
		after := strings.Fields(text[to+1:])
		if len(after) < 2 {
			continue
		}
		parent, _ := atoi(after[1])
		command, _ := os.ReadFile("/proc/" + e.Name() + "/cmdline")
		list = append(list, program{id, parent, sys.Clean(text[from+1 : to]), strings.TrimSpace(strings.ReplaceAll(string(command), "\x00", " "))})
	}
	return list
}

var psLine = regexp.MustCompile(`^\s*(\d+)\s+(\d+)\s+(.+)$`)

func parsePs(output string) []program {
	var list []program
	for _, line := range sys.Lines(output) {
		if m := psLine.FindStringSubmatch(line); m != nil {
			id, _ := atoi(m[1])
			parent, _ := atoi(m[2])
			first, _, _ := strings.Cut(m[3], " ")
			list = append(list, program{id, parent, path.Base(first), strings.TrimSpace(m[3])})
		}
	}
	return list
}

// own: Was Bastion selbst gestartet hat, zählt nicht.
func own(list []program, id, self int) bool {
	for range 32 {
		if id == self {
			return true
		}
		i := slices.IndexFunc(list, func(p program) bool { return p.id == id })
		if id <= 0 || i < 0 || list[i].parent == id {
			return false
		}
		id = list[i].parent
	}
	return false
}

func findInstall(list []program, self int) string {
	for _, p := range list {
		if name := activity(p); name != "" && !own(list, p.id, self) {
			return name
		}
	}
	return ""
}

var (
	dnfScript = regexp.MustCompile(`\s/\S*/(?:dnf|dnf-3|yum)\s`)
	// „apt update“ lädt nur die Listen.
	aptVerb        = regexp.MustCompile(`\s(?:install|reinstall|remove|purge|autoremove|upgrade|dist-upgrade|full-upgrade|safe-upgrade)(?:\s|$)`)
	linuxVerb      = regexp.MustCompile(`\s(?:install|reinstall|remove|autoremove|upgrade|update|up|dup|dist-upgrade|patch|in|rm)(?:\s|$)`)
	smallVerb      = regexp.MustCompile(`\s(?:add|del|fix|install|remove|delete|autoremove|upgrade)(?:\s|$)`)
	pacmanVerb     = regexp.MustCompile(`\s-(?:S(?:[^silgw]|$)|R|U)`)
	pkgFile        = regexp.MustCompile(`-pkg\s+(.+?)(?:\s+-\w|$)`)
	softwareUpdate = regexp.MustCompile(`\s(?:-i|--install|-ia|-iaR)\b`)
	brewVerb       = regexp.MustCompile(`brew(?:\.rb|\.sh)?\s+(?:install|reinstall|upgrade|uninstall|remove)\b`)
)

func activity(p program) string {
	name := strings.ToLower(p.name)
	when := func(yes bool, text string) string {
		if yes {
			return text
		}
		return ""
	}
	switch name {
	case "apt", "apt-get", "aptitude":
		return when(aptVerb.MatchString(p.command), name)
	case "dnf", "dnf5", "yum", "zypper", "microdnf":
		return when(linuxVerb.MatchString(p.command), name)
	case "dpkg":
		return when(!strings.Contains(p.command, " -l") && !strings.Contains(p.command, "--print") && !strings.Contains(p.command, "--compare"), "dpkg")
	case "apk", "opkg", "pkg", "pkg-static":
		return when(smallVerb.MatchString(p.command), name)
	case "pacman":
		return when(pacmanVerb.MatchString(p.command), "pacman")
	case "installer":
		m := pkgFile.FindStringSubmatch(p.command)
		if m == nil {
			return when(strings.Contains(p.command, "-pkg"), "Installationsprogramm")
		}
		file := path.Base(strings.Trim(m[1], `" `))
		return or(strings.TrimSuffix(file, path.Ext(file)), "Installationsprogramm")
	case "softwareupdate":
		return when(softwareUpdate.MatchString(p.command), "Softwareupdate von macOS")
	case "ruby", "bash", "brew":
		return when(brewVerb.MatchString(p.command), "Homebrew")
	}
	if strings.HasPrefix(name, "python") && dnfScript.MatchString(p.command) {
		return when(linuxVerb.MatchString(p.command), "dnf")
	}
	return ""
}
