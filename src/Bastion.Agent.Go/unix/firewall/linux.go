//go:build unix

package firewall

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// files sind gemerkte Dateien mit Inhalt.
type files map[string][]byte

func remember(paths ...string) (files, error) {
	kept := files{}
	for _, p := range paths {
		data, err := os.ReadFile(p)
		if errors.Is(err, os.ErrNotExist) {
			continue
		}
		if err != nil {
			return nil, err
		}
		kept[p] = data
	}
	return kept, nil
}

func (f files) restore() (err error) {
	for path, data := range f {
		err = errors.Join(err, os.WriteFile(path, data, 0o640))
	}
	return err
}

// ---------- ufw ----------

const ufwCommand = "/usr/sbin/ufw"

// ufw unter Debian und Ubuntu. Regeln lassen sich dort nur anlegen und löschen, nicht aus- und einschalten.
type ufw struct{}

func (ufw) read(ctx context.Context) (*State, error) {
	added, err := tool(ctx, ufwCommand, "show", "added")
	if err != nil {
		return nil, err
	}
	conf, err := os.ReadFile("/etc/ufw/ufw.conf")
	if err != nil {
		return nil, err
	}
	defaults, err := os.ReadFile("/etc/default/ufw")
	return parseUfw(string(conf), string(defaults), added), err
}

var setting = regexp.MustCompile(`(?m)^\s*([A-Z_]+)\s*=\s*"?([A-Za-z]+)`)

func parseUfw(conf, defaults, added string) *State {
	values := map[string]string{}
	for _, m := range setting.FindAllStringSubmatch(conf+"\n"+defaults, -1) {
		if values[m[1]] == "" {
			values[m[1]] = strings.ToLower(m[2])
		}
	}
	policy := func(key string) string {
		if values[key] == "accept" {
			return "allow"
		}
		return "block"
	}
	p := Profile{Key: "all", Enabled: values["ENABLED"] == "yes", Inbound: policy("DEFAULT_INPUT_POLICY"), Outbound: "allow", Active: true}
	if values["DEFAULT_OUTPUT_POLICY"] != "" {
		p.Outbound = policy("DEFAULT_OUTPUT_POLICY")
	}
	s := &State{Kind: "ufw", Profiles: []Profile{p}, Rules: []Rule{}}
	for _, line := range strings.Split(added, "\n") {
		if text, ok := strings.CutPrefix(strings.TrimSpace(line), "ufw "); ok {
			s.Rules = append(s.Rules, ufwRule(text))
		}
	}
	return s
}

var word = regexp.MustCompile(`'([^']*)'|(\S+)`)

// words zerlegt eine Zeile, einfache Anführungszeichen halten Leerzeichen zusammen.
func words(text string) []string {
	var list []string
	for _, m := range word.FindAllStringSubmatch(text, -1) {
		if strings.HasPrefix(m[0], "'") && m[2] == "" {
			list = append(list, m[1])
		} else {
			list = append(list, m[2])
		}
	}
	return list
}

// ufwRule zerlegt „allow from 192.0.2.0/24 to any port 5432 proto tcp comment 'Name'“ und die Kurzform „allow 22/tcp“.
func ufwRule(text string) Rule {
	list := words(text)
	next := func() (w string) {
		if len(list) > 0 {
			w, list = list[0], list[1:]
		}
		return w
	}
	route := len(list) > 0 && list[0] == "route"
	if route {
		next()
	}
	action, in := next(), true
	var comment, protocol, to, from, toPort, fromPort, device, app, simple string
	port := &toPort
	for len(list) > 0 {
		switch w := next(); w {
		case "in", "log", "log-all":
		case "out":
			in = route
		case "on":
			device = next()
		case "proto":
			protocol = next()
		case "comment":
			comment = next()
		case "to":
			to, port = next(), &toPort
		case "from":
			from, port = next(), &fromPort
		case "port":
			*port = next()
		case "app":
			app = next()
		default:
			simple = w
		}
	}
	if simple != "" {
		if simple[0] >= '0' && simple[0] <= '9' {
			var proto string
			toPort, proto, _ = strings.Cut(simple, "/")
			protocol = cmp.Or(proto, protocol)
		} else {
			app = simple
		}
	}
	if !in {
		to, from, toPort, fromPort = from, to, fromPort, toPort
	}
	var extra []string
	for _, e := range []struct {
		when bool
		text string
	}{{app != "", "Dienst " + app}, {device != "", "Netzwerkkarte " + device}, {action == "limit", "begrenzt häufige Verbindungen"}, {route, "Weiterleitung"}, {to != "" && to != "any", "Adresse am Gerät " + to}} {
		if e.when {
			extra = append(extra, e.text)
		}
	}
	if from == "any" {
		from = ""
	}
	ports := strings.NewReplacer(":", "-", ",", ", ").Replace
	return Rule{Id: text, Name: cmp.Or(comment, app, text), In: in, Allow: action == "allow" || action == "limit", Enabled: true, Protocol: strings.ToUpper(protocol),
		LocalPort: ports(toPort), RemotePort: ports(fromPort), Remote: from, Locked: route, Extra: strings.Join(extra, ", ")}
}

