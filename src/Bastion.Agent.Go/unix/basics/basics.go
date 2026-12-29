//go:build unix

// Package basics enthält kleine Aufträge rund um das Gerät: Computername, Zeitzone, die Konsole von Proxmox-VMs und Skripte für eigene Felder.
package basics

import (
	"context"
	"encoding/json"
	"path/filepath"
	"regexp"
	"strings"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

func init() {
	parts.Actions(sys.Actions{
		"timezone":        timeZone,
		"computername":    computerName,
		"script.run":      runCommand,
		"condition.paths": pathFacts,
		"roles.list": func(context.Context, sys.Request) sys.Result {
			return sys.Fail("Rollen und Features gibt es nur unter Windows Server.")
		},
	})
	feature.RegisterChannel("console", console)
	feature.OnConnected(commands.send)
	feature.RegisterMessage("RunFieldScripts", func(ctx context.Context, h feature.Host, args []json.RawMessage) {
		var run string
		var scripts []script
		if len(args) < 2 || sys.Unmarshal(args[0], &run) != nil || sys.Unmarshal(args[1], &scripts) != nil {
			logs.Warn("Skripte", "Skripte für eigene Felder nicht lesbar")
			return
		}
		results := runScripts(ctx, scripts)
		if err := h.Invoke(nil, "ReportFieldScripts", run, results); err != nil {
			logs.Warn("Skripte", "Skripte für eigene Felder nicht gemeldet: %v", err)
		}
	})
}

var zoneName = regexp.MustCompile(`^[A-Za-z0-9/_+-]{1,64}$`)

func timeZone(ctx context.Context, r sys.Request) sys.Result {
	zone := r.Args["timezone"]
	if !zoneName.MatchString(zone) {
		return sys.Fail("Ungültige Zeitzone.")
	}
	command := []string{"/usr/bin/timedatectl", "set-timezone", zone}
	if sys.Mac {
		command = []string{"/usr/sbin/systemsetup", "-settimezone", zone}
	}
	if !sys.IsFile(command[0]) {
		return sys.Fail("Fehlgeschlagen: " + filepath.Base(command[0]) + " fehlt auf dem Gerät.")
	}
	if code, out := sys.Run(ctx, 30*time.Second, command[0], command[1:]...); code != 0 {
		return sys.Fail("Fehlgeschlagen: " + strings.TrimSpace(out))
	}
	return sys.Ok("Zeitzone ist jetzt " + zone + ".")
}
