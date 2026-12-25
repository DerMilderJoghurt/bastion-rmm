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

// Uninstall entfernt „dpkg|curl“, „rpm|curl“, „flatpak|org.example.App@max“ oder „snap|firefox“. Nimmt apt dabei weitere
// Pakete mit, passiert zuerst nichts: Die Antwort nennt sie, und erst mit der bestätigten Liste in „with“ wird entfernt.
func Uninstall(ctx context.Context, r sys.Request) sys.Result {
	if sys.Mac {
		return sys.Fail("Deinstallieren geht hier nur unter Windows und Linux, auf dem Mac über „Software installieren“.")
	}
	source, name, _ := strings.Cut(r.Args["id"], "|")
	manager := source
	switch source {
	case "dpkg":
		manager = "apt"
	case "rpm":
		manager = main()
	case "flatpak", "snap":
	default:
		return sys.Fail("Ungültige Anwendung.")
	}
	if !ValidName(name) {
		return sys.Fail("Ungültige Anwendung.")
	}
	if manager == "apt" {
		code, plan := sys.Run(ctx, 30*time.Second, "/usr/bin/apt-get", "-s", "remove", "--", name)
		if code != 0 {
			return sys.Fail("„" + name + "“ lässt sich nicht entfernen: " + sys.LastLine(plan))
		}
		others := slices.DeleteFunc(aptRemovals(plan), func(n string) bool { return n == name })
		if len(others) > maxRemovals {
			return sys.Fail(fmt.Sprintf("Ohne „%s“ müssten %d weitere Pakete weg. So viel entfernt Bastion nicht auf einmal, bitte am Gerät erledigen.", name, len(others)))
		}
		agreed := strings.Split(r.Args["with"], ",")
		if slices.ContainsFunc(others, func(n string) bool { return !slices.Contains(agreed, n) }) {
			return sys.Result{Message: fmt.Sprintf("Dabei würden auch %d weitere Pakete entfernt: %s", len(others), strings.Join(others, ", ")), Output: sys.Ptr(strings.Join(others, ","))}
		}
	} else if source == "rpm" {
		if code, needed := sys.Run(ctx, 30*time.Second, "/usr/bin/rpm", "-e", "--test", "--", name); code != 0 {
			lines := sys.Lines(needed)
			lines = lines[min(1, len(lines)):]
			lines = lines[:min(5, len(lines))]
			for i := range lines {
				lines[i] = strings.TrimSpace(lines[i])
			}
			return sys.Fail("„" + name + "“ lässt sich nicht entfernen, andere Pakete brauchen es: " + strings.Join(lines, ", "))
		}
	}
	command, err := command(ctx, manager, name, "uninstall", "", nil)
	if err != nil {
		return sys.Fail(err.Error())
	}
	shown := name
	if source == "flatpak" {
		if app, user := splitUser(name); user != "" {
			shown = app + "“ für „" + user
		}
	}
	// Der Server wartet höchstens 45 Sekunden. Dauert es länger, läuft die Deinstallation im Hintergrund weiter.
	done := make(chan sys.Result, 1)
	go func() {
		code, out := command.run(30 * time.Minute).Run(context.WithoutCancel(ctx))
		problem := ""
		if code != 0 {
			problem = "Deinstallation von „" + shown + "“ fehlgeschlagen: " + or(sys.LastLine(out), fmt.Sprintf("Code %d", code))
		}
		job := sys.NewId()
		report.Reports.Add(report.Run{Action: report.Uninstall, Key: source + "|" + name, Title: name, Source: command.Tool, Error: problem, Code: &code, Output: out, JobId: job})
		if problem != "" {
			done <- sys.Result{Message: problem, Output: sys.Ptr(sys.ReportPrefix + job)}
			return
		}
		done <- sys.Ok("„" + shown + "“ deinstalliert.")
	}()
	select {
	case result := <-done:
		return result
	case <-time.After(25 * time.Second):
		return sys.Ok("Deinstallation von „" + shown + "“ läuft noch im Hintergrund. Bitte die Liste gleich neu laden.")
	}
}
