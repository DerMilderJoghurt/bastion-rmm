//go:build linux

package srv

import (
	"compress/gzip"
	"context"
	"errors"
	"io"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/sys"
)

func eq(t *testing.T, got, want any) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("ist   %v\nsoll  %v", got, want)
	}
}

func parse(t *testing.T, text string) []sys.Node {
	t.Helper()
	n, err := sys.Parse(text)
	if err != nil {
		t.Fatal(err)
	}
	return n.Items()
}

func TestAbfragenOhneWerte(t *testing.T) {
	for in, want := range map[string]string{
		`SELECT * FROM kunde WHERE mail = 'a@kunde.example' AND nr = 4711 -- von Hand`: `SELECT * FROM kunde WHERE mail = … AND nr = …`,
		`SELECT 'it''s', E'a\'b', 1.5`:       `SELECT …, E…, …`,
		`ALTER ROLE app PASSWORD 'geheim'`:   `ALTER ROLE app PASSWORD …`,
		`CREATE USER a IDENTIFIED BY geheim`: `CREATE USER a IDENTIFIED …`,
		`SELECT $$geheim$$, $x$auch$x$`:      `SELECT …, …`,
		`SELECT 'abgeschnitt`:                `SELECT …`,
		"select 1 /* geheim */\n  from t2":   `select … from t2`,
	} {
		eq(t, mask(in), want)
	}
}

func TestSitzungenVonPostgres(t *testing.T) {
	now := time.Unix(1_800_000_000, 0)
	list := parse(t, `[{"pid":10,"user":"bericht","address":"192.0.2.31","database":"shop","state":"active","since":1799997180,"query":"SELECT 1","blockers":[],"begun":1},
	 {"pid":11,"user":"shop","database":"shop","state":"active","since":1799999900,"query":"x","blockers":[10],"begun":2,"wait":"Lock"},
	 {"pid":12,"state":"idle in transaction","since":1799999000,"open":900,"blockers":[],"begun":3},{"pid":13,"state":"idle","since":1799999000,"blockers":[],"begun":4},{"pid":14,"state":"active","since":1799997180,"blockers":[],"begun":4}]`)
	var got []string
	for _, r := range pgSessionRows("p", list, true, now) {
		got = append(got, r.text("id")+" "+r.text("state")+" "+r.text("tone"))
	}
	eq(t, got, []string{"p|10|1 Hält 1 andere auf bad", "p|11|2 Wartet auf 10 warn", "p|12|3 Transaktion offen warn", "p|13|4 Ruht outline", "p|14|4 Läuft lange warn"})
}

func TestFehlerVonPostgres(t *testing.T) {
	eq(t, pgWhy(`psql: error: connection to server on socket "/run/x" failed: FATAL:  Peer authentication failed for user "postgres"`).Error()[:40], "PostgreSQL lässt Bastion nicht hinein. "[:40])
	eq(t, pgWhy("ERROR:  invalid value\nHINT: x").Error(), "PostgreSQL meldet: invalid value")
	eq(t, conninfo(`a'b\c`), `dbname='a\'b\\c'`)
	eq(t, unit("16384", "8kB"), "128MB")
	eq(t, unit("0", "ms")+unit("-1", "MB")+unit("on", "")+unit("200", "ms"), "0-1on200ms")
	eq(t, pgConf("port = 5433 # x\n#port = 1\ndata_directory = '/srv/pg'\n", "port")+pgConf("data_directory='/srv/pg'", "data_directory"), "5433/srv/pg")
}

func TestSitzungenVonMysql(t *testing.T) {
	list := parse(t, `[{"id":1,"user":"app","host":"192.0.2.5:4711","database":"nc","command":"Query","time":5,"query":"UPDATE t SET a='x'"},{"id":2,"user":"app","host":"localhost","command":"Sleep","time":5},
	 {"id":3,"user":"system user","host":"","command":"Daemon","time":1},{"id":4,"user":"app","host":"app","command":"Query","time":900},{"id":5,"user":"r","host":"db2:1","command":"Binlog Dump","time":9999}]`)
	var got []string
	for _, r := range mySessionRows("m", list, parse(t, `[{"waits":1,"holds":2}]`), time.Now()) {
		got = append(got, r.text("device")+": "+r.text("state"))
	}
	eq(t, got, []string{"192.0.2.5: Wartet auf 2", "Dieses Gerät: Hält 1 andere auf", "Dieses Gerät: Vom Server selbst", "app: Läuft lange", "db2: Versorgt einen Partner"})
	eq(t, myWhy("ERROR 1698 (28000): Access denied for user 'root'@'localhost'").Error(), myAccess)
	eq(t, myWhy("ERROR 1231 (42000) at line 1: Variable 'x' can't be set").Error(), "Der Server meldet: Variable 'x' can't be set")
	for _, bad := range []string{"", "a'b", `a\b`, "a\nb", "a`b"} {
		if _, err := literal(bad); err == nil {
			t.Fatalf("%q ging durch", bad)
		}
	}
}

