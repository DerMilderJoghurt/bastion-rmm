//go:build unix

// Package firewall zeigt und ändert die Firewall des Systems: ufw, firewalld oder die des Macs. Nach jeder Änderung baut der
// Agent eine neue Verbindung zum Server auf. Gelingt das nicht mehr, nimmt er die Änderung zurück, denn sonst wäre das Gerät
// nicht mehr erreichbar.
package firewall

import (
	"context"
	"errors"
	"fmt"
	"log/slog"
	"net/netip"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"
	"unicode"

	"bastion-agent/unix/sys"
)

type (
	// State ist FirewallDto. Was den Vorgabewert hat, fehlt im JSON.
	State struct {
		Kind     string    `json:"kind"`
		Profiles []Profile `json:"profiles"`
		Rules    []Rule    `json:"rules"`
		Scopes   []string  `json:"scopes,omitzero"`
		Note     string    `json:"note,omitempty"`
	}
	// Profile ist FirewallProfileDto. Unter Linux und auf dem Mac gibt es nur „all“.
	Profile struct {
		Key      string `json:"key"`
		Enabled  bool   `json:"enabled,omitempty"`
		Inbound  string `json:"inbound,omitempty"`
		Outbound string `json:"outbound,omitempty"`
		Active   bool   `json:"active,omitempty"`
	}
	// Rule ist FirewallRuleDto.
	Rule struct {
		Id         string   `json:"id"`
		Name       string   `json:"name"`
		In         bool     `json:"in,omitempty"`
		Allow      bool     `json:"allow,omitempty"`
		Enabled    bool     `json:"enabled,omitempty"`
		Scopes     []string `json:"scopes,omitzero"`
		Protocol   string   `json:"protocol,omitempty"`
		LocalPort  string   `json:"localPort,omitempty"`
		RemotePort string   `json:"remotePort,omitempty"`
		Remote     string   `json:"remote,omitempty"`
		Program    string   `json:"program,omitempty"`
		Locked     bool     `json:"locked,omitempty"`
		Extra      string   `json:"extra,omitempty"`
	}
	// Input ist eine neue oder geänderte Regel aus dem Dialog, geprüft. Port ist eingehend der am Gerät, ausgehend der der Gegenstelle.
	Input struct {
		Name      string
		In, Allow bool
		Scopes    []string // leer = alle
		Protocol  string   // TCP, UDP oder leer für jedes
		Port      []string
		Program   string
		Remote    []string
	}
)

// system ist eine Firewall. backup merkt sich den Stand und gibt zurück, was ihn wiederherstellt.
type system interface {
	read(ctx context.Context) (*State, error)
	turn(ctx context.Context, on bool) error
	enable(ctx context.Context, r *Rule, on bool) error
	add(ctx context.Context, i *Input, s *State) error
	edit(ctx context.Context, old *Rule, i *Input) error
	remove(ctx context.Context, r *Rule) error
	backup(ctx context.Context) (func(context.Context) error, error)
}

const (
	none       = "Auf diesem Gerät gibt es keine Firewall, die Bastion kennt."
	probeLimit = 12 * time.Second
)

// Probe baut eine neue Verbindung zum Server auf und nennt sonst den Grund. Setzt der Kern beim Start.
var Probe func(ctx context.Context) error

func current(ctx context.Context) (string, system) {
	hasUfw := sys.Linux && sys.IsFile(ufwCommand)
	switch {
	case sys.Mac && sys.IsFile(macCommand):
		return "mac", mac{}
	case sys.Linux && sys.IsFile(firewalldCommand) && (!hasUfw || firewalldRunning(ctx)):
		return "firewalld", firewalld{}
	case hasUfw:
		return "ufw", ufw{}
	}
	return "", nil
}

// Kind ist die Firewall dieses Geräts, leer = keine erkannt.
func Kind(ctx context.Context) string { kind, _ := current(ctx); return kind }

// Snapshot ist der Stand für das Inventar, leer ohne Firewall.
func Snapshot(ctx context.Context) (string, error) {
	_, f := current(ctx)
	if f == nil {
		return "", nil
	}
	s, err := f.read(ctx)
	if err != nil {
		return "", err
	}
	return sys.Packed(s), nil
}

// Actions sind die Aufträge dieses Pakets.
var Actions = sys.Actions{"fw.list": listAction, "fw.action": changeAction}

func listAction(ctx context.Context, _ sys.Request) sys.Result {
	_, f := current(ctx)
	if f == nil {
		return sys.Fail(none)
	}
	return answer(ctx, f, "")
}

