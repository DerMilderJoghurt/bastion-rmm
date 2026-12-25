//go:build unix

package firewall

import (
	"context"
	"encoding/base64"
	"errors"
	"io"
	"slices"
	"strings"
	"testing"

	"github.com/andybalholm/brotli"

	"bastion-agent/unix/sys"
)

func eq(t *testing.T, got, want any) {
	t.Helper()
	if a, b := sys.JSON(got), sys.JSON(want); a != b {
		t.Errorf("\nerhalten: %s\nerwartet: %s", a, b)
	}
}

var web = Rule{Id: "r1", Name: "Beispiel Web", In: true, Allow: true, Enabled: true, Scopes: []string{"public"}, Protocol: "TCP", LocalPort: "443", Remote: "192.0.2.0/24"}

type fake struct {
	log  []string
	fail bool
}

func (f *fake) read(context.Context) (*State, error) {
	locked := web
	locked.Id, locked.Locked = "r2", true
	return &State{Kind: "firewalld", Profiles: []Profile{{Key: "all", Enabled: true}}, Rules: []Rule{web, locked}, Scopes: []string{"public", "dmz"}}, nil
}

func (f *fake) do(what string) error {
	f.log = append(f.log, what)
	if f.fail {
		return errors.New("kaputt")
	}
	return nil
}

func (f *fake) turn(_ context.Context, on bool) error { return f.do("turn " + sys.JSON(on)) }
func (f *fake) enable(_ context.Context, r *Rule, on bool) error {
	return f.do(r.Id + " " + sys.JSON(on))
}
func (f *fake) edit(_ context.Context, r *Rule, i *Input) error {
	return f.do("edit " + r.Id + " " + i.Name)
}
func (f *fake) remove(_ context.Context, r *Rule) error { return f.do("delete " + r.Id) }
func (f *fake) add(_ context.Context, i *Input, _ *State) error {
	return f.do("add " + strings.Join(i.Port, ",") + " " + strings.Join(i.Remote, ","))
}
func (f *fake) backup(context.Context) (func(context.Context) error, error) {
	f.log = append(f.log, "backup")
	return func(context.Context) error { f.log = append(f.log, "restore"); return nil }, nil
}

func try(f *fake, args sys.Args, probes ...error) error {
	_, err := change(context.Background(), f, args, func(context.Context) error {
		p := probes[0]
		probes = probes[1:]
		return p
	})
	return err
}

func TestAendertUndNimmtZurueck(t *testing.T) {
	offline := errors.New("kein Netz")
	for _, c := range []struct {
		fail   bool
		args   sys.Args
		probes []error
		log    string
		err    string
	}{
		{false, sys.Args{"op": "profile", "profile": "all", "on": "0"}, []error{nil, nil}, "backup,turn false", ""},
		{false, sys.Args{"op": "delete", "id": "r1"}, []error{nil, offline}, "backup,delete r1,restore", "Zurückgenommen"},
		{true, sys.Args{"op": "rule", "id": "r1", "on": "1"}, []error{nil}, "backup,r1 true,restore", "kaputt"},
		{false, sys.Args{"op": "delete", "id": "r1"}, []error{offline}, "", "Nichts geändert: Eine neue Verbindung zum Server gelingt schon jetzt nicht (kein Netz)"},
		{false, sys.Args{"op": "profile", "profile": "public"}, nil, "", "Dieses Profil"},
		{false, sys.Args{"op": "delete", "id": "r2"}, nil, "", "nicht ändern"},
		{false, sys.Args{"op": "delete", "id": "r9"}, nil, "", "nicht mehr"},
		{false, sys.Args{"op": "unsinn", "id": "r1"}, nil, "", "Unbekannte Aktion."},
	} {
		f := &fake{fail: c.fail}
		err := try(f, c.args, c.probes...)
		if strings.Join(f.log, ",") != c.log || (err == nil) != (c.err == "") || err != nil && !strings.Contains(err.Error(), c.err) {
			t.Errorf("%v: %v %v", c.args, f.log, err)
		}
	}
}

func TestAngaben(t *testing.T) {
	add := func(port, remote, protocol, scopes, program string) sys.Args {
		return sys.Args{"op": "add", "name": "Neu", "dir": "in", "action": "allow", "port": port, "remote": remote, "protocol": protocol, "scopes": scopes, "program": program}
	}
	for _, args := range []sys.Args{add("443", "", "tcp", "", ""), add("80, 443, 5000-5010", "192.0.2.10, 198.51.100.0/24", "TCP", "public", ""), add("53", "2001:db8::/32", "UDP", "", "/usr/bin/x")} {
		if err := try(&fake{}, args, nil, nil); err != nil {
			t.Error(args, err)
		}
	}
	for _, args := range []sys.Args{add("70000", "", "TCP", "", ""), add("20-10", "", "TCP", "", ""), add("443; calc", "", "TCP", "", ""), add("443", "192.0.2.300", "TCP", "", ""), add("443", "192.0.2.0/33", "TCP", "", ""),
		add("443", "$(calc)", "TCP", "", ""), add("443", "", "", "", ""), add("", "", "XYZ", "", ""), add("443", "", "TCP", "fremd", ""), add("443", "", "TCP", "", "relativ/x"), add("443", "fe80::1%eth0", "TCP", "", ""), add("443\n", "", "TCP", "a\x07b", "")} {
		if f := (&fake{}); try(f, args, nil, nil) == nil || f.log != nil {
			t.Error(args, "angenommen")
		}
	}
	// Was schon in der Regel steht, darf bleiben.
	if _, err := parseInput(sys.Args{"dir": "in", "action": "allow", "protocol": "ESP", "port": "ssh"}, &State{}, &Rule{Protocol: "ESP", LocalPort: "ssh"}); err != nil {
		t.Error(err)
	}
}

