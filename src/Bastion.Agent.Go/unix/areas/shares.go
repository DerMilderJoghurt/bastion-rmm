//go:build unix

package areas

import (
	"cmp"
	"context"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"syscall"
	"time"
	"unicode"
	"unicode/utf8"

	"bastion-agent/unix/backup"
	"bastion-agent/unix/sys"
)

// Freigaben: Unter Linux ändert Bastion nur die von Samba, die Rechte stehen dort in der smb.conf. Auf dem Mac legt es nur Name und Ordner an.
// Der Ordner und die Dateien darin bleiben beim Entfernen einer Freigabe immer liegen.

// share ist ShareDto.
type share struct {
	Name        string  `json:"name"`
	Path        *string `json:"path"`
	Type        string  `json:"type"`
	Description *string `json:"description"`
	Hidden      bool    `json:"hidden"`
}

func shares(ctx context.Context) []share {
	list := []share{}
	if sys.Mac {
		list = macShares(ctx)
	} else {
		list = append(parseSamba(sys.File(smbConf)), parseExports(sys.File("/etc/exports"))...)
	}
	slices.SortStableFunc(list, func(a, b share) int {
		if a.Hidden != b.Hidden {
			return map[bool]int{true: 1, false: -1}[a.Hidden]
		}
		return cmp.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name))
	})
	return list
}

func macShares(ctx context.Context) []share {
	return parseSharing(tool(ctx, sharingTool, "-l"))
}

func parseSharing(text string) []share {
	list, name := []share{}, ""
	for _, line := range strings.Split(text, "\n") {
		if n, ok := strings.CutPrefix(line, "name:"); ok {
			name = strings.TrimSpace(n)
		} else if path, ok := strings.CutPrefix(line, "path:"); ok && name != "" {
			list = append(list, share{name, sys.Ptr(strings.TrimSpace(path)), "SMB", nil, false})
			name = ""
		}
	}
	return list
}

func parseExports(text string) []share {
	list := []share{}
	for _, line := range strings.Split(strings.ReplaceAll(text, "\\\n", " "), "\n") {
		line, _, _ = strings.Cut(line, "#")
		line = strings.TrimSpace(line)
		path, rest := line, ""
		switch {
		case strings.HasPrefix(line, `"`):
			path, rest, _ = strings.Cut(line[1:], `"`)
		case strings.HasPrefix(line, "/"):
			if at := strings.IndexAny(line, " \t"); at > 0 {
				path, rest = line[:at], line[at:]
			}
		default:
			continue
		}
		list = append(list, share{path, &path, "NFS", sys.Str(strings.TrimSpace(rest)), false})
	}
	return list
}

func parseSamba(text string) []share {
	list := []share{}
	for _, line := range strings.Split(text, "\n") {
		name := sambaHead(line)
		if name == "" || slices.Contains([]string{"global", "homes", "printers", "print$"}, strings.ToLower(name)) {
			continue
		}
		s := sambaSection(text, name)
		if s["path"] == "" || slices.ContainsFunc(list, func(x share) bool { return strings.EqualFold(x.Name, name) }) {
			continue
		}
		list = append(list, share{name, sys.Ptr(s["path"]), "SMB", sys.Str(s["comment"]), !yes(s, true, "browseable", "browsable") || strings.HasSuffix(name, "$")})
	}
	return list
}

// ---- Auftrag ----

// right ist RightDto: wer in einem Ordner was darf. Id ist ein Benutzer „anna“ oder eine Gruppe „@buero“.
type right struct {
	Id        string `json:"id"`
	Name      string `json:"name"`
	Kind      string `json:"kind"`
	Rights    string `json:"rights"` // read, change, full oder special
	Inherited bool   `json:"inherited"`
	Everyone  bool   `json:"everyone"`
	Fixed     bool   `json:"fixed"`
	Deny      bool   `json:"deny"`
}