func answer(ctx context.Context, f system, message string) sys.Result {
	s, err := f.read(ctx)
	if err != nil {
		return sys.Fail(err.Error())
	}
	if message == "" {
		message = fmt.Sprintf("%d Regeln", len(s.Rules))
	}
	return sys.Text(message, sys.Packed(s))
}

var one = make(chan struct{}, 1)

func changeAction(ctx context.Context, r sys.Request) sys.Result {
	_, f := current(ctx)
	if f == nil {
		return sys.Fail(none)
	}
	select {
	case one <- struct{}{}:
		defer func() { <-one }()
	case <-time.After(time.Second):
		return sys.Fail("An der Firewall läuft gerade schon eine Änderung.")
	}
	probe := func(ctx context.Context) error {
		if Probe == nil {
			return errors.New("der Agent kann das hier nicht prüfen")
		}
		ctx, cancel := context.WithTimeout(ctx, probeLimit)
		defer cancel()
		return Probe(ctx)
	}
	// Bricht der Auftrag ab, muss die Änderung trotzdem fertig geprüft oder zurückgenommen werden.
	ctx = context.WithoutCancel(ctx)
	done, err := change(ctx, f, r.Args, probe)
	if err != nil {
		return sys.Fail(err.Error())
	}
	slog.Info("Firewall: " + done)
	return answer(ctx, f, done)
}

func change(ctx context.Context, f system, args sys.Args, probe func(context.Context) error) (string, error) {
	state, err := f.read(ctx)
	if err != nil {
		return "", err
	}
	run, done, err := prepare(f, state, args)
	if err != nil {
		return "", err
	}
	if err = probe(ctx); err != nil {
		return "", fmt.Errorf("Nichts geändert: Eine neue Verbindung zum Server gelingt schon jetzt nicht (%w), Bastion könnte also nicht prüfen, ob das Gerät danach erreichbar bleibt.", err)
	}
	restore, err := f.backup(ctx)
	if err != nil {
		return "", err
	}
	back := func() string {
		if err := restore(ctx); err != nil {
			slog.Error("Firewall: Der alte Stand ließ sich nicht ganz wiederherstellen", "error", err)
			return " Der alte Stand ließ sich nicht ganz wiederherstellen: " + err.Error()
		}
		return ""
	}
	if err = run(ctx); err != nil {
		// Vielleicht ist schon ein Teil geändert.
		return "", errors.New(err.Error() + back())
	}
	if err = probe(ctx); err != nil {
		slog.Warn("Firewall: Änderung zurückgenommen, der Server war danach nicht erreichbar", "error", err)
		return "", errors.New("Zurückgenommen: Damit hätte der Agent den Server nicht mehr erreicht und das Gerät wäre in Bastion offline gegangen." + back())
	}
	return done, nil
}

func prepare(f system, state *State, args sys.Args) (run func(context.Context) error, done string, err error) {
	on := args["on"] == "1"
	word := map[bool]string{true: "eingeschaltet", false: "ausgeschaltet"}[on]
	var rule *Rule
	op := args["op"]
	switch op {
	case "rule", "delete", "edit":
		i := slices.IndexFunc(state.Rules, func(r Rule) bool { return r.Id == strings.TrimSpace(args["id"]) })
		if i < 0 {
			return nil, "", errors.New("Diese Regel gibt es am Gerät nicht mehr. Bitte neu abfragen.")
		}
		if rule = &state.Rules[i]; rule.Locked {
			return nil, "", errors.New("Diese Regel lässt sich hier nicht ändern.")
		}
	}
	switch op {
	case "profile":
		if !slices.ContainsFunc(state.Profiles, func(p Profile) bool { return p.Key == args["profile"] }) {
			return nil, "", errors.New("Dieses Profil gibt es nicht.")
		}
		return func(ctx context.Context) error { return f.turn(ctx, on) }, "Firewall " + word + ".", nil
	case "rule":
		return func(ctx context.Context) error { return f.enable(ctx, rule, on) }, fmt.Sprintf("Regel „%s“ %s.", rule.Name, word), nil
	case "delete":
		return func(ctx context.Context) error { return f.remove(ctx, rule) }, fmt.Sprintf("Regel „%s“ gelöscht.", rule.Name), nil
	case "add", "edit":
		input, err := parseInput(args, state, rule)
		if err != nil {
			return nil, "", err
		}
		if op == "add" {
			return func(ctx context.Context) error { return f.add(ctx, input, state) }, fmt.Sprintf("Regel „%s“ angelegt.", input.Name), nil
		}
		return func(ctx context.Context) error { return f.edit(ctx, rule, input) }, fmt.Sprintf("Regel „%s“ geändert.", input.Name), nil
	}
	return nil, "", errors.New("Unbekannte Aktion.")
}

