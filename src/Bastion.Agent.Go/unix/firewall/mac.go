//go:build unix

package firewall

import (
	"context"
	"errors"
	"os"
	"path/filepath"
	"regexp"
	"strings"

	"bastion-agent/unix/sys"
)

const macCommand = "/usr/libexec/ApplicationFirewall/socketfilterfw"

// mac ist die Firewall des Macs. Sie prüft nur eingehende Verbindungen und unterscheidet nach Programmen, nicht nach Ports.
type mac struct{}

func (mac) read(ctx context.Context) (*State, error) {
	state, err := tool(ctx, macCommand, "--getglobalstate")
	if err != nil {
		return nil, err
	}
	apps, err := tool(ctx, macCommand, "--listapps")
	own, _ := os.Executable()
	return parseMac(state, apps, own), err
}

var (
	macLevel = regexp.MustCompile(`State\s*=\s*(\d)`)
	macApp   = regexp.MustCompile(`(?im)^\s*\d+\s*:\s*(/.+?)\s*\n\s*\(\s*(Allow|Block)`)
)

func parseMac(state, apps, own string) *State {
	level := sys.Find(macLevel, state)
	if level == "" && strings.Contains(strings.ToLower(state), "enabled") {
		level = "1"
	}
	p := Profile{Key: "all", Enabled: level != "" && level != "0", Inbound: "block", Outbound: "allow", Active: true}
	if level == "2" {
		p.Inbound = "all"
	}
	s := &State{Kind: "mac", Profiles: []Profile{p}, Rules: []Rule{}}
	for _, m := range macApp.FindAllStringSubmatch(apps, -1) {
		name := filepath.Base(m[1])
		s.Rules = append(s.Rules, Rule{Id: m[1], Name: strings.TrimSuffix(name, filepath.Ext(name)), In: true, Allow: strings.EqualFold(m[2], "Allow"), Enabled: true, Program: m[1], Locked: m[1] == own})
	}
	return s
}

func (mac) turn(ctx context.Context, on bool) error {
	return do(ctx, macCommand, "--setglobalstate", map[bool]string{true: "on", false: "off"}[on])
}

func (mac) enable(context.Context, *Rule, bool) error {
	return errors.New("Der Mac kann Regeln nur löschen, nicht ausschalten.")
}

func (m mac) edit(ctx context.Context, old *Rule, i *Input) error {
	i.Program = old.Program
	return m.add(ctx, i, nil)
}

func (mac) remove(ctx context.Context, r *Rule) error { return do(ctx, macCommand, "--remove", r.Id) }

func (mac) add(ctx context.Context, i *Input, _ *State) error {
	if i.Program == "" {
		return errors.New("Bitte den ganzen Pfad des Programms angeben.")
	}
	if !sys.Exists(i.Program) {
		return errors.New("Dieses Programm gibt es auf dem Gerät nicht.")
	}
	if err := do(ctx, macCommand, "--add", i.Program); err != nil {
		return err
	}
	option := "--blockapp"
	if i.Allow {
		option = "--unblockapp"
	}
	return do(ctx, macCommand, option, i.Program)
}

// Der Agent baut seine Verbindung selbst auf, die Firewall des Macs hält ihn nie auf. Zurückzunehmen ist nur ein halber Versuch.
func (mac) backup(context.Context) (func(context.Context) error, error) {
	return func(context.Context) error { return nil }, nil
}