func TestBenutzerVonMysql(t *testing.T) {
	var got []string
	for _, u := range parse(t, `[{"user":"root","host":"localhost","super":1,"locked":0,"plugin":"unix_socket","empty":1},{"user":"app","host":"%","super":0,"locked":0,"plugin":"mysql_native_password","empty":0},{"user":"offen","host":"%","locked":false,"plugin":"caching_sha2_password","empty":true},{"user":"alt","host":"%","locked":true,"plugin":"x","empty":false}]`) {
		r := myUserRow("m", u)
		got = append(got, strings.Join([]string{r.text("title"), r.text("host"), r.text("rights"), r.text("state"), r.text("method")}, ", "))
	}
	eq(t, got, []string{"root, Nur dieses Gerät, Vollzugriff, Erlaubt, Systemkonto, ohne Kennwort", "app, Überall, Einzelne Rechte, Erlaubt, Kennwort", "offen, Überall, Einzelne Rechte, Ohne Kennwort, Kennwort", "alt, Überall, Einzelne Rechte, Gesperrt, Kennwort"})
}

const nginxText1 = `# configuration file /etc/nginx/nginx.conf:
http { log_format x '{ "a": "$b" }'; access_log /var/log/nginx/access.log; include /etc/nginx/sites-enabled/*; }
# configuration file /etc/nginx/sites-enabled/shop.conf:
server { listen 80; server_name shop.example; return 301 https://$host$request_uri; }
server {
  listen 443 ssl; listen [::]:443 ssl;  # { nur ein Kommentar
  server_name shop.example www.shop.example;
  ssl_certificate /etc/ssl/shop.pem;
  access_log /var/log/nginx/shop.log combined;
  location ~ \.php$ { fastcgi_pass unix:/run/php.sock; }
  location / { proxy_pass http://nutzer:geheim@127.0.0.1:3000; proxy_set_header X "a;}b"; }
}
server { listen 8080 default_server; server_name _; root /srv/${name}/x; access_log off; }
server { listen 81; server_name nur-weiter.example; return 302 https://anders.example; }
`

func show(list []site) []string {
	var all []string
	for _, s := range list {
		all = append(all, strings.Join([]string{s.title, s.file, strings.Join(s.hosts, " "), strings.Join(s.ports, "+"), s.target, s.root, s.cert, strings.Join(s.logs, " ")}, "|"))
	}
	return all
}

func TestSeitenVonNginx(t *testing.T) {
	eq(t, show(nginxSites(nginxText1)), []string{
		"shop.example|/etc/nginx/sites-enabled/shop.conf|https://shop.example https://www.shop.example|443+80|http://127.0.0.1:3000||/etc/ssl/shop.pem|/var/log/nginx/shop.log /var/log/nginx/access.log",
		"Standardseite|/etc/nginx/sites-enabled/shop.conf|http://*:8080|8080||/srv/${name}/x||",
		"nur-weiter.example|/etc/nginx/sites-enabled/shop.conf|http://nur-weiter.example:81|81||||/var/log/nginx/access.log",
	})
	// Kaputte Dateien dürfen den Agent nicht anhalten.
	for i := range nginxText1 {
		nginxSites(nginxText1[:i])
		nginxSites(nginxText1[i:])
	}
}

func TestSeitenVonApache(t *testing.T) {
	const out = `VirtualHost configuration:
*:443                  is a NameVirtualHost
         default server cloud.example (/etc/apache2/sites-enabled/cloud.conf:5)
         port 443 namevhost cloud.example (/etc/apache2/sites-enabled/cloud.conf:5)
                 alias wolke.example
*:80                   cloud.example (/etc/apache2/sites-enabled/cloud.conf:1)
ServerRoot: "/etc/apache2"
`
	const file = `<VirtualHost *:80>
  ServerName cloud.example
  Redirect permanent / https://cloud.example/
</VirtualHost>
<VirtualHost *:443>
  DocumentRoot "/var/www/cloud mit leer"
  SSLEngine on
  SSLCertificateFile /etc/ssl/c.pem
  CustomLog ${APACHE_LOG_DIR}/cloud.log combined
</VirtualHost>`
	eq(t, show(apacheSites(out, func(string) string { return file })), []string{"cloud.example|/etc/apache2/sites-enabled/cloud.conf|https://cloud.example https://wolke.example|443+80||/var/www/cloud mit leer|/etc/ssl/c.pem|/var/log/apache2/cloud.log"})
	eq(t, show(apacheSites("Main DocumentRoot: \"/usr/local/apache2/htdocs\"\n", nil)), []string{"Standardseite|||||/usr/local/apache2/htdocs||"})
}

