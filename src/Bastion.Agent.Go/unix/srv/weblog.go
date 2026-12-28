//go:build linux

package srv

import (
	"bufio"
	"cmp"
	"context"
	"fmt"
	"io"
	"os"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

const (
	// So viel liest der Agent je Protokoll vom Ende her, und so viele Protokolle.
	logTail, logFiles = 24 << 20, 25
	logHours          = 24 * time.Hour
	maxErrors         = 300
)

// hit ist ein Fehler im Zugriffsprotokoll. Adresse des Besuchers und Suchbegriffe bleiben auf dem Gerät.
type hit struct {
	site         int
	at           time.Time
	method, path string
	code         int
}

// logLine passt auf das übliche Format von nginx und Apache, bei Apache auch mit dem Namen der Seite davor.
var logLine = regexp.MustCompile(`^(?:(\S+):\d+ )?\S+ \S+ .*?\[([^\]]+)\] "(\S+) (\S+)[^"]*" (\d{3}) `)

func parseHit(line string) (hit, string, bool) {
	m := logLine.FindStringSubmatch(line)
	if m == nil {
		return hit{}, "", false
	}
	at, err := time.Parse("02/Jan/2006:15:04:05 -0700", m[2])
	if err != nil {
		return hit{}, "", false
	}
	code, _ := strconv.Atoi(m[5])
	return hit{at: at, method: m[3], path: quiet(m[4]), code: code}, m[1], true
}

var (
	longId = regexp.MustCompile(`^(?:[0-9]{3,}|[0-9a-fA-F-]{16,}|[^/]{60,})$`)
	mailId = regexp.MustCompile(`[^/@]+@[^/@]+`)
)

// quiet kürzt eine Adresse: ohne Suchbegriffe, Nummern, Kennungen und Mailadressen. So fallen auch gleiche Fehler zusammen.
func quiet(path string) string {
	path, _, _ = strings.Cut(path, "?")
	path, _, _ = strings.Cut(path, ";")
	parts := strings.Split(path, "/")
	for i, p := range parts {
		if longId.MatchString(p) || mailId.MatchString(p) {
			parts[i] = "…"
		}
	}
	return sys.Short(strings.Join(parts, "/"), 200)
}

// hits sind alle Fehler der letzten 24 Stunden. nil = es gibt kein lesbares Protokoll.
func (w *webPlace) hits(ctx context.Context, sites []site) []hit {
	since := time.Now().Add(-logHours)
	var list []hit
	found := false
	read := func(r io.Reader, of []int) {
		found = true
		lines := bufio.NewScanner(r)
		lines.Buffer(make([]byte, 64<<10), 1<<20)
		for lines.Scan() {
			h, host, ok := parseHit(lines.Text())
			if !ok || h.code < 400 || h.at.Before(since) || w.kind == "nginx" && h.code == 499 {
				continue
			}
			h.site = -1
			if len(of) == 1 {
				h.site = of[0]
			}
			for _, i := range of {
				if host != "" && slices.ContainsFunc(sites[i].hosts, func(a string) bool { return strings.HasSuffix(a, "//"+host) || strings.Contains(a, "//"+host+":") }) {
					h.site = i
				}
			}
			list = append(list, h)
		}
	}
	all := make([]int, len(sites))
	files, order := map[string][]int{}, []string{}
	for i, s := range sites {
		all[i] = i
		for _, f := range s.logs {
			if files[f] == nil {
				order = append(order, f)
			}
			files[f] = append(files[f], i)
		}
	}
	if w.container != "" {
		// Die üblichen Images schreiben ihr Protokoll in die Ausgabe des Containers.
		c := sys.Command{File: dockerTool(), Args: []string{"logs", "--since", "24h", "--tail", "50000", w.container}, Timeout: toolLimit, StdoutOnly: true}
		if code, out := c.Run(ctx); code == 0 && out != "" {
			read(strings.NewReader(out), all)
		}
		return known(list, found)
	}
	if w.kind == "apache" && len(order) == 0 {
		order = []string{"/var/log/apache2/other_vhosts_access.log"}
		files[order[0]] = all
	}
	for _, f := range order[:min(len(order), logFiles)] {
		for _, path := range []string{f + ".1", f} {
			info, err := os.Stat(path)
			if err != nil || !info.Mode().IsRegular() || info.ModTime().Before(since) {
				if err == nil && path == f {
					found = true
				}
				continue
			}
			if file, err := os.Open(path); err == nil {
				if info.Size() > logTail {
					_, _ = file.Seek(-logTail, io.SeekEnd)
				}
				read(file, files[f])
				_ = file.Close()
			}
		}
	}
	return known(list, found)
}

func known(list []hit, found bool) []hit {
	if found && list == nil {
		return []hit{}
	}
	return list
}

// serverErrors zählt Fehler ab 500 einer Seite, -1 = unbekannt.
func serverErrors(hits []hit, site int) int64 {
	if hits == nil {
		return -1
	}
	n := int64(0)
	for _, h := range hits {
		if h.site == site && h.code >= 500 {
			n++
		}
	}
	return n
}

var meanings = map[int]string{
	400: "Die Anfrage war fehlerhaft", 401: "Anmeldung nötig oder falsch", 403: "Zugriff nicht erlaubt", 404: "Diese Seite gibt es nicht", 405: "Diese Art von Anfrage ist nicht erlaubt", 408: "Der Besucher hat zu lange gebraucht", 413: "Die Datei ist größer als erlaubt", 429: "Zu viele Anfragen",
	500: "Das Programm der Seite ist abgestürzt", 502: "Das Programm hinter der Seite läuft nicht", 503: "Die Seite ist überlastet oder abgeschaltet", 504: "Das Programm hinter der Seite antwortet nicht rechtzeitig",
}

func meaning(code int) string {
	if text := meanings[code]; text != "" {
		return text
	}
	if code >= 500 {
		return "Fehler auf dem Server"
	}
	return "Die Anfrage wurde abgelehnt"
}

func errorRows(w *webPlace, sites []site, hits []hit) []Row {
	type key struct {
		site int
		path string
		code int
	}
	count, last := map[key]int64{}, map[key]time.Time{}
	for _, h := range hits {
		k := key{h.site, h.path, h.code}
		count[k]++
		if h.at.After(last[k]) {
			last[k] = h.at
		}
	}
	rows := []Row{}
	for k, n := range count {
		name, tone := "", "warn"
		if k.site >= 0 {
			name = sites[k.site].title
		}
		if k.code >= 500 {
			tone = "bad"
		} else if k.code == 404 || k.code == 401 {
			tone = "outline"
		}
		rows = append(rows, row("id", fmt.Sprintf("%s|%s|%d|%s", w.id, name, k.code, k.path), "instance", w.id, "title", k.path, "site", name, "code", strconv.Itoa(k.code), "count", n, "last", last[k], "meaning", meaning(k.code), "server", k.code >= 500, "type", w.kind, "tone", tone))
	}
	slices.SortFunc(rows, func(a, b Row) int {
		return cmp.Or(cmp.Compare(b.number("server"), a.number("server")), cmp.Compare(b.number("count"), a.number("count")), cmp.Compare(a.text("id"), b.text("id")))
	})
	return rows[:min(len(rows), maxErrors)]
}

// webLines zeigt die letzten Einträge zu einem Fehler, ohne Besucher und Suchbegriffe.
func webLines(ctx context.Context, j *job) (*Reply, string, error) {
	r := j.rows[0]
	w, err := webAt(ctx, r.text("instance"))
	if err != nil {
		return nil, "", err
	}
	sites := w.sites(ctx)
	rows := []Row{}
	for _, h := range slices.Backward(w.hits(ctx, sites)) {
		if h.path == r.text("title") && strconv.Itoa(h.code) == r.text("code") && (h.site < 0 || sites[h.site].title == r.text("site")) && len(rows) < 100 {
			rows = append(rows, row("title", h.at, "method", h.method, "address", h.path, "code", strconv.Itoa(h.code)))
		}
	}
	return &Reply{Rows: rows}, plural(int64(len(rows)), "Eintrag", "Einträge") + " aus den letzten 24 Stunden.", nil
}
