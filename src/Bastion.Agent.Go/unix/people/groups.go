//go:build unix

package people

import (
	"context"
	"errors"
	"fmt"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// Group ist eine lokale Gruppe (LocalGroupDto), Sid ist „gid:27“.
type Group struct {
	Sid     string   `json:"sid"`
	Name    string   `json:"name"`
	Members []Member `json:"members"`
	Comment *string  `json:"comment"`
}

// Member ist ein Mitglied (GroupMemberDto), Sid ist „user:anna“.
type Member struct {
	Sid     string  `json:"sid"`
	Name    *string `json:"name"`
	Kind    string  `json:"kind"`
	Source  string  `json:"source"`
	Enabled bool    `json:"enabled"`
}

type groupReply struct {
	State   string  `json:"state"`
	Groups  []Group `json:"groups"`
	Steps   []any   `json:"steps"`
	Message *string `json:"message"`
}

func (g Group) has(user string) bool {
	return slices.ContainsFunc(g.Members, func(m Member) bool { return *m.Name == user })
}

const (
	dscacheutil = "/usr/bin/dscacheutil"
	dseditgroup = "/usr/sbin/dseditgroup"
	dscl        = "/usr/bin/dscl"
	groupGone   = "Diese Gruppe gibt es auf dem Gerät nicht mehr."
)

var groupGate sync.Mutex

func readGroups(ctx context.Context) ([]Group, error) {
	if sys.Mac {
		code, groups := sys.Stdout(ctx, 20*time.Second, dscacheutil, "-q", "group")
		if code != 0 {
			return nil, errors.New("Die Gruppen lassen sich nicht lesen.")
		}
		_, users := sys.Stdout(ctx, 20*time.Second, dscacheutil, "-q", "user")
		return parseMacGroups(groups, users), nil
	}
	text := sys.File("/etc/group")
	if text == "" {
		return nil, errors.New("Die Gruppen lassen sich nicht lesen.")
	}
	return parseGroups(text, sys.File("/etc/passwd")), nil
}

// parseGroups liest „name:x:27:anna,bert“. Wer die Gruppe als Hauptgruppe hat, steht nur in der passwd.
func parseGroups(group, passwd string) []Group {
	main := map[string][]string{}
	for _, f := range fields(passwd, 4) {
		main[f[3]] = append(main[f[3]], f[0])
	}
	list := []Group{}
	for _, f := range fields(group, 4) {
		if f[0] != "" && f[2] != "" {
			list = append(list, newGroup(f[0], f[2], append(slices.Clone(main[f[2]]), split(f[3])...)))
		}
	}
	return list
}

// parseMacGroups liest Blöcke aus „name: …“, „gid: …“ und „users: a b“, durch Leerzeilen getrennt.
func parseMacGroups(groups, users string) []Group {
	main := map[string][]string{}
	for _, b := range blocks(users) {
		if b["gid"] != "" && b["name"] != "" {
			main[b["gid"]] = append(main[b["gid"]], b["name"])
		}
	}
	list, seen := []Group{}, map[string]bool{}
	for _, b := range blocks(groups) {
		key := b["name"] + ":" + b["gid"]
		if b["gid"] == "" || b["name"] == "" || seen[key] {
			continue
		}
		seen[key] = true
		list = append(list, newGroup(b["name"], b["gid"], append(slices.Clone(main[b["gid"]]), strings.Fields(b["users"])...)))
	}
	return list
}

func newGroup(name, gid string, members []string) Group {
	g := Group{Sid: "gid:" + gid, Name: name, Members: []Member{}}
	for _, m := range members {
		if m = strings.TrimSpace(m); m != "" && !g.has(m) {
			g.Members = append(g.Members, Member{Sid: "user:" + m, Name: &m, Kind: "user", Source: "local", Enabled: true})
		}
	}
	return g
}

func blocks(text string) []map[string]string {
	var all []map[string]string
	block := map[string]string{}
	for line := range strings.SplitSeq(text+"\n\n", "\n") {
		if line = strings.TrimSpace(line); line == "" {
			if len(block) > 0 {
				all, block = append(all, block), map[string]string{}
			}
		} else if key, value, ok := strings.Cut(line, ":"); ok && key != "" {
			block[key] = strings.TrimSpace(value)
		}
	}
	return all
}

func knownUser(ctx context.Context, name string) bool {
	if !sys.Mac {
		return entry(name) != nil
	}
	_, users := sys.Stdout(ctx, 20*time.Second, dscacheutil, "-q", "user")
	return slices.ContainsFunc(blocks(users), func(b map[string]string) bool { return b["name"] == name })
}

// setMember nimmt ein Konto auf oder heraus; leer = erledigt, sonst warum nicht.
func setMember(ctx context.Context, id, user string, add bool) string {
	groups, err := readGroups(ctx)
	if err != nil {
		return err.Error()
	}
	at := slices.IndexFunc(groups, func(g Group) bool { return g.Sid == id })
	if at < 0 {
		return groupGone
	}
	group := groups[at]
	if group.has(user) == add {
		return ""
	}
	// Nur bekannte Konten: So kommt auch kein Name mit Sonderzeichen in den Befehl.
	if add && !knownUser(ctx, user) {
		return fmt.Sprintf("„%s“ gibt es auf dem Gerät nicht.", user)
	}
	if !add && sys.Mac && group.Name == "admin" && !slices.ContainsFunc(group.Members, func(m Member) bool { return *m.Name != user && *m.Name != "root" }) {
		return "Sonst gäbe es auf diesem Mac keinen nutzbaren Administrator mehr."
	}
	if !add && !sys.Mac {
		if f := entry(user); f != nil && "gid:"+f[3] == id {
			return fmt.Sprintf("Das ist die Hauptgruppe von „%s“. Daraus lässt sich das Konto nicht entfernen.", user)
		}
	}
	flag := "-d"
	if add {
		flag = "-a"
	}
	if sys.Mac {
		return step(ctx, "", dseditgroup, "-o", "edit", flag, user, "-t", "user", group.Name)
	}
	return step(ctx, "", "gpasswd", flag, user, group.Name)
}

func createGroup(ctx context.Context, name string) string {
	if sys.Mac {
		return step(ctx, "", dseditgroup, "-o", "create", name)
	}
	return step(ctx, "", "groupadd", "--", name)
}

func renameGroup(ctx context.Context, old, name string) string {
	if old == name {
		return ""
	}
	if sys.Mac {
		return step(ctx, "", dscl, ".", "-change", "/Groups/"+old, "RecordName", old, name)
	}
	return step(ctx, "", "groupmod", "-n", name, "--", old)
}

func deleteGroup(ctx context.Context, g Group) string {
	if sys.Mac {
		return step(ctx, "", dseditgroup, "-o", "delete", g.Name)
	}
	// groupdel nennt den Benutzer zwar auch, aber nur auf Englisch.
	for _, f := range fields(sys.File("/etc/passwd"), 4) {
		if "gid:"+f[3] == g.Sid {
			return fmt.Sprintf("Das ist die Hauptgruppe von „%s“. Sie lässt sich erst löschen, wenn das Konto weg ist.", f[0])
		}
	}
	return step(ctx, "", "groupdel", "--", g.Name)
}

const maxGroupName, maxComment = 32, 256

func groupNameError(name string) string {
	if unixName.MatchString(name) {
		return ""
	}
	return fmt.Sprintf("Der Name darf nur Kleinbuchstaben, Ziffern, „-“ und „_“ enthalten, beginnt mit einem Buchstaben und hat höchstens %d Zeichen.", maxGroupName)
}

// builtIn sagt, warum sich eine Gruppe nicht umbenennen oder löschen lässt; leer = sie gehört nicht zum Betriebssystem.
func builtIn(g Group, mac bool) string {
	first := 1000
	if mac {
		first = 501
	}
	gid := number(strings.TrimPrefix(g.Sid, "gid:"))
	if gid < first || gid >= 60000 && gid <= 65535 || slices.Contains([]string{"sudo", "wheel", "admin", "staff"}, g.Name) {
		return "Diese Gruppe gehört zum Betriebssystem. Ändern lassen sich nur ihre Mitglieder."
	}
	return ""
}

// Groups beantwortet local.groups: lesen, Mitglieder ändern, Gruppen anlegen, umbenennen und löschen.
func Groups(ctx context.Context, r sys.Request) sys.Result {
	ctx = context.WithoutCancel(ctx)
	reply := func(message string) sys.Result {
		groups, err := readGroups(ctx)
		if err != nil {
			return sys.Data("", groupReply{State: "failed", Message: sys.Ptr(err.Error())})
		}
		return sys.Data("", groupReply{State: "ok", Groups: groups, Message: sys.Str(message)})
	}
	switch op := r.Args["op"]; op {
	case "read":
		return reply("")
	case "member":
		user := r.Args["name"]
		if sid := r.Args["sid"]; len(sid) > len("user:") {
			user = strings.TrimPrefix(sid, "user:")
		}
		if id := r.Args["group"]; id == "" || len(id) > 300 || user == "" || len(user) > 300 {
			return sys.Fail("Gruppe oder Konto fehlt.")
		}
		groupGate.Lock()
		defer groupGate.Unlock()
		if failed := setMember(ctx, r.Args["group"], user, r.Args["add"] == "1"); failed != "" {
			return sys.Fail(failed)
		}
		return reply("")
	case "create", "edit", "delete":
		groupGate.Lock()
		defer groupGate.Unlock()
		// Nicht mitten in einem Wechsel des Admin-Kontos, das legt der Agent vielleicht gerade erst an.
		keeper.gate.Lock()
		defer keeper.gate.Unlock()
		note, failed := manage(ctx, op, r.Args)
		if failed != "" {
			return sys.Fail(failed)
		}
		return reply(note)
	}
	return sys.Data("", groupReply{State: "unsupported", Message: sys.Ptr("Festlegen lassen sich lokale Gruppen nur unter Windows.")})
}

func manage(ctx context.Context, op string, a sys.Args) (note, failed string) {
	name, comment := strings.TrimSpace(a["name"]), strings.TrimSpace(a["comment"])
	if op != "delete" {
		if bad := groupNameError(name); bad != "" {
			return "", bad
		}
	}
	if len([]rune(comment)) > maxComment || sys.HasControl(comment) {
		return "", "Die Beschreibung ist zu lang oder enthält Steuerzeichen."
	}
	groups, err := readGroups(ctx)
	if err != nil {
		return "", err.Error()
	}
	named := func(n string) int { return slices.IndexFunc(groups, func(g Group) bool { return g.Name == n }) }
	taken := fmt.Sprintf("Eine Gruppe „%s“ gibt es auf dem Gerät schon.", name)
	if op == "create" {
		if named(name) >= 0 {
			return "", taken
		}
		if failed = createGroup(ctx, name); failed != "" {
			return "", failed
		}
		logs.Info("Lokale Gruppen", "Gruppe %s angelegt", name)
		if groups, err = readGroups(ctx); err != nil {
			return "", err.Error()
		}
		at := named(name)
		if at < 0 {
			return "", "Die Gruppe wurde angelegt, das Gerät zeigt sie aber nicht an."
		}
		var missing []string
		members := sys.Lines(a["members"])
		for _, m := range members[:min(len(members), maxEntries)] {
			m = strings.TrimSpace(m)
			m = m[strings.IndexByte(m, '\\')+1:]
			why := "auf dem Gerät unbekannt"
			if knownUser(ctx, m) {
				why = setMember(ctx, groups[at].Sid, m, true)
			}
			if why != "" {
				missing = append(missing, fmt.Sprintf("%s (%s)", m, strings.TrimRight(why, ". ")))
			}
		}
		// Die Gruppe steht. Wer fehlt, soll trotzdem auffallen.
		if len(missing) > 0 {
			note = "Die Gruppe ist angelegt, nicht aufgenommen: " + strings.Join(missing, ", ")
		}
		return note, ""
	}
	at := slices.IndexFunc(groups, func(g Group) bool { return g.Sid == a["group"] })
	if at < 0 {
		if op == "delete" {
			return "", ""
		}
		return "", groupGone
	}
	group := groups[at]
	if why := builtIn(group, sys.Mac); why != "" {
		return "", why
	}
	if op == "delete" {
		failed = deleteGroup(ctx, group)
	} else if other := named(name); other >= 0 && groups[other].Sid != group.Sid {
		return "", taken
	} else {
		failed = renameGroup(ctx, group.Name, name)
	}
	if failed == "" {
		logs.Info("Lokale Gruppen", "Gruppe %s: %s", group.Name, map[bool]string{true: "gelöscht", false: "geändert in " + name}[op == "delete"])
	}
	return "", failed
}
