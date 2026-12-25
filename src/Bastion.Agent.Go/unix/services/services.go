//go:build unix

// Package services zeigt und steuert die Dienste von systemd und launchd, ändert ihren Starttyp und löscht eigene Dienste so, dass sie sich
// zurückholen lassen. Auf Systemen ohne systemd bleibt es beim Kern.
package services

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"path/filepath"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

// Service ist ein Dienst, wie ihn der Server kennt (ServiceDto).
type Service struct {
	Name        string  `json:"name"`
	DisplayName string  `json:"displayName"`
	Status      string  `json:"status"`    // running, stopped, starting, stopping, failed …
	StartType   string  `json:"startType"` // auto, manual, disabled
	Pid         int     `json:"pid"`
	Description *string `json:"description"`
	Own         bool    `json:"own,omitempty"` // gehört nicht zum Betriebssystem und lässt sich löschen
}

func init() {
	if !sys.Mac && (!sys.IsDir("/run/systemd/system") || sys.Appliance()) {
		return
	}
	parts.Section("services", "svc.list", func(ctx context.Context) (any, error) { return List(ctx), nil })
	parts.Health("failedServices", func(ctx context.Context) (any, error) {
		if sys.Mac {
			return nil, nil
		}
		return failed(sys.Read(ctx, toolLimit, "systemctl", "list-units", "--type=service", "--state=failed", "--plain", "--no-legend", "--no-pager")), nil
	})
	parts.Actions(sys.Actions{
		"svc.list": func(ctx context.Context, _ sys.Request) sys.Result {
			list := List(ctx)
			return sys.Data(fmt.Sprintf("%d Dienste", len(list)), list)
		},
		"svc.control": func(ctx context.Context, r sys.Request) sys.Result {
			return control(context.WithoutCancel(ctx), r.Args, r.User)
		},
	}, "svc.list")
}

const toolLimit = 15 * time.Second

func failed(output string) []string {
	list := []string{}
	for _, line := range sys.Lines(output) {
		if f := strings.Fields(line); len(f) > 0 && len(list) < 50 {
			list = append(list, strings.TrimSuffix(f[0], ".service"))
		}
	}
	return list
}

// List sind alle Dienste des Geräts.
func List(ctx context.Context) []Service {
	if sys.Mac {
		return listMac(ctx)
	}
	units := sys.Read(ctx, toolLimit, "systemctl", "list-units", "--type=service", "--all", "--no-legend", "--no-pager", "--plain")
	files := sys.Read(ctx, toolLimit, "systemctl", "list-unit-files", "--type=service", "--no-legend", "--no-pager", "--plain")
	list := parseUnits(units, files)
	for i, s := range list {
		list[i].Own = locked(unitFolder+"/"+s.Name) == ""
	}
	return list
}

func parseUnits(units, files string) []Service {
	start := map[string]string{}
	for _, line := range sys.Lines(files) {
		if f := strings.Fields(line); len(f) >= 2 && start[f[0]] == "" {
			start[f[0]] = f[1]
		}
	}
	startType := func(unit string) string {
		switch start[unit] {
		case "enabled", "enabled-runtime":
			return "auto"
		case "masked", "masked-runtime":
			return "disabled"
		}
		return "manual"
	}
	list, seen := []Service{}, map[string]bool{}
	for _, line := range sys.Lines(units) {
		f := strings.Fields(line)
		if len(f) < 4 || !strings.HasSuffix(f[0], ".service") || seen[f[0]] {
			continue
		}
		status := f[3]
		switch status {
		case "exited", "dead":
			status = "stopped"
		case "start", "start-pre", "start-post":
			status = "starting"
		case "stop", "stop-sigterm":
			status = "stopping"
		}
		seen[f[0]] = true
		list = append(list, Service{Name: f[0], DisplayName: cmp.Or(strings.Join(f[4:], " "), f[0]), Status: status, StartType: startType(f[0])})
	}
	for unit := range start {
		if !seen[unit] && !strings.Contains(unit, "@") {
			list = append(list, Service{Name: unit, DisplayName: unit, Status: "stopped", StartType: startType(unit)})
		}
	}
	slices.SortFunc(list, func(a, b Service) int { return cmp.Compare(a.Name, b.Name) })
	return list
}

// ---- Steuern ----

