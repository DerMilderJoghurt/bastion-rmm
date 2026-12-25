//go:build unix

package people

import (
	"context"
	"os"
	"slices"
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/sys"
)

const (
	testPasswd = "root:x:0:0:root:/root:/bin/bash\ndaemon:x:1:1::/usr/sbin:/usr/sbin/nologin\nnobody:x:65534:65534::/:/usr/sbin/nologin\n" +
		"anna:x:1000:1000:Anna Beispiel,,,:/home/anna:/bin/bash\nbert:x:1001:27::/home/bert:/bin/bash\ncarl:x:1002:1002::/home/carl:/usr/sbin/nologin\n"
	testGroup  = "root:x:0:\nsudo:x:27:anna\nanna:x:1000:\nlager:x:1500:anna,carl\n"
	testShadow = "root:*:19000:0:99999:7:::\nanna:$6$x:19700:0:90:7:::\nbert:!$6$x:19700:0:99999:7:::\n"
)

func TestUsers(t *testing.T) {
	last := parseLast("Username  Port  From  Latest\nanna  pts/0  192.0.2.7  Thu Dec  4 08:15:00 +0100 2025\nbert   **Never logged in**\n")
	list := parseUsers(testPasswd, testGroup, testShadow, last)
	if len(list) != 4 {
		t.Fatalf("%+v", list)
	}
	anna, bert, carl, root := list[0], list[1], list[2], list[3]
	if *anna.FullName != "Anna Beispiel" || !anna.Enabled || !anna.Admin || anna.NeverExpires || anna.LastLogon.Format(time.RFC3339) != "2025-12-04T07:15:00Z" || anna.PasswordChanged.Format(time.DateOnly) != "2023-12-09" {
		t.Errorf("anna: %+v", anna)
	}
	if bert.Enabled || !bert.Admin || !bert.NeverExpires || bert.FullName != nil || bert.LastLogon != nil {
		t.Errorf("bert: %+v", bert)
	}
	if carl.Enabled || carl.Admin || !root.BuiltIn || !root.Admin || !root.Enabled {
		t.Errorf("carl: %+v, root: %+v", carl, root)
	}
}

func TestProxmoxUsers(t *testing.T) {
	list := parsePve(`[{"userid":"root@pam","enable":1},{"userid":"max@pve","firstname":"Max","lastname":"Muster","groups":"technik","enable":"1","comment":" Leitung "},
		{"userid":"alt@pve","expire":1000},{"userid":"aus@ldap","enable":0},{"userid":"böse; rm"}]`,
		`[{"path":"/","roleid":"Administrator","type":"group","ugid":"technik"},{"path":"/vms","roleid":"Administrator","type":"user","ugid":"aus@ldap"}]`, time.Now())
	got := []string{}
	for _, u := range list {
		got = append(got, sys.JSON([]any{u.Name, u.Enabled, u.Admin, u.BuiltIn, sys.Val(u.FullName), sys.Val(u.Description)}))
	}
	want := []string{`["alt@pve",false,false,false,"",""]`, `["aus@ldap",false,false,false,"",""]`, `["max@pve",true,true,false,"Max Muster","Leitung"]`, `["root@pam",true,true,true,"",""]`}
	if !slices.Equal(got, want) {
		t.Errorf("%v", got)
	}
}

func TestValidate(t *testing.T) {
	for text, a := range map[string]sys.Args{
		"":                        {"op": "create", "name": "anna", "password": "geheim", "groups": "gid:27", "picked": "1"},
		"Unbekannte Aktion.":      {"op": "unlock", "name": "anna"},
		"Ungültiger Benutzername": {"op": "delete", "name": "-rf"},
		"root hat immer":          {"op": "admin", "name": "root"},
		"Dieses Konto":            {"op": "delete", "name": "root"},
		"Steuerzeichen":           {"op": "password", "name": "anna", "password": "a\nroot:x"},
		"Anzeigename":             {"op": "create", "name": "anna", "password": "x", "fullname": "a:b"},
		"Ungültige Gruppe":        {"op": "create", "name": "anna", "password": "x", "groups": "S-1-5-32-545"},
		"nur für Benutzer im":     {"op": "password", "name": "max@ldap", "password": "geheim"},
		"Linux-Kontos":            {"op": "password", "name": "root@pam", "password": "geheim"},
		"5 bis 127":               {"op": "password", "name": "max@pve", "password": "abcd"},
		"root@pam lässt":          {"op": "disable", "name": "root@pam"},
		"gibt es für Proxmox":     {"op": "admin", "name": "max@pve"},
	} {
		if _, bad := validate(a); (text == "") != (bad == "") || !strings.Contains(bad, text) {
			t.Errorf("%v: %q statt %q", a, bad, text)
		}
	}
}

