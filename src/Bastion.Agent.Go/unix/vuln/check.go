//go:build unix

package vuln

import (
	"context"
	"io/fs"
	"os"
	"regexp"
	"runtime"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// Zweite Prüfung zum Versionsvergleich des Servers: Ist ein betroffenes Programm wirklich da?

type request struct {
	Key, Kind, Name, Version string
	Path, Packages           *string
}

func (r request) packages() []string {
	if r.Packages != nil {
		return strings.Split(*r.Packages, " ")
	}
	return strings.Split(r.Name, " ")
}

type answer struct {
	Key   string   `json:"key"`
	State string   `json:"state"`
	Steps []string `json:"steps"`
}

const (
	confirmed = "confirmed" // ist da, die Version passt
	differs   = "differs"   // ist da, aber in einer anderen Version
	missing   = "missing"   // nur noch der Eintrag, nicht mehr das Programm
	unclear   = "unknown"
	limit     = 20 * time.Second
)

func check(ctx context.Context, items []request) []answer {
	var names []string
	for _, i := range items {
		if i.Kind == "package" {
			names = append(names, i.packages()...)
		}
	}
	installed := installedPackages(ctx, names)
	list := make([]answer, 0, len(items))
	for _, i := range items {
		a := answer{Key: i.Key, State: unclear, Steps: []string{}}
		switch i.Kind {
		case "package":
			a.State, a.Steps = checkPackage(ctx, i, installed)
		case "os":
			if sys.Mac {
				if _, v := sys.Stdout(ctx, limit, "sw_vers", "-productVersion"); strings.TrimSpace(v) != "" {
					v = strings.TrimSpace(v)
					a.State, a.Steps = differs, []string{"macOS meldet Version " + v}
					if v == i.Version {
						a.State = confirmed
					}
				}
			}
		case "portable", "setup":
			a.State, a.Steps = checkFile(i)
		default:
			if path := sys.Val(i.Path); sys.Mac && len(path) > 1 {
				a.State, a.Steps = checkApp(ctx, path, i.Version)
			}
		}
		list = append(list, a)
	}
	return list
}

func checkApp(ctx context.Context, path, version string) (string, []string) {
	if !sys.Exists(path) && !sys.IsDir(path) {
		return missing, []string{path + " gibt es nicht"}
	}
	steps := []string{path + " ist da"}
	if strings.HasSuffix(path, ".app") {
		if _, v := sys.Stdout(ctx, limit, "defaults", "read", path+"/Contents/Info", "CFBundleShortVersionString"); strings.TrimSpace(v) != "" {
			v = strings.TrimSpace(v)
			steps = append(steps, "Version im Programm: "+v)
			if same, known := sameVersion(v, version); known && !same {
				return differs, steps
			}
		}
	}
	return confirmed, steps
}

func checkFile(i request) (string, []string) {
	path := sys.Val(i.Path)
	info, err := os.Stat(path)
	if err != nil || !info.Mode().IsRegular() {
		return missing, []string{"Datei " + path + " gibt es nicht mehr"}
	}
	step, state := "Datei "+path+" ist da", confirmed
	if p := describe(path, func() (fs.FileInfo, error) { return info, nil }); p != nil {
		step += ", Version " + p.Version
		if same, known := sameVersion(p.Version, i.Version); known && !same {
			state = differs
		}
	}
	return state, []string{step, "Zuletzt geändert am " + info.ModTime().Format("02.01.2006")}
}

var digits = regexp.MustCompile(`\d+`)

// sameVersion: 24.08 und 24.8.0.0 sind dasselbe. Nicht bekannt heißt: anderes Schema, z. B. zählt die Datei 3.0 und der Eintrag 2024, dann sagt die
// Zahl nichts.
func sameVersion(file, expected string) (same, known bool) {
	split := func(v string) (list []int64) {
		for _, s := range digits.FindAllString(v, -1) {
			n, err := strconv.ParseInt(s, 10, 64)
			if err != nil {
				n = 0
			}
			list = append(list, n)
		}
		return
	}
	a, b := split(file), split(expected)
	if len(a) == 0 || len(b) == 0 || a[0] != b[0] {
		return false, false
	}
	short := min(len(a), len(b))
	for i := range short {
		if a[i] != b[i] {
			return false, true
		}
	}
	if short > 1 {
		return true, true
	}
	for _, n := range append(a[short:], b[short:]...) {
		if n != 0 {
			return false, true
		}
	}
	return true, true
}

// ---- Linux-Pakete ----

var packageName = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9.+_~-]*$`)

const dpkgInfo = "/var/lib/dpkg/info"

type installedPackage struct {
	there   bool
	version string
}

// installedPackages fragt Zustand und Version direkt in der Paketdatenbank ab.
func installedPackages(ctx context.Context, names []string) map[string]installedPackage {
	result, args := map[string]installedPackage{}, []string(nil)
	asked := map[string]bool{}
	for _, n := range names {
		if !asked[n] && packageName.MatchString(n) {
			asked[n], args = true, append(args, n)
		}
	}
	if len(args) == 0 {
		return result
	}
	program, query := "rpm", []string{"-q", "--qf", `%{NAME}\tinstalled\t%{EPOCHNUM}:%{VERSION}-%{RELEASE}\n`, "--"}
	if sys.IsDir(dpkgInfo) {
		program, query = "dpkg-query", []string{"-W", `-f=${Package}\t${db:Status-Status}\t${source:Version}\n`, "--"}
	}
	_, out := sys.Stdout(ctx, limit, program, append(query, args...)...)
	for _, line := range sys.Lines(out) {
		if f := strings.Split(line, "\t"); len(f) == 3 && !result[f[0]].there {
			result[f[0]] = installedPackage{strings.TrimSpace(f[1]) == "installed", f[2]}
		}
	}
	return result
}

func checkPackage(ctx context.Context, i request, installed map[string]installedPackage) (string, []string) {
	var steps []string
	present, state, file := 0, confirmed, ""
	for _, name := range i.packages() {
		p := installed[name]
		if !p.there {
			continue
		}
		present++
		// rpm nennt immer eine Epoche, der Server nur eine, die es wirklich gibt.
		equal := p.version == i.Version || p.version == "0:"+i.Version
		if !equal {
			state = differs
		}
		if len(steps) < 4 || !equal {
			steps = append(steps, "Paket "+name+" ist installiert, Version "+strings.TrimPrefix(p.version, "0:"))
		}
		if file == "" {
			file = fileOf(ctx, name)
		}
	}
	if present == 0 {
		return missing, []string{"Das Paket ist nicht mehr installiert"}
	}
	if present > 4 {
		steps = append(steps, strconv.Itoa(present)+" Pakete insgesamt")
	}
	if file != "" {
		steps = append(steps, "Datei "+file+" ist da")
	}
	return state, steps
}

// fileOf ist eine Datei des Pakets, die es wirklich gibt: am liebsten ein Programm oder eine Bibliothek.
func fileOf(ctx context.Context, name string) string {
	var list string
	if sys.IsDir(dpkgInfo) {
		arch := map[string]string{"arm": "armhf", "386": "i386"}[runtime.GOARCH]
		if arch == "" {
			arch = runtime.GOARCH
		}
		if list = sys.File(dpkgInfo + "/" + name + ".list"); list == "" {
			list = sys.File(dpkgInfo + "/" + name + ":" + arch + ".list")
		}
	} else {
		_, list = sys.Stdout(ctx, limit, "rpm", "-ql", "--", name)
	}
	tried := 0
	for _, f := range sys.Lines(list) {
		if !strings.Contains(f, "/bin/") && !strings.Contains(f, "/sbin/") && !strings.Contains(f, ".so") && !strings.HasPrefix(f, "/boot/vmlinuz") {
			continue
		}
		if info, err := os.Stat(f); err == nil && !info.IsDir() {
			return f
		}
		if tried++; tried == 20 {
			break
		}
	}
	return ""
}