// shareDetail ist ShareDetailDto.
type shareDetail struct {
	Name        *string `json:"name"`
	Path        *string `json:"path"`
	Description *string `json:"description"`
	Hidden      bool    `json:"hidden"`
	Exists      bool    `json:"exists"`
	Locked      *string `json:"locked"`
	Risk        *string `json:"risk"`
	NoRights    *string `json:"noRights"`
	ShareRights []right `json:"shareRights"`
	Open        bool    `json:"open"`
	Inherit     bool    `json:"inherit"`
	Rights      []right `json:"rights"`
	Accounts    []right `json:"accounts"`
	Hint        *string `json:"hint"`
}

// shareOrder ist ShareOrder. Rights nil = bleiben, wie sie sind.
type shareOrder struct {
	Old         *string
	Name, Path  string
	Description *string
	Hidden      bool
	Create      bool
	Rights      []right
}

type shareAsk struct{ Name, Path *string }

// savedShare ist eine gesicherte Freigabe, section ihr Abschnitt in der smb.conf.
type savedShare struct {
	What        string  `json:"what"`
	Name        *string `json:"name"`
	Path        string  `json:"path"`
	Description *string `json:"description"`
	FolderSddl  *string `json:"folderSddl"`
	ShareSddl   *string `json:"shareSddl"`
	Section     *string `json:"section"`
}

type shareBackup struct {
	Id   string    `json:"id"`
	What string    `json:"what"`
	Name *string   `json:"name"`
	Path string    `json:"path"`
	Utc  time.Time `json:"utc"`
	By   string    `json:"by"`
}

const (
	shareKind   = "shares"
	sharingTool = "/usr/sbin/sharing"
	maxName     = 80
	maxRights   = 100
	badChars    = `"/\[]:|<>+=;,*?`
)

func changeShare(ctx context.Context, op string, data []byte, by string) sys.Result {
	switch op {
	case "inspect":
		ask, err := decode[shareAsk](data)
		if err != nil {
			return sys.Fail(err.Error())
		}
		inspect := inspectSamba
		if sys.Mac {
			inspect = inspectMacShare
		}
		detail, problem := inspect(ctx, sys.Val(ask.Name), sys.Val(ask.Path))
		if problem != "" {
			return sys.Fail(problem)
		}
		return sys.Data("", detail)
	case "backups":
		list := []shareBackup{}
		for _, b := range backup.List[savedShare](shareKind) {
			list = append(list, shareBackup{b.Id, b.Data.What, b.Data.Name, b.Data.Path, b.Utc, b.By})
		}
		return sys.Data("", list)
	case "save":
		o, err := decode[shareOrder](data)
		if err != nil {
			return sys.Fail(err.Error())
		}
		if problem := cmp.Or(o.problem(), o.folder()); problem != "" {
			return sys.Fail(problem)
		}
		if sys.Mac {
			return saveMacShare(ctx, o)
		}
		return saveSamba(ctx, o, by)
	case "delete":
		ask, err := decode[shareAsk](data)
		name := sys.Val(ask.Name)
		if err != nil || name == "" {
			return sys.Fail("Der Name fehlt.")
		}
		if builtIn(name) {
			return sys.Fail("„" + name + "“ legt das System selbst an, sie lässt sich nicht entfernen.")
		}
		if sys.Mac {
			return deleteMacShare(ctx, name)
		}
		return deleteSamba(ctx, name, sys.Val(ask.Path), by)
	case "restore":
		ask, _ := decode[struct{ Id string }](data)
		all := backup.List[savedShare](shareKind)
		i := slices.IndexFunc(all, func(b backup.Saved[savedShare]) bool { return b.Id == ask.Id })
		if i < 0 {
			return sys.Fail("Diese Sicherung gibt es nicht mehr.")
		}
		got := restoreSamba(ctx, all[i].Data)
		if got.Ok {
			backup.Remove(shareKind, ask.Id)
		}
		return got
	}
	return sys.Fail("Unbekannte Aktion.")
}