// parseInput prüft die Angaben. Was in einer schon vorhandenen Regel steht, darf so bleiben, auch wenn es sich hier nicht neu eingeben ließe.
func parseInput(args sys.Args, state *State, old *Rule) (*Input, error) {
	if old == nil {
		old = &Rule{}
	}
	for key, max := range map[string]int{"name": 200, "program": 400, "scopes": 200, "protocol": 20, "port": 1000, "remote": 2000} {
		if v := strings.TrimSpace(args[key]); len([]rune(v)) > max || strings.ContainsFunc(v, unicode.IsControl) {
			return nil, errors.New("Eine Angabe ist zu lang oder enthält ungültige Zeichen.")
		}
	}
	text := func(key string) string { return strings.TrimSpace(args[key]) }
	i := &Input{Name: text("name"), Program: strings.Trim(text("program"), `"`), In: text("dir") == "in", Allow: text("action") == "allow", Scopes: items(text("scopes")), Port: items(text("port")), Remote: items(text("remote"))}
	if state.Kind == "mac" {
		i.Name = filepath.Base(i.Program)
	}
	if !i.In && text("dir") != "out" {
		return nil, errors.New("Richtung fehlt.")
	}
	if !i.Allow && text("action") != "block" {
		return nil, errors.New("Aktion fehlt.")
	}
	for _, s := range i.Scopes {
		if !slices.Contains(state.Scopes, s) {
			return nil, errors.New("Dieses Profil gibt es nicht.")
		}
	}
	if len(i.Scopes) == len(state.Scopes) {
		i.Scopes = nil
	}
	switch p := text("protocol"); {
	case strings.EqualFold(p, "TCP"), strings.EqualFold(p, "UDP"):
		i.Protocol = strings.ToUpper(p)
	case p == "" || p == old.Protocol:
		i.Protocol = p
	default:
		return nil, errors.New("Dieses Protokoll geht hier nicht.")
	}
	port := old.LocalPort
	if !i.In {
		port = old.RemotePort
	}
	if len(i.Port) > 0 && text("port") != port {
		if i.Protocol != "TCP" && i.Protocol != "UDP" {
			return nil, errors.New("Ein Port braucht das Protokoll TCP oder UDP.")
		}
		for _, p := range i.Port {
			if !isPort(p) {
				return nil, fmt.Errorf("„%s“ ist kein Port zwischen 1 und 65535.", p)
			}
		}
	}
	if i.Program != "" && i.Program != old.Program && !filepath.IsAbs(i.Program) {
		return nil, errors.New("Bitte den ganzen Pfad des Programms angeben.")
	}
	if text("remote") != old.Remote {
		for _, r := range i.Remote {
			if !isRemote(r) {
				return nil, fmt.Errorf("„%s“ ist keine Adresse. Möglich sind zum Beispiel 192.0.2.10 oder 192.0.2.0/24.", r)
			}
		}
	}
	return i, nil
}

func items(text string) []string {
	var list []string
	for _, item := range strings.FieldsFunc(text, func(r rune) bool { return r == ',' || r == ';' || r == ' ' }) {
		if !slices.ContainsFunc(list, func(s string) bool { return strings.EqualFold(s, item) }) {
			list = append(list, item)
		}
	}
	return list
}

var portText = regexp.MustCompile(`^(\d{1,5})(?:-(\d{1,5}))?$`)

func isPort(text string) bool {
	m := portText.FindStringSubmatch(text)
	if m == nil {
		return false
	}
	from, _ := strconv.Atoi(m[1])
	to, _ := strconv.Atoi(m[2])
	return from >= 1 && from <= 65535 && (m[2] == "" || to > from && to <= 65535)
}

func isRemote(text string) bool {
	if strings.Contains(text, "/") {
		_, err := netip.ParsePrefix(text)
		return err == nil
	}
	a, err := netip.ParseAddr(text)
	return err == nil && a.Zone() == ""
}

// tool führt ein Programm des Systems aus und meldet dessen Fehlertext.
func tool(ctx context.Context, file string, args ...string) (string, error) {
	code, output := sys.Run(ctx, 30*time.Second, file, args...)
	if output = strings.TrimSpace(output); code != 0 {
		return "", fmt.Errorf("%s: %s", filepath.Base(file), sys.Short(output, 300))
	}
	return output, nil
}

func do(ctx context.Context, file string, args ...string) error {
	_, err := tool(ctx, file, args...)
	return err
}