func TestSeitenVonCaddy(t *testing.T) {
	n, err := sys.Parse(`{"apps":{"http":{"servers":{"srv0":{"listen":[":443"],"routes":[{"match":[{"host":["app.example","www.example"]}],"handle":[{"handler":"subroute","routes":[{"handle":[{"handler":"reverse_proxy","upstreams":[{"dial":"app:3000"}]}]}]}]}]},
	 "srv1":{"listen":[":8080"],"routes":[{"handle":[{"handler":"vars","root":"/srv"},{"handler":"file_server"}]}]}}}}}`)
	if err != nil {
		t.Fatal(err)
	}
	list := caddySites(n, "/etc/caddy/Caddyfile")
	eq(t, show(list), []string{"app.example|/etc/caddy/Caddyfile|https://app.example https://www.example|443|app:3000|||", "Standardseite|/etc/caddy/Caddyfile|http://*:8080|8080||/srv||"})
	eq(t, list[0].auto && !list[1].auto, true)
}

func TestFehlerInDerKonfiguration(t *testing.T) {
	eq(t, webProblem("nginx", "nginx: [emerg] unknown directive \"proxy_pas\" in /etc/nginx/a.conf:24\nnginx: configuration file /etc/nginx/nginx.conf test failed"), `Datei /etc/nginx/a.conf, Zeile 24: unbekannte Angabe "proxy_pas"`)
	eq(t, webProblem("apache", "AH00526: Syntax error on line 3 of /etc/apache2/a.conf:\nInvalid command 'Foo'\nAction '-t' failed."), "Datei /etc/apache2/a.conf, Zeile 3: Invalid command 'Foo'")
	eq(t, webProblem("caddy", `Error: adapting config using caddyfile: /etc/caddy/Caddyfile:2: unrecognized directive: foo`), "/etc/caddy/Caddyfile:2: unrecognized directive: foo")
}

func TestZugriffsprotokoll(t *testing.T) {
	h, host, ok := parseHit(`shop.example:443 192.0.2.7 - max [28/Dec/2026:02:11:04 +0100] "GET /konto/max@kunde.example/4711/bild?suche=geheim HTTP/1.1" 503 12 "-" "x"`)
	eq(t, []any{ok, host, h.path, h.code, h.method}, []any{true, "shop.example", "/konto/…/…/bild", 503, "GET"})
	_, _, ok = parseHit("Unsinn")
	eq(t, ok, false)
	eq(t, quiet("/a/"+strings.Repeat("b", 70)+"/0f8fad5b-d9cb-469f-a165-70867728950e;jsessionid=1"), "/a/…/…")
}

func TestZielordner(t *testing.T) {
	for _, bad := range []string{"", "relativ", "/", "/etc", "/etc/x", "/usr/local", "/var/../etc", "/var/a;b", "/var/$(x)", "/dev/shm"} {
		if _, err := folder(bad); err == nil {
			t.Fatalf("%q ging durch", bad)
		}
	}
	dir := filepath.Join(t.TempDir(), "neu", "ordner")
	got, err := folder(dir + "/")
	eq(t, []any{got, err}, []any{dir, nil})
	info, _ := os.Stat(dir)
	eq(t, info.Mode().Perm(), os.FileMode(0o700))
	eq(t, strings.HasPrefix(fileName("mysql", "a/../b c"), "mysql_a-..-b-c_"), true)
}

func TestSchreiben(t *testing.T) {
	path := filepath.Join(t.TempDir(), "x.gz")
	if _, err := write(path, func(w io.Writer) error { _, _ = w.Write([]byte("halb")); return errors.New("nein") }); err == nil {
		t.Fatal("Fehler verschluckt")
	}
	files, _ := os.ReadDir(filepath.Dir(path))
	eq(t, len(files), 0)
	n, err := write(path, func(w io.Writer) error {
		z := gzip.NewWriter(w)
		_, _ = z.Write([]byte("ganz"))
		return z.Close()
	})
	if err != nil || n == 0 {
		t.Fatal(n, err)
	}
	info, _ := os.Stat(path)
	eq(t, info.Mode().Perm(), os.FileMode(0o600))
}