func ufwAdd(i *Input) ([]string, error) {
	remote := "any"
	switch {
	case i.Program != "":
		return nil, errors.New("ufw kennt keine Regeln für einzelne Programme.")
	case len(i.Remote) > 1:
		return nil, errors.New("Bei ufw geht nur eine Gegenstelle je Regel.")
	case len(i.Remote) == 1:
		remote = i.Remote[0]
	case i.Protocol == "":
		return nil, errors.New("Bitte ein Protokoll mit Port oder eine Gegenstelle angeben.")
	}
	args := []string{"deny", "out"}
	if i.Allow {
		args[0] = "allow"
	}
	if i.In {
		args[1] = "in"
	}
	if i.Protocol != "" {
		args = append(args, "proto", strings.ToLower(i.Protocol))
	}
	if i.In {
		args = append(args, "from", remote, "to", "any")
	} else {
		args = append(args, "from", "any", "to", remote)
	}
	if len(i.Port) > 0 {
		args = append(args, "port", strings.ReplaceAll(strings.Join(i.Port, ","), "-", ":"))
	}
	// ufw lehnt einfache Anführungszeichen im Kommentar ab.
	if name := strings.ReplaceAll(i.Name, "'", ""); name != "" {
		args = append(args, "comment", name)
	}
	return args, nil
}

// ufwDelete: Zum Löschen will ufw dieselbe Regel ohne Kommentar.
func ufwDelete(id string) []string {
	list := words(id)
	if n := len(list); n > 2 && list[n-2] == "comment" {
		list = list[:n-2]
	}
	return append([]string{"--force", "delete"}, list...)
}

func (ufw) turn(ctx context.Context, on bool) error {
	if on {
		return do(ctx, ufwCommand, "--force", "enable")
	}
	return do(ctx, ufwCommand, "disable")
}

func (ufw) enable(context.Context, *Rule, bool) error {
	return errors.New("ufw kann Regeln nur löschen, nicht ausschalten.")
}

func (ufw) edit(context.Context, *Rule, *Input) error {
	return errors.New("Lege bei ufw eine neue Regel an und lösche die alte.")
}

func (ufw) add(ctx context.Context, i *Input, _ *State) error {
	args, err := ufwAdd(i)
	if err != nil {
		return err
	}
	return do(ctx, ufwCommand, args...)
}

func (ufw) remove(ctx context.Context, r *Rule) error { return do(ctx, ufwCommand, ufwDelete(r.Id)...) }

func (u ufw) backup(ctx context.Context) (func(context.Context) error, error) {
	kept, err := remember("/etc/ufw/ufw.conf", "/etc/ufw/user.rules", "/etc/ufw/user6.rules")
	if err != nil {
		return nil, err
	}
	state, err := u.read(ctx)
	if err != nil {
		return nil, err
	}
	return func(ctx context.Context) error {
		// Erst ausschalten: Dann ist die Leitung frei, auch wenn danach etwas schiefgeht.
		err := errors.Join(u.turn(ctx, false), kept.restore())
		if state.Profiles[0].Enabled {
			err = errors.Join(err, u.turn(ctx, true))
		}
		return err
	}, nil
}

