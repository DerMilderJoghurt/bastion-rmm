//go:build unix

package pkgs

import (
	"context"
	"os"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// Die OPNsense aktualisiert sich nur im Ganzen: Pakete, Grundsystem und Kern gehören zusammen. Der Agent stößt dasselbe an wie der Knopf in ihrer
// Oberfläche und liest mit, was sie dabei schreibt. Danach startet sie, wenn nötig, von selbst neu. Installieren lassen sich nur ihre Plugins.

const (
	opnMajor = "major" // Kennung der nächsten Hauptversion
	opnTool  = "/usr/local/sbin/configctl"
	opnLog   = "/tmp/pkg_upgrade.progress"
)

func opnsenseStore() *source {
	run := func(op string) func(string) Command {
		return func(name string) Command {
			c := Command{File: opnTool, Args: []string{"firmware", op}, Tool: "configctl"}
			if op == "install" || op == "remove" {
				c.Args = append(c.Args, name)
			} else if name == opnMajor {
				c.Args[1] = "upgrade"
			}
			c.do = func(ctx context.Context, write func(string)) (int, string) { return opnRun(ctx, c, name, write) }
			return c
		}
	}
	return &source{id: "opnsense", listed: "pkg", keep: func(name string) bool { return !strings.HasPrefix(name, "os-") },
		scan: func(context.Context, bool) ([]App, error) { return foundUpdates("opnsense") },
		search: func(ctx context.Context, q string) ([]App, error) {
			list, err := pkgSearch(ctx, "os-*"+strings.TrimPrefix(q, "os-")+"*")
			for i := range list {
				list[i].Source = "opnsense"
			}
			return list, err
		},
		verbs: map[string]func(string) Command{"install": run("install"), "upgrade": run("update"), "uninstall": run("remove")},
		apart: "opnsense:" + opnMajor, bundle: func(ids []string) []string {
			// Eine neue Hauptversion gibt es nur, wenn sie allein ausgewählt ist, nie nebenbei.
			if rest := slices.DeleteFunc(slices.Clone(ids), func(id string) bool { return id == "opnsense:"+opnMajor }); len(rest) > 0 {
				return rest[:1]
			}
			return ids
		},
		busy: func(ctx context.Context) string {
			if _, out := sys.Stdout(ctx, 20*time.Second, opnTool, "firmware", "running"); strings.TrimSpace(out) == "busy" {
				return "Firmware der OPNsense"
			}
			return ""
		}}
}

var opnRequest = regexp.MustCompile(`^\*{3}GOT REQUEST TO [A-Z ]+\*{3}`)

// opnRun startet den Auftrag. Er läuft bei der OPNsense selbst weiter, auch wenn der Agent dabei endet.
func opnRun(ctx context.Context, c Command, name string, write func(string)) (int, string) {
	all := sys.NewOutput(reportOutput)
	say := func(text string) { all.Add(text); write(text) }
	fail := func(text string) (int, string) { say(text + "\n"); return 1, all.String() }
	if small().busy(ctx) != "" {
		return fail("Auf der OPNsense läuft schon ein Auftrag an der Firmware.")
	}
	// Was vom letzten Mal noch dasteht, darf nicht als Antwort gelten. Die Datei selbst bleibt, die OPNsense nutzt sie auch als Sperre.
	_ = os.Truncate(opnLog, 0)
	if c.Args[1] == "update" || c.Args[1] == "upgrade" {
		sys.Run(ctx, 20*time.Second, opnTool, "firmware", "flush")
	}
	if code, out := sys.Run(ctx, time.Minute, c.File, c.Args...); code != 0 || strings.Contains(out, "rror") {
		return fail("Die OPNsense nimmt den Auftrag nicht an: " + sys.LastLine(out))
	}
	seen, quiet := 0, 0
	for begun := time.Now(); ; {
		if sleep(ctx, time.Second); ctx.Err() != nil {
			return -1, all.String()
		}
		text := sys.File(opnLog)
		started := opnRequest.MatchString(text)
		if !started {
			if time.Since(begun) > time.Minute {
				return fail("Die OPNsense hat mit dem Auftrag nicht begonnen.")
			}
			continue
		}
		if len(text) > seen {
			say(text[seen:])
			seen, quiet = len(text), 0
		} else {
			quiet++
		}
		switch {
		case strings.Contains(text, "***REBOOT***"):
			say("\n[hinweis] Die Firewall startet jetzt neu.\n")
			return opnResult(ctx, c, name, text, all, say)
		case strings.Contains(text, "***DONE***"):
			return opnResult(ctx, c, name, text, all, say)
		case quiet > 0 && quiet%30 == 0 && small().busy(ctx) == "":
			return fail("Die OPNsense hat den Auftrag abgebrochen.")
		case time.Since(begun) > 2*time.Hour:
			return fail("Die OPNsense ist nach zwei Stunden nicht fertig geworden.")
		}
	}
}

// opnResult: Die OPNsense meldet immer „fertig“. Ob es geklappt hat, steht nur in der Ausgabe und in der Liste der Pakete.
func opnResult(ctx context.Context, c Command, name, text string, all *sys.Output, say func(string)) (int, string) {
	problem := opnProblem(text)
	if problem == "" && (c.Args[1] == "install" || c.Args[1] == "remove") {
		if _, there := pkgInstalled(ctx)[name]; there != (c.Args[1] == "install") {
			problem = "Das Plugin ist danach " + map[bool]string{true: "noch installiert.", false: "nicht installiert."}[there]
		}
	}
	if problem != "" {
		say("\n" + problem + "\n")
		return 1, all.String()
	}
	return 0, all.String()
}

func opnProblem(text string) string {
	switch {
	case strings.Contains(text, "Installation out of date"):
		return "Die OPNsense ist nicht auf dem neuesten Stand. Vor einem neuen Plugin braucht sie erst ihre Updates."
	case strings.Contains(text, "Partial update failure detected"):
		return "Das Update ist nur zum Teil gelungen. Bitte noch einmal starten."
	case strings.Contains(text, "The upgrade was aborted due to an error"):
		return "Die OPNsense hat das Upgrade abgebrochen."
	}
	return ""
}