// builtIn: Das legt Samba selbst an.
func builtIn(name string) bool {
	return slices.Contains([]string{"global", "homes", "printers", "print$", "ipc$", "sysvol", "netlogon"}, strings.ToLower(name))
}

func nameProblem(name string) string {
	switch {
	case name == "":
		return "Der Name fehlt."
	case utf8.RuneCountInString(name) > maxName:
		return "Der Name darf höchstens 80 Zeichen haben."
	case sys.HasControl(name) || strings.ContainsAny(name, badChars):
		return "Der Name darf keines dieser Zeichen enthalten: " + strings.Join(strings.Split(badChars, ""), " ")
	case strings.TrimSpace(name) != name || name == "." || name == ".." || name[0] == '%':
		return "Dieser Name geht nicht."
	}
	return ""
}

func (o shareOrder) problem() string {
	if o.Old != nil && builtIn(*o.Old) {
		return "„" + *o.Old + "“ legt das System selbst an, sie lässt sich nicht ändern."
	}
	if bad := nameProblem(o.Name); bad != "" {
		return bad
	}
	if builtIn(o.Name) {
		return "Diesen Namen verwendet das System selbst."
	}
	if text := sys.Val(o.Description); utf8.RuneCountInString(text) > 256 || sys.HasControl(text) {
		return "Die Beschreibung ist zu lang oder enthält Steuerzeichen."
	}
	if len(o.Path) >= 1000 || sys.HasControl(o.Path) || !filepath.IsAbs(o.Path) || strings.HasPrefix(o.Path, "//") {
		return "Bitte einen Ordner auf dem Gerät selbst angeben."
	}
	if len(o.Rights) > maxRights {
		return "Mehr als 100 Einträge gehen nicht."
	}
	for _, r := range o.Rights {
		if !slices.Contains([]string{"read", "change", "full", "special"}, r.Rights) || r.account() == "" || len(r.Id) >= 300 || len(r.Name) >= 300 || sys.HasControl(r.Id+r.Name) {
			return "Ein Eintrag bei den Rechten ist unvollständig."
		}
	}
	return ""
}

func (r right) account() string { return cmp.Or(r.Id, r.Name) }

// folder prüft den Ordner und legt ihn auf Wunsch an.
func (o shareOrder) folder() string {
	switch {
	case sys.IsDir(o.Path):
		return ""
	case sys.Exists(o.Path):
		return "Das ist eine Datei, kein Ordner."
	case !o.Create:
		return "Diesen Ordner gibt es auf dem Gerät nicht."
	}
	if err := os.MkdirAll(o.Path, 0o755); err != nil {
		return "Der Ordner ließ sich nicht anlegen: " + err.Error()
	}
	return ""
}

// folderRisk warnt vor Ordnern, die niemand aus Versehen freigeben sollte.
func folderRisk(path string) string {
	below := func(p string, folders ...string) bool {
		return slices.ContainsFunc(folders, func(f string) bool { return p == f || strings.HasPrefix(p, f+"/") })
	}
	switch p := strings.TrimRight(path, "/"); {
	case path == "":
		return ""
	case p == "":
		return "Das ist das ganze System. Jeder mit Zugriff sieht dann alles darauf."
	case slices.Contains([]string{"/home", "/Users", "/root", "/var/root"}, p):
		return "Hier liegen die Daten der Benutzer dieses Geräts."
	case below(p, "/etc", "/bin", "/sbin", "/usr", "/lib", "/lib64", "/boot", "/dev", "/proc", "/sys", "/run", "/var", "/System", "/Library", "/Applications", "/private") &&
		!strings.HasPrefix(p, "/var/www/") && !strings.HasPrefix(p, "/var/samba/") && !strings.HasPrefix(p, "/var/lib/samba/"):
		return "Das ist ein Ordner des Systems. Gib besser nur einen eigenen Ordner frei."
	}
	return ""
}