// ---------- firewalld ----------

const (
	firewalldCommand = "/usr/bin/firewall-cmd"
	firewalldOffline = "/usr/bin/firewall-offline-cmd"
	firewalldZones   = "/etc/firewalld/zones"
)

// firewalld unter Fedora, Red Hat und openSUSE. Statt Profilen hat es Zonen, dort steht nur, was eingehend erlaubt oder gesperrt ist.
type firewalld struct{}

func firewalldRunning(ctx context.Context) bool {
	code, _ := sys.Run(ctx, 15*time.Second, firewalldCommand, "--state")
	return code == 0
}

func (firewalld) read(ctx context.Context) (*State, error) {
	on, file := firewalldRunning(ctx), firewalldOffline
	if on {
		file = firewalldCommand
	}
	list, err := tool(ctx, file, "--list-all-zones")
	if err != nil {
		return nil, err
	}
	zone, err := tool(ctx, file, "--get-default-zone")
	return parseFirewalld(on, list, zone), err
}

// parseFirewalld liest --list-all-zones: je Zone eine Zeile „public (default, active)“ und eingerückte Zeilen „ports: 80/tcp“.
func parseFirewalld(on bool, list, standard string) *State {
	s := &State{Kind: "firewalld", Rules: []Rule{}, Scopes: []string{}}
	zone, key, inbound := "", "", "block"
	for _, line := range strings.Split(list, "\n") {
		if strings.TrimSpace(line) == "" {
			continue
		}
		if line[0] != ' ' && line[0] != '\t' {
			name, rest, _ := strings.Cut(strings.TrimSpace(line), " ")
			if zone = ""; name == standard || strings.Contains(rest, "active") && !strings.Contains(rest, "inactive") {
				zone = name
				s.Scopes = append(s.Scopes, zone)
			}
			continue
		}
		text := strings.TrimSpace(line)
		if zone == "" {
			continue
		}
		if key == "rich rules" && strings.HasPrefix(text, "rule ") {
			s.Rules = append(s.Rules, richRule(zone, text))
			continue
		}
		name, rest, ok := strings.Cut(text, ":")
		if !ok {
			continue
		}
		key = name
		for _, v := range strings.Fields(rest) {
			r := Rule{Id: zone + "|", Name: v, In: true, Allow: true, Enabled: true, Scopes: []string{zone}}
			switch key {
			case "target":
				if zone == standard && v == "ACCEPT" {
					inbound = "allow"
				}
				continue
			case "services":
				r.Id += "service|" + v
				r.Extra = "Dienst " + v
			case "ports":
				port, protocol, ok := strings.Cut(v, "/")
				if !ok {
					continue
				}
				r.Id += "port|" + v
				r.LocalPort, r.Protocol = port, strings.ToUpper(protocol)
			default:
				continue
			}
			s.Rules = append(s.Rules, r)
		}
	}
	s.Profiles = []Profile{{Key: "all", Enabled: on, Inbound: inbound, Outbound: "allow", Active: true}}
	return s
}

var (
	richService  = regexp.MustCompile(`service name="([^"]+)"`)
	richPort     = regexp.MustCompile(`(?:^|\s)port port="([^"]+)"`)
	richAnyPort  = regexp.MustCompile(`port port="([^"]+)"`)
	richProtocol = regexp.MustCompile(`protocol="(tcp|udp)"`)
	richSource   = regexp.MustCompile(`source (?:NOT )?address="([^"]+)"`)
	richAccept   = regexp.MustCompile(`\baccept\b`)
)

func richRule(zone, text string) Rule {
	get := func(re *regexp.Regexp) string { return sys.Find(re, text) }
	return Rule{Id: zone + "|rich|" + text, Name: cmp.Or(get(richService), get(richAnyPort), "Eigene Regel"), In: true, Allow: richAccept.MatchString(text), Enabled: true, Scopes: []string{zone},
		Protocol: strings.ToUpper(get(richProtocol)), LocalPort: get(richPort), Remote: get(richSource), Extra: text}
}

