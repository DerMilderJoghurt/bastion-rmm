//go:build linux

package srv

import (
	"cmp"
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

var postgres = service{key: "postgres", title: "PostgreSQL", read: readPostgres, actions: map[string]action{
	"backup.all":       {table: "instances", check: "can", long: pgBackup},
	"instance.reload":  {table: "instances", check: "reload", one: pgReload},
	"instance.restart": {table: "instances", check: "restart", one: restartOf(pgPlaces)},
	"db.backup":        {table: "databases", check: "can", long: pgBackup},
	"db.vacuum":        {table: "databases", check: "can", long: pgVacuum},
	"session.cancel":   {table: "sessions", check: "can", one: pgSession("pg_cancel_backend", "Die Abfrage ist abgebrochen.")},
	"session.kill":     {table: "sessions", check: "can", one: pgSession("pg_terminate_backend", "Die Sitzung ist beendet.")},
	"user.off":         {table: "users", check: "can", one: pgLogin(false)},
	"user.on":          {table: "users", check: "can", one: pgLogin(true)},
	"setting.set":      {table: "settings", check: "edit", one: pgSetting},
}}

// Bis dann gibt es Updates von PostgreSQL (postgresql.org/support/versioning).
var pgSupport = map[string]string{"10": "2022-11-10", "11": "2023-11-09", "12": "2024-11-21", "13": "2025-11-13", "14": "2026-11-12", "15": "2027-11-11", "16": "2028-11-09", "17": "2029-11-08", "18": "2030-11-14", "19": "2031-11-19"}

type pgPlace struct {
	place
	port, socket, data, version string
}

// ---- Finden ----

func pgPlaces(ctx context.Context) []*pgPlace {
	var list []*pgPlace
	seen := map[string]bool{}
	for _, pid := range processes("postgres", "postmaster") {
		if slices.Contains([]string{"postgres", "postmaster"}, strings.TrimSpace(sys.File("/proc/"+parent(pid)+"/comm"))) {
			continue
		}
		p := pgOfPid(pid)
		if p == nil || seen[p.data] {
			continue
		}
		seen[p.data] = true
		list = append(list, p)
	}
	// Debian und Ubuntu: je Cluster ein Ordner. Was hier nicht läuft, ist gestoppt.
	for _, conf := range glob("/etc/postgresql/*/*/postgresql.conf") {
		version, name := filepath.Base(filepath.Dir(filepath.Dir(conf))), filepath.Base(filepath.Dir(conf))
		text := sys.File(conf)
		data := cmp.Or(pgConf(text, "data_directory"), "/var/lib/postgresql/"+version+"/"+name)
		if seen[data] {
			continue
		}
		seen[data] = true
		port := cmp.Or(pgConf(text, "port"), "5432")
		list = append(list, &pgPlace{place: place{id: "port:" + port, title: "Port " + port + " (" + name + ")", unit: "postgresql@" + version + "-" + name + ".service", source: "Paket des Systems"}, port: port, data: data, version: version})
	}
	for _, file := range slices.Concat([]string{"/var/lib/pgsql/data/PG_VERSION"}, glob("/var/lib/pgsql/*/data/PG_VERSION")) {
		data, version := filepath.Dir(file), strings.TrimSpace(sys.File(file))
		if version == "" || seen[data] {
			continue
		}
		seen[data] = true
		port := cmp.Or(pgConf(sys.File(data+"/postgresql.conf"), "port"), "5432")
		list = append(list, &pgPlace{place: place{id: "port:" + port, title: "Port " + port, unit: knownUnit(ctx, "postgresql-"+version+".service", "postgresql.service"), source: "Paket des Systems"}, port: port, data: data, version: version})
	}
	for _, c := range containers(ctx) {
		if c.has("PG_MAJOR", "PGDATA") || strings.Contains(c.imageName(), "postgres") && c.has("POSTGRES_USER", "POSTGRES_PASSWORD", "POSTGRESQL_PASSWORD") {
			list = append(list, &pgPlace{place: c, port: "5432"})
		}
	}
	// Zwei Cluster mit gleichem Port, von denen höchstens einer läuft: Beide brauchen eine eigene Kennung.
	ids := map[string]bool{}
	for _, p := range list {
		if ids[p.id] {
			p.id += ":" + p.data
		}
		ids[p.id] = true
	}
	return list
}

func glob(pattern string) []string { list, _ := filepath.Glob(pattern); return list }

var pgLine = regexp.MustCompile(`(?m)^\s*(\w+)\s*=?\s*(?:'([^']*)'|([^\s#']+))`)

func pgConf(text, key string) string {
	value := ""
	for _, m := range pgLine.FindAllStringSubmatch(text, -1) {
		if m[1] == key {
			value = cmp.Or(m[2], m[3])
		}
	}
	return value
}

// pgOfPid liest postmaster.pid im Datenordner: Nummer, Ordner, Start, Port, Ordner des Sockets.
func pgOfPid(pid string) *pgPlace {
	args := strings.Split(raw("/proc/"+pid+"/cmdline"), "\x00")
	data := ""
	for i, a := range args {
		if a == "-D" && i+1 < len(args) {
			data = args[i+1]
		} else if strings.HasPrefix(a, "-D") && len(a) > 2 {
			data = a[2:]
		}
	}
	if data == "" {
		for _, v := range strings.Split(raw("/proc/"+pid+"/environ"), "\x00") {
			if rest, ok := strings.CutPrefix(v, "PGDATA="); ok {
				data = rest
			}
		}
	}
	lines := strings.Split(sys.File(data+"/postmaster.pid"), "\n")
	if data == "" || len(lines) < 5 {
		return nil
	}
	p := &pgPlace{port: strings.TrimSpace(lines[3]), socket: strings.TrimSpace(lines[4]), data: data, version: strings.TrimSpace(sys.File(data + "/PG_VERSION"))}
	begun, _ := strconv.ParseInt(strings.TrimSpace(lines[2]), 10, 64)
	p.place = place{id: "port:" + p.port, title: "Port " + p.port, source: "Auf dem Gerät installiert", running: true, started: time.Unix(begun, 0), unit: unitOfPid(pid), account: ownerOf(data)}
	if p.unit != "" {
		p.source = "Dienst " + p.unit
	}
	return p
}

// ---- Fragen ----

// Im Container liest die Shell Benutzer und Kennwort aus dessen eigener Umgebung. Sie verlassen ihn nicht.
const pgInside = `PGUSER="${POSTGRES_USER:-${POSTGRESQL_USERNAME:-postgres}}"
[ -n "$POSTGRES_USER_FILE" ] && [ -r "$POSTGRES_USER_FILE" ] && PGUSER="$(cat "$POSTGRES_USER_FILE")"
PGPASSWORD="${POSTGRES_PASSWORD:-${POSTGRESQL_PASSWORD:-$POSTGRESQL_POSTGRES_PASSWORD}}"
for f in "$POSTGRES_PASSWORD_FILE" "$POSTGRESQL_PASSWORD_FILE"; do [ -n "$f" ] && [ -r "$f" ] && PGPASSWORD="$(cat "$f")"; done
export PGUSER PGPASSWORD PGAPPNAME=bastion
exec "$@"`

func (p *pgPlace) tool(args ...string) sys.Command {
	if p.container != "" {
		return p.inside(pgInside, args...)
	}
	// Bei mehreren Fassungen auf einem Gerät passt nur das Programm der eigenen.
	if own := sys.First("/usr/lib/postgresql/"+p.version+"/bin/"+args[0], "/usr/pgsql-"+p.version+"/bin/"+args[0]); own != "" {
		args[0] = own
	}
	c := p.command(args...)
	c.Env = map[string]string{"PGHOST": p.socket, "PGPORT": p.port, "PGAPPNAME": "bastion"}
	return c
}

// conninfo nennt eine Datenbank so, dass ihr Name nicht als Verbindungsangabe gelesen wird.
func conninfo(database string) string {
	return "dbname='" + strings.NewReplacer(`\`, `\\`, `'`, `\'`).Replace(database) + "'"
}

// run führt SQL aus. Angaben kommen als Variablen und nie in den Text: :'name' wird ein Wert, :"name" ein Bezeichner.
func (p *pgPlace) run(ctx context.Context, database, sql string, limit time.Duration, values ...string) (string, error) {
	args := []string{"psql", "-X", "-q", "-A", "-t", "-w", "-v", "ON_ERROR_STOP=1", "-v", "VERBOSITY=terse"}
	for i := 0; i+1 < len(values); i += 2 {
		args = append(args, "-v", values[i]+"="+values[i+1])
	}
	c := p.tool(append(args, "-d", conninfo(database))...)
	c.Stdin, c.Timeout = sql, limit
	code, out, errs := c.Split(ctx)
	if code != 0 {
		return "", pgWhy(errs)
	}
	return out, nil
}

func pgWhy(output string) error {
	line := strings.TrimSpace(output)
	if i := strings.Index(line, "ERROR:"); i >= 0 {
		line = line[i+6:]
	} else if i = strings.Index(line, "FATAL:"); i >= 0 {
		line = line[i+6:]
	}
	line = strings.TrimSpace(strings.SplitN(strings.TrimSpace(line), "\n", 2)[0])
	switch {
	case line == sys.Timeout:
		return fail("PostgreSQL hat nicht rechtzeitig geantwortet.")
	case strings.Contains(line, "Peer authentication failed"), strings.Contains(line, "password authentication failed"), strings.Contains(line, "no password supplied"):
		return fail("PostgreSQL lässt Bastion nicht hinein. In pg_hba.conf muss die Anmeldung über den lokalen Socket erlaubt sein („local all postgres peer“).")
	case strings.Contains(line, "too many clients"), strings.Contains(line, "remaining connection slots"):
		return fail("Alle Verbindungen sind belegt, PostgreSQL nimmt keine weitere an.")
	case line == "":
		return fail("PostgreSQL hat ohne Angabe von Gründen abgelehnt.")
	}
	return fail("PostgreSQL meldet: " + sys.Short(line, 300))
}

// ask liest Zeilen als JSON.
func (p *pgPlace) ask(ctx context.Context, database, sql string, values ...string) ([]sys.Node, error) {
	out, err := p.run(ctx, database, "SELECT coalesce(json_agg(row_to_json(t)), '[]') FROM ("+sql+") t;", toolLimit, values...)
	if err != nil {
		return nil, err
	}
	n, err := sys.Parse(out)
	if err != nil {
		return nil, fail("Die Antwort von PostgreSQL ist unlesbar.")
	}
	return n.Items(), nil
}

const (
	pgServer = `SELECT current_setting('server_version') AS version, current_setting('server_version_num')::int AS num, current_setting('data_directory') AS data, extract(epoch FROM pg_postmaster_start_time())::bigint AS started,
  current_setting('listen_addresses') AS listen, current_setting('ssl') AS ssl, current_setting('autovacuum') AS vacuum, current_setting('max_connections')::int AS max, (SELECT count(*) FROM pg_stat_activity WHERE backend_type = 'client backend') AS used,
  (SELECT round(100.0 * sum(blks_hit) / nullif(sum(blks_hit) + sum(blks_read), 0), 1) FROM pg_stat_database) AS hit, (SELECT rolsuper FROM pg_roles WHERE rolname = current_user) AS super, pg_is_in_recovery() AS standby,
  (SELECT string_agg(name, ', ') FROM pg_settings WHERE pending_restart) AS pending`
	pgDatabases = `SELECT d.datname AS name, pg_get_userbyid(d.datdba) AS owner, CASE WHEN has_database_privilege(d.oid, 'CONNECT') THEN pg_database_size(d.oid) END AS size, pg_encoding_to_char(d.encoding) AS encoding, d.datcollate AS collation, d.datallowconn AS allowed,
  coalesce(s.numbackends, 0) AS connections, round(100.0 * s.blks_hit / nullif(s.blks_hit + s.blks_read, 0), 1) AS hit, s.deadlocks, round(100.0 * age(d.datfrozenxid) / 2000000000) AS age
  FROM pg_database d LEFT JOIN pg_stat_database s ON s.datid = d.oid WHERE NOT d.datistemplate ORDER BY d.datname`
	// Vor Version 14 heißt „hält auf“ gleich, pg_blocking_pids gibt es seit 9.6.
	pgSessions = `SELECT a.pid, a.usename AS "user", host(a.client_addr) AS address, a.datname AS database, a.state, extract(epoch FROM CASE WHEN a.state = 'active' THEN a.query_start ELSE a.state_change END)::bigint AS since, extract(epoch FROM now() - a.xact_start)::bigint AS open,
  left(a.query, 2000) AS query, a.application_name AS program, a.wait_event_type AS wait, pg_blocking_pids(a.pid) AS blockers, extract(epoch FROM a.backend_start)::bigint AS begun
  FROM pg_stat_activity a WHERE a.backend_type = 'client backend' AND a.pid <> pg_backend_pid() ORDER BY a.pid`
	pgUsers = `SELECT r.rolname AS name, r.rolsuper AS super, r.rolcreatedb AS createdb, r.rolcreaterole AS createrole, r.rolreplication AS replication, r.rolbypassrls AS bypass, r.rolcanlogin AS login, r.rolconnlimit AS "limit", extract(epoch FROM CASE WHEN isfinite(r.rolvaliduntil) THEN r.rolvaliduntil END)::bigint AS until,
  r.rolname = current_user AS own, r.oid = 10 AS first, ARRAY(SELECT g.rolname FROM pg_auth_members m JOIN pg_roles g ON g.oid = m.roleid WHERE m.member = r.oid ORDER BY 1) AS member FROM pg_roles r WHERE r.rolname NOT LIKE 'pg\_%' ORDER BY r.rolname`
	pgStandbys = `SELECT application_name AS name, host(client_addr) AS address, state, sync_state AS mode, pg_wal_lsn_diff(CASE WHEN pg_is_in_recovery() THEN NULL ELSE pg_current_wal_lsn() END, replay_lsn) AS behind, extract(epoch FROM replay_lag)::bigint AS lag FROM pg_stat_replication ORDER BY 1`
	pgSlots    = `SELECT slot_name AS name, slot_type AS type, active, pg_wal_lsn_diff(CASE WHEN pg_is_in_recovery() THEN NULL ELSE pg_current_wal_lsn() END, restart_lsn) AS held FROM pg_replication_slots ORDER BY 1`
	pgReceiver = `SELECT status, sender_host AS host, sender_port AS port, extract(epoch FROM now() - pg_last_xact_replay_timestamp())::bigint AS lag, pg_last_wal_receive_lsn() = pg_last_wal_replay_lsn() AS even FROM pg_stat_wal_receiver`
	pgSettings = `SELECT name, current_setting(name) AS value, boot_val AS boot, unit, context, sourcefile AS file, pending_restart AS pending, vartype AS type FROM pg_settings WHERE name = ANY(string_to_array(:'names', ','))`
)

// pgKnown sind die Einstellungen, die Bastion zeigt, mit einer Erklärung in einfachen Worten.
var pgKnown = [][2]string{
	{"max_connections", "So viele Verbindungen nimmt der Server höchstens an."},
	{"shared_buffers", "Eigener Zwischenspeicher. Üblich ist ein Viertel des Arbeitsspeichers."},
	{"effective_cache_size", "Schätzung, wie viel Zwischenspeicher insgesamt da ist. Üblich ist die Hälfte bis drei Viertel des Arbeitsspeichers."},
	{"work_mem", "Speicher je Sortierung einer Abfrage. Zu viel davon lässt den Speicher ausgehen, wenn viele zugleich arbeiten."},
	{"maintenance_work_mem", "Speicher für Aufräumen und neue Indexe."},
	{"max_wal_size", "So groß darf das Protokoll zwischen zwei Sicherungspunkten werden."},
	{"wal_keep_size", "So viel Protokoll hebt der Server für Partner auf, die hinterherhängen."},
	{"max_slot_wal_keep_size", "Höchstens so viel Protokoll hält ein abgehängter Partner zurück. -1 = ohne Grenze, dann kann die Platte volllaufen."},
	{"autovacuum", "Räumt gelöschte Zeilen von selbst auf. Sollte immer an sein."},
	{"statement_timeout", "Bricht Abfragen nach dieser Zeit ab. 0 = nie."},
	{"idle_in_transaction_session_timeout", "Trennt Verbindungen, die eine Transaktion offen lassen und nichts tun. 0 = nie."},
	{"log_min_duration_statement", "Schreibt Abfragen ins Protokoll, die länger dauern. -1 = keine."},
	{"listen_addresses", "Auf diesen Adressen nimmt der Server Verbindungen an. localhost = nur von diesem Gerät."},
	{"ssl", "Verschlüsselte Verbindungen möglich."},
	{"password_encryption", "So speichert der Server neue Kennwörter. md5 ist veraltet."},
}

// ---- Lesen ----

func readPostgres(ctx context.Context) *State {
	places := pgPlaces(ctx)
	if len(places) == 0 {
		return nil
	}
	return each(newState("instances", "databases", "sessions", "users", "replication", "settings"), places, func(s *State, p *pgPlace) { pgRead(ctx, s, p) })
}

func productName(version string) string {
	major, _, _ := strings.Cut(version, ".")
	return strings.TrimSpace("PostgreSQL " + major)
}

func pgRead(ctx context.Context, s *State, p *pgPlace) {
	r := row("id", p.id, "title", p.title, "product", productName(p.version), "source", p.source, "path", p.data, "run", p.running, "restart", p.canRestart(), "can", 0, "reload", 0, "access", "none", "started", p.started)
	s.add("instances", r)
	if !p.running {
		r.tone("Gestoppt", "bad")
		return
	}
	r.tone("Läuft", "ok")
	list, err := p.ask(ctx, "postgres", pgServer)
	if err != nil || len(list) == 0 {
		if err == nil {
			err = fail("PostgreSQL hat nicht geantwortet.")
		}
		r.put("accessText", "Kein Zugriff").put("note", err.Error()).put("tone", "warn")
		s.miss("databases", err.Error())
		sys.Note(ctx)
		return
	}
	x := list[0]
	version, _, _ := strings.Cut(x.Get("version").Str(), " ")
	major, _, _ := strings.Cut(version, ".")
	used, most, can := sys.Val(x.Get("used").Int()), sys.Val(x.Get("max").Int()), x.Get("super").Bool()
	r.put("product", "PostgreSQL "+version).put("support", day(pgSupport[major])).put("connections", fmt.Sprintf("%d von %d", used, most)).put("used", used).put("max", most).put("path", x.Get("data").Str()).put("started", unixOf(x.Get("started")))
	r.put("listen", reach(x.Get("listen").Str(), p.container != "")).put("ssl", onOff(x.Get("ssl").Str())).put("vacuum", onOff(x.Get("vacuum").Str())).put("can", can).put("reload", can).put("pending", x.Get("pending").Str())
	if hit := x.Get("hit").Real(); hit != nil {
		r.put("hit", percent(*hit))
	}
	if can {
		r.put("access", "manage").put("accessText", "Ansehen und bedienen")
	} else {
		r.put("access", "view").put("accessText", "Nur ansehen")
	}
	if p.container == "" {
		r.put("free", freeOn(x.Get("data").Str()))
	}
	if names := x.Get("pending").Str(); names != "" {
		r.put("note", "Diese Einstellungen gelten erst nach einem Neustart: "+names)
	}

	if list, err = p.ask(ctx, "postgres", pgDatabases); err != nil {
		s.miss("databases", err.Error())
	}
	for _, d := range list {
		name := d.Get("name").Str()
		// Die Datenbank „postgres“ ist auf jedem Server leer da. Sie zählt nur, wenn etwas darin liegt.
		if name == "postgres" && len(list) > 1 && sys.Val(d.Get("size").Int()) < 12<<20 {
			continue
		}
		db := row("id", p.id+"|"+name, "instance", p.id, "title", name, "owner", d.Get("owner").Str(), "size", d.Get("size").Int(), "connections", d.Get("connections").Int(), "encoding", d.Get("encoding").Str(), "collation", d.Get("collation").Str(), "deadlocks", d.Get("deadlocks").Int(), "age", d.Get("age").Int(),
			"can", can && d.Get("allowed").Bool(), "backup", lastGood("postgres", p.id, "db.backup", name))
		if hit := d.Get("hit").Real(); hit != nil {
			db.put("hit", percent(*hit))
		}
		if !d.Get("allowed").Bool() {
			db.put("locked", "Diese Datenbank nimmt keine Verbindungen an.")
		}
		s.add("databases", db)
	}

	if list, err = p.ask(ctx, "postgres", pgSessions); err != nil {
		s.miss("sessions", err.Error())
	}
	s.add("sessions", pgSessionRows(p.id, list, can, time.Now())...)

	if list, err = p.ask(ctx, "postgres", pgUsers); err != nil {
		s.miss("users", err.Error())
	}
	for _, u := range list {
		s.add("users", pgUserRow(p.id, u, can))
	}
	pgReplication(ctx, s, p, can, x.Get("standby").Bool())

	names := make([]string, len(pgKnown))
	for i, k := range pgKnown {
		names[i] = k[0]
	}
	if list, err = p.ask(ctx, "postgres", pgSettings, "names", strings.Join(names, ",")); err != nil {
		s.miss("settings", err.Error())
	}
	byName := map[string]sys.Node{}
	for _, v := range list {
		byName[v.Get("name").Str()] = v
	}
	for _, k := range pgKnown {
		v, ok := byName[k[0]]
		if !ok {
			continue
		}
		when, edit := "Sofort", can && v.Get("context").Str() != "internal"
		if v.Get("context").Str() == "postmaster" {
			when = "Nach einem Neustart"
		}
		set := row("id", p.id+"|"+k[0], "instance", p.id, "title", k[0], "text", k[1], "value", v.Get("value").Str(), "fallback", unit(v.Get("boot").Str(), v.Get("unit").Str()), "when", when, "source", v.Get("file").Str(), "edit", edit, "can", can)
		if v.Get("pending").Bool() {
			set.put("when", "Wartet auf einen Neustart").put("tone", "warn")
		}
		s.add("settings", set)
	}
}

// unit rechnet eine Vorgabe in die Schreibweise um, in der auch der Wert steht: „16384“ mit „8kB“ wird zu „128MB“.
func unit(value, unit string) string {
	factor := map[string]int64{"B": 1, "kB": 1 << 10, "8kB": 8 << 10, "MB": 1 << 20, "16MB": 16 << 20, "GB": 1 << 30}[unit]
	n, err := strconv.ParseInt(value, 10, 64)
	switch {
	case err != nil || n <= 0:
		return value
	case factor == 0:
		return value + unit
	}
	n *= factor
	for _, u := range []struct {
		name string
		size int64
	}{{"GB", 1 << 30}, {"MB", 1 << 20}, {"kB", 1 << 10}} {
		if n%u.size == 0 {
			return strconv.FormatInt(n/u.size, 10) + u.name
		}
	}
	return strconv.FormatInt(n, 10) + "B"
}

func unixOf(n sys.Node) time.Time {
	if v := n.Int(); v != nil && *v > 0 {
		return time.Unix(*v, 0)
	}
	return time.Time{}
}

func onOff(v string) string {
	switch strings.ToLower(v) {
	case "on", "1", "yes", "true":
		return "An"
	case "off", "0", "no", "false":
		return "Aus"
	}
	return v
}

// reach sagt, von wo der Dienst erreichbar ist.
func reach(listen string, container bool) string {
	if container {
		return "Netz des Containers"
	}
	var others []string
	for _, a := range strings.FieldsFunc(listen, func(r rune) bool { return r == ',' || r == ' ' }) {
		switch {
		case a == "*" || a == "0.0.0.0" || a == "::":
			return "Allen Netzen des Geräts"
		case a != "localhost" && a != "::1" && !strings.HasPrefix(a, "127."):
			others = append(others, a)
		}
	}
	if others == nil {
		return "Nur von diesem Gerät"
	}
	return strings.Join(others, ", ")
}

func pgSessionRows(instance string, list []sys.Node, can bool, now time.Time) []Row {
	blocks := map[int64]int64{}
	for _, x := range list {
		for _, b := range x.Get("blockers").Items() {
			blocks[sys.Val(b.Int())]++
		}
	}
	var rows []Row
	for _, x := range list {
		pid, since, active := sys.Val(x.Get("pid").Int()), unixOf(x.Get("since")), x.Get("state").Str() == "active"
		r := row("id", fmt.Sprintf("%s|%d|%d", instance, pid, sys.Val(x.Get("begun").Int())), "instance", instance, "title", pid, "user", x.Get("user").Str(), "device", cmp.Or(x.Get("address").Str(), "Dieses Gerät"), "database", x.Get("database").Str(), "since", since, "program", x.Get("program").Str(), "active", active, "can", can,
			"query", mask(x.Get("query").Str()))
		if blocked := x.Get("blockers").Items(); len(blocked) > 0 {
			r.put("blockedBy", blocked[0].Int()).tone(fmt.Sprintf("Wartet auf %d", sys.Val(blocked[0].Int())), "warn")
		} else if n := blocks[pid]; n > 0 {
			r.put("blocks", n).tone("Hält "+plural(n, "andere auf", "andere auf"), "bad")
		} else if active && now.Sub(since) > 10*time.Minute {
			r.tone("Läuft lange", "warn")
		} else if active {
			r.tone("Arbeitet", "info")
		} else if strings.HasPrefix(x.Get("state").Str(), "idle in transaction") {
			r.tone("Transaktion offen", "outline")
			if sys.Val(x.Get("open").Int()) > 600 {
				r.put("tone", "warn")
			}
		} else {
			r.tone("Ruht", "outline")
		}
		if n := blocks[pid]; n > 0 {
			r.put("blocks", n)
		}
		if w := x.Get("wait").Str(); w != "" && w != "Client" && w != "Activity" {
			r.put("wait", w)
		}
		rows = append(rows, r)
	}
	return rows
}

var (
	sqlComment = regexp.MustCompile(`(?s)/\*.*?\*/|--[^\n]*`)
	sqlText    = regexp.MustCompile(`(?s)'(?:[^'\\]|\\.|'')*(?:'|$)|\$(\w*)\$.*?(?:\$\w*\$|$)`)
	sqlNumber  = regexp.MustCompile(`\b\d+(?:\.\d+)?\b`)
	sqlSpace   = regexp.MustCompile(`\s+`)
	sqlSecret  = regexp.MustCompile(`(?i)\b(password|identified)\b.*`)
)

// mask nimmt aus einer Abfrage alle Werte heraus: Darin stehen Namen, Nummern und manchmal Kennwörter.
func mask(sql string) string {
	sql = sqlComment.ReplaceAllString(sqlText.ReplaceAllString(sql, "…"), " ")
	sql = sqlNumber.ReplaceAllString(sqlSecret.ReplaceAllString(sql, "$1 …"), "…")
	return sys.Short(strings.TrimSpace(sqlSpace.ReplaceAllString(sql, " ")), 200)
}

func pgUserRow(instance string, u sys.Node, can bool) Row {
	name, super := u.Get("name").Str(), u.Get("super").Bool()
	var rights, member []string
	for _, x := range [][2]string{{"super", "Vollzugriff"}, {"createdb", "Datenbanken anlegen"}, {"createrole", "Benutzer verwalten"}, {"replication", "Replikation"}, {"bypass", "Umgeht Zeilenrechte"}} {
		if u.Get(x[0]).Bool() {
			rights = append(rights, x[1])
		}
	}
	for _, m := range u.Get("member").Items() {
		member = append(member, m.Str())
	}
	until := unixOf(u.Get("until"))
	r := row("id", instance+"|"+name, "instance", instance, "title", name, "rights", cmp.Or(strings.Join(rights, "\n"), "Normale Rechte"), "member", member, "until", until, "on", u.Get("login").Bool(), "super", super, "can", can)
	if n := u.Get("limit").Int(); n != nil && *n >= 0 {
		r.put("limit", *n)
	}
	switch {
	case !u.Get("login").Bool():
		r.tone("Aus", "outline")
	case !until.IsZero() && until.Before(time.Now()):
		r.tone("Kennwort abgelaufen", "warn")
	default:
		r.tone("Erlaubt", "ok")
	}
	if u.Get("own").Bool() || u.Get("first").Bool() {
		r.put("can", 0).put("locked", "Diesen Benutzer braucht PostgreSQL selbst.")
	}
	return r
}

func pgReplication(ctx context.Context, s *State, p *pgPlace, can, standby bool) {
	held := map[string]bool{}
	list, err := p.ask(ctx, "postgres", pgStandbys)
	if err != nil {
		s.miss("replication", err.Error())
	}
	for _, x := range list {
		name, lag := x.Get("name").Str(), sys.Val(x.Get("lag").Int())
		held[name] = true
		r := row("id", p.id+"|standby|"+name+"|"+x.Get("address").Str(), "instance", p.id, "title", cmp.Or(name, x.Get("address").Str()), "role", "Holt Daten von hier", "address", x.Get("address").Str(), "lag", span(lag), "lagSeconds", lag, "held", x.Get("behind").Int(), "mode", map[string]string{"async": "Versetzt", "sync": "Gleichzeitig", "quorum": "Gleichzeitig (Mehrheit)", "potential": "Ersatz"}[x.Get("mode").Str()], "can", can)
		if x.Get("state").Str() == "streaming" && lag < 300 {
			r.tone("Aktuell", "ok")
		} else if x.Get("state").Str() == "streaming" {
			r.tone("Hängt hinterher", "warn")
		} else {
			r.tone("Holt auf", "warn")
		}
		s.add("replication", r)
	}
	if list, err = p.ask(ctx, "postgres", pgSlots); err != nil {
		s.miss("replication", err.Error())
	}
	for _, x := range list {
		name := x.Get("name").Str()
		if x.Get("active").Bool() && held[name] {
			continue
		}
		r := row("id", p.id+"|slot|"+name, "instance", p.id, "title", name, "role", "Vorgemerkter Platz", "held", x.Get("held").Int(), "slot", name, "mode", map[string]string{"physical": "Ganzer Server", "logical": "Einzelne Tabellen"}[x.Get("type").Str()], "can", can)
		if x.Get("active").Bool() {
			r.tone("Aktiv", "ok")
		} else {
			r.tone("Holt nichts ab", "bad")
		}
		s.add("replication", r)
	}
	if !standby {
		return
	}
	list, _ = p.ask(ctx, "postgres", pgReceiver)
	r := row("id", p.id+"|source", "instance", p.id, "title", "Quelle", "role", "Dieser Server ist die Kopie", "can", can).tone("Keine Verbindung zur Quelle", "bad")
	for _, x := range list {
		lag := sys.Val(x.Get("lag").Int())
		if x.Get("even").Bool() {
			lag = 0 // Ohne Änderungen an der Quelle wächst sonst nur der Abstand zur letzten.
		}
		r.put("title", cmp.Or(x.Get("host").Str(), "Quelle")).put("address", strings.Trim(x.Get("host").Str()+":"+x.Get("port").Text(), ":")).put("lag", span(lag)).put("lagSeconds", lag)
		if x.Get("status").Str() == "streaming" && lag < 300 {
			r.tone("Aktuell", "ok")
		} else {
			r.tone("Hängt hinterher", "warn")
		}
	}
	s.add("replication", r)
}

// ---- Ändern ----

func pgAt(ctx context.Context, instance string) (*pgPlace, error) {
	for _, p := range pgPlaces(ctx) {
		if p.id == instance && p.running {
			return p, nil
		}
	}
	return nil, fail("Diese Instanz läuft gerade nicht.")
}

// restartOf startet eine Instanz neu, gleich ob Dienst oder Container.
func restartOf[T interface{ at() *place }](places func(context.Context) []T) func(context.Context, *job, Row) (string, error) {
	return func(ctx context.Context, _ *job, r Row) (string, error) {
		for _, x := range places(ctx) {
			if p := x.at(); p.id == r.text("id") {
				if err := p.restart(ctx); err != nil {
					return "", err
				}
				time.Sleep(2 * time.Second) // Danach liest der Agent den neuen Stand.
				return "Neu gestartet.", nil
			}
		}
		return "", fail("Diese Instanz gibt es nicht mehr.")
	}
}

func (p *place) at() *place { return p }

func pgReload(ctx context.Context, _ *job, r Row) (string, error) {
	p, err := pgAt(ctx, r.text("id"))
	if err != nil {
		return "", err
	}
	if _, err = p.run(ctx, "postgres", "SELECT pg_reload_conf();", toolLimit); err != nil {
		return "", err
	}
	time.Sleep(500 * time.Millisecond)
	return "Die Einstellungen sind neu geladen.", nil
}

// pgSession prüft den Beginn der Sitzung mit: Nummern vergibt das System mit der Zeit neu.
func pgSession(function, message string) func(context.Context, *job, Row) (string, error) {
	return func(ctx context.Context, _ *job, r Row) (string, error) {
		p, err := pgAt(ctx, r.text("instance"))
		if err != nil {
			return "", err
		}
		begun := r.text("id")[strings.LastIndexByte(r.text("id"), '|')+1:]
		out, err := p.run(ctx, "postgres", "SELECT "+function+"(pid) FROM pg_stat_activity WHERE pid = :'pid'::int AND extract(epoch FROM backend_start)::bigint = :'begun'::bigint;", toolLimit, "pid", strconv.FormatInt(r.number("title"), 10), "begun", begun)
		if err != nil {
			return "", err
		}
		if strings.TrimSpace(out) != "t" {
			return "", fail("Diese Sitzung gibt es nicht mehr.")
		}
		return message, nil
	}
}

func pgLogin(on bool) func(context.Context, *job, Row) (string, error) {
	return func(ctx context.Context, _ *job, r Row) (string, error) {
		p, err := pgAt(ctx, r.text("instance"))
		if err != nil {
			return "", err
		}
		word, message := "NOLOGIN", "Der Benutzer kann sich nicht mehr anmelden."
		if on {
			word, message = "LOGIN", "Der Benutzer kann sich wieder anmelden."
		}
		_, err = p.run(ctx, "postgres", `ALTER ROLE :"name" `+word+";", toolLimit, "name", r.text("title"))
		return message, err
	}
}

func pgSetting(ctx context.Context, j *job, r Row) (string, error) {
	p, err := pgAt(ctx, r.text("instance"))
	if err != nil {
		return "", err
	}
	name, value := r.text("title"), strings.TrimSpace(j.values["value"])
	if !slices.ContainsFunc(pgKnown, func(k [2]string) bool { return k[0] == name }) {
		return "", fail("Diese Einstellung ändert Bastion nicht.")
	}
	sql := `ALTER SYSTEM SET :"name" = :'value';`
	if value == "" {
		sql = `ALTER SYSTEM RESET :"name";`
	}
	if name == "listen_addresses" {
		// Eine Liste braucht jeden Teil als eigenen Wert, als ein einziger Text würde sie zu einem Namen in Anführungszeichen.
		return "", fail("Die Adressen änderst du besser von Hand in der postgresql.conf: Ein Fehler darin sperrt alle Programme aus.")
	}
	if _, err = p.run(ctx, "postgres", sql, toolLimit, "name", name, "value", value); err != nil {
		return "", err
	}
	if _, err = p.run(ctx, "postgres", "SELECT pg_reload_conf();", toolLimit); err != nil {
		return "", err
	}
	time.Sleep(500 * time.Millisecond)
	if strings.Contains(r.text("when"), "Neustart") {
		return "Gespeichert. Der Wert gilt erst nach einem Neustart von PostgreSQL.", nil
	}
	return "Gespeichert, der Wert gilt sofort.", nil
}

// targets macht aus den gewählten Zeilen eine Liste von Datenbanken. Bei einer Instanz sind es alle.
func targets(j *job) []Row {
	var list []Row
	for _, r := range j.rows {
		if r["instance"] != nil {
			list = append(list, r)
			continue
		}
		for _, d := range j.state.Tables["databases"] {
			if d.text("instance") == r.text("id") && d.number("can") == 1 {
				list = append(list, d)
			}
		}
	}
	return list
}

func pgBackup(_ context.Context, j *job) ([]*work, error) {
	target, err := folder(j.values["folder"])
	if err != nil {
		return nil, err
	}
	keep, _ := strconv.Atoi(j.values["keep"])
	var all []*work
	for _, d := range targets(j) {
		instance, name, size := d.text("instance"), d.text("title"), d.number("size")
		all = append(all, &work{run{Op: "db.backup", Title: "Sicherung", Target: name, Instance: instance}, func(ctx context.Context, r *run) error {
			p, err := pgAt(ctx, instance)
			if err != nil {
				return err
			}
			if err = room(target, size); err != nil {
				return err
			}
			r.Path = filepath.Join(target, fileName("postgresql", name)+".dump")
			c := p.tool("pg_dump", "-Fc", "-w", "-d", conninfo(name))
			c.Timeout = 12 * time.Hour
			r.Size, err = write(r.Path, func(w io.Writer) error {
				head := &peek{w: w}
				c.Output = head
				if code, _, errs := c.Split(ctx); code != 0 {
					return pgWhy(strings.Replace(errs, "pg_dump: error:", "ERROR:", 1))
				}
				if !strings.HasPrefix(string(head.first), "PGDMP") {
					return fail("Die Sicherung ist unvollständig.")
				}
				return nil
			})
			if err != nil {
				r.Path = ""
				return err
			}
			r.Message = "Gesichert nach " + r.Path + gone(expire("postgres", target, keep))
			return nil
		}})
	}
	if len(all) == 0 {
		return nil, fail("Es gibt keine Datenbank zum Sichern.")
	}
	return all, nil
}

func gone(n int) string {
	if n == 0 {
		return ""
	}
	return ". " + plural(int64(n), "alte Sicherung gelöscht", "alte Sicherungen gelöscht")
}

// room sagt vorher Bescheid, wenn der Platz sicher nicht reicht. Gepackt braucht eine Sicherung selten mehr als ein Fünftel.
func room(folder string, size int64) error {
	free, ok := freeOn(folder).(int64)
	if ok && free < size/5+64<<20 {
		return fail(fmt.Sprintf("Auf dem Laufwerk mit %s sind nur noch %d MB frei. Das reicht für diese Sicherung wahrscheinlich nicht.", folder, free>>20))
	}
	return nil
}

// peek merkt sich den Anfang und das Ende von dem, was durchläuft.
type peek struct {
	w           io.Writer
	first, last []byte
}

func (p *peek) Write(b []byte) (int, error) {
	if len(p.first) < 64 {
		p.first = append(p.first, b[:min(len(b), 64-len(p.first))]...)
	}
	p.last = append(p.last, b[max(0, len(b)-256):]...)
	p.last = p.last[max(0, len(p.last)-256):]
	return p.w.Write(b)
}

func pgVacuum(_ context.Context, j *job) ([]*work, error) {
	var all []*work
	for _, d := range targets(j) {
		instance, name := d.text("instance"), d.text("title")
		all = append(all, &work{run{Op: "db.vacuum", Title: "Aufräumen", Target: name, Instance: instance}, func(ctx context.Context, r *run) error {
			p, err := pgAt(ctx, instance)
			if err != nil {
				return err
			}
			_, err = p.run(ctx, name, "VACUUM (ANALYZE);", 12*time.Hour)
			r.Message = "Aufgeräumt, die Statistik ist neu."
			return err
		}})
	}
	return all, nil
}
