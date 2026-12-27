package main

import (
	"context"
	"os"
	"slices"
	"strings"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/ha"
	"bastion-agent/unix/homeassistant"
	"bastion-agent/unix/sys"
)

// Home Assistant OS: Der Agent läuft als App in einem Container und fragt für alles, was das Gerät angeht, den Supervisor.

func onHomeAssistant() bool { return sys.HomeAssistant() }

const haSource = "homeassistant"

// haMissing nennt Aufträge, die im Container zwar gingen, aber nur diesen beträfen.
func haMissing(kind string) bool {
	switch kind {
	case "computername", "message", "proc.kill", "roles.list", "script.run", "timezone", "users.list":
		return true
	}
	return slices.ContainsFunc([]string{"docker.", "pve.", "fw.", "firewall.", "vm.", "users.", "user.", "group.", "dev.", "power.", "ps."}, func(p string) bool { return strings.HasPrefix(kind, p) })
}

// ---- Angaben zum Gerät ----

func haHost() string { return ha.HostName() }

func haVersion() string {
	return tool.FirstOf(ha.Info("/os/info").Get("version").Text(), ha.Info("/core/info").Get("version").Text())
}

func haDescription() string {
	if v := ha.Info("/os/info").Get("version").Text(); v != "" {
		return ha.Title(ha.System) + " " + v
	}
	return tool.FirstOf(ha.Info("/info").Get("operating_system").Text(), "Home Assistant")
}

func haReboot() (*bool, []string) {
	if v := ha.Info("/os/info").Get("version_pending").Text(); v != "" {
		return tool.Ptr(true), []string{ha.Title(ha.System) + " " + v}
	}
	for _, i := range ha.Info("/resolution/info").Get("issues").Items() {
		if i.Get("type").Text() == "reboot_required" {
			return tool.Ptr(true), []string{"Home Assistant"}
		}
	}
	return tool.Ptr(false), nil
}

// haInternal: Netze, die nur die Container untereinander verbinden.
func haInternal(name string) bool {
	return name == "hassio" || name == "docker0" || strings.HasPrefix(name, "veth")
}

// haNameservers: Im Container steht nur der DNS-Server von Home Assistant, die des Netzes kennt der Supervisor.
func haNameservers() []string {
	list := []string{}
	interfaces := ha.Info("/network/info").Get("interfaces").Items()
	for _, primary := range []bool{true, false} {
		for _, i := range interfaces {
			if i.Get("primary").Bool() != primary || !i.Get("enabled").Bool() {
				continue
			}
			for _, kind := range []string{"ipv4", "ipv6"} {
				for _, s := range i.Get(kind, "nameservers").Items() {
					if s := s.Text(); s != "" && !slices.Contains(list, s) && len(list) < 16 {
						list = append(list, s)
					}
				}
			}
		}
	}
	return list
}

// Die Ordner, die Home Assistant einer App freigibt.
var haFolderNames = [][2]string{{"/homeassistant", "Konfiguration von Home Assistant"}, {"/app_configs", "Konfiguration der Apps"}, {"/local_apps", "Eigene Apps"}, {"/backup", "Sicherungen"},
	{"/media", "Medien"}, {"/share", "Gemeinsame Dateien"}, {"/ssl", "Zertifikate"}}

func haFolders() []drive {
	list := []drive{}
	for _, f := range haFolderNames {
		if tool.IsDir(f[0]) {
			list = append(list, drive{Name: f[0], Label: tool.Ptr(f[1])})
		}
	}
	return append(list, drive{Name: "/", Label: tool.Ptr("Container der App")})
}

func haHome() string { return haFolders()[0].Name }

// ---- Dienste: Core und die Apps ----

func haServices() ([]service, error) {
	apps, err := ha.Apps()
	if err != nil {
		return nil, err
	}
	core := service{Name: ha.Core, DisplayName: ha.Title(ha.Core), Status: "unknown", StartType: "auto"}
	if info, err := ha.State("/core/info"); err == nil && info.Has("boot") && !info.Get("boot").Bool() {
		core.StartType = "manual"
	}
	if load := homeassistant.Usage(); load != nil {
		core.Status = "stopped"
		if _, ok := load[ha.Core]; ok {
			core.Status = "running"
		}
	}
	list := []service{core}
	states := map[string]string{"started": "running", "startup": "starting", "stopping": "stopping", "stopped": "stopped", "error": "failed"}
	for _, a := range apps {
		s := service{Name: a.Slug, DisplayName: a.Name, Status: tool.FirstOf(states[a.State], "unknown"), StartType: "manual", Description: tool.Optional(tool.Clip(a.Description, 500))}
		if a.Auto {
			s.StartType = "auto"
		}
		list = append(list, s)
	}
	return list, nil
}