func samePath(a, b string) bool { return strings.TrimRight(a, "/") == strings.TrimRight(b, "/") }

// ---- Samba ----

// smbConf ändert der Agent nur in den Zeilen, um die es geht. Alles, was Bastion nicht kennt, auch Kommentare, bleibt unverändert stehen.
var smbConf = "/etc/samba/smb.conf"

const (
	noSamba    = "Auf diesem Gerät ist Samba nicht installiert. Bastion installiert es nicht von selbst."
	onlySamba  = "NFS-Freigaben und Freigaben aus anderen Dateien zeigt Bastion nur an."
	stillThere = "Der Ordner und alle Dateien darin sind noch da."
)

func notInSamba(name string) string {
	return "Die Freigabe „" + name + "“ steht nicht in der smb.conf. " + onlySamba
}

// sambaHead ist der Name, wenn mit der Zeile ein Abschnitt beginnt.
func sambaHead(line string) string {
	if line = strings.TrimSpace(line); len(line) > 2 && line[0] == '[' && line[len(line)-1] == ']' {
		return strings.TrimSpace(line[1 : len(line)-1])
	}
	return ""
}

// sambaKey: Schlüssel klein und ohne doppelte Leerzeichen.
func sambaKey(line string) (key, value string, ok bool) {
	line = strings.TrimSpace(line)
	if line == "" || line[0] == '#' || line[0] == ';' {
		return "", "", false
	}
	key, value, ok = strings.Cut(line, "=")
	key = strings.Join(strings.Fields(strings.ToLower(key)), " ")
	return key, strings.TrimSpace(value), ok && key != ""
}

// sambaFind liefert die Zeilen der Datei und wo der Abschnitt beginnt und endet, from < 0 = gibt es nicht.
func sambaFind(text, name string) (from, to int, lines []string) {
	lines = strings.Split(text, "\n")
	from = slices.IndexFunc(lines, func(l string) bool { h := sambaHead(l); return h != "" && strings.EqualFold(h, name) })
	if from < 0 {
		return -1, -1, lines
	}
	for to = from + 1; to < len(lines) && sambaHead(lines[to]) == ""; to++ {
	}
	// Leerzeilen und Kommentare direkt vor dem nächsten Abschnitt gehören zu diesem.
	for to > from+1 {
		if last := strings.TrimSpace(lines[to-1]); last != "" && last[0] != '#' && last[0] != ';' {
			break
		}
		to--
	}
	return from, to, lines
}

// sambaSection: nil = den Abschnitt gibt es nicht.
func sambaSection(text, name string) map[string]string {
	from, to, lines := sambaFind(text, name)
	if from < 0 {
		return nil
	}
	all := map[string]string{}
	for _, line := range lines[from+1 : to] {
		if key, v, ok := sambaKey(line); ok {
			all[key] = v
		}
	}
	return all
}

func sambaWithout(text, name string) (rest, section string) {
	from, to, lines := sambaFind(text, name)
	if from < 0 {
		return text, ""
	}
	section = strings.Join(lines[from:to], "\n")
	return strings.Join(slices.Delete(lines, from, to), "\n"), section
}

// yes liest den ersten gesetzten Schalter.
func yes(s map[string]string, standard bool, keys ...string) bool {
	for _, key := range keys {
		switch strings.ToLower(s[key]) {
		case "yes", "true", "1":
			return true
		case "no", "false", "0":
			return false
		}
	}
	return standard
}

var sambaNames = regexp.MustCompile(`[@+&]*"[^"]+"|[^\s,;]+`)

func splitNames(value string) []string {
	var list []string
	for _, n := range sambaNames.FindAllString(value, -1) {
		if n = strings.ReplaceAll(n, `"`, ""); !slices.Contains(list, n) {
			list = append(list, n)
		}
	}
	return list
}

