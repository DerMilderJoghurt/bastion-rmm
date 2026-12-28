//go:build linux

package srv

import (
	"cmp"
	"compress/gzip"
	"context"
	"fmt"
	"io"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

var mysql = service{key: "mysql", title: "MySQL und MariaDB", read: readMysql, actions: map[string]action{
	"backup.all":       {table: "instances", check: "can", long: myBackup},
	"instance.restart": {table: "instances", check: "restart", one: restartOf(myPlaces)},
	"db.backup":        {table: "databases", check: "can", long: myBackup},
	"db.optimize":      {table: "databases", check: "can", long: myOptimize},
	"session.cancel":   {table: "sessions", check: "can", one: myKill("KILL QUERY ", "Die Abfrage ist abgebrochen.")},
	"session.kill":     {table: "sessions", check: "can", one: myKill("KILL ", "Die Sitzung ist beendet.")},
	"user.off":         {table: "users", check: "can", one: myLogin(false)},
	"user.on":          {table: "users", check: "can", one: myLogin(true)},
	"setting.set":      {table: "settings", check: "edit", one: mySetting},
}}

// Bis dann gibt es Updates vom Hersteller (mariadb.org/about, Oracle Lifetime Support).
var (
	mariaSupport = map[string]string{"10.5": "2025-06-24", "10.6": "2026-07-06", "10.11": "2028-02-16", "11.4": "2029-05-29", "11.8": "2028-06-04", "12.3": "2029-06-12"}
	mysqlSupport = map[string]string{"5.7": "2023-10-31", "8.0": "2026-04-30", "8.4": "2032-04-30", "9.7": "2034-04-30"}
)

type myPlace struct {
	place
	socket string
	// login sind die Angaben, mit denen der Agent als root hineinkommt.
	login []string
	maria bool
}

func myPlaces(ctx context.Context) []*myPlace {
	var list []*myPlace
	for _, pid := range processes("mysqld", "mariadbd") {
		args := strings.Split(raw("/proc/"+pid+"/cmdline"), "\x00")
		p := &myPlace{maria: strings.Contains(sys.File("/proc/"+pid+"/comm"), "maria")}
		for i, a := range args {
			if v, ok := strings.CutPrefix(a, "--socket="); ok {
				p.socket = v
			} else if a == "--socket" && i+1 < len(args) {
				p.socket = args[i+1]
			}
		}
		p.place = place{title: "Dienst", source: "Auf dem Gerät installiert", running: true, started: startOf(pid), unit: unitOfPid(pid)}
		if p.unit != "" {
			p.source = "Dienst " + p.unit
		}
		p.socket = cmp.Or(p.socket, sys.First("/run/mysqld/mysqld.sock", "/var/run/mysqld/mysqld.sock", "/var/lib/mysql/mysql.sock", "/tmp/mysql.sock"))
		p.id = "socket:" + p.socket
		if !slices.ContainsFunc(list, func(o *myPlace) bool { return o.id == p.id }) {
			list = append(list, p)
		}
	}
	if len(list) == 0 {
		if unit := knownUnit(ctx, "mariadb.service", "mysql.service", "mysqld.service"); unit != "" {
			list = append(list, &myPlace{place: place{id: "unit:" + unit, title: "Dienst", source: "Dienst " + unit, unit: unit}, maria: strings.HasPrefix(unit, "maria")})
		}
	}
	for _, c := range containers(ctx) {
		if maria := c.has("MARIADB_VERSION", "MARIADB_MAJOR", "MARIADB_ROOT_PASSWORD"); maria || c.has("MYSQL_VERSION", "MYSQL_MAJOR") || c.has("MYSQL_ROOT_PASSWORD") && (strings.Contains(c.imageName(), "mysql") || strings.Contains(c.imageName(), "mariadb")) {
			list = append(list, &myPlace{place: c, maria: maria || strings.Contains(c.imageName(), "maria")})
		}
	}
	if len(list) > 1 {
		for _, p := range list {
			if p.container == "" && p.socket != "" {
				p.title = "Dienst (" + filepath.Base(p.socket) + ")"
			}
		}
	}
	return list
}

// Im Container liest die Shell das Kennwort von root aus dessen eigener Umgebung, es verlässt ihn nicht. $1 sind die möglichen Namen des Programms.
const myInside = `for v in "$MARIADB_ROOT_PASSWORD" "$MYSQL_ROOT_PASSWORD"; do [ -z "$MYSQL_PWD" ] && MYSQL_PWD="$v"; done
for f in "$MARIADB_ROOT_PASSWORD_FILE" "$MYSQL_ROOT_PASSWORD_FILE"; do [ -z "$MYSQL_PWD" ] && [ -n "$f" ] && [ -r "$f" ] && MYSQL_PWD="$(cat "$f")"; done
export MYSQL_PWD
for t in $1; do command -v "$t" >/dev/null 2>&1 && { shift; exec "$t" -uroot "$@"; }; done
echo "ERROR: Im Container fehlt das Programm $1." >&2; exit 127`

func (p *myPlace) tool(names string, args ...string) sys.Command {
	if p.container != "" {
		return p.inside(myInside, append([]string{names}, args...)...)
	}
	file := ""
	for _, n := range strings.Fields(names) {
		if sys.Which(n) {
			file = n
			break
		}
	}
	login := p.login
	if login == nil {
		login = []string{"-uroot"}
	}
	// Die Angabe einer Zugangsdatei muss ganz vorne stehen.
	return p.command(append(append(append([]string{cmp.Or(file, "mysql")}, login...), "--socket="+p.socket), args...)...)
}

func (p *myPlace) run(ctx context.Context, sql string, limit time.Duration) (string, error) {
	c := p.tool("mariadb mysql", "--batch", "--raw", "--skip-column-names", "--default-character-set=utf8mb4")
	c.Stdin, c.Timeout = sql, limit
	code, out, errs := c.Split(ctx)
	if code != 0 {
		return "", myWhy(errs)
	}
	return out, nil
}

var (
	myError  = regexp.MustCompile(`ERROR (\d+) \([^)]*\)(?: at line \d+)?: (.*)`)
	myAccess = "MySQL lässt Bastion nicht hinein. Unter Linux meldet sich der Agent als root über den lokalen Socket an, dafür braucht root dort die Anmeldeart „unix_socket“ (MariaDB) oder „auth_socket“ (MySQL)."
)

func myWhy(output string) error {
	if strings.TrimSpace(output) == sys.Timeout {
		return fail("Die Datenbank hat nicht rechtzeitig geantwortet.")
	}
	if m := myError.FindStringSubmatch(output); m != nil {
		switch m[1] {
		case "1045", "1698":
			return fail(myAccess)
		case "1040":
			return fail("Alle Verbindungen sind belegt, der Server nimmt keine weitere an.")
		case "1094":
			return fail("Diese Sitzung gibt es nicht mehr.")
		case "2002":
			return fail("Der Server antwortet nicht.")
		}
		return fail("Der Server meldet: " + sys.Short(m[2], 300))
	}
	return failure("Der Server hat abgelehnt", output)
}

// ask liest Zeilen, jede ist ein JSON_OBJECT.
func (p *myPlace) ask(ctx context.Context, sql string) ([]sys.Node, error) {
	out, err := p.run(ctx, sql, toolLimit)
	if err != nil {
		return nil, err
	}
	var list []sys.Node
	for _, line := range sys.Lines(out) {
		if n, err := sys.Parse(line); err == nil && n.IsObject() {
			list = append(list, n)
		}
	}
	return list, nil
}

// connect sucht den Weg hinein: root über den Socket, sonst das Wartungskonto von Debian.
func (p *myPlace) connect(ctx context.Context) error {
	_, err := p.run(ctx, "SELECT 1;", toolLimit)
	if err != nil && p.container == "" && sys.Exists("/etc/mysql/debian.cnf") {
		p.login = []string{"--defaults-file=/etc/mysql/debian.cnf"}
		if _, again := p.run(ctx, "SELECT 1;", toolLimit); again == nil {
			return nil
		}
		p.login = nil
	}
	return err
}

const (
	myVariables = "SHOW GLOBAL VARIABLES;"
	myStatus    = "SHOW GLOBAL STATUS WHERE Variable_name IN ('Uptime','Threads_connected','Slow_queries','Innodb_buffer_pool_read_requests','Innodb_buffer_pool_reads','Aborted_connects');"
	myDatabases = `SELECT JSON_OBJECT('name', s.SCHEMA_NAME, 'charset', s.DEFAULT_CHARACTER_SET_NAME, 'collation', s.DEFAULT_COLLATION_NAME, 'tables', COUNT(t.TABLE_NAME), 'size', CAST(COALESCE(SUM(t.DATA_LENGTH + t.INDEX_LENGTH), 0) AS SIGNED), 'waste', CAST(COALESCE(SUM(t.DATA_FREE), 0) AS SIGNED), 'engines', GROUP_CONCAT(DISTINCT t.ENGINE ORDER BY t.ENGINE SEPARATOR ', '))
 FROM information_schema.SCHEMATA s LEFT JOIN information_schema.TABLES t ON t.TABLE_SCHEMA = s.SCHEMA_NAME AND t.TABLE_TYPE = 'BASE TABLE' WHERE s.SCHEMA_NAME NOT IN ('information_schema','performance_schema','sys','mysql') GROUP BY s.SCHEMA_NAME, s.DEFAULT_CHARACTER_SET_NAME, s.DEFAULT_COLLATION_NAME ORDER BY s.SCHEMA_NAME;`
	mySessions = `SELECT JSON_OBJECT('id', ID, 'user', USER, 'host', HOST, 'database', DB, 'command', COMMAND, 'time', TIME, 'state', STATE, 'query', LEFT(INFO, 2000)) FROM information_schema.PROCESSLIST WHERE ID <> CONNECTION_ID() ORDER BY ID;`
	// Wer wen aufhält. In MariaDB steht das in information_schema, in MySQL 8 in performance_schema.
	myWaitsMaria = `SELECT JSON_OBJECT('waits', r.trx_mysql_thread_id, 'holds', b.trx_mysql_thread_id) FROM information_schema.INNODB_LOCK_WAITS w JOIN information_schema.INNODB_TRX b ON b.trx_id = w.blocking_trx_id JOIN information_schema.INNODB_TRX r ON r.trx_id = w.requesting_trx_id;`
	myWaitsMysql = `SELECT JSON_OBJECT('waits', r.trx_mysql_thread_id, 'holds', b.trx_mysql_thread_id) FROM performance_schema.data_lock_waits w JOIN information_schema.INNODB_TRX b ON b.trx_id = w.BLOCKING_ENGINE_TRANSACTION_ID JOIN information_schema.INNODB_TRX r ON r.trx_id = w.REQUESTING_ENGINE_TRANSACTION_ID;`
	myUsersMaria = `SELECT JSON_OBJECT('user', User, 'host', Host, 'super', JSON_VALUE(Priv, '$.access') >= 1073741823 OR JSON_VALUE(Priv, '$.access') & 32768 > 0, 'locked', COALESCE(JSON_VALUE(Priv, '$.account_locked'), 'false') IN ('true', '1'), 'plugin', IF(Priv LIKE '%unix_socket%', 'unix_socket', JSON_VALUE(Priv, '$.plugin')), 'empty', COALESCE(JSON_VALUE(Priv, '$.authentication_string'), '') = '', 'role', COALESCE(JSON_VALUE(Priv, '$.is_role'), 'false') IN ('true', '1')) FROM mysql.global_priv ORDER BY User, Host;`
	myUsersMysql = `SELECT JSON_OBJECT('user', User, 'host', Host, 'super', Super_priv = 'Y', 'locked', account_locked = 'Y', 'plugin', plugin, 'empty', authentication_string = '', 'role', FALSE) FROM mysql.user ORDER BY User, Host;`
)

type mySettingInfo struct {
	name, text string
	bytes      bool
	// static wirkt erst nach einem Neustart und lässt sich hier nicht ändern.
	static bool
}

var myKnown = []mySettingInfo{
	{name: "max_connections", text: "So viele Verbindungen nimmt der Server höchstens an."},
	{name: "innodb_buffer_pool_size", text: "Eigener Zwischenspeicher. Auf einem reinen Datenbankserver sind 50 bis 70 % des Arbeitsspeichers üblich.", bytes: true},
	{name: "max_allowed_packet", text: "So groß darf eine einzelne Übertragung sein. Zu klein bricht große Uploads und Importe ab.", bytes: true},
	{name: "wait_timeout", text: "Trennt ruhende Verbindungen nach so vielen Sekunden."},
	{name: "slow_query_log", text: "Schreibt langsame Abfragen in ein Protokoll."},
	{name: "long_query_time", text: "Ab so vielen Sekunden gilt eine Abfrage als langsam."},
	{name: "innodb_flush_log_at_trx_commit", text: "1 = nach jedem Speichern sicher auf der Platte. 0 und 2 sind schneller, bei einem Absturz fehlt bis zu eine Sekunde."},
	{name: "local_infile", text: "Erlaubt Programmen, Dateien vom eigenen Gerät einzulesen. Sollte aus sein, wenn es niemand braucht."},
	{name: "require_secure_transport", text: "Nimmt übers Netz nur verschlüsselte Verbindungen an."},
	{name: "bind_address", text: "Auf diesen Adressen nimmt der Server Verbindungen an. 127.0.0.1 = nur von diesem Gerät.", static: true},
	{name: "log_bin", text: "Protokoll aller Änderungen, nötig für Replikation und zum Zurückspulen auf einen Zeitpunkt.", static: true},
	{name: "innodb_file_per_table", text: "Jede Tabelle hat eine eigene Datei. Nur dann wird Platz beim Optimieren frei.", static: true},
}

func readMysql(ctx context.Context) *State {
	places := myPlaces(ctx)
	if len(places) == 0 {
		return nil
	}
	return each(newState("instances", "databases", "sessions", "users", "replication", "settings"), places, func(s *State, p *myPlace) { myRead(ctx, s, p) })
}

func pairs(out string) map[string]string {
	all := map[string]string{}
	for _, line := range sys.Lines(out) {
		if k, v, ok := strings.Cut(line, "\t"); ok {
			all[k] = strings.TrimSpace(v)
		}
	}
	return all
}

var versionRule = regexp.MustCompile(`^\d+(?:\.\d+)+`)

func myRead(ctx context.Context, s *State, p *myPlace) {
	product := "MySQL"
	if p.maria {
		product = "MariaDB"
	}
	r := row("id", p.id, "title", p.title, "product", product, "source", p.source, "run", p.running, "restart", p.canRestart(), "can", 0, "access", "none", "started", p.started)
	s.add("instances", r)
	if !p.running {
		r.tone("Gestoppt", "bad")
		return
	}
	r.tone("Läuft", "ok")
	err := p.connect(ctx)
	var out string
	if err == nil {
		out, err = p.run(ctx, myVariables, toolLimit)
	}
	if err != nil {
		r.put("accessText", "Kein Zugriff").put("note", err.Error()).put("tone", "warn")
		s.miss("databases", err.Error())
		sys.Note(ctx)
		return
	}
	vars := pairs(out)
	version := versionRule.FindString(vars["version"])
	p.maria = strings.Contains(strings.ToLower(vars["version"]+vars["version_comment"]), "mariadb")
	branch := strings.Join(strings.Split(version+"..", ".")[:2], ".")
	product, support := "MySQL", mysqlSupport[branch]
	if p.maria {
		product, support = "MariaDB", mariaSupport[branch]
	}
	out, _ = p.run(ctx, myStatus, toolLimit)
	status := pairs(out)
	used, most := num(status["Threads_connected"]), num(vars["max_connections"])
	r.put("product", product+" "+version).put("support", day(support)).put("connections", fmt.Sprintf("%d von %d", used, most)).put("used", used).put("max", most).put("path", strings.TrimRight(vars["datadir"], "/")).put("access", "manage").put("accessText", "Ansehen und bedienen").put("can", 1)
	r.put("listen", reach(vars["bind_address"], p.container != ""))
	if vars["skip_networking"] == "ON" {
		r.put("listen", "Nur von diesem Gerät")
	}
	if vars["have_ssl"] == "YES" || vars["ssl_cert"] != "" {
		r.put("ssl", "An")
	} else {
		r.put("ssl", "Aus")
	}
	if up := num(status["Uptime"]); up > 0 {
		r.put("started", time.Now().Add(-time.Duration(up)*time.Second).Truncate(time.Minute))
	}
	if asked, missed := num(status["Innodb_buffer_pool_read_requests"]), num(status["Innodb_buffer_pool_reads"]); asked > 0 {
		r.put("hit", percent(100*float64(asked-missed)/float64(asked)))
	}
	if vars["slow_query_log"] == "ON" {
		r.put("slow", plural(num(status["Slow_queries"]), "Abfrage seit dem Start", "Abfragen seit dem Start"))
	} else {
		r.put("slow", "Werden nicht aufgezeichnet")
	}
	if p.container == "" {
		r.put("free", freeOn(vars["datadir"]))
	}

	sessions, err := p.ask(ctx, mySessions)
	if err != nil {
		s.miss("sessions", err.Error())
	}
	waits, _ := p.ask(ctx, map[bool]string{true: myWaitsMaria, false: myWaitsMysql}[p.maria])
	s.add("sessions", mySessionRows(p.id, sessions, waits, time.Now())...)
	open := map[string]int64{}
	for _, x := range sessions {
		open[x.Get("database").Str()]++
	}

	list, err := p.ask(ctx, myDatabases)
	if err != nil {
		s.miss("databases", err.Error())
	}
	for _, d := range list {
		name, engines := d.Get("name").Str(), d.Get("engines").Str()
		db := row("id", p.id+"|"+name, "instance", p.id, "title", name, "engine", engines, "size", d.Get("size").Int(), "tables", d.Get("tables").Int(), "charset", d.Get("charset").Str(), "collation", d.Get("collation").Str(), "connections", open[name], "waste", d.Get("waste").Int(), "can", 1, "old", strings.Contains(engines, "MyISAM"),
			"backup", lastGood("mysql", p.id, "db.backup", name))
		s.add("databases", db)
	}

	if list, err = p.ask(ctx, map[bool]string{true: myUsersMaria, false: myUsersMysql}[p.maria]); err != nil {
		s.miss("users", err.Error())
	}
	for _, u := range list {
		if !truth(u.Get("role")) {
			s.add("users", myUserRow(p.id, u))
		}
	}
	myReplication(ctx, s, p)
	for _, k := range myKnown {
		v, ok := vars[k.name]
		if !ok {
			continue
		}
		when := "Sofort"
		if k.static {
			when = "Nach einem Neustart"
		}
		shown := onOff(v)
		if k.name != "slow_query_log" && k.name != "local_infile" && k.name != "require_secure_transport" && k.name != "log_bin" && k.name != "innodb_file_per_table" {
			shown = v
		}
		if k.bytes {
			shown = size(num(v))
		}
		s.add("settings", row("id", p.id+"|"+k.name, "instance", p.id, "title", k.name, "text", k.text, "value", v, "shown", shown, "when", when, "edit", !k.static, "can", 1))
	}
}

func num(text string) int64 { n, _ := strconv.ParseInt(strings.TrimSpace(text), 10, 64); return n }

func size(bytes int64) string {
	for _, u := range []struct {
		name string
		size int64
	}{{"GB", 1 << 30}, {"MB", 1 << 20}, {"KB", 1 << 10}} {
		if bytes >= u.size {
			return strings.Replace(strings.TrimSuffix(strconv.FormatFloat(float64(bytes)/float64(u.size), 'f', 1, 64), ".0"), ".", ",", 1) + " " + u.name
		}
	}
	return plural(bytes, "Byte", "Byte")
}

// truth: MariaDB liefert Ja und Nein in JSON als 0 und 1.
func truth(n sys.Node) bool { return n.Bool() || sys.Val(n.Int()) == 1 }

func mySessionRows(instance string, list, waits []sys.Node, now time.Time) []Row {
	waiting, holding := map[int64]int64{}, map[int64]int64{}
	for _, w := range waits {
		a, b := sys.Val(w.Get("waits").Int()), sys.Val(w.Get("holds").Int())
		waiting[a] = b
		holding[b]++
	}
	var rows []Row
	for _, x := range list {
		id, command, seconds := sys.Val(x.Get("id").Int()), x.Get("command").Str(), sys.Val(x.Get("time").Int())
		host := x.Get("host").Str()
		if i := strings.LastIndexByte(host, ':'); i > 0 && strings.Count(host, ":") == 1 {
			host = host[:i]
		}
		if host == "localhost" || host == "" {
			host = "Dieses Gerät"
		}
		r := row("id", fmt.Sprintf("%s|%d", instance, id), "instance", instance, "title", id, "user", x.Get("user").Str(), "device", host, "database", x.Get("database").Str(), "since", now.Add(-time.Duration(seconds)*time.Second).Truncate(time.Second), "query", mask(x.Get("query").Str()), "active", command == "Query", "can", 1)
		switch own := strings.Contains(command, "Daemon") || slices.Contains([]string{"system user", "event_scheduler"}, x.Get("user").Str()); {
		case own:
			r.put("can", 0).put("locked", "Das ist ein eigener Vorgang des Servers.").tone("Vom Server selbst", "outline")
		case waiting[id] != 0:
			r.put("blockedBy", waiting[id]).tone(fmt.Sprintf("Wartet auf %d", waiting[id]), "warn")
		case holding[id] != 0:
			r.tone("Hält "+plural(holding[id], "andere auf", "andere auf"), "bad")
		case command == "Sleep":
			r.tone("Ruht", "outline")
		case strings.HasPrefix(command, "Binlog"):
			r.tone("Versorgt einen Partner", "info")
		case seconds > 600:
			r.tone("Läuft lange", "warn")
		default:
			r.tone("Arbeitet", "info")
		}
		if n := holding[id]; n > 0 {
			r.put("blocks", n)
		}
		rows = append(rows, r)
	}
	return rows
}

func myUserRow(instance string, u sys.Node) Row {
	name, host, locked, super, plugin := u.Get("user").Str(), u.Get("host").Str(), truth(u.Get("locked")), truth(u.Get("super")), u.Get("plugin").Str()
	socket := strings.Contains(plugin, "socket")
	r := row("id", instance+"|"+name+"@"+host, "instance", instance, "title", cmp.Or(name, "(ohne Namen)"), "host", map[string]string{"%": "Überall", "localhost": "Nur dieses Gerät"}[host], "super", super, "on", !locked, "can", 1)
	if r["host"] == nil {
		r.put("host", host)
	}
	r.put("rights", map[bool]string{true: "Vollzugriff", false: "Einzelne Rechte"}[super])
	r.put("method", map[bool]string{true: "Systemkonto, ohne Kennwort", false: "Kennwort"}[socket])
	switch empty := truth(u.Get("empty")) && !socket && plugin != ""; {
	case locked:
		r.tone("Gesperrt", "outline")
	case empty || name == "":
		r.put("open", 1).tone("Ohne Kennwort", "bad")
	default:
		r.tone("Erlaubt", "ok")
	}
	if slices.Contains([]string{"root", "mysql", "mariadb.sys", "mysql.sys", "mysql.session", "mysql.infoschema", "debian-sys-maint", "healthcheck", ""}, name) {
		r.put("can", 0).put("locked", "Diesen Benutzer braucht der Server oder das System selbst.")
	}
	return r
}

func myReplication(ctx context.Context, s *State, p *myPlace) {
	out, err := p.run(ctx, "SHOW SLAVE STATUS\\G", toolLimit)
	if err != nil { // seit MySQL 8.4 nur noch mit dem neuen Namen
		if out, err = p.run(ctx, "SHOW REPLICA STATUS\\G", toolLimit); err != nil {
			s.miss("replication", err.Error())
			return
		}
	}
	x := map[string]string{}
	for _, line := range sys.Lines(out) {
		if k, v, ok := strings.Cut(strings.TrimSpace(line), ": "); ok {
			x[strings.NewReplacer("Master", "Source", "Slave", "Replica").Replace(k)] = strings.TrimSpace(v)
		}
	}
	if host := x["Source_Host"]; host != "" {
		lag := num(x["Seconds_Behind_Source"])
		r := row("id", p.id+"|source", "instance", p.id, "title", host, "role", "Dieser Server ist die Kopie", "error", cmp.Or(x["Last_SQL_Error"], x["Last_IO_Error"]))
		switch on := x["Replica_IO_Running"] == "Yes" && x["Replica_SQL_Running"] == "Yes"; {
		case !on:
			r.tone("Steht", "bad")
		case lag > 300:
			r.tone("Hängt hinterher", "warn").put("lag", span(lag)).put("lagSeconds", lag)
		default:
			r.tone("Aktuell", "ok").put("lag", span(lag)).put("lagSeconds", lag)
		}
		s.add("replication", r)
	}
	for _, session := range s.Tables["sessions"] {
		if session.text("instance") == p.id && session.text("state") == "Versorgt einen Partner" {
			s.add("replication", row("id", p.id+"|partner|"+session.text("device"), "instance", p.id, "title", session.text("device"), "role", "Holt Daten von hier").tone("Verbunden", "ok"))
		}
	}
}

// ---- Ändern ----

func myAt(ctx context.Context, instance string) (*myPlace, error) {
	for _, p := range myPlaces(ctx) {
		if p.id == instance && p.running {
			return p, p.connect(ctx)
		}
	}
	return nil, fail("Diese Instanz läuft gerade nicht.")
}

func myKill(command, message string) func(context.Context, *job, Row) (string, error) {
	return func(ctx context.Context, _ *job, r Row) (string, error) {
		p, err := myAt(ctx, r.text("instance"))
		if err != nil {
			return "", err
		}
		// Die Zeile ist frisch gelesen, die Nummer eine Zahl.
		_, err = p.run(ctx, command+strconv.FormatInt(r.number("title"), 10)+";", toolLimit)
		return message, err
	}
}

// literal macht aus einem Namen einen Text für SQL. Mit Rückstrich oder Anführungszeichen hinge die Bedeutung vom Modus des Servers ab.
func literal(text string) (string, error) {
	if text == "" || strings.ContainsAny(text, "\\'\"`\x00\n\r") {
		return "", fail("Mit den Sonderzeichen in diesem Namen kann Bastion nicht umgehen.")
	}
	return "'" + text + "'", nil
}

func myLogin(on bool) func(context.Context, *job, Row) (string, error) {
	return func(ctx context.Context, _ *job, r Row) (string, error) {
		p, err := myAt(ctx, r.text("instance"))
		if err != nil {
			return "", err
		}
		account := strings.TrimPrefix(r.text("id"), r.text("instance")+"|")
		cut := strings.LastIndexByte(account, '@')
		name, err := literal(account[:cut])
		if err != nil {
			return "", err
		}
		host, err := literal(account[cut+1:])
		if err != nil {
			return "", err
		}
		word, message := " ACCOUNT LOCK;", "Der Benutzer kann sich nicht mehr anmelden."
		if on {
			word, message = " ACCOUNT UNLOCK;", "Der Benutzer kann sich wieder anmelden."
		}
		_, err = p.run(ctx, "ALTER USER "+name+"@"+host+word, toolLimit)
		return message, err
	}
}

var (
	myValue = regexp.MustCompile(`^(?i)(\d+(?:\.\d+)?)([KMG]?)B?$`)
	myFile  = "zz-bastion.cnf"
)

func mySetting(ctx context.Context, j *job, r Row) (string, error) {
	i := slices.IndexFunc(myKnown, func(k mySettingInfo) bool { return k.name == r.text("title") && !k.static })
	if i < 0 {
		return "", fail("Diese Einstellung ändert Bastion nicht.")
	}
	value := strings.ToUpper(strings.ReplaceAll(strings.TrimSpace(j.values["value"]), " ", ""))
	switch value {
	case "AN", "ON":
		value = "1"
	case "AUS", "OFF":
		value = "0"
	}
	m := myValue.FindStringSubmatch(value)
	if m == nil {
		return "", fail("Bitte eine Zahl, bei Größen auch mit K, M oder G, zum Beispiel 512M.")
	}
	if m[2] != "" {
		n, err := strconv.ParseFloat(m[1], 64)
		if err != nil {
			return "", fail("Das ist keine Zahl.")
		}
		value = strconv.FormatInt(int64(n*float64(map[string]int64{"K": 1 << 10, "M": 1 << 20, "G": 1 << 30}[strings.ToUpper(m[2])])), 10)
	} else {
		value = m[1]
	}
	p, err := myAt(ctx, r.text("instance"))
	if err != nil {
		return "", err
	}
	name := myKnown[i].name
	if _, err = p.run(ctx, "SET GLOBAL "+name+" = "+value+";", toolLimit); err != nil {
		return "", err
	}
	if p.container != "" {
		return "Der Wert gilt sofort, aber nur bis zum nächsten Neustart des Containers.", nil
	}
	dir := myConfDir(p.maria)
	if dir == "" {
		return "Der Wert gilt sofort. In die Konfiguration konnte Bastion ihn nicht schreiben, nach einem Neustart ist er wieder weg.", nil
	}
	if err = remember(filepath.Join(dir, myFile), name, value); err != nil {
		return "", fail("Der Wert gilt sofort, ließ sich aber nicht dauerhaft speichern: " + err.Error())
	}
	return "Gespeichert, der Wert gilt sofort und auch nach einem Neustart.", nil
}

func myConfDir(maria bool) string {
	dirs := []string{"/etc/mysql/mysql.conf.d", "/etc/mysql/conf.d", "/etc/my.cnf.d"}
	if maria {
		dirs = []string{"/etc/mysql/mariadb.conf.d", "/etc/mysql/conf.d", "/etc/my.cnf.d"}
	}
	for _, d := range dirs {
		if sys.IsDir(d) {
			return d
		}
	}
	return ""
}

func myBackup(_ context.Context, j *job) ([]*work, error) {
	target, err := folder(j.values["folder"])
	if err != nil {
		return nil, err
	}
	keep, _ := strconv.Atoi(j.values["keep"])
	var all []*work
	for _, d := range targets(j) {
		instance, name, size := d.text("instance"), d.text("title"), d.number("size")
		all = append(all, &work{run{Op: "db.backup", Title: "Sicherung", Target: name, Instance: instance}, func(ctx context.Context, r *run) error {
			p, err := myAt(ctx, instance)
			if err != nil {
				return err
			}
			if err = room(target, size); err != nil {
				return err
			}
			r.Path = filepath.Join(target, fileName(map[bool]string{true: "mariadb", false: "mysql"}[p.maria], name)+".sql.gz")
			c := p.tool("mariadb-dump mysqldump", "--single-transaction", "--quick", "--routines", "--events", "--triggers", "--default-character-set=utf8mb4", "--databases", "--", name)
			c.Timeout = 12 * time.Hour
			r.Size, err = write(r.Path, func(w io.Writer) error {
				packed := gzip.NewWriter(w)
				text := &peek{w: packed}
				c.Output = text
				if code, _, errs := c.Split(ctx); code != 0 {
					return myWhy(errs)
				}
				if !strings.Contains(string(text.last), "-- Dump completed") {
					return fail("Die Sicherung ist unvollständig, am Ende fehlt der Abschluss.")
				}
				return packed.Close()
			})
			if err != nil {
				r.Path = ""
				return err
			}
			r.Message = "Gesichert nach " + r.Path + gone(expire("mysql", target, keep))
			return nil
		}})
	}
	if len(all) == 0 {
		return nil, fail("Es gibt keine Datenbank zum Sichern.")
	}
	return all, nil
}

// checkLine ist eine Zeile von mysqlcheck, die kein „OK“ ist: „shop.artikel  error : …“.
var checkLine = regexp.MustCompile(`(?mi)^(?:error|warning)\s*:\s*(.+)$`)

func myOptimize(_ context.Context, j *job) ([]*work, error) {
	var all []*work
	for _, d := range targets(j) {
		instance, name := d.text("instance"), d.text("title")
		all = append(all, &work{run{Op: "db.optimize", Title: "Prüfen und optimieren", Target: name, Instance: instance}, func(ctx context.Context, r *run) error {
			p, err := myAt(ctx, instance)
			if err != nil {
				return err
			}
			for _, step := range []string{"--check", "--optimize"} {
				args := []string{step, "--databases", "--", name}
				if step == "--check" {
					args = append([]string{"--auto-repair"}, args...)
				}
				c := p.tool("mariadb-check mysqlcheck", args...)
				c.Timeout = 12 * time.Hour
				code, out, errs := c.Split(ctx)
				if code != 0 {
					return myWhy(errs)
				}
				for _, m := range checkLine.FindAllStringSubmatch(out, -1) {
					if strings.Contains(m[0], "rror") {
						return fail("Eine Tabelle ist beschädigt: " + sys.Short(m[1], 300))
					}
				}
			}
			r.Message = "Alle Tabellen sind in Ordnung und optimiert."
			return nil
		}})
	}
	return all, nil
}