// protected: Den eigenen Dienst nicht über die Oberfläche stoppen, sonst ist das Gerät nicht mehr erreichbar.
func protected(name string) bool {
	name = strings.ToLower(strings.TrimSuffix(name, ".service"))
	return name == "bastionagent" || name == "bastion-agent" || name == "de.bastion-rmm.agent"
}

func control(ctx context.Context, args sys.Args, by string) sys.Result {
	name, op := strings.TrimSpace(args["name"]), args["op"]
	switch op {
	case "deleted":
		return deleted()
	case "restore":
		return restore(ctx, args["id"])
	}
	if name == "" || len(name) > 256 || name[0] == '-' || sys.HasControl(name) || strings.ContainsAny(name, "\"';&|`$") {
		return sys.Fail("Ungültiger Dienstname.")
	}
	switch op {
	case "starttype":
		return startType(ctx, name, args["type"])
	case "inspect":
		return sys.Data("", inspect(ctx, name))
	case "delete":
		return remove(ctx, name, by)
	case "stop", "restart":
		if protected(name) {
			return sys.Fail("Den Bastion-Agent selbst kann man hier nicht stoppen. Neustart geht über „Agent aktualisieren“ bzw. das Gerät.")
		}
	case "start":
	default:
		return sys.Fail("Unbekannte Aktion.")
	}
	return do(ctx, name, op)
}

var done = map[string]string{"start": "gestartet", "stop": "gestoppt", "restart": "neu gestartet"}

func do(ctx context.Context, name, op string) sys.Result {
	if sys.Mac {
		return doMac(ctx, name, op)
	}
	code, _, errText := sys.Command{File: "systemctl", Args: []string{op, name}, Timeout: time.Minute}.Split(ctx)
	switch {
	case code == -1 && errText == sys.Timeout:
		return sys.Fail("systemctl hat nicht rechtzeitig geantwortet.")
	case code != 0:
		return sys.Fail("systemctl " + op + " fehlgeschlagen: " + strings.TrimSpace(errText))
	}
	return sys.Ok("„" + name + "“ " + done[op] + ".")
}

func startType(ctx context.Context, name, kind string) sys.Result {
	switch {
	case protected(name):
		return sys.Fail("Der Starttyp des Bastion-Agents lässt sich hier nicht ändern, sonst wäre das Gerät nach einem Neustart nicht mehr erreichbar.")
	case sys.Mac:
		return startTypeMac(ctx, name, kind)
	case kind != "auto" && kind != "manual":
		return sys.Fail("Diesen Starttyp gibt es hier nicht.")
	}
	command, text := "enable", "eingeschaltet"
	if kind == "manual" {
		command, text = "disable", "ausgeschaltet"
	}
	if code, output := execute(ctx, "systemctl", command, name); code != 0 {
		return sys.Fail("Starttyp von „" + name + "“ nicht geändert: " + clip(output))
	}
	// systemctl meldet auch dann Erfolg, wenn die Unit gar keinen Autostart kennt (static).
	_, output := execute(ctx, "systemctl", "is-enabled", name)
	state, _, _ := strings.Cut(output, "\n")
	if (state == "enabled") != (kind == "auto") {
		return sys.Fail("Der Autostart von „" + name + "“ lässt sich nicht ändern (systemd meldet „" + state + "“).")
	}
	return sys.Ok("Autostart von „" + name + "“ " + text + ".")
}

func clip(s string) string {
	if r := []rune(s); len(r) > 300 {
		return string(r[:300])
	}
	return s
}

// execute wartet höchstens 30 Sekunden. Bei einem Fehler ist die Ausgabe der Grund.
func execute(ctx context.Context, file string, args ...string) (int, string) {
	code, out, errText := sys.Command{File: file, Args: args, Timeout: 30 * time.Second}.Split(ctx)
	name := filepath.Base(file)
	switch errText = strings.TrimSpace(errText); {
	case code == -1 && errText == sys.Timeout:
		return code, name + " hat nicht rechtzeitig geantwortet."
	case code == -1:
		return code, name + " ließ sich nicht starten."
	case code != 0 && errText != "":
		return code, errText
	}
	return code, strings.TrimSpace(out)
}

func must(code int, output string) error {
	if code != 0 {
		return errors.New(cmp.Or(clip(output), fmt.Sprintf("Fehler %d", code)))
	}
	return nil
}
