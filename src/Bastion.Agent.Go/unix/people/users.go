//go:build unix

// Package people kümmert sich um lokale Benutzer, lokale Gruppen und das von Bastion verwaltete Admin-Konto.
package people

import (
	"cmp"
	"context"
	"fmt"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// Actions sind die Aufträge dieses Pakets.
var Actions = sys.Actions{"users.list": List, "users.action": Change, "local.groups": Groups, "admin.account": Account}

// User ist ein lokaler Benutzer (LocalUserDto).
type User struct {
	Name            string     `json:"name"`
	FullName        *string    `json:"fullName"`
	Enabled         bool       `json:"enabled"`
	Admin           bool       `json:"admin"`
	BuiltIn         bool       `json:"builtIn"`
	PasswordChanged *time.Time `json:"passwordChanged"`
	LastLogon       *time.Time `json:"lastLogon"`
	Description     *string    `json:"description"`
	Locked          bool       `json:"locked"`
	Container       *string    `json:"container"`
	NeverExpires    bool       `json:"neverExpires"`
	Source          *string    `json:"source"`
}

// Users ist die Liste dazu (LocalUsersDto).
type Users struct {
	Mode   string  `json:"mode"`
	Domain *string `json:"domain"`
	Users  []User  `json:"users"`
}

const (
	pvesh       = "/usr/bin/pvesh"
	maxPassword = 127
	maxEntries  = 100
	maxOutput   = 300_000
	// So viele Benutzer gehen höchstens mit dem Inventar.
	maxInventory = 2000
)

var (
	unixName  = regexp.MustCompile(`^[a-z_][a-z0-9_-]{0,31}$`)
	pveName   = regexp.MustCompile(`^[A-Za-z0-9._-]{1,64}@[A-Za-z0-9._-]{1,32}$`)
	groupId   = regexp.MustCompile(`^gid:[0-9]{1,10}$`)
	lastLine  = regexp.MustCompile(`^(\S+)\s.*?(\w{3} \w{3} +\d+ \d\d:\d\d:\d\d [+-]\d{4} \d{4})\s*$`)
	manySpace = regexp.MustCompile(` +`)
)

const notHere = "Lokale Benutzer gibt es bisher unter Windows und Linux."

func collect(ctx context.Context) []User {
	list := parseUsers(sys.File("/etc/passwd"), sys.File("/etc/group"), sys.File("/etc/shadow"), lastLogins(ctx))
	// Proxmox VE: zusätzlich die Benutzer der Proxmox-Oberfläche (pam, pve, ldap …).
	if sys.Exists(pvesh) {
		uc, users := sys.Stdout(ctx, 30*time.Second, pvesh, "get", "/access/users", "--output-format", "json")
		ac, acl := sys.Stdout(ctx, 30*time.Second, pvesh, "get", "/access/acl", "--output-format", "json")
		if uc != 0 || ac != 0 {
			sys.Note(ctx)
		}
		if ac != 0 {
			acl = "[]"
		}
		if uc == 0 {
			list = append(list, parsePve(users, acl, time.Now())...)
		}
	}
	return list
}

// List beantwortet users.list.
func List(ctx context.Context, _ sys.Request) sys.Result {
	if !sys.Linux {
		return sys.Fail(notHere)
	}
	list := sys.List(collect(ctx))
	got := sys.Data(fmt.Sprintf("%d Benutzer", len(list)), Users{Mode: "local", Users: list})
	if len(*got.Output) > maxOutput {
		return sys.Fail(fmt.Sprintf("Zu viele Benutzer (%d) für eine Antwort.", len(list)))
	}
	return got
}

// Inventory ist der Stand für das Inventar.
func Inventory(ctx context.Context) (any, error) {
	if !sys.Linux {
		return nil, nil
	}
	list := sys.List(collect(ctx))
	return Users{Mode: "local", Users: list[:min(len(list), maxInventory)]}, nil
}

func fields(text string, least int) [][]string {
	var all [][]string
	for _, line := range sys.Lines(text) {
		if f := strings.Split(line, ":"); len(f) >= least && !strings.ContainsAny(line[:1], "#+-") {
			all = append(all, f)
		}
	}
	return all
}

func split(list string) []string {
	return strings.FieldsFunc(list, func(r rune) bool { return r == ',' })
}

// parseUsers nimmt root und Benutzer mit einer Nummer ab 1000 (ohne nobody). Administrator ist, wer in sudo, wheel oder admin steht. root zählt
// als integriertes Konto: Auf Servern wie Proxmox ist es oft das einzige.
func parseUsers(passwd, group, shadow string, last map[string]time.Time) []User {
	admins, gids := map[string]bool{}, map[string]bool{}
	for _, f := range fields(group, 4) {
		if slices.Contains([]string{"sudo", "wheel", "admin"}, f[0]) {
			gids[f[2]] = true
			for _, m := range split(f[3]) {
				admins[m] = true
			}
		}
	}
	shadows := map[string][]string{}
	for _, f := range fields(shadow, 3) {
		shadows[f[0]] = f
	}
	var list []User
	for _, f := range fields(passwd, 7) {
		uid, err := strconv.Atoi(f[2])
		if err != nil || uid != 0 && (uid < 1000 || uid >= 60000) {
			continue
		}
		u := User{Name: f[0], BuiltIn: uid == 0, Admin: uid == 0 || admins[f[0]] || gids[f[3]], NeverExpires: true,
			Enabled: !strings.HasSuffix(f[6], "nologin") && !strings.HasSuffix(f[6], "/false")}
		if name, _, _ := strings.Cut(f[4], ","); name != "" {
			u.FullName = &name
		}
		if sh := shadows[f[0]]; sh != nil {
			u.Enabled = u.Enabled && !strings.HasPrefix(sh[1], "!")
			if days, err := strconv.Atoi(sh[2]); err == nil && days > 0 {
				u.PasswordChanged = sys.Ptr(time.Unix(0, 0).UTC().AddDate(0, 0, days))
			}
			if len(sh) > 4 && sh[4] != "" && sh[4] != "-1" {
				limit, err := strconv.Atoi(sh[4])
				u.NeverExpires = err == nil && limit >= 99999
			}
		}
		if t, ok := last[f[0]]; ok {
			u.LastLogon = &t
		}
		list = append(list, u)
	}
	slices.SortStableFunc(list, func(a, b User) int { return cmp.Compare(a.Name, b.Name) })
	return list
}

// parsePve liest „pvesh get /access/users“. Administrator ist, wer auf „/“ die Rolle Administrator hat, selbst oder über eine Gruppe.
func parsePve(users, acl string, now time.Time) []User {
	all, err := sys.Parse(users)
	if err != nil {
		return nil
	}
	rights, _ := sys.Parse(acl)
	admins := map[string]bool{}
	for _, a := range rights.Items() {
		if a.Get("path").Text() == "/" && a.Get("roleid").Text() == "Administrator" {
			admins[a.Get("type").Text()+" "+a.Get("ugid").Text()] = true
		}
	}
	var list []User
	for _, n := range all.Items() {
		id := n.Get("userid").Text()
		if !pveName.MatchString(id) {
			continue
		}
		// Fehlt „enable“, ist das Konto aktiv. Je nach Version ist es eine Zahl oder ein Text.
		on := n.Get("enable").Text() != "0"
		if until := n.Get("expire").Int(); until != nil && *until > 0 && time.Unix(*until, 0).Before(now) {
			on = false
		}
		u := User{Name: id, Enabled: on, BuiltIn: id == "root@pam", Source: sys.Ptr("pve"), Admin: id == "root@pam" || admins["user "+id],
			FullName: sys.Str(n.Get("firstname").Text() + " " + n.Get("lastname").Text()), Description: sys.Str(n.Get("comment").Text())}
		for _, g := range split(n.Get("groups").Text()) {
			u.Admin = u.Admin || admins["group "+g]
		}
		list = append(list, u)
	}
	slices.SortStableFunc(list, func(a, b User) int { return cmp.Compare(a.Name, b.Name) })
	return list
}

func lastLogins(ctx context.Context) map[string]time.Time {
	if !sys.Which("lastlog") {
		return nil
	}
	code, out := sys.Stdout(ctx, 30*time.Second, "lastlog", "--time", "36500")
	if code != 0 {
		return nil
	}
	return parseLast(out)
}

// parseLast liest „Name  Port  Von  Wochentag Monat Tag HH:MM:SS +ZONE Jahr“.
func parseLast(text string) map[string]time.Time {
	found := map[string]time.Time{}
	for _, line := range sys.Lines(text) {
		if m := lastLine.FindStringSubmatch(line); m != nil {
			if t, err := time.Parse("Mon Jan 2 15:04:05 -0700 2006", manySpace.ReplaceAllString(m[2], " ")); err == nil {
				found[m[1]] = t.UTC()
			}
		}
	}
	return found
}

// ---- Ändern ----

// order ist ein geprüfter Auftrag.
type order struct {
	op, name, password, fullName          string
	never, mustChange, picked, admin, pve bool
	groups                                []string
}

func validate(a sys.Args) (order, string) {
	o := order{op: a["op"], name: strings.TrimSpace(a["name"])}
	if !slices.Contains([]string{"create", "password", "admin", "enable", "disable", "delete"}, o.op) {
		return o, "Unbekannte Aktion."
	}
	if strings.Contains(o.name, "@") {
		return o, o.validatePve(a)
	}
	if !unixName.MatchString(o.name) {
		return o, "Ungültiger Benutzername."
	}
	switch {
	case o.op == "delete" && o.name == "root":
		return o, "Dieses Konto lässt sich nicht löschen."
	case o.op == "admin" && o.name == "root":
		return o, "root hat immer Admin-Rechte."
	}
	if o.op == "create" || o.op == "password" {
		o.password = a["password"]
		if o.password == "" || len([]rune(o.password)) > maxPassword || sys.HasControl(o.password) {
			return o, "Das Kennwort ist leer, zu lang oder enthält Steuerzeichen."
		}
		// „Kennwort läuft nie ab“ schließt „bei der nächsten Anmeldung ändern“ aus.
		o.never = a["neverexpires"] == "1"
		o.mustChange = a["mustchange"] == "1" && !o.never
	}
	if o.op == "create" {
		o.fullName = strings.TrimSpace(a["fullname"])
		if len([]rune(o.fullName)) > 64 || sys.HasControl(o.fullName) || strings.ContainsAny(o.fullName, ":,") {
			return o, "Ungültiger Anzeigename."
		}
		o.groups, o.picked = split(a["groups"]), a["picked"] == "1"
		if len(o.groups) > maxEntries || slices.ContainsFunc(o.groups, func(g string) bool { return !groupId.MatchString(g) }) {
			return o, "Ungültige Gruppe."
		}
	}
	o.admin = a["admin"] == "1"
	return o, ""
}

func (o *order) validatePve(a sys.Args) string {
	o.pve = true
	switch {
	case !pveName.MatchString(o.name):
		return "Ungültiger Benutzername."
	case o.op == "create" || o.op == "admin":
		return "Diese Aktion gibt es für Proxmox-Benutzer nicht."
	case o.name == "root@pam" && (o.op == "delete" || o.op == "disable"):
		return "root@pam lässt sich nicht löschen oder deaktivieren."
	case o.op != "password":
		return ""
	case strings.HasSuffix(o.name, "@pam"):
		return "Das Kennwort von pam-Benutzern ist das Kennwort des Linux-Kontos. Bitte dort zurücksetzen."
	case !strings.HasSuffix(o.name, "@pve"):
		return "Kennwörter lassen sich nur für Benutzer im Realm pve setzen."
	}
	o.password = a["password"]
	if n := len([]rune(o.password)); n < 5 || n > maxPassword || sys.HasControl(o.password) {
		return "Das Kennwort muss 5 bis 127 Zeichen lang sein und darf keine Steuerzeichen enthalten."
	}
	return ""
}

// step startet ein Programm; leer = geklappt, sonst was es gemeldet hat.
func step(ctx context.Context, input, file string, args ...string) string {
	code, out := sys.Command{File: file, Args: args, Stdin: input, Timeout: 30 * time.Second}.Run(ctx)
	if code == 0 {
		return ""
	}
	return fmt.Sprintf("%s meldet Fehler %d: %s", file[strings.LastIndexByte(file, '/')+1:], code, strings.TrimSpace(out))
}

// chain macht einen Schritt nach dem anderen, bis einer nicht klappt.
func chain(steps ...func() string) string {
	for _, s := range steps {
		if failed := s(); failed != "" {
			return failed
		}
	}
	return ""
}

// Change beantwortet users.action.
func Change(ctx context.Context, r sys.Request) sys.Result {
	if !sys.Linux {
		return sys.Fail(notHere)
	}
	o, bad := validate(r.Args)
	if bad != "" {
		return sys.Fail(bad)
	}
	run := o.run
	if o.pve {
		run = o.runPve
	}
	// Ein abgebrochener Auftrag soll kein halbes Konto hinterlassen.
	if failed := run(context.WithoutCancel(ctx)); failed != "" {
		return sys.Fail(hide(failed, o.password))
	}
	if o.op == "admin" && o.admin {
		return sys.Ok(fmt.Sprintf("„%s“ hat jetzt Admin-Rechte.", o.name))
	}
	return sys.Ok(fmt.Sprintf(map[string]string{"create": "Benutzer „%s“ angelegt.", "password": "Kennwort von „%s“ gesetzt.", "admin": "„%s“ hat keine Admin-Rechte mehr.",
		"enable": "„%s“ aktiviert.", "disable": "„%s“ deaktiviert.", "delete": "Benutzer „%s“ gelöscht."}[o.op], o.name))
}

func (o order) runPve(ctx context.Context) string {
	switch o.op {
	case "password":
		return step(ctx, "", pvesh, "set", "/access/password", "--userid", o.name, "--password", o.password)
	case "enable":
		return step(ctx, "", pvesh, "set", "/access/users/"+o.name, "--enable", "1")
	case "disable":
		return step(ctx, "", pvesh, "set", "/access/users/"+o.name, "--enable", "0")
	}
	return step(ctx, "", pvesh, "delete", "/access/users/"+o.name)
}

func adminGroup() string {
	if slices.ContainsFunc(fields(sys.File("/etc/group"), 3), func(f []string) bool { return f[0] == "sudo" }) {
		return "sudo"
	}
	return "wheel"
}

func (o order) run(ctx context.Context) string {
	password := func() string { return step(ctx, o.name+":"+o.password+"\n", "chpasswd") }
	expiry := func() string {
		switch {
		case o.never:
			return step(ctx, "", "chage", "-M", "-1", "--", o.name)
		case o.mustChange:
			return step(ctx, "", "chage", "-d", "0", "--", o.name)
		}
		return ""
	}
	switch o.op {
	case "create":
		// Eine Gruppe, die es nicht mehr gibt, soll auffallen, bevor das Konto entsteht.
		names := map[string]string{}
		for _, f := range fields(sys.File("/etc/group"), 4) {
			names["gid:"+f[2]] = f[0]
		}
		var into []string
		for _, id := range o.groups {
			name, ok := names[id]
			if !ok {
				return "Eine der gewählten Gruppen gibt es auf dem Gerät nicht mehr."
			}
			into = append(into, name)
		}
		if !o.picked {
			into = nil
			if o.admin {
				into = []string{adminGroup()}
			}
		}
		args := []string{"-m", "-s", "/bin/bash"}
		if o.fullName != "" {
			args = append(args, "-c", o.fullName)
		}
		return chain(func() string { return step(ctx, "", "useradd", append(args, "--", o.name)...) }, password, expiry, func() string {
			if len(into) == 0 {
				return ""
			}
			return step(ctx, "", "usermod", "-aG", strings.Join(into, ","), "--", o.name)
		})
	case "password":
		return chain(password, expiry)
	case "delete":
		// Nur echte Benutzerkonten, der Benutzerordner bleibt erhalten.
		if f := entry(o.name); f == nil || number(f[2]) < 1000 {
			return "Dieses Konto lässt sich nicht löschen."
		}
		return step(ctx, "", "userdel", "--", o.name)
	case "admin":
		if o.admin {
			return step(ctx, "", "usermod", "-aG", adminGroup(), "--", o.name)
		}
		return step(ctx, "", "gpasswd", "-d", o.name, adminGroup())
	case "enable":
		return step(ctx, "", "usermod", "-U", "-e", "", "--", o.name)
	}
	return step(ctx, "", "usermod", "-L", "-e", "1", "--", o.name)
}

// entry ist die Zeile eines Kontos in /etc/passwd oder nil.
func entry(name string) []string {
	for _, f := range fields(sys.File("/etc/passwd"), 6) {
		if f[0] == name {
			return f
		}
	}
	return nil
}

func number(s string) int {
	if n, err := strconv.Atoi(s); err == nil {
		return n
	}
	return -1
}