func TestGroups(t *testing.T) {
	list := parseGroups(testGroup+"+::::\n", testPasswd)
	if len(list) != 4 || !list[1].has("bert") || !list[1].has("anna") || list[1].Sid != "gid:27" || list[0].Members[0].Sid != "user:root" {
		t.Errorf("%+v", list)
	}
	mac := parseMacGroups("name: admin\npassword: *\ngid: 80\nusers: root anna \n\nname: admin\ngid: 80\n\nname: staff\ngid: 20\n", "name: bert\nuid: 502\ngid: 20\n\n")
	if len(mac) != 2 || !mac[0].has("anna") || !mac[1].has("bert") {
		t.Errorf("%+v", mac)
	}
	for _, c := range []struct {
		sid, name string
		mac, own  bool
	}{{"gid:1500", "lager", false, true}, {"gid:27", "sudo", false, false}, {"gid:65534", "nogroup", false, false}, {"gid:1001", "wheel", false, false}, {"gid:501", "lager", true, true}, {"gid:80", "admin", true, false}} {
		if (builtIn(Group{Sid: c.sid, Name: c.name}, c.mac) == "") != c.own {
			t.Error(c)
		}
	}
}

func TestPick(t *testing.T) {
	is := func(what string, mine *local, foreign bool, wantMine string, wantForeign bool) {
		t.Helper()
		name := ""
		if mine != nil {
			name = mine.name
		}
		if name != wantMine || foreign != wantForeign {
			t.Errorf("%s: %q %v", what, name, foreign)
		}
	}
	m, f := pick([]local{{"chef", "1005"}}, "chef", "1005", "chef")
	is("gemerkt", m, f, "chef", false)
	m, f = pick([]local{{"anna", "1005"}}, "chef", "1005", "chef")
	is("Nummer geerbt", m, f, "", false)
	m, f = pick([]local{{"chef", "1000"}, {ownAccount, "1005"}}, "chef", "", "")
	is("Name vergeben", m, f, ownAccount, true)
	m, f = pick([]local{{"chef", "1000"}}, "chef", "", "")
	is("fremdes Konto", m, f, "", true)
	m, f = pick([]local{{ownAccount, "0"}}, ownAccount, "", "")
	is("Nummer von root", m, f, "", true)
}

func TestDecide(t *testing.T) {
	now := time.Now()
	soon, far := now.Add(time.Hour), now.Add(48*time.Hour)
	for i, c := range []struct {
		s             state
		alone         time.Duration
		open, offline bool
	}{
		{state{}, 0, true, false},
		{state{OnDemand: true}, time.Hour, false, false},
		{state{OnDemand: true, OpenUntil: &soon}, 0, true, false},
		{state{OnDemand: true, OpenUntil: &far}, 0, false, false},
		{state{OnDemand: true, OfflineMinutes: 15}, 14 * time.Minute, false, false},
		{state{OnDemand: true, OfflineMinutes: 15}, 15 * time.Minute, true, true},
		{state{OnDemand: true, OfflineMinutes: 15, OpenUntil: &soon}, 15 * time.Minute, true, false},
	} {
		if open, offline := c.s.decide(now, c.alone); open != c.open || offline != c.offline {
			t.Errorf("%d: %v %v", i, open, offline)
		}
	}
}

func TestHide(t *testing.T) {
	const pw = "Abcdef-123456"
	if got := hide("falsch: "+pw+"!", pw); got != "falsch: •••!" {
		t.Error(got)
	}
	if got := hide("falsch: Abcd\n ef-1", pw); strings.Contains(got, "Abcd") {
		t.Error(got)
	}
	if got := hide("Benutzer unbekannt", pw, ""); got != "Benutzer unbekannt" {
		t.Error(got)
	}
}

