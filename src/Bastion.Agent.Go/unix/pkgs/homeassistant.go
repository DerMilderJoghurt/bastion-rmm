//go:build unix

package pkgs

import (
	"context"

	"bastion-agent/logs"
	"bastion-agent/unix/ha"
)

// Home Assistant: Core, Supervisor, Betriebssystem und Apps. Eingespielt wird alles vom Supervisor, der Agent stößt es an und wartet.

func homeAssistantStore() *source {
	run := func(verb string, work func(context.Context, string, ha.Note) error) func(string) Command {
		return func(name string) Command {
			// So hieße der Befehl in der Konsole von Home Assistant.
			c := Command{Tool: "ha", Args: []string{"apps", verb, name}}
			if ha.Title(name) != "" {
				c.Args = []string{name, verb}
			}
			c.do = func(ctx context.Context, write func(string)) (int, string) {
				if err := work(ctx, name, func(text string) { write(text + "\n") }); err != nil {
					write(err.Error() + "\n")
					return 1, err.Error()
				}
				return 0, ""
			}
			return c
		}
	}
	return &source{id: "homeassistant", listed: "homeassistant", keep: func(name string) bool { return ha.Title(name) != "" || name == ha.Self() },
		verbs: map[string]func(string) Command{"upgrade": run("update", ha.Upgrade), "uninstall": run("uninstall", func(ctx context.Context, name string, _ ha.Note) error { return ha.Uninstall(ctx, name) })},
		scan: func(ctx context.Context, asked bool) ([]App, error) {
			ha.Forget()
			if asked {
				// Scheitert das, gilt, was Home Assistant zuletzt selbst gefunden hat.
				if err := ha.Search(ctx); err != nil {
					logs.Info("Updates", "Home Assistant hat nicht neu gesucht: %v", err)
				}
			}
			found, err := ha.Updates()
			if err != nil {
				return nil, err
			}
			list := []App{}
			for _, u := range found {
				list = append(list, App{Id: u.ID, Name: u.Title, Version: u.From, Available: &u.To, Source: "homeassistant", Reboot: u.Restart})
			}
			return list, nil
		}}
}