func TestMac(t *testing.T) {
	s := parseMac("Firewall is enabled. (State = 1)", "Total number of apps = 2\n1 : /Applications/Beispiel.app\n             (Allow incoming connections)\n\n2 : /usr/local/bin/dienst\n             (Block incoming connections)\n", "/usr/local/bin/dienst")
	eq(t, []any{s.Profiles[0].Enabled, s.Rules[0].Name, s.Rules[0].Allow, s.Rules[1].Name, s.Rules[1].Allow, s.Rules[1].Locked}, []any{true, "Beispiel", true, "dienst", false, true})
	eq(t, parseMac("Firewall is disabled. (State = 0)", "", "").Profiles[0].Enabled, false)
}

func TestUfw(t *testing.T) {
	s := parseUfw("ENABLED=yes\n", "DEFAULT_INPUT_POLICY=\"DROP\"\nDEFAULT_OUTPUT_POLICY=\"ACCEPT\"\n",
		"Added user rules (see 'ufw status' for running firewall):\nufw allow from 192.0.2.0/24 to any port 5432 proto tcp comment 'Beispiel DB'\nufw deny out 25/tcp\nufw limit OpenSSH\nufw route allow in on eth0 out on eth1\n")
	eq(t, s.Profiles, []Profile{{"all", true, "block", "allow", true}})
	db, mail, ssh := s.Rules[0], s.Rules[1], s.Rules[2]
	eq(t, []any{len(s.Rules), db.Name, db.LocalPort, db.Protocol, db.Remote, mail.In, mail.Allow, mail.RemotePort, ssh.Extra, s.Rules[3].Locked}, []any{4, "Beispiel DB", "5432", "TCP", "192.0.2.0/24", false, false, "25", "Dienst OpenSSH, begrenzt häufige Verbindungen", true})
	eq(t, ufwDelete(db.Id), strings.Fields("--force delete allow from 192.0.2.0/24 to any port 5432 proto tcp"))
	args, err := ufwAdd(&Input{Name: "N'eu", In: true, Allow: true, Protocol: "TCP", Port: []string{"80", "9000-9010"}})
	eq(t, []any{args, err}, []any{strings.Fields("allow in proto tcp from any to any port 80,9000:9010 comment Neu"), nil})
}

func TestFirewalld(t *testing.T) {
	s := parseFirewalld(true, "drop\n  target: DROP\n  services: \n\npublic (default, active)\n  target: default\n  services: dhcpv6-client ssh\n  ports: 8080/tcp\n  rich rules: \n\trule family=\"ipv4\" source address=\"192.0.2.0/24\" port port=\"443\" protocol=\"tcp\" accept\n", "public")
	eq(t, []any{s.Scopes, s.Rules[0].Name, s.Rules[1].Name, s.Rules[2].Name, s.Rules[2].Id}, []any{[]string{"public"}, "dhcpv6-client", "ssh", "8080/tcp", "public|port|8080/tcp"})
	rich := s.Rules[3]
	eq(t, []any{rich.LocalPort, rich.Protocol, rich.Remote, rich.Allow}, []any{"443", "TCP", "192.0.2.0/24", true})
	options, _ := firewalldAdd(&Input{In: true, Allow: true, Protocol: "TCP", Port: []string{"80", "443"}})
	eq(t, options, []string{"--add-port=80/tcp", "--add-port=443/tcp"})
	options, _ = firewalldAdd(&Input{In: true, Protocol: "TCP", Port: []string{"22"}, Remote: []string{"2001:db8::1"}})
	eq(t, options, []string{`--add-rich-rule=rule family="ipv6" source address="2001:db8::1" port port="22" protocol="tcp" drop`})
}

func TestGepackt(t *testing.T) {
	data, _ := base64.StdEncoding.DecodeString(sys.Packed(State{Kind: "ufw", Profiles: []Profile{{Key: "all"}}, Rules: []Rule{web}}))
	text, err := io.ReadAll(brotli.NewReader(strings.NewReader(string(data))))
	eq(t, []any{string(text), err}, []any{`{"kind":"ufw","profiles":[{"key":"all"}],"rules":[{"id":"r1","name":"Beispiel Web","in":true,"allow":true,"enabled":true,"scopes":["public"],"protocol":"TCP","localPort":"443","remote":"192.0.2.0/24"}]}`, nil})
	if !slices.Contains(items("a, b;a c"), "c") {
		t.Error("Liste")
	}
}
