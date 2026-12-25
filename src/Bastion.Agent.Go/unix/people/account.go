//go:build unix

package people

import (
	"context"
	"crypto/rand"
	"errors"
	"fmt"
	"math/big"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"time"
	"unicode"

	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// Das verwaltete Admin-Konto. „check“ sagt, ob ein Wechsel möglich ist, „set“ setzt genau das Kennwort, das der Server schickt. Dasselbe
// Kennwort noch einmal zu setzen schadet nicht, der Server darf einen abgebrochenen Wechsel also wiederholen.

const (
	ownAccount = "bastion-admin"
	ownTitle   = "Bastion Admin"
	noRename   = "Auf dem Mac lässt sich ein Konto nicht sicher umbenennen."
	source     = "Admin-Konto"
)

var (
	ownName  = regexp.MustCompile(`^[a-z][a-z0-9_-]{0,19}$`)
	reserved = strings.Fields(`administrator guest gast defaultaccount wdagutilityaccount system network local none users benutzer administrators administratoren
		root daemon nobody bin sys adm sudo wheel staff admin sync mail operator`)
	guid     = regexp.MustCompile(`^[0-9a-fA-F]{8}(-?[0-9a-fA-F]{4}){3}-?[0-9a-fA-F]{12}$`)
	macError = regexp.MustCompile(`eDS\w+|DS Error: -?\d+`)
)

type accountReply struct {
	State    string  `json:"state"`
	Changed  bool    `json:"changed"`
	LoggedOn bool    `json:"loggedOn"`
	Stamp    *string `json:"stamp"`
	Message  *string `json:"message"`
	Account  *string `json:"account"`
	Identity *string `json:"identity"`
	Access   *access `json:"access"`
}

// stamp ist die Nummer des zuletzt gesetzten Kennworts, nie das Kennwort. Aufbau wie beim .NET-Agent.
type stamp struct{ Account, Id string }

func stampFile() string { return filepath.Join(sys.DataDir(), "admin-account.json") }

func stampOf(account string) *string {
	var s stamp
	if sys.Load(stampFile(), &s) && strings.EqualFold(s.Account, account) {
		return &s.Id
	}
	return nil
}

func saveStamp(s stamp) {
	if err := sys.Save(stampFile(), s); err != nil {
		logs.Warn(source, "Stand nicht gespeichert: %v", err)
	}
}

// local ist ein Konto des Betriebssystems mit seiner Nummer.
type local struct{ name, id string }

func findLocal(ctx context.Context, id string, names ...string) ([]local, error) {
	var all []local
	if sys.Mac {
		code, out := sys.Run(ctx, 30*time.Second, dscl, ".", "-list", "/Users", "UniqueID")
		if code != 0 {
			return nil, errors.New("Die lokalen Konten ließen sich nicht lesen.")
		}
		for _, line := range sys.Lines(out) {
			if f := strings.Fields(line); len(f) == 2 {
				all = append(all, local{f[0], f[1]})
			}
		}
	} else {
		for _, f := range fields(sys.File("/etc/passwd"), 3) {
			all = append(all, local{f[0], f[2]})
		}
	}
	return slices.DeleteFunc(all, func(l local) bool { return !slices.Contains(names, l.name) && l.id != id }), nil
}

// pick entscheidet, welches Konto Bastion gehört: nur eines mit gemerkter Nummer und gemerktem Namen, denn die Nummer kann später ein anderes
// Konto erben, oder das alte „bastion-admin“ aus der Zeit, als sich der Agent noch keine Nummer merkte. foreign: Der Name gehört einem anderen.
func pick(found []local, wanted, id, knownAs string) (mine *local, foreign bool) {
	var named *local
	for i, l := range found {
		if strings.EqualFold(l.name, wanted) {
			named = &found[i]
		}
		if id != "" && l.id == id && l.id != "0" && l.name == knownAs {
			mine = &found[i]
		}
	}
	if mine == nil && id == "" {
		if i := slices.IndexFunc(found, func(l local) bool { return strings.EqualFold(l.name, ownAccount) && l.id != "0" }); i >= 0 {
			mine = &found[i]
		}
	}
	return mine, named != nil && named != mine
}

func rename(ctx context.Context, l local, name string) string {
	f := entry(l.name)
	if f == nil || f[2] != l.id {
		return "Das Konto gibt es nicht mehr."
	}
	args, home := []string{}, "/home/"+name
	if f[5] == "/home/"+l.name && !sys.Exists(home) {
		args = append(args, "-m", "-d", home)
	}
	if failed := step(ctx, "", "usermod", append(args, "-l", name, "--", l.name)...); failed != "" {
		return failed
	}
	// Die gleichnamige Gruppe mitnehmen, wenn das geht. Ohne sie funktioniert das Konto genauso.
	if slices.ContainsFunc(fields(sys.File("/etc/group"), 3), func(g []string) bool { return g[0] == l.name }) {
		step(ctx, "", "groupmod", "-n", name, "--", l.name)
	}
	return ""
}

// setAccess schaltet genau das Konto mit diesem Namen und dieser Nummer ein oder aus.
func setAccess(ctx context.Context, account, id string, active bool) string {
	found, err := findLocal(ctx, id, account)
	if err != nil {
		return err.Error()
	}
	if !slices.Contains(found, local{account, id}) {
		return fmt.Sprintf("Das Konto „%s“ gibt es am Gerät nicht mehr.", account)
	}
	if sys.Mac {
		return step(ctx, "", "/usr/bin/pwpolicy", "-u", account, map[bool]string{true: "-enableuser", false: "-disableuser"}[active])
	}
	// Ein abgelaufenes Konto gilt für jede Anmeldung, auch per SSH-Schlüssel.
	return step(ctx, "", "chage", "-E", map[bool]string{true: "-1", false: "0"}[active], "--", account)
}

// loggedOn sagt, ob gerade jemand mit dem Konto angemeldet ist.
func loggedOn(ctx context.Context, account string) bool {
	code, out := sys.Run(ctx, 30*time.Second, "who")
	return code == 0 && slices.ContainsFunc(sys.Lines(out), func(l string) bool { name, _, _ := strings.Cut(l, " "); return name == account })
}

// Account beantwortet admin.account.
func Account(ctx context.Context, r sys.Request) sys.Result {
	ctx = context.WithoutCancel(ctx)
	op, account := r.Args["op"], r.Args["account"]
	fail := func(why string) sys.Result {
		return sys.Data("", accountReply{State: "failed", Message: sys.Str(hide(why, r.Args["password"], r.Args["old"]))})
	}
	switch {
	case !slices.Contains([]string{"check", "set", "rename", "open"}, op):
		return sys.Fail("Unbekannte Aktion.")
	case r.Args["existing"] == "1":
		return fail("Ein vorhandenes Konto geht nur unter Windows.")
	case !ownName.MatchString(account) || slices.Contains(reserved, account):
		return fail("Dieser Name geht für das Admin-Konto nicht.")
	}
	keeper.gate.Lock()
	defer keeper.gate.Unlock()
	reply, err := own(ctx, op, account, r.Args)
	if err != nil {
		return fail(err.Error())
	}
	return sys.Data("", reply)
}

// own arbeitet am eigenen Konto. Unter welchem Namen es gerade läuft, entscheidet die Nummer, nicht der Name.
func own(ctx context.Context, op, wanted string, a sys.Args) (accountReply, error) {
	known := loadState()
	id, knownAs := a["identity"], a["known"]
	if known != nil {
		id, knownAs = known.Identity, known.Account
	}
	found, err := findLocal(ctx, id, wanted, ownAccount)
	if err != nil {
		return accountReply{}, err
	}
	mine, foreign := pick(found, wanted, id, knownAs)
	reply := accountReply{State: "ok", LoggedOn: loggedOn(ctx, wanted), Stamp: stampOf(wanted)}
	if mine == nil && foreign {
		reply.State, reply.Message = "failed", sys.Ptr(fmt.Sprintf("Am Gerät gibt es schon ein anderes Konto „%s“. Bastion übernimmt es nicht. Wähle einen anderen Namen für das Admin-Konto.", wanted))
		return reply, nil
	}
	actual, note := wanted, ""
	if mine != nil {
		actual = mine.name
	}
	if actual != wanted {
		switch {
		case foreign:
			note = fmt.Sprintf("Am Gerät gibt es schon ein anderes Konto „%s“. Das Admin-Konto heißt deshalb weiter „%s“.", wanted, actual)
		case sys.Mac:
			note = fmt.Sprintf("%s Es heißt weiter „%s“.", noRename, actual)
		case op == "rename":
			if problem := rename(ctx, *mine, wanted); problem != "" {
				note = fmt.Sprintf("Das Admin-Konto ließ sich nicht umbenennen und heißt weiter „%s“: %s", actual, problem)
				break
			}
			logs.Info(source, "%s heißt jetzt %s", actual, wanted)
			if s := stampOf(actual); s != nil {
				saveStamp(stamp{wanted, *s})
			}
			mine.name, actual = wanted, wanted
			if known != nil {
				known.Account = wanted
				if err := known.save(); err != nil {
					return reply, err
				}
				keeper.apply(ctx, true)
			}
		case op == "check":
			reply.State, reply.Account, reply.Identity, reply.LoggedOn, reply.Stamp = "rename", &actual, &mine.id, loggedOn(ctx, actual), stampOf(actual)
			return reply, nil
		}
	}
	reply.LoggedOn, reply.Stamp = loggedOn(ctx, actual), stampOf(actual)
	if op == "set" {
		setPassword(ctx, actual, a, &reply)
		// Erst jetzt gibt es ein neues Konto und damit seine Nummer.
		if mine == nil && reply.Changed {
			if found, err = findLocal(ctx, "", actual); err != nil {
				return reply, err
			}
			if len(found) > 0 {
				mine = &found[0]
			}
		}
	}
	if _, asked := a["offline"]; mine != nil && asked {
		minutes := func(key string, most int64) int {
			n, _ := sys.Int(a[key])
			return int(max(0, min(n, most)))
		}
		next := state{}
		if known != nil {
			next = *known
		}
		next.Account, next.Identity, next.Hide, next.OnDemand, next.OfflineMinutes = actual, mine.id, a["hide"] == "1", a["demand"] == "1", minutes("offline", 7*24*60)
		// Als Dauer, nicht als Uhrzeit: Die Uhr am Gerät muss nicht stimmen.
		if open := minutes("open", 24*60); open > 0 {
			next.OpenUntil = sys.Ptr(time.Now().UTC().Add(time.Duration(open) * time.Minute))
		}
		if err := next.save(); err != nil {
			return reply, err
		}
		reply.Access = keeper.apply(ctx, op == "set")
	}
	reply.Account = &actual
	if mine != nil {
		reply.Identity = &mine.id
	}
	if reply.Message == nil {
		reply.Message = sys.Str(note)
	}
	return reply, nil
}

func setPassword(ctx context.Context, account string, a sys.Args, reply *accountReply) {
	password, id := a["password"], a["id"]
	if len(password) < 12 || len(password) > maxPassword || strings.ContainsFunc(password, func(r rune) bool { return r < '!' || r > '~' }) || !guid.MatchString(id) {
		reply.State, reply.Message = "failed", sys.Ptr("Ungültiges Kennwort.")
		return
	}
	set := setLinux
	if sys.Mac {
		set = setMac
	}
	changed, failed := set(ctx, account, password, a["old"])
	if reply.Changed = changed; changed {
		reply.Stamp = &id
		saveStamp(stamp{account, id})
	}
	// Der Grund geht nur an Bastion. Im Log hat nichts zu stehen, was mit einem Kennwort in Berührung kam.
	if failed == "" {
		logs.Info(source, "Kennwort gewechselt")
		return
	}
	logs.Warn(source, "Kennwort nicht gewechselt, der Grund steht in Bastion am Gerät")
	reply.State, reply.Message = "failed", sys.Ptr(hide(failed, password, a["old"]))
}

// setLinux verwendet ein eigenes Konto mit sudo, nie root.
func setLinux(ctx context.Context, account, password, _ string) (changed bool, failed string) {
	group := ""
	for _, f := range fields(sys.File("/etc/group"), 3) {
		if f[0] == "sudo" || f[0] == "wheel" && group == "" {
			group = f[0]
		}
	}
	if group == "" {
		return false, "Es gibt weder die Gruppe sudo noch wheel."
	}
	if f := entry(account); f == nil {
		if failed = step(ctx, "", "useradd", "-m", "-s", "/bin/bash", "-c", ownTitle, "--", account); failed != "" {
			return false, failed
		}
	} else if f[2] == "0" {
		return false, "Das Konto hat die Kennung von root, das fasst Bastion nicht an."
	}
	if failed = step(ctx, account+":"+password+"\n", "chpasswd"); failed != "" {
		return false, failed
	}
	return true, chain(func() string { return step(ctx, "", "usermod", "-aG", group, "--", account) },
		func() string { return step(ctx, "", "chage", "-M", "-1", "-E", "-1", "--", account) })
}

// setMac gibt Kennwörter an die Eingabe von dscl, nicht als Parameter, sonst stünden sie in der Prozessliste. Hat das Konto ein Secure Token,
// verlangt macOS das bisherige Kennwort.
func setMac(ctx context.Context, account, password, old string) (changed bool, failed string) {
	path := "/Users/" + account
	if step(ctx, "", dscl, ".", "-read", path, "UniqueID") != "" {
		old = randomText(32)
		if failed = step(ctx, "", "/usr/sbin/sysadminctl", "-addUser", account, "-fullName", ownTitle, "-password", old, "-admin"); failed != "" {
			return false, hide(failed, old)
		}
	}
	change := func(line string) string {
		code, out := sys.Command{File: dscl, Args: []string{"."}, Stdin: line, Timeout: 30 * time.Second}.Run(ctx)
		if code == 0 && !strings.Contains(strings.ToLower(out), "error") {
			return ""
		}
		// Nur der Fehler, ohne die Eingabe, in der das Kennwort stehen könnte.
		if out = macError.FindString(out); out == "" {
			out = "Verzeichnisdienst meldet einen Fehler"
		}
		return "macOS hat das Kennwort nicht angenommen: " + out
	}
	if old == "" || change(fmt.Sprintf("passwd %s %s %s\n", path, old, password)) != "" {
		if failed = change(fmt.Sprintf("passwd %s %s\n", path, password)); failed != "" {
			return false, failed
		}
	}
	return true, step(ctx, "", dseditgroup, "-o", "edit", "-a", account, "-t", "user", "admin")
}

func randomText(length int) string {
	const letters = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789"
	b := make([]byte, length)
	for i := range b {
		n, err := rand.Int(rand.Reader, big.NewInt(int64(len(letters))))
		if err != nil {
			panic(err)
		}
		b[i] = letters[n.Int64()]
	}
	return string(b)
}

// hide entfernt Kennwörter aus einer Fehlermeldung. Programme zitieren manchmal ihre Eingabe, auch umgebrochen oder abgeschnitten.
func hide(text string, secrets ...string) string {
	const part = 6
	slices.SortFunc(secrets, func(a, b string) int { return len(b) - len(a) })
	for _, s := range secrets {
		if len(s) > 3 {
			text = regexp.MustCompile(`(?i)`+regexp.QuoteMeta(s)).ReplaceAllLiteralString(text, "•••")
		}
	}
	plain := strings.ToLower(strings.Map(func(r rune) rune {
		if unicode.IsSpace(r) {
			return -1
		}
		return r
	}, text))
	for _, s := range secrets {
		s = strings.ToLower(s)
		for i := 0; i+part <= len(s); i++ {
			if strings.Contains(plain, s[i:i+part]) {
				return "Das System hat einen Fehler gemeldet. Die Meldung enthielt das Kennwort und wurde deshalb verworfen."
			}
		}
	}
	return text
}
