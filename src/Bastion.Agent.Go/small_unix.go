package main

import (
	"context"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
)

// Was die Paketverwaltung vom Kern braucht. Auf kleinen Systemen führt er die Liste der Programme und sucht auf FreeBSD und OPNsense nach Updates.

func init() {
	pkgs.AgentVersion = func() string { return version }
	// Ein Austausch des Agents darf keine Installation abbrechen.
	feature.OnBeforeUpdate(func(ctx context.Context) (func(), bool) {
		limit := 15 * time.Minute
		if end, ok := ctx.Deadline(); ok {
			limit = time.Until(end)
		}
		return pkgs.Updates.Release, pkgs.Updates.Hold(ctx, limit)
	})
	sys.Trace = func(text string) { logs.Debug("Programme", "%s", text) }
	if !pkgs.Small() {
		return
	}
	pkgs.Reboot = func() (bool, []string) {
		pending, reasons := rebootPending()
		return pending != nil && *pending, reasons
	}
	pkgs.Listed = func() map[string]string {
		found := map[string]string{}
		for _, s := range collectSoftware() {
			if s.Version != nil {
				found[s.Name] = *s.Version
			}
		}
		return found
	}
	pkgs.FindUpdates = func() ([]pkgs.App, error) {
		found, err := pkgUpdates.now()
		if err != nil {
			return nil, err
		}
		list := []pkgs.App{}
		if found.major != "" {
			list = append(list, pkgs.App{Id: "major", Name: "Neue Hauptversion " + found.major, Version: opnsenseProduct().Version, Available: tool.Ptr(found.major), Reboot: true})
		}
		for _, u := range found.packages {
			set := system() == "opnsense" && isBaseSet(u.name)
			name := u.name
			if set {
				name = map[string]string{"base": "Grundsystem (base)", "kernel": "Kern (kernel)"}[u.name]
			}
			list = append(list, pkgs.App{Id: u.name, Name: name, Version: u.from, Available: tool.Ptr(u.to), Reboot: set})
		}
		return list, nil
	}
}

// now sucht gleich und merkt sich das Ergebnis auch für die Übersicht der Firewall.
func (c *pkgChecker) now() (*pkgFindings, error) {
	found, err := findPkgUpdates()
	c.Lock()
	defer c.Unlock()
	if c.tried, c.err = time.Now(), err; err == nil {
		c.found = found
	}
	return found, err
}