func newRight(name, rights string) right {
	plain, kind := strings.TrimLeft(name, "@+&"), "user"
	if plain != name {
		kind = "group"
	}
	return right{Id: name, Name: plain, Kind: kind, Rights: rights}
}

func sambaRights(s map[string]string) []right {
	list := []right{}
	writable := !yes(s, !yes(s, false, "writeable", "writable", "write ok"), "read only")
	read, write, valid := splitNames(s["read list"]), splitNames(s["write list"]), splitNames(s["valid users"])
	if len(valid) == 0 {
		all := right{Id: "*", Name: "Alle Samba-Benutzer", Kind: "group", Rights: "read", Everyone: true}
		if yes(s, false, "guest ok", "public") {
			all.Name = "Alle, auch ohne Anmeldung"
		}
		if writable {
			all.Rights = "change"
		}
		list = append(list, all)
	}
	for _, n := range distinct(slices.Concat(valid, write, read), func(n string) string { return n }) {
		if slices.Contains(write, n) || writable && !slices.Contains(read, n) {
			list = append(list, newRight(n, "change"))
		} else {
			list = append(list, newRight(n, "read"))
		}
	}
	return list
}

func sambaAccounts() []right {
	list := []right{{Id: "*", Name: "Alle Samba-Benutzer", Kind: "group", Rights: "read", Everyone: true}}
	for _, line := range sys.Lines(sys.File("/etc/group")) {
		p := strings.Split(line, ":")
		if len(p) < 3 {
			continue
		}
		if id, ok := sys.Int(p[2]); ok && (id >= 1000 && id < 65000 || p[0] == "users") {
			list = append(list, newRight("@"+p[0], "read"))
		}
	}
	for _, line := range sys.Lines(sys.File("/etc/passwd")) {
		p := strings.Split(line, ":")
		if len(p) < 7 {
			continue
		}
		if id, ok := sys.Int(p[2]); ok && id >= 1000 && id < 65000 {
			list = append(list, newRight(p[0], "read"))
		}
	}
	return list
}

func inspectSamba(_ context.Context, name, path string) (*shareDetail, string) {
	text, err := os.ReadFile(smbConf)
	if err != nil {
		return nil, noSamba
	}
	d := &shareDetail{Name: sys.Str(name), Rights: []right{}, Accounts: sambaAccounts()}
	hint := "Die Rechte gelten für den Zugriff über das Netzwerk. Zusätzlich müssen die Benutzer den Ordner auf dem Gerät selbst lesen oder beschreiben dürfen, und jeder braucht ein Samba-Kennwort (smbpasswd)."
	if name != "" {
		s := sambaSection(string(text), name)
		if s == nil {
			return nil, notInSamba(name)
		}
		path = cmp.Or(path, s["path"])
		d.Description, d.Hidden, d.Rights = sys.Str(s["comment"]), !yes(s, true, "browseable", "browsable"), sambaRights(s)
		if yes(s, false, "guest ok", "public") {
			hint += " Diese Freigabe ist zurzeit auch ohne Anmeldung offen. Beim Speichern mit Rechten gilt das nicht mehr."
		}
		if builtIn(name) {
			d.Locked = sys.Ptr("Diese Freigabe legt Samba selbst an. Sie lässt sich nicht ändern.")
		}
	}
	d.Path, d.Exists, d.Risk, d.Hint = sys.Str(path), sys.IsDir(path), sys.Str(folderRisk(path)), &hint
	return d, ""
}

type setting struct{ key, value string }