// TestReal ändert Konten auf diesem Gerät und läuft deshalb nur auf Wunsch (BASTION_TEST_REAL=1 als root im Container).
func TestReal(t *testing.T) {
	if os.Getenv("BASTION_TEST_REAL") == "" || os.Getuid() != 0 {
		t.Skip("nur auf Wunsch")
	}
	ctx := context.Background()
	run := func(want bool, kind string, a sys.Args) sys.Result {
		t.Helper()
		got := Actions[kind](ctx, sys.Request{Kind: kind, Args: a})
		if got.Ok != want {
			t.Fatalf("%s %v: %s", kind, a, got.Message)
		}
		t.Log(kind, a["op"], got.Message, sys.Short(sys.Val(got.Output), 300))
		return got
	}
	find := func(name string) *User {
		for _, u := range collect(ctx) {
			if u.Name == name {
				return &u
			}
		}
		return nil
	}
	const name, account = "bastiontest", "bastion-probe"
	t.Cleanup(func() {
		for _, n := range []string{name, account, "bastion-probe2"} {
			step(ctx, "", "userdel", "-r", n)
		}
		step(ctx, "", "groupdel", "testlager2")
	})
	run(true, "local.groups", sys.Args{"op": "create", "name": "testlager", "members": "gibtesnicht"})
	groups, _ := readGroups(ctx)
	id := groups[slices.IndexFunc(groups, func(g Group) bool { return g.Name == "testlager" })].Sid
	run(true, "users.action", sys.Args{"op": "create", "name": name, "password": "Geheim-123!x", "fullname": "Test Person", "picked": "1", "groups": id, "mustchange": "1"})
	if u := find(name); u == nil || !u.Enabled || u.Admin || *u.FullName != "Test Person" {
		t.Fatalf("%+v", u)
	}
	run(true, "users.action", sys.Args{"op": "admin", "name": name, "admin": "1"})
	run(true, "users.action", sys.Args{"op": "disable", "name": name})
	if u := find(name); u.Enabled || !u.Admin {
		t.Fatalf("%+v", u)
	}
	run(true, "users.action", sys.Args{"op": "enable", "name": name})
	run(true, "users.action", sys.Args{"op": "password", "name": name, "password": "Anders-123!x", "neverexpires": "1"})
	run(true, "local.groups", sys.Args{"op": "member", "group": id, "sid": "user:" + name, "add": "0"})
	run(true, "local.groups", sys.Args{"op": "member", "group": id, "name": name, "add": "1"})
	run(true, "local.groups", sys.Args{"op": "edit", "group": id, "name": "testlager2"})
	run(true, "local.groups", sys.Args{"op": "delete", "group": id})
	run(true, "users.action", sys.Args{"op": "delete", "name": name})
	if find(name) != nil {
		t.Fatal("noch da")
	}

	set := sys.Args{"op": "set", "account": account, "password": "Sicher-1234567!", "id": "6f1c1f0e-1111-4222-8333-444455556666", "offline": "15", "demand": "1"}
	run(true, "admin.account", set)
	if u := find(account); u == nil || !u.Admin {
		t.Fatalf("%+v", u)
	}
	expired := func(name string) bool {
		_, out := sys.Run(ctx, time.Second*10, "getent", "shadow", name)
		return strings.HasSuffix(strings.TrimSpace(out), ":0:")
	}
	if !expired(account) {
		t.Error("sollte zu sein")
	}
	run(true, "admin.account", sys.Args{"op": "open", "account": account, "offline": "15", "demand": "1", "open": "10"})
	if expired(account) {
		t.Error("sollte offen sein")
	}
	run(true, "admin.account", sys.Args{"op": "check", "account": "bastion-probe2"})
	run(true, "admin.account", sys.Args{"op": "rename", "account": "bastion-probe2"})
	if find(account) != nil || find("bastion-probe2") == nil {
		t.Error("nicht umbenannt")
	}
	Release(ctx)
	if s := loadState(); s.restricted() || s.Account != "bastion-probe2" {
		t.Errorf("%+v", s)
	}
}
