//go:build unix

package pkgs

import (
	"cmp"
	"context"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/report"
	"bastion-agent/unix/sys"
)

// AgentVersion trägt der Kern beim Start ein, für die eigene Zeile in der Software-Liste.
var AgentVersion = func() string { return "" }

const maxRemovals = 40

// Installed sind alle Programme: unter Linux dpkg oder rpm samt Flatpak und Snap, auf dem Mac Apps und Homebrew.
func Installed(ctx context.Context) []Software {
	var list []Software
	if sys.Mac {
		list = macSoftware()
	} else {
		list = append(linuxSoftware(ctx), flatpakList(ctx)...)
		list = append(list, snapList(ctx)...)
	}
	own := Software{Id: "agent|bastion", Name: "Bastion RMM Agent", Version: sys.Str(AgentVersion()), Publisher: sys.Ptr("Bastion RMM"), Source: "agent", Scope: "machine"}
	if exe, err := os.Executable(); err == nil {
		dir := filepath.Dir(exe)
		own.Location, own.Installed = &dir, created(dir)
	}
	return append(list, own)
}

func linuxSoftware(ctx context.Context) []Software {
	kernel := strings.TrimSpace(sys.File("/proc/sys/kernel/osrelease"))
	out := sys.Read(ctx, 30*time.Second, "dpkg-query", "-W", `-f=${Package}\t${Version}\t${Maintainer}\t${Installed-Size}\t${db:Status-Abbrev}\t${source:Package}\t${source:Version}\t${binary:Summary}\t${Essential}\n`)
	list := parseDpkg(out, kernel, sys.IsFile("/usr/bin/apt-get"))
	if len(list) == 0 {
		out = sys.Read(ctx, 30*time.Second, "rpm", "-qa", "--qf", `%{NAME}\t%{VERSION}-%{RELEASE}\t%{VENDOR}\t%{SIZE}\t%{SOURCERPM}\t%{EPOCH}\t%{ARCH}\t%{SUMMARY}\n`)
		m := main()
		list = parseRpm(out, kernel, m == "dnf" || m == "zypper")
	}
	slices.SortStableFunc(list, func(a, b Software) int { return cmp.Compare(a.Name, b.Name) })
	return list
}

func parseDpkg(output, kernel string, removable bool) []Software {
	var list []Software
	for _, line := range sys.Lines(output) {
		f := strings.Split(line, "\t")
		if len(f) < 5 || !strings.HasPrefix(f[4], "ii") {
			continue
		}
		maintainer, _, _ := strings.Cut(f[2], "<")
		s := Software{Id: "dpkg|" + f[0], Name: f[0], Version: &f[1], Publisher: sys.Str(maintainer), Source: "dpkg", Scope: "machine", CanUninstall: removable && at(f, 8) != "yes", SourceVersion: sys.Str(at(f, 6)), Detail: sys.Str(at(f, 7))}
		if kb, ok := sys.Int(f[3]); ok {
			s.SizeBytes = sys.Ptr(kb * 1024)
		}
		if len(f) > 5 {
			if s.FromSource = &f[5]; idleKernel(f[0], f[5], kernel) {
				s.FromSource = sys.Ptr("-")
			}
		}
		list = append(list, s)
	}
	return list
}

func parseRpm(output, kernel string, removable bool) []Software {
	var list []Software
	for _, line := range sys.Lines(output) {
		f := strings.Split(line, "\t")
		if len(f) < 4 {
			continue
		}
		s := Software{Id: "rpm|" + f[0], Name: f[0], Version: &f[1], Source: "rpm", Scope: "machine", CanUninstall: removable && f[0] != "gpg-pubkey", Detail: sys.Str(at(f, 7))}
		if f[2] != "(none)" {
			s.Publisher = &f[2]
		}
		if size, ok := sys.Int(f[3]); ok {
			s.SizeBytes = &size
		}
		if len(f) > 5 {
			epoch := f[5]
			if epoch == "(none)" || epoch == "" {
				epoch = "0"
			}
			s.SourceVersion = sys.Ptr(epoch + ":" + f[1])
		}
		if len(f) > 6 {
			if strings.HasPrefix(f[0], "kernel") && !runningRpm(f[0], f[1]+"."+f[6], kernel) {
				s.FromSource = sys.Ptr("-")
			} else {
				s.FromSource = sourceOfRpm(f[4])
			}
		}
		list = append(list, s)
	}
	return list
}

func runningRpm(name, version, kernel string) bool {
	switch name {
	case "kernel", "kernel-core", "kernel-default":
		return true
	case "kernel-modules", "kernel-modules-core":
		return strings.HasPrefix(kernel, version)
	}
	return false
}

var kernelPackage = regexp.MustCompile(`^linux-(image|headers|modules|libc-dev|tools|kbuild|compiler|hwe|aws|azure|gcp|oracle|generic|virtual|source|doc|cloud-tools|buildinfo|base)\b`)

// Alte Kernel bleiben installiert, laufen aber nicht. Für Schwachstellen zählt nur der laufende, und von dessen Paketen
// nur das eigentliche Abbild.
func idleKernel(name, source, running string) bool {
	return (source == "linux" || strings.HasPrefix(source, "linux-")) && kernelPackage.MatchString(name) && name != "linux-image-"+running && name != "linux-image-unsigned-"+running
}

// openssl-3.2.2-6.el9.src.rpm wird zu openssl.
func sourceOfRpm(file string) *string {
	parts := strings.Split(file, "-")
	if len(parts) < 3 {
		return nil
	}
	return sys.Ptr(strings.Join(parts[:len(parts)-2], "-"))
}