// settings sind die Zeilen, die Bastion für den Auftrag setzt; leere fallen weg.
func (o shareOrder) settings() []setting {
	yesNo := map[bool]string{true: "yes", false: "no"}
	list := []setting{{"path", o.Path}, {"comment", sys.Val(o.Description)}, {"browseable", yesNo[!o.Hidden]}}
	if o.Rights == nil {
		return list
	}
	names := func(which func(right) bool) string {
		var all []string
		for _, r := range o.Rights {
			if r.Id == "*" || !which(r) {
				continue
			}
			n := r.account()
			if strings.IndexFunc(n, unicode.IsSpace) >= 0 {
				if group, ok := strings.CutPrefix(n, "@"); ok {
					n = `@"` + group + `"`
				} else {
					n = `"` + n + `"`
				}
			}
			all = append(all, n)
		}
		return strings.Join(all, ", ")
	}
	valid, read, readOnly := names(func(right) bool { return true }), "", true
	// Mit „Alle“ gibt es keine Liste der erlaubten Benutzer, sonst wären alle anderen ausgesperrt.
	if i := slices.IndexFunc(o.Rights, func(r right) bool { return r.Id == "*" }); i >= 0 {
		if valid = ""; o.Rights[i].Rights != "read" {
			read = names(func(r right) bool { return r.Rights == "read" })
		}
		readOnly = o.Rights[i].Rights != "change" && o.Rights[i].Rights != "full"
	}
	return append(list, setting{"guest ok", "no"}, setting{"read only", yesNo[readOnly]}, setting{"valid users", valid}, setting{"read list", read},
		setting{"write list", names(func(r right) bool { return r.Rights != "read" })})
}

// sambaChange ist der neue Text der Datei.
func sambaChange(text string, o shareOrder) string {
	values := o.settings()
	from, to, lines := sambaFind(text, cmp.Or(sys.Val(o.Old), o.Name))
	head := "[" + o.Name + "]"
	if from < 0 {
		for len(lines) > 0 && strings.TrimSpace(lines[len(lines)-1]) == "" {
			lines = lines[:len(lines)-1]
		}
		lines = append(lines, "", head)
		for _, v := range values {
			if v.value != "" {
				lines = append(lines, "   "+v.key+" = "+v.value)
			}
		}
		return strings.Join(append(lines, ""), "\n")
	}
	// Andere Schreibweisen derselben Schalter.
	drop := []string{"browsable"}
	if o.Rights != nil {
		drop = append(drop, "writeable", "writable", "write ok", "public")
	}
	section, seen := []string{head}, map[string]bool{}
	for _, line := range lines[from+1 : to] {
		key, _, ok := sambaKey(line)
		at := slices.IndexFunc(values, func(v setting) bool { return v.key == key })
		switch {
		case ok && slices.Contains(drop, key):
		case !ok || at < 0:
			section = append(section, line)
		case !seen[key]:
			if seen[key] = true; values[at].value != "" {
				section = append(section, line[:len(line)-len(strings.TrimLeftFunc(line, unicode.IsSpace))]+key+" = "+values[at].value)
			}
		}
	}
	for _, v := range values {
		if !seen[v.key] && v.value != "" {
			section = append(section, "   "+v.key+" = "+v.value)
		}
	}
	return strings.Join(slices.Replace(lines, from, to, section...), "\n")
}

func saveSamba(ctx context.Context, o shareOrder, by string) sys.Result {
	data, err := os.ReadFile(smbConf)
	if err != nil {
		return sys.Fail(noSamba)
	}
	text, old := string(data), sys.Val(o.Old)
	if o.Old != nil {
		now := sambaSection(text, old)
		if now == nil {
			return sys.Fail("Die Freigabe „" + old + "“ gibt es nicht mehr.")
		}
		if !samePath(now["path"], o.Path) {
			return sys.Fail("Die Freigabe zeigt inzwischen auf „" + now["path"] + "“. Bitte neu ansehen.")
		}
	}
	if !strings.EqualFold(old, o.Name) && sambaSection(text, o.Name) != nil {
		return sys.Fail("Eine Freigabe mit dem Namen „" + o.Name + "“ gibt es schon.")
	}
	if name := unknownAccount(ctx, o.Rights); name != "" {
		return sys.Fail("„" + name + "“ gibt es auf dem Gerät nicht.")
	}
	if o.Rights != nil && len(o.Rights) == 0 {
		return sys.Fail("Mindestens ein Benutzer oder eine Gruppe muss Zugriff haben.")
	}
	done := "angelegt"
	if o.Old != nil {
		done = "geändert"
		if err := backUpSection(by, old, o.Path, text); err != nil {
			return sys.Fail(err.Error())
		}
	}
	if err := writeSamba(ctx, sambaChange(text, o)); err != nil {
		return sys.Fail(err.Error())
	}
	return sys.Ok("Freigabe „" + o.Name + "“ " + done + ".")
}