// firewalldAdd liefert die Optionen zum Anlegen, je Port eine. Mit Gegenstelle oder zum Sperren braucht es die ausführliche Form.
func firewalldAdd(i *Input) ([]string, error) {
	protocol := strings.ToLower(i.Protocol)
	switch {
	case !i.In:
		return nil, errors.New("firewalld kennt hier nur eingehende Regeln.")
	case i.Program != "":
		return nil, errors.New("firewalld kennt keine Regeln für einzelne Programme.")
	case len(i.Remote) > 1:
		return nil, errors.New("Bei firewalld geht nur eine Gegenstelle je Regel.")
	case len(i.Port) == 0 && len(i.Remote) == 0:
		return nil, errors.New("Bitte einen Port oder eine Gegenstelle angeben.")
	}
	var options []string
	if i.Allow && len(i.Remote) == 0 {
		for _, p := range i.Port {
			options = append(options, "--add-port="+p+"/"+protocol)
		}
		return options, nil
	}
	start, end := "--add-rich-rule=rule", " drop"
	if len(i.Remote) == 1 {
		family := "ipv4"
		if strings.Contains(i.Remote[0], ":") {
			family = "ipv6"
		}
		start += fmt.Sprintf(` family="%s" source address="%s"`, family, i.Remote[0])
	}
	if i.Allow {
		end = " accept"
	}
	if len(i.Port) == 0 {
		if protocol != "" {
			start += ` protocol value="` + protocol + `"`
		}
		return []string{start + end}, nil
	}
	for _, p := range i.Port {
		options = append(options, fmt.Sprintf(`%s port port="%s" protocol="%s"%s`, start, p, protocol, end))
	}
	return options, nil
}

// both: gilt sofort und nach einem Neustart.
func (firewalld) both(ctx context.Context, zone, option string) error {
	if !firewalldRunning(ctx) {
		return do(ctx, firewalldOffline, "--zone="+zone, option)
	}
	if err := do(ctx, firewalldCommand, "--permanent", "--zone="+zone, option); err != nil {
		return err
	}
	return do(ctx, firewalldCommand, "--zone="+zone, option)
}

func (firewalld) turn(ctx context.Context, on bool) error {
	verb := "disable"
	if on {
		verb = "enable"
	}
	return do(ctx, "systemctl", verb, "--now", "firewalld")
}

func (firewalld) enable(context.Context, *Rule, bool) error {
	return errors.New("firewalld kann Regeln nur löschen, nicht ausschalten.")
}

func (firewalld) edit(context.Context, *Rule, *Input) error {
	return errors.New("Lege bei firewalld eine neue Regel an und lösche die alte.")
}

func (f firewalld) add(ctx context.Context, i *Input, s *State) error {
	options, err := firewalldAdd(i)
	if err != nil {
		return err
	}
	zones := i.Scopes
	if len(zones) == 0 {
		zones = s.Scopes
	}
	for _, zone := range zones {
		for _, option := range options {
			if err := f.both(ctx, zone, option); err != nil {
				return err
			}
		}
	}
	return nil
}

func (f firewalld) remove(ctx context.Context, r *Rule) error {
	parts := strings.SplitN(r.Id, "|", 3)
	if len(parts) < 3 {
		return errors.New("Diese Regel lässt sich hier nicht ändern.")
	}
	if parts[1] == "rich" {
		parts[1] = "rich-rule"
	}
	return f.both(ctx, parts[0], "--remove-"+parts[1]+"="+parts[2])
}

func (f firewalld) backup(ctx context.Context) (func(context.Context) error, error) {
	on := firewalldRunning(ctx)
	paths, _ := filepath.Glob(firewalldZones + "/*.xml")
	kept, err := remember(paths...)
	if err != nil {
		return nil, err
	}
	return func(ctx context.Context) error {
		now, _ := filepath.Glob(firewalldZones + "/*.xml")
		var err error
		for _, file := range now {
			if !slices.Contains(paths, file) {
				err = errors.Join(err, os.Remove(file))
			}
		}
		err = errors.Join(err, kept.restore())
		if on && firewalldRunning(ctx) {
			return errors.Join(err, do(ctx, firewalldCommand, "--reload"))
		}
		return errors.Join(err, f.turn(ctx, on))
	}, nil
}