// Alte Sicherungen: nur eigene, nur in diesem Ordner, und die neueste je Datenbank bleibt immer.
func TestAlteSicherungen(t *testing.T) {
	dir := t.TempDir()
	t.Setenv("BASTION_DATA_DIR", dir)
	book.loaded, book.list = true, nil
	t.Cleanup(func() { book.loaded, book.list = false, nil })
	add := func(target, file string, days int) {
		path := filepath.Join(dir, file)
		if err := os.WriteFile(path, []byte("x"), 0o600); err != nil {
			t.Fatal(err)
		}
		if target != "" {
			book.list = append(book.list, &run{Id: file, Service: "mysql", Instance: "i", Op: "db.backup", Target: target, Path: path, State: good, End: time.Now().AddDate(0, 0, -days)})
		}
	}
	add("a", "a1", 40)
	add("a", "a2", 20)
	add("a", "a3", 1)
	add("b", "b1", 90)
	add("", "fremd", 0)
	eq(t, expire("mysql", dir, 0), 0)
	eq(t, expire("mysql", dir, 30), 1)
	eq(t, expire("postgres", dir, 1), 0)
	for file, want := range map[string]bool{"a1": false, "a2": true, "a3": true, "b1": true, "fremd": true} {
		eq(t, []any{file, sys.Exists(filepath.Join(dir, file))}, []any{file, want})
	}
	eq(t, lastGood("mysql", "i", "db.backup", "b").IsZero(), false)
	eq(t, len(history("mysql")), 4)
}

func TestVorgaenge(t *testing.T) {
	t.Setenv("BASTION_DATA_DIR", t.TempDir())
	book.loaded, book.list = true, nil
	t.Cleanup(func() { book.loaded, book.list = false, nil })
	s := &service{key: "mysql", title: "Test"}
	ok := func(context.Context, *run) error { return nil }
	panics := func(context.Context, *run) error { panic("Unsinn") }
	text, done := start(s, []*work{{run{Op: "x", Target: "a"}, ok}, {run{Op: "x", Target: "b"}, panics}}, "Test")
	eq(t, []any{text, done}, []any{"1 von 2 gescheitert: Interner Fehler: Unsinn", true})
	book.list = append(book.list, &run{Service: "mysql", Op: "x", Target: "a", State: running})
	_, done = start(s, []*work{{run{Op: "x", Target: "a"}, ok}}, "Test")
	eq(t, done, false)
	// Nach einem Neustart des Agents gilt Laufendes als abgebrochen.
	save()
	book.loaded, book.list = false, nil
	eq(t, history("mysql")[0].text("state"), "Abgebrochen")
}

func TestEigeneDateiFuerEinstellungen(t *testing.T) {
	path := filepath.Join(t.TempDir(), "zz.cnf")
	for _, x := range [][2]string{{"wait_timeout", "100"}, {"max_connections", "200"}, {"wait_timeout", "300"}} {
		if err := remember(path, x[0], x[1]); err != nil {
			t.Fatal(err)
		}
	}
	eq(t, strings.Split(sys.File(path), "\n")[1:], []string{"[mysqld]", "wait_timeout = 300", "max_connections = 200", ""})
}

func TestImages(t *testing.T) {
	for image, want := range map[string]string{"nginx:1.27": "nginx", "jc21/nginx-proxy-manager@sha256:aa": "nginx", "registry.example:5000/firma/httpd": "apache", "caddy": "caddy", "nginx/nginx-prometheus-exporter:1": "", "postgres:17": "", "php:8-apache": ""} {
		p := place{image: image}
		eq(t, []string{image, webImage(p.imageName())}, []string{image, want})
	}
	eq(t, onlyCerts("-----BEGIN PRIVATE KEY-----\ngeheim\n-----END PRIVATE KEY-----\n-----BEGIN CERTIFICATE-----\nx\n-----END CERTIFICATE-----"), "-----BEGIN CERTIFICATE-----\nx\n-----END CERTIFICATE-----")
	eq(t, reach("localhost", false)+reach("127.0.0.1", false)+reach("*", false)+reach("10.0.0.1", false), "Nur von diesem GerätNur von diesem GerätAllen Netzen des Geräts10.0.0.1")
}

func TestAuftraege(t *testing.T) {
	for _, s := range services {
		for name, a := range s.actions {
			n := 0
			for _, on := range []bool{a.one != nil, a.ask != nil, a.long != nil} {
				if on {
					n++
				}
			}
			if n != 1 || a.table == "" {
				t.Fatalf("%s %s: genau eine Art, und eine Tabelle", s.key, name)
			}
		}
	}
	eq(t, change(context.Background(), sys.Request{Args: sys.Args{"service": "x"}}).Ok, false)
	eq(t, change(context.Background(), sys.Request{Args: sys.Args{"service": "web", "op": "löschen"}}).Ok, false)
	eq(t, change(context.Background(), sys.Request{Args: sys.Args{"service": "web", "op": "config.check", "ids": "kaputt"}}).Message, "Der Auftrag ist unvollständig.")
}