func backUpSection(by, name, path, text string) error {
	_, section := sambaWithout(text, name)
	return backup.Add(shareKind, by, savedShare{What: "section", Name: &name, Path: path, Section: &section})
}

func unknownAccount(ctx context.Context, rights []right) string {
	known := sambaAccounts()
	for _, r := range rights {
		id := r.account()
		if slices.ContainsFunc(known, func(k right) bool { return k.Id == id }) || strings.Contains(id, `\`) {
			continue
		}
		// Konten aus einer Domäne stehen in keiner Datei, das System kennt sie trotzdem.
		plain, table := strings.TrimLeft(id, "@"), "passwd"
		if plain != id {
			table = "group"
		}
		if tool(ctx, "/usr/bin/getent", table, "--", plain) == "" {
			return plain
		}
	}
	return ""
}

func deleteSamba(ctx context.Context, name, path, by string) sys.Result {
	data, err := os.ReadFile(smbConf)
	if err != nil {
		return sys.Fail(noSamba)
	}
	now := sambaSection(string(data), name)
	if now == nil {
		return sys.Fail(notInSamba(name))
	}
	if path != "" && !samePath(now["path"], path) {
		return sys.Fail("Die Freigabe zeigt inzwischen auf „" + now["path"] + "“. Bitte neu ansehen.")
	}
	if err := backUpSection(by, name, now["path"], string(data)); err != nil {
		return sys.Fail(err.Error())
	}
	rest, _ := sambaWithout(string(data), name)
	if err := writeSamba(ctx, rest); err != nil {
		return sys.Fail(err.Error())
	}
	return sys.Ok("Freigabe „" + name + "“ entfernt. " + stillThere)
}

func restoreSamba(ctx context.Context, s savedShare) sys.Result {
	data, err := os.ReadFile(smbConf)
	if err != nil {
		return sys.Fail(noSamba)
	}
	if s.Section == nil || s.Name == nil {
		return sys.Fail("Die Sicherung ist unvollständig.")
	}
	rest, _ := sambaWithout(string(data), *s.Name)
	if err := writeSamba(ctx, strings.TrimRightFunc(rest, unicode.IsSpace)+"\n\n"+strings.Trim(*s.Section, "\n")+"\n"); err != nil {
		return sys.Fail(err.Error())
	}
	return sys.Ok("Freigabe „" + *s.Name + "“ ist wieder wie vorher.")
}

// writeSamba: Samba prüft die neue Datei, bevor sie die alte ersetzt. Bestehende Verbindungen bleiben offen.
func writeSamba(ctx context.Context, text string) error {
	draft := smbConf + ".bastion"
	defer os.Remove(draft)
	if err := writeLike(draft, smbConf, text, 0o644); err != nil {
		return err
	}
	if check := "/usr/bin/testparm"; sys.Exists(check) {
		if code, out := sys.Run(ctx, toolLimit, check, "-s", draft); code != 0 {
			return failure("Samba lehnt die neue Einstellung ab: ", out)
		}
	}
	if err := os.Rename(draft, smbConf); err != nil {
		return err
	}
	if control := "/usr/bin/smbcontrol"; sys.Exists(control) {
		sys.Run(ctx, toolLimit, control, "all", "reload-config")
	}
	return nil
}

type toolError string

func (e toolError) Error() string { return string(e) }

// failure nimmt die Zeile mit dem Fehler, sonst alles.
func failure(prefix, output string) error {
	for _, line := range sys.Lines(output) {
		if strings.Contains(line, "rror") {
			return toolError(prefix + strings.TrimSpace(line))
		}
	}
	return toolError(prefix + strings.TrimSpace(output))
}

// writeLike legt eine Datei mit den Rechten und dem Besitzer einer anderen an. Fehlt die, gilt mode.
func writeLike(file, model, text string, mode os.FileMode) error {
	_ = os.Remove(file)
	owner := func() error { return nil }
	if info, err := os.Stat(model); err == nil {
		mode = info.Mode().Perm()
		if stat, ok := info.Sys().(*syscall.Stat_t); ok {
			owner = func() error { return os.Chown(file, int(stat.Uid), int(stat.Gid)) }
		}
	}
	f, err := os.OpenFile(file, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return err
	}
	_, err = f.WriteString(text)
	if err = cmp.Or(err, f.Close()); err != nil {
		return err
	}
	if err := owner(); err != nil {
		return err
	}
	return os.Chmod(file, mode)
}

// ---- Mac ----

func inspectMacShare(ctx context.Context, name, path string) (*shareDetail, string) {
	if name != "" {
		all := macShares(ctx)
		i := slices.IndexFunc(all, func(s share) bool { return s.Name == name })
		if i < 0 {
			return nil, "Die Freigabe „" + name + "“ gibt es nicht mehr."
		}
		path = cmp.Or(path, sys.Val(all[i].Path))
	}
	return &shareDetail{Name: sys.Str(name), Path: sys.Str(path), Exists: sys.IsDir(path), Risk: sys.Str(folderRisk(path)), Rights: []right{}, Accounts: []right{},
		NoRights: sys.Ptr("Auf dem Mac legt Bastion nur die Freigabe an. Wer zugreifen darf, bestimmen die Rechte des Ordners im Finder unter „Freigabe & Zugriffsrechte“."),
		Hint:     sys.Ptr("Damit andere zugreifen können, muss in den Systemeinstellungen die Dateifreigabe eingeschaltet sein.")}, ""
}

func macSays(code int, out, done string) sys.Result {
	if code != 0 {
		return sys.Fail("macOS meldet: " + strings.TrimSpace(out))
	}
	return sys.Ok(done)
}

func saveMacShare(ctx context.Context, o shareOrder) sys.Result {
	all := macShares(ctx)
	find := func(name string) *share {
		if i := slices.IndexFunc(all, func(s share) bool { return s.Name == name }); i >= 0 {
			return &all[i]
		}
		return nil
	}
	old := sys.Val(o.Old)
	if o.Old != nil {
		now := find(old)
		if now == nil {
			return sys.Fail("Die Freigabe „" + old + "“ gibt es nicht mehr.")
		}
		if !samePath(sys.Val(now.Path), o.Path) {
			return sys.Fail("Die Freigabe zeigt inzwischen auf einen anderen Ordner. Bitte neu ansehen.")
		}
	}
	if old != o.Name && find(o.Name) != nil {
		return sys.Fail("Eine Freigabe mit dem Namen „" + o.Name + "“ gibt es schon.")
	}
	if o.Old == nil {
		// 001 = nur SMB
		code, out := sys.Run(ctx, toolLimit, sharingTool, "-a", o.Path, "-n", o.Name, "-S", o.Name, "-s", "001")
		return macSays(code, out, "Freigabe „"+o.Name+"“ angelegt.")
	}
	code, out := sys.Run(ctx, toolLimit, sharingTool, "-e", old, "-n", o.Name, "-S", o.Name)
	return macSays(code, out, "Freigabe „"+o.Name+"“ geändert.")
}

func deleteMacShare(ctx context.Context, name string) sys.Result {
	code, out := sys.Run(ctx, toolLimit, sharingTool, "-r", name)
	return macSays(code, out, "Freigabe „"+name+"“ entfernt. "+stillThere)
}