// SoftwareAction antwortet auf sw.list.
func SoftwareAction(ctx context.Context, _ sys.Request) sys.Result {
	list := Installed(ctx)
	return sys.Data(fmt.Sprintf("%d Anwendungen", len(list)), list)
}

// splitSoftware zerlegt „dpkg|curl“, „rpm|curl“, „flatpak|org.example.App@max“ oder „snap|firefox“; shown ist der Name für Meldungen.
func splitSoftware(args sys.Args) (source, name, manager, shown string) {
	if s := small(); s != nil {
		// Die Liste kommt vom Kern, dort trennt ein Doppelpunkt.
		if source, name, _ = strings.Cut(args["id"], ":"); source != cmp.Or(s.listed, s.id) || !ValidName(name) {
			return "", "", "", ""
		}
		return source, name, s.id, name
	}
	source, name, _ = strings.Cut(args["id"], "|")
	switch source {
	case "dpkg":
		manager = "apt"
	case "rpm":
		manager = main()
	case "flatpak", "snap":
		manager = source
	default:
		return "", "", "", ""
	}
	if !ValidName(name) {
		return "", "", "", ""
	}
	shown = name
	if app, user := splitUser(name); source == "flatpak" && user != "" {
		shown = app + " (" + user + ")"
	}
	return source, name, manager, shown
}

// checkUninstall sagt, ob sich das Programm deinstallieren lässt: seinen Namen oder, warum nicht. Nimmt apt weitere Pakete mit, nennt die
// Antwort sie, und erst mit der bestätigten Liste in „with“ geht es weiter.
func checkUninstall(ctx context.Context, args sys.Args) (refusal *sys.Result, shown string) {
	no := func(text string) (*sys.Result, string) { return sys.Ptr(sys.Fail(text)), shown }
	if sys.Mac {
		return no("Deinstallieren geht hier nur unter Windows und Linux, auf dem Mac über „Software installieren“.")
	}
	source, name, manager, shown := splitSoftware(args)
	if name == "" {
		return no("Ungültige Anwendung.")
	}
	if s := small(); s != nil {
		return s.checkRemoval(ctx, name, args["with"]), shown
	}
	if manager == "apt" {
		code, plan := sys.Run(ctx, 30*time.Second, "/usr/bin/apt-get", "-s", "remove", "--", name)
		if code != 0 {
			return no("„" + name + "“ lässt sich nicht entfernen: " + sys.LastLine(plan))
		}
		if refusal := agree(name, slices.DeleteFunc(aptRemovals(plan), func(n string) bool { return n == name }), args["with"]); refusal != nil {
			return refusal, shown
		}
	} else if source == "rpm" {
		if code, needed := sys.Run(ctx, 30*time.Second, "/usr/bin/rpm", "-e", "--test", "--", name); code != 0 {
			lines := sys.Lines(needed)
			lines = lines[min(1, len(lines)):]
			lines = lines[:min(5, len(lines))]
			for i := range lines {
				lines[i] = strings.TrimSpace(lines[i])
			}
			return no("„" + name + "“ lässt sich nicht entfernen, andere Pakete brauchen es: " + strings.Join(lines, ", "))
		}
	}
	if _, err := command(ctx, manager, name, "uninstall", "", nil); err != nil {
		return no(err.Error())
	}
	return nil, shown
}

// Uninstall antwortet auf sw.uninstall. Was dagegen spricht, steht sofort in der Antwort, sonst reiht es den Auftrag ein.
func Uninstall(ctx context.Context, r sys.Request) sys.Result {
	refusal, shown := checkUninstall(ctx, r.Args)
	if refusal != nil {
		return *refusal
	}
	args := map[string]string{"id": r.Args["id"]}
	if with := r.Args["with"]; with != "" {
		args["with"] = with
	}
	return queued(Updates.installs.add(opRemove, shown, args))
}

// uninstall entfernt einen Eintrag aus dem Reiter „Software“ und meldet das Ergebnis.
func (q *jobs) uninstall(ctx context.Context, x *job) string {
	source, name, manager, shown := splitSoftware(x.args)
	tool, problem := or(source, "dpkg"), ""
	// Seit dem Einreihen kann sich etwas geändert haben, auch welche Pakete mit gehen.
	refusal, _ := checkUninstall(ctx, x.args)
	if refusal != nil {
		problem = refusal.Message
	} else if c, err := command(ctx, manager, name, "uninstall", "", nil); err != nil {
		problem = err.Error()
	} else {
		tool = c.Tool
		code, text, err := q.repeat(ctx, x, x.log.Line, func() (*int, string, string) {
			x.log.Line("[start] " + c.Display())
			exit, out := c.stream(ctx, 30*time.Minute, x.log.Add)
			x.log.Line(fmt.Sprintf("[ende] Exit-Code %d", exit))
			if exit == 0 {
				return &exit, "", out
			}
			return &exit, "Deinstallation von „" + shown + "“ fehlgeschlagen: " + or(sys.LastLine(out), fmt.Sprintf("Code %d", exit)), out
		})
		if x.ExitCode = code; err != nil {
			problem = err.Error()
		} else if problem = text; problem == "" {
			x.log.Line("[fertig] „" + shown + "“ deinstalliert.")
		}
	}
	report.Reports.Add(report.Run{Action: report.Uninstall, Key: x.args["id"], Title: or(shown, x.Name), Source: tool, Error: problem, Code: x.ExitCode, Output: x.log.String(), JobId: x.Id})
	return problem
}
