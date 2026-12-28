//go:build linux

package srv

import (
	"cmp"
	"context"
	"crypto/sha1"
	"crypto/x509"
	"encoding/hex"
	"encoding/pem"
	"fmt"
	"net/url"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

var web = service{key: "web", title: "Webserver", read: readWeb, actions: map[string]action{
	"config.check":     {table: "instances", check: "check", ask: webCheck},
	"instance.reload":  {table: "instances", check: "reload", one: webReload},
	"instance.restart": {table: "instances", check: "restart", one: webRestart},
	"error.lines":      {table: "errors", ask: webLines},
}}

// webPlace ist ein Webserver: nginx, Apache oder Caddy.
type webPlace struct {
	place
	kind string
	// program ist, womit sich die Konfiguration prüfen lässt.
	program string
	config  string
	env     map[string]string
}

// site ist eine Seite, wie sie in der Konfiguration steht.
type site struct {
	title, file, root, target, cert string
	hosts, ports, logs              []string
	// auto: Der Webserver holt und erneuert das Zertifikat selbst.
	auto bool
	// forward leitet nur weiter, meist von http auf https.
	forward bool
}

var webNames = map[string]string{"nginx": "nginx", "apache": "Apache", "caddy": "Caddy"}

func webPlaces(ctx context.Context) []*webPlace {
	var list []*webPlace
	for _, k := range []struct {
		kind      string
		processes []string
		programs  []string
		units     []string
	}{
		{"nginx", []string{"nginx", "openresty"}, []string{"nginx", "openresty"}, []string{"nginx.service", "openresty.service"}},
		{"apache", []string{"apache2", "httpd"}, []string{"apache2ctl", "apachectl", "httpd"}, []string{"apache2.service", "httpd.service"}},
		{"caddy", []string{"caddy"}, []string{"caddy"}, []string{"caddy.service"}},
	} {
		w := &webPlace{kind: k.kind, place: place{id: k.kind, title: webNames[k.kind]}}
		for _, name := range k.programs {
			if w.program == "" && sys.Which(name) {
				w.program = name
			}
		}
		for _, pid := range processes(k.processes...) {
			if slices.Contains(k.processes, strings.TrimSpace(sys.File("/proc/"+parent(pid)+"/comm"))) {
				continue
			}
			w.running, w.started, w.unit = true, startOf(pid), unitOfPid(pid)
			if k.kind == "caddy" {
				w.config, w.env = caddyConfig(strings.Split(raw("/proc/"+pid+"/cmdline"), "\x00")), environment(pid)
			}
			break
		}
		if !w.running {
			w.unit = knownUnit(ctx, k.units...)
		}
		if w.program == "" || !w.running && w.unit == "" {
			continue
		}
		w.source = "Auf dem Gerät installiert"
		if w.unit != "" {
			w.source = "Dienst " + w.unit
		}
		list = append(list, w)
	}
	for _, c := range containers(ctx) {
		if kind := webImage(c.imageName()); kind != "" {
			w := &webPlace{place: c, kind: kind, program: map[string]string{"nginx": "nginx", "apache": "httpd", "caddy": "caddy"}[kind]}
			if kind == "apache" && c.has("APACHE_CONFDIR") {
				w.program = "apache2ctl"
			}
			list = append(list, w)
		}
	}
	return list
}

// webImage erkennt Webserver am Namen. Viele Programme bringen einen eigenen mit, der dort nur ein Teil ist und hier stören würde.
func webImage(name string) string {
	switch {
	case strings.Contains(name, "exporter"), strings.Contains(name, "ingress"):
		return ""
	case strings.Contains(name, "nginx"), name == "openresty", name == "swag":
		return "nginx"
	case name == "httpd", strings.Contains(name, "apache"):
		return "apache"
	case strings.Contains(name, "caddy"):
		return "caddy"
	}
	return ""
}

func environment(pid string) map[string]string {
	all := map[string]string{}
	for _, v := range strings.Split(raw("/proc/"+pid+"/environ"), "\x00") {
		if k, value, ok := strings.Cut(v, "="); ok {
			all[k] = value
		}
	}
	return all
}

func caddyConfig(args []string) string {
	for i, a := range args {
		if (a == "--config" || a == "-config") && i+1 < len(args) {
			return args[i+1]
		}
		if v, ok := strings.CutPrefix(a, "--config="); ok {
			return v
		}
	}
	return "/etc/caddy/Caddyfile"
}

func (w *webPlace) tool(args ...string) sys.Command {
	c := w.command(append([]string{w.program}, args...)...)
	c.Env = w.env
	return c
}

// file liest eine Datei dort, wo der Webserver läuft.
func (w *webPlace) file(ctx context.Context, path string) string {
	if w.container == "" {
		return sys.File(path)
	}
	c := w.command("cat", "--", path)
	c.StdoutOnly = true
	if code, out := c.Run(ctx); code == 0 {
		return out
	}
	return ""
}

func (w *webPlace) version(ctx context.Context) string {
	flag := map[string]string{"nginx": "-v", "apache": "-v", "caddy": "version"}[w.kind]
	_, out := w.tool(flag).Run(ctx)
	return webVersion(w.kind, out)
}

var webVersionRule = regexp.MustCompile(`\d+\.\d+(?:\.\d+)*`)

func webVersion(kind, out string) string {
	return strings.TrimSpace(webNames[kind] + " " + webVersionRule.FindString(out))
}

// check prüft die Konfiguration, ohne etwas zu ändern. Leer = in Ordnung.
func (w *webPlace) check(ctx context.Context) string {
	c := w.tool("-t")
	if w.kind == "caddy" {
		c = w.tool("validate", "--config", cmp.Or(w.config, "/etc/caddy/Caddyfile"))
	}
	code, out := c.Run(ctx)
	if code == 0 {
		return ""
	}
	return webProblem(w.kind, out)
}

var (
	nginxProblem  = regexp.MustCompile(`\[emerg\](?: \d+#\d+:)? (.+?) in (/\S+):(\d+)`)
	nginxOther    = regexp.MustCompile(`\[emerg\](?: \d+#\d+:)? (.+)`)
	apacheProblem = regexp.MustCompile(`(?s)Syntax error on line (\d+) of (/\S+?):\s*(.+?)(?:\n|$)`)
	caddyProblem  = regexp.MustCompile(`(?m)^Error: (?:adapting config using caddyfile: )?(.+)$`)
)

func webProblem(kind, out string) string {
	switch kind {
	case "nginx":
		if m := nginxProblem.FindStringSubmatch(out); m != nil {
			return fmt.Sprintf("Datei %s, Zeile %s: %s", m[2], m[3], nginxText(m[1]))
		}
		if m := nginxOther.FindStringSubmatch(out); m != nil {
			return nginxText(m[1])
		}
	case "apache":
		if m := apacheProblem.FindStringSubmatch(out); m != nil {
			return fmt.Sprintf("Datei %s, Zeile %s: %s", m[2], m[1], strings.TrimSpace(m[3]))
		}
	case "caddy":
		if m := caddyProblem.FindStringSubmatch(out); m != nil {
			return sys.Short(m[1], 300)
		}
	}
	return sys.Short(cmp.Or(sys.LastLine(out), "Die Prüfung ist ohne Meldung gescheitert."), 300)
}

func nginxText(text string) string {
	for _, x := range [][2]string{{"unknown directive ", "unbekannte Angabe "}, {"cannot load certificate ", "Das Zertifikat lässt sich nicht laden: "}, {"host not found in upstream ", "Das Ziel ist nicht zu finden: "}, {"duplicate listen options for ", "Doppelte Angabe für "}} {
		if rest, ok := strings.CutPrefix(text, x[0]); ok {
			return sys.Short(x[1]+rest, 300)
		}
	}
	return sys.Short(text, 300)
}

func (w *webPlace) sites(ctx context.Context) []site {
	switch w.kind {
	case "nginx":
		code, out, _ := w.tool("-T").Split(ctx)
		if code != 0 { // Mit einem Fehler darin zeigt nginx nichts. Dann gelten die Dateien an den üblichen Stellen.
			out = w.nginxFiles(ctx)
		}
		return nginxSites(out)
	case "apache":
		_, out := w.tool("-S").Run(ctx)
		return apacheSites(out, func(path string) string { return w.file(ctx, path) })
	case "caddy":
		c := w.tool("adapt", "--config", cmp.Or(w.config, "/etc/caddy/Caddyfile"))
		if strings.HasSuffix(w.config, ".json") {
			n, _ := sys.Parse(w.file(ctx, w.config))
			return caddySites(n, w.config)
		}
		c.StdoutOnly = true
		_, out := c.Run(ctx)
		n, _ := sys.Parse(out)
		return caddySites(n, cmp.Or(w.config, "/etc/caddy/Caddyfile"))
	}
	return nil
}

func (w *webPlace) nginxFiles(ctx context.Context) string {
	const script = `for f in /etc/nginx/nginx.conf /etc/nginx/conf.d/*.conf /etc/nginx/sites-enabled/*; do [ -f "$f" ] && { echo "# configuration file $f:"; cat "$f"; echo; }; done; true`
	c := w.command("sh", "-c", script)
	c.StdoutOnly = true
	_, out := c.Run(ctx)
	return out
}

// ---- nginx ----

type directive struct {
	args     []string
	file     string
	children []directive
}

func (d directive) is(name string) bool { return len(d.args) > 0 && d.args[0] == name }
func (d directive) first(name string) string {
	for _, c := range d.children {
		if c.is(name) && len(c.args) > 1 {
			return c.args[1]
		}
	}
	return ""
}

var nginxFile = regexp.MustCompile(`^# configuration file (.+):$`)

// parseNginx liest die Ausgabe von „nginx -T“: alle Dateien hintereinander, jede mit einer Überschrift.
func parseNginx(text string) []directive {
	type frame struct{ list []directive }
	stack := []frame{{}}
	var args []string
	file := ""
	word, quoted := strings.Builder{}, false
	flush := func() {
		if word.Len() > 0 || quoted {
			args = append(args, word.String())
			word.Reset()
			quoted = false
		}
	}
	for i := 0; i < len(text); i++ {
		switch c := text[i]; {
		case c == '#' && word.Len() == 0:
			end := strings.IndexByte(text[i:], '\n')
			if end < 0 {
				end = len(text) - i
			}
			if m := nginxFile.FindStringSubmatch(strings.TrimRight(text[i:i+end], "\r")); m != nil {
				file = m[1]
			}
			i += end
		case c == '\'' || c == '"':
			quoted = true
			for i++; i < len(text) && text[i] != c; i++ {
				if text[i] == '\\' && i+1 < len(text) {
					i++
				}
				word.WriteByte(text[i])
			}
		case c == '\\' && i+1 < len(text):
			word.WriteByte(c)
			i++
			word.WriteByte(text[i])
		case c == '$' && i+1 < len(text) && text[i+1] == '{':
			word.WriteString("${")
			i++
		case c == '}' && strings.Contains(word.String(), "${") && !strings.Contains(word.String()[strings.LastIndex(word.String(), "${"):], "}"):
			word.WriteByte(c)
		case c == ';':
			flush()
			if len(args) > 0 {
				stack[len(stack)-1].list = append(stack[len(stack)-1].list, directive{args: args, file: file})
			}
			args = nil
		case c == '{':
			flush()
			stack[len(stack)-1].list = append(stack[len(stack)-1].list, directive{args: args, file: file})
			stack = append(stack, frame{})
			args = nil
		case c == '}':
			flush()
			args = nil
			if len(stack) > 1 {
				done := stack[len(stack)-1].list
				stack = stack[:len(stack)-1]
				list := stack[len(stack)-1].list
				list[len(list)-1].children = done
			}
		case c == ' ' || c == '\t' || c == '\n' || c == '\r':
			flush()
		default:
			word.WriteByte(c)
		}
	}
	for len(stack) > 1 { // fehlende Klammer am Ende
		done := stack[len(stack)-1].list
		stack = stack[:len(stack)-1]
		list := stack[len(stack)-1].list
		list[len(list)-1].children = done
	}
	return stack[0].list
}

func nginxSites(text string) []site {
	var list []site
	var walk func(all []directive, log []string)
	walk = func(all []directive, log []string) {
		if own := nginxLogs(all); own != nil {
			log = own
		}
		for _, d := range all {
			if d.is("server") && len(d.args) == 1 {
				list = append(list, nginxSite(d, log))
			} else if d.is("http") || d.is("server") {
				walk(d.children, log)
			}
		}
	}
	all := parseNginx(text)
	// Eingebundene Dateien stehen in der Ausgabe außerhalb von http { }.
	log := []string{}
	for _, d := range all {
		if d.is("http") {
			if own := nginxLogs(d.children); own != nil {
				log = own
			}
		}
	}
	walk(all, log)
	return merge(list)
}

// nginxLogs sind die Protokolle dieser Ebene, nil = keine eigene Angabe.
func nginxLogs(all []directive) []string {
	var list []string
	found := false
	for _, d := range all {
		if d.is("access_log") && len(d.args) > 1 {
			found = true
			if strings.HasPrefix(d.args[1], "/") && !strings.Contains(d.args[1], "$") {
				list = append(list, d.args[1])
			}
		}
	}
	if found && list == nil {
		return []string{}
	}
	return list
}

func nginxSite(d directive, log []string) site {
	s := site{file: d.file, root: d.first("root"), cert: d.first("ssl_certificate"), logs: log}
	if own := nginxLogs(d.children); own != nil {
		s.logs = own
	}
	var names []string
	type listen struct {
		port string
		tls  bool
	}
	var ports []listen
	for _, c := range d.children {
		switch {
		case c.is("server_name"):
			for _, n := range c.args[1:] {
				if n != "_" && n != "" && !strings.HasPrefix(n, "~") {
					names = append(names, n)
				}
			}
		case c.is("listen") && len(c.args) > 1:
			if strings.HasPrefix(c.args[1], "unix:") {
				continue
			}
			port := c.args[1][strings.LastIndexByte(c.args[1], ':')+1:]
			if _, err := strconv.Atoi(port); err != nil {
				port = "80"
			}
			if l := (listen{port, slices.Contains(c.args, "ssl") || slices.Contains(c.args, "quic")}); !slices.Contains(ports, l) {
				ports = append(ports, l)
			}
		case c.is("return") && len(c.args) > 1 && strings.HasPrefix(c.args[1], "30"):
			s.forward = true
		case c.is("location"):
			root := len(c.args) == 2 && c.args[1] == "/"
			if target := cmp.Or(c.first("proxy_pass"), c.first("fastcgi_pass"), c.first("uwsgi_pass"), c.first("grpc_pass")); target != "" && (root || s.target == "") {
				s.target = clean(target)
			}
			if root && s.root == "" {
				s.root = c.first("root")
			}
		}
	}
	if len(ports) == 0 {
		ports = []listen{{"80", false}}
	}
	s.forward = s.forward && s.target == "" && s.root == ""
	s.title = "Standardseite"
	if len(names) > 0 {
		s.title = names[0]
	} else {
		names = []string{"*"}
	}
	for _, l := range ports {
		s.ports = append(s.ports, l.port)
		for _, n := range names {
			s.hosts = append(s.hosts, address(n, l.port, l.tls))
		}
	}
	return s
}

func address(host, port string, tls bool) string {
	scheme, usual := "http", "80"
	if tls {
		scheme, usual = "https", "443"
	}
	if port == usual {
		return scheme + "://" + host
	}
	return scheme + "://" + host + ":" + port
}

// clean nimmt Zugangsdaten aus einer Adresse.
func clean(target string) string {
	if u, err := url.Parse(target); err == nil && u.User != nil {
		u.User = nil
		return u.String()
	}
	return target
}

// merge fasst zusammen, was für Menschen eine Seite ist: Ein Block, der nur auf https weiterleitet, gehört zu dem mit demselben Namen.
func merge(list []site) []site {
	var out []site
	for _, s := range list {
		i := slices.IndexFunc(out, func(o site) bool { return o.title == s.title && (o.forward || s.forward) })
		if i < 0 || s.forward && !slices.ContainsFunc(list, func(o site) bool { return o.title == s.title && !o.forward }) {
			out = append(out, s)
			continue
		}
		main, side := out[i], s
		if main.forward {
			main, side = side, main
		}
		main.ports = union(main.ports, side.ports)
		main.logs = union(main.logs, side.logs)
		out[i] = main
	}
	return out
}

func union(a, b []string) []string {
	a = slices.Clone(a)
	for _, x := range b {
		if !slices.Contains(a, x) {
			a = append(a, x)
		}
	}
	return a
}

// ---- Apache ----

var (
	apacheHost   = regexp.MustCompile(`^\s*(?:(\S+):(\d+|\*)|port (\d+) namevhost)\s+(\S+) \((/[^()]+):(\d+)\)`)
	apacheAlias  = regexp.MustCompile(`^\s+(?:wild )?alias (\S+)`)
	apacheMain   = regexp.MustCompile(`Main DocumentRoot: "([^"]+)"`)
	apacheAccess = regexp.MustCompile(`"([^"]*)"|(\S+)`)
)

// apacheSites liest die Ausgabe von „apache2ctl -S“ und holt den Rest aus den Dateien, die darin stehen.
func apacheSites(out string, file func(string) string) []site {
	var list []site
	files := map[string][]string{}
	for _, line := range sys.Lines(out) {
		if m := apacheAlias.FindStringSubmatch(line); m != nil && len(list) > 0 {
			s := &list[len(list)-1]
			s.hosts = append(s.hosts, address(m[1], s.ports[0], strings.HasPrefix(s.hosts[0], "https")))
			continue
		}
		m := apacheHost.FindStringSubmatch(line)
		if m == nil || strings.Contains(line, "default server") {
			continue
		}
		port, name := cmp.Or(m[2], m[3]), m[4]
		if port == "*" {
			port = "80"
		}
		if files[m[5]] == nil {
			files[m[5]] = strings.Split(file(m[5]), "\n")
		}
		at, _ := strconv.Atoi(m[6])
		s, tls := apacheBlock(files[m[5]], at)
		s.title, s.file, s.ports, s.hosts = name, m[5], []string{port}, []string{address(name, port, tls || port == "443")}
		list = append(list, s)
	}
	if m := apacheMain.FindStringSubmatch(out); m != nil && len(list) == 0 {
		list = []site{{title: "Standardseite", root: m[1]}}
	}
	return merge(list)
}

func apacheBlock(lines []string, at int) (site, bool) {
	s, tls := site{}, false
	for i := max(at, 1); i <= len(lines) && i > 0; i++ {
		var f []string
		for _, m := range apacheAccess.FindAllStringSubmatch(lines[i-1], -1) {
			f = append(f, cmp.Or(m[1], m[2]))
		}
		if len(f) < 1 {
			continue
		}
		key := strings.ToLower(f[0])
		if key == "</virtualhost>" {
			break
		}
		if len(f) < 2 {
			continue
		}
		switch key {
		case "documentroot":
			s.root = f[1]
		case "sslengine":
			tls = strings.EqualFold(f[1], "on")
		case "sslcertificatefile":
			s.cert = f[1]
		case "proxypass", "proxypassmatch":
			if len(f) > 2 && f[2] != "!" && (s.target == "" || f[1] == "/") {
				s.target = clean(f[2])
			}
		case "customlog":
			if path := strings.NewReplacer("${APACHE_LOG_DIR}", "/var/log/apache2").Replace(f[1]); strings.HasPrefix(path, "/") {
				s.logs = append(s.logs, path)
			}
		case "redirect", "redirectpermanent":
			s.forward = f[1] == "/" || len(f) > 2 && f[2] == "/"
		case "rewriterule":
			s.forward = s.forward || strings.HasPrefix(f[min(2, len(f)-1)], "https://%{")
		}
	}
	// Viele Seiten leiten per http nur weiter und haben trotzdem einen Ordner.
	s.forward = s.forward && !tls && s.target == ""
	return s, tls
}

// ---- Caddy ----

func caddySites(n sys.Node, file string) []site {
	var list []site
	http := n.Get("apps", "http")
	keys := http.Get("servers").Keys()
	slices.Sort(keys)
	files := map[string]string{}
	for _, f := range n.Get("apps", "tls", "certificates", "load_files").Items() {
		for _, t := range f.Get("tags").Items() {
			files[t.Str()] = f.Get("certificate").Str()
		}
	}
	for _, key := range keys {
		server := http.Get("servers", key)
		port := "443"
		for _, l := range server.Get("listen").Items() {
			port = l.Str()[strings.LastIndexByte(l.Str(), ':')+1:]
		}
		for _, r := range server.Get("routes").Items() {
			var hosts []string
			for _, m := range r.Get("match").Items() {
				for _, h := range m.Get("host").Items() {
					hosts = append(hosts, h.Str())
				}
			}
			s := site{file: file, ports: []string{port}, title: "Standardseite"}
			caddyHandlers(r.Get("handle"), &s)
			tls := port != "80" && len(hosts) > 0
			if len(hosts) == 0 {
				hosts = []string{"*"}
			} else {
				s.title = hosts[0]
			}
			for _, h := range hosts {
				s.hosts = append(s.hosts, address(h, port, tls))
			}
			s.auto = tls && len(files) == 0
			for _, path := range files {
				if tls && len(files) == 1 {
					s.cert = path
				}
			}
			list = append(list, s)
		}
	}
	for _, log := range n.Get("logging", "logs").Keys() {
		if path := n.Get("logging", "logs", log, "writer", "filename").Str(); path != "" {
			for i := range list {
				list[i].logs = append(list[i].logs, path)
			}
		}
	}
	return list
}

func caddyHandlers(handlers sys.Node, s *site) {
	for _, h := range handlers.Items() {
		switch h.Get("handler").Str() {
		case "subroute":
			for _, r := range h.Get("routes").Items() {
				caddyHandlers(r.Get("handle"), s)
			}
		case "reverse_proxy":
			for _, u := range h.Get("upstreams").Items() {
				if s.target == "" {
					s.target = u.Get("dial").Str()
				}
			}
		case "vars":
			s.root = cmp.Or(s.root, h.Get("root").Str())
		case "file_server":
			s.root = cmp.Or(s.root, h.Get("root").Str())
		}
	}
}

// ---- Lesen ----

func readWeb(ctx context.Context) *State {
	places := webPlaces(ctx)
	if len(places) == 0 {
		return nil
	}
	return each(newState("instances", "sites", "errors"), places, func(s *State, w *webPlace) { webRead(ctx, s, w) })
}

func webRead(ctx context.Context, s *State, w *webPlace) {
	r := row("id", w.id, "title", w.title, "product", webNames[w.kind], "source", w.source, "type", w.kind, "run", w.running, "started", w.started, "check", w.container == "" || w.running, "reload", 0, "restart", w.canRestart())
	s.add("instances", r)
	if !w.running {
		r.tone("Gestoppt", "bad")
		if w.container != "" {
			return
		}
	} else {
		r.tone("Läuft", "ok").put("reload", 1)
	}
	r.put("product", w.version(ctx)).put("path", cmp.Or(w.config, map[string]string{"nginx": "/etc/nginx/nginx.conf"}[w.kind]))
	if why := w.check(ctx); why != "" {
		r.put("config", "Fehlerhaft").put("problem", why).put("tone", "bad")
	} else {
		r.put("config", "In Ordnung")
	}
	sites := w.sites(ctx)
	hits := w.hits(ctx, sites)
	var ports []string
	total := int64(0)
	for i, x := range sites {
		ports = union(ports, x.ports)
		out := row("id", fmt.Sprintf("%s|%s|%s|%s", w.id, x.file, x.title, strings.Join(x.ports, "+")), "instance", w.id, "title", x.title, "folder", x.file, "hosts", x.hosts, "target", cmp.Or(x.target, x.root), "type", w.kind, "run", w.running, "log", strings.Join(x.logs, "\n"))
		if w.running {
			out.tone("Läuft", "ok")
		} else {
			out.tone("Gestoppt", "outline")
		}
		if x.cert != "" {
			if c := certOf(w.certText(ctx, x.cert)); c != nil {
				out.put("cert", c.name).put("expires", c.until).put("thumb", c.thumb)
			} else {
				out.put("cert", "Nicht lesbar").put("tone", "warn")
			}
		} else if x.auto {
			out.put("cert", "Holt und erneuert Caddy selbst")
		}
		if n := serverErrors(hits, i); n >= 0 {
			out.put("errors", n)
			total += n
		}
		s.add("sites", out)
	}
	r.put("sites", len(sites)).put("ports", strings.Join(ports, ", "))
	if hits != nil {
		r.put("errors", total)
	}
	if w.container == "" && w.running {
		r.put("connections", connections(ports))
	}
	s.add("errors", errorRows(w, sites, hits)...)
}

// certText holt aus einer Datei nur die Zertifikate. Steht der private Schlüssel mit darin, verlässt er den Container nicht.
func (w *webPlace) certText(ctx context.Context, path string) string {
	if !filepath.IsAbs(path) {
		path = map[string]string{"nginx": "/etc/nginx/", "apache": "/etc/apache2/"}[w.kind] + path
	}
	if w.container == "" {
		return onlyCerts(sys.File(path))
	}
	c := w.command("sed", "-n", "/BEGIN CERTIFICATE/,/END CERTIFICATE/p", path)
	c.StdoutOnly = true
	_, out := c.Run(ctx)
	return onlyCerts(out)
}

var certBlock = regexp.MustCompile(`(?s)-----BEGIN CERTIFICATE-----.*?-----END CERTIFICATE-----`)

func onlyCerts(text string) string { return strings.Join(certBlock.FindAllString(text, 20), "\n") }

type certInfo struct {
	name, thumb string
	until       time.Time
}

func certOf(text string) *certInfo {
	block, _ := pem.Decode([]byte(text))
	if block == nil {
		return nil
	}
	c, err := x509.ParseCertificate(block.Bytes)
	if err != nil {
		return nil
	}
	sum := sha1.Sum(c.Raw)
	name := c.Subject.CommonName
	if name == "" && len(c.DNSNames) > 0 {
		name = c.DNSNames[0]
	}
	return &certInfo{name: name, thumb: strings.ToUpper(hex.EncodeToString(sum[:])), until: c.NotAfter}
}

// Certificates sagt, welche Webserver welche Zertifikate benutzen.
func Certificates(ctx context.Context) []CertUse {
	var list []CertUse
	for _, w := range webPlaces(ctx) {
		if !w.running {
			continue
		}
		for _, x := range w.sites(ctx) {
			if x.cert != "" {
				list = append(list, CertUse{Path: x.cert, Container: strings.TrimPrefix(w.id, "docker:"), Pem: w.certText(ctx, x.cert), Use: webNames[w.kind] + ": " + x.title})
				if w.container == "" {
					list[len(list)-1].Container = ""
				}
			}
		}
	}
	return list
}

// connections zählt offene Verbindungen zu diesen Ports.
func connections(ports []string) int64 {
	want := map[string]bool{}
	for _, p := range ports {
		if n, err := strconv.Atoi(p); err == nil {
			want[fmt.Sprintf("%04X", n)] = true
		}
	}
	n := int64(0)
	for _, file := range []string{"/proc/net/tcp", "/proc/net/tcp6"} {
		for _, line := range strings.Split(sys.File(file), "\n") {
			if f := strings.Fields(line); len(f) > 3 && f[3] == "01" && want[f[1][strings.LastIndexByte(f[1], ':')+1:]] {
				n++
			}
		}
	}
	return n
}

// ---- Ändern ----

func webAt(ctx context.Context, id string) (*webPlace, error) {
	for _, w := range webPlaces(ctx) {
		if w.id == id {
			return w, nil
		}
	}
	return nil, fail("Diesen Webserver gibt es nicht mehr.")
}

func webCheck(ctx context.Context, j *job) (*Reply, string, error) {
	w, err := webAt(ctx, j.rows[0].text("id"))
	if err != nil {
		return nil, "", err
	}
	if why := w.check(ctx); why != "" {
		return &Reply{Facts: map[string]any{"Ergebnis": "Fehlerhaft", "Ursache": why, "Folge": "Der Webserver läuft mit dem alten Stand weiter. Nach einem Neustart würde er nicht mehr starten."}}, "Die Konfiguration hat einen Fehler.", nil
	}
	return &Reply{Facts: map[string]any{"Ergebnis": "In Ordnung"}}, "Die Konfiguration ist in Ordnung.", nil
}

func webReload(ctx context.Context, _ *job, r Row) (string, error) {
	w, err := webAt(ctx, r.text("id"))
	if err != nil {
		return "", err
	}
	if why := w.check(ctx); why != "" {
		return "", fail("Nicht neu geladen, die Konfiguration hat einen Fehler. " + why)
	}
	c := map[string]sys.Command{"nginx": w.tool("-s", "reload"), "apache": w.tool("-k", "graceful"), "caddy": w.tool("reload", "--config", cmp.Or(w.config, "/etc/caddy/Caddyfile"))}[w.kind]
	if w.kind == "apache" && w.container == "" && strings.HasSuffix(w.program, "ctl") {
		c = w.tool("graceful")
	}
	if w.unit != "" {
		c = sys.Command{File: systemctl, Args: []string{"reload", w.unit}, Timeout: time.Minute}
	}
	if code, out := c.Run(ctx); code != 0 {
		return "", failure("Das Neuladen ist gescheitert", out)
	}
	return "Die Konfiguration ist neu geladen.", nil
}

func webRestart(ctx context.Context, _ *job, r Row) (string, error) {
	w, err := webAt(ctx, r.text("id"))
	if err != nil {
		return "", err
	}
	if w.running || w.container == "" {
		if why := w.check(ctx); why != "" {
			return "", fail("Nicht neu gestartet, der Webserver käme danach nicht mehr hoch. " + why)
		}
	}
	if err = w.restart(ctx); err != nil {
		return "", err
	}
	time.Sleep(2 * time.Second)
	return "Neu gestartet.", nil
}