func haStartType(name, kind string) feature.Result {
	path, ok := homeassistant.Path(name, "options")
	if !ok {
		return feature.Failed("Ungültiger Dienstname.")
	}
	var boot any = kind
	if name == ha.Core {
		boot = kind == "auto"
	}
	ctx, stop := context.WithTimeout(context.Background(), 30*time.Second)
	defer stop()
	defer ha.Forget()
	title := homeassistant.Title(name)
	if _, err := ha.Post(ctx, path, map[string]any{"boot": boot}); err != nil {
		return feature.Failed("Starttyp von „" + title + "“ nicht geändert: " + err.Error())
	}
	return feature.Done("Starttyp von „" + title + "“ geändert.")
}

// ---- Programme ----

func haSoftware() []software {
	list := []software{}
	for _, id := range []string{ha.Core, ha.Supervisor, ha.System} {
		if v := ha.Info("/" + id + "/info").Get("version").Text(); v != "" {
			list = append(list, packageRow(haSource, id, ha.Title(id), v, "Home Assistant"))
		}
	}
	apps, err := ha.Apps()
	if err != nil {
		logs.Warn("Inventar", "Apps nicht lesbar: %v", err)
		return nil
	}
	sources := ha.Repositories()
	for _, a := range apps {
		row := packageRow(haSource, a.Slug, a.Name, a.Version, tool.FirstOf(sources[a.Repository], a.Repository))
		row.CanUninstall = !a.Own
		list = append(list, row)
	}
	return list
}

// ---- Auslastung ----

func haProcesses() []process {
	list := []process{}
	names := map[string]string{ha.Core: ha.Title(ha.Core), ha.Supervisor: ha.Title(ha.Supervisor)}
	if apps, err := ha.Apps(); err == nil {
		for _, a := range apps {
			names[a.Slug] = a.Name
		}
	}
	for id, load := range homeassistant.Usage() {
		kind := "App"
		if ha.Title(id) != "" {
			kind = "System"
		}
		list = append(list, process{Name: tool.FirstOf(names[id], id), CPU: round1(load.CPU), Memory: load.Memory, User: &kind})
	}
	slices.SortFunc(list, func(a, b process) int {
		if a.CPU != b.CPU {
			return map[bool]int{true: -1, false: 1}[a.CPU > b.CPU]
		}
		return int(b.Memory>>10) - int(a.Memory>>10)
	})
	return list
}

// ---- Neustart, Herunterfahren und Entfernen ----

func haPower(kind string) error {
	ctx, stop := context.WithTimeout(context.Background(), 5*time.Minute)
	defer stop()
	_, err := ha.Post(ctx, map[string]string{"restart": "/host/reboot", "shutdown": "/host/shutdown"}[kind], nil)
	if err != nil && !ha.Refused(err) {
		return nil // Der Supervisor ist schon weg, genau das war gewollt.
	}
	return err
}

// haShutdown: Endet die App, weil das ganze Gerät herunterfährt, weiß es der Supervisor. Ob es danach wieder startet, sagt er nicht. Ausgeschaltet
// wird so ein Gerät selten, gemeldet wird deshalb ein Neustart.
func haShutdown() string {
	ctx, stop := context.WithTimeout(context.Background(), 3*time.Second)
	defer stop()
	info, err := ha.Get(ctx, "/info")
	if err == nil && slices.Contains([]string{"shutdown", "stopping"}, info.Get("state").Text()) {
		return "restart"
	}
	return ""
}

// haRemove entfernt die App. Der Supervisor beendet dabei auch diesen Container.
func haRemove(c *config) error {
	if err := os.Remove(c.path("state.json")); err != nil {
		return err
	}
	go func() {
		time.Sleep(2 * time.Second) // erst die Antwort an den Server hinausgehen lassen
		ctx, stop := context.WithTimeout(context.Background(), 5*time.Minute)
		defer stop()
		if _, err := ha.Post(ctx, "/addons/self/uninstall", map[string]any{"remove_config": false}); ha.Refused(err) {
			logs.Error("Agent", "Home Assistant hat die App nicht entfernt: %v", err)
		}
	}()
	return nil
}
