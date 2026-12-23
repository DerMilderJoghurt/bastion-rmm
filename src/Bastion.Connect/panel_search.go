package main

import (
	"context"
	"fmt"
	"io/fs"
	"path"
	"path/filepath"
	"strings"
	"time"
)

// Dateisuche im Agent-Fenster (ab 1.8.0). Sie läuft hier im Programm und damit mit den Rechten des Benutzers, nicht im Dienst: Einen
// Ordner, den der Benutzer nicht öffnen darf, kann auch die Suche nicht lesen.

const (
	searchLimit = 1000
	searchDelay = 500 * time.Millisecond // erst suchen, wenn das Tippen aufhört
	searchFlush = 150 * time.Millisecond
)

type foundFile struct {
	path string
	size int64
	mod  time.Time
	dir  bool
}

type fileSearch struct {
	query   string
	found   []foundFile
	running bool
	more    bool // mehr Treffer als searchLimit
	stop    context.CancelFunc
}

// nameFilter prüft Namen: Jedes Wort muss vorkommen. Mit * oder ? gilt das Wort als Muster für den ganzen Namen.
func nameFilter(query string) func(name string) bool {
	words := strings.Fields(strings.ToLower(query))
	return func(name string) bool {
		name = strings.ToLower(name)
		for _, w := range words {
			if strings.ContainsAny(w, "*?") {
				if ok, _ := path.Match(strings.NewReplacer(`\`, `\\`, `[`, `\[`).Replace(w), name); !ok {
					return false
				}
			} else if !strings.Contains(name, w) {
				return false
			}
		}
		return len(words) > 0
	}
}

// findFiles geht die Ordner nacheinander durch und meldet Treffer. Verknüpfungen folgt es nicht, Unlesbares überspringt es.
func findFiles(ctx context.Context, roots []string, skip func(path string) bool, match func(name string) bool, report func(foundFile) bool) {
	for i, root := range roots {
		stopped := false
		_ = filepath.WalkDir(root, func(at string, d fs.DirEntry, err error) error {
			if ctx.Err() != nil {
				stopped = true
				return fs.SkipAll
			}
			if err != nil || at == root {
				return nil
			}
			if d.IsDir() && (skip(at) || contains(roots[:i], at)) {
				return fs.SkipDir
			}
			if !match(d.Name()) {
				return nil
			}
			f := foundFile{path: at, dir: d.IsDir()}
			if info, err := d.Info(); err == nil {
				f.size, f.mod = info.Size(), info.ModTime()
			}
			if !report(f) {
				stopped = true
				return fs.SkipAll
			}
			return nil
		})
		if stopped {
			return
		}
	}
}

// contains: Der Ordner war schon dran, etwa der eigene Ordner des Benutzers vor dem ganzen Laufwerk.
func contains(roots []string, at string) bool {
	for _, r := range roots {
		if strings.EqualFold(filepath.Clean(r), at) {
			return true
		}
	}
	return false
}

func (p *Panel) stopSearch() {
	if p.files.stop != nil {
		p.files.stop()
		p.files.stop = nil
	}
	p.files.running = false
}

// searchChanged beginnt nach jeder Eingabe von vorn.
func (p *Panel) searchChanged() {
	if p.section != "search" {
		return
	}
	query := strings.TrimSpace(p.search["search"])
	if query == p.files.query && (p.files.running || p.files.stop != nil) {
		return
	}
	p.stopSearch()
	p.files = fileSearch{query: query}
	if len([]rune(query)) < 2 {
		return
	}
	ctx, cancel := context.WithCancel(context.Background())
	p.files.stop, p.files.running = cancel, true
	places := p.places
	go func() {
		select {
		case <-ctx.Done():
			return
		case <-time.After(searchDelay):
		}
		var batch []foundFile
		count, last := 0, time.Now()
		send := func(done, more bool) {
			files := batch
			batch, last = nil, time.Now()
			p.host.post(func() {
				if ctx.Err() != nil {
					return // inzwischen etwas anderes gesucht
				}
				p.files.found = append(p.files.found, files...)
				p.files.running, p.files.more = !done, more
				p.host.invalidate()
			})
		}
		more := false
		roots, skip := places()
		findFiles(ctx, roots, skip, nameFilter(query), func(f foundFile) bool {
			if count++; count > searchLimit {
				more = true
				return false
			}
			batch = append(batch, f)
			if time.Since(last) > searchFlush {
				send(false, false)
			}
			return true
		})
		send(true, more)
	}()
}

func (p *Panel) searchBody(x, y, w float64) float64 {
	p.searchBox("Name oder Teil davon, zum Beispiel rechnung oder *.pdf", x, y, min(460, w*.65))
	f := &p.files
	status := ""
	switch {
	case f.query == "" || len([]rune(f.query)) < 2:
	case f.more:
		status = fmt.Sprintf(p.t("Mehr als %d Treffer"), searchLimit)
	case f.running:
		status = fmt.Sprintf(p.t("Sucht … %d Treffer"), len(f.found))
	default:
		status = fmt.Sprintf(p.t("%d Treffer"), len(f.found))
	}
	p.c.text(x+w-p.c.width(status, false, 12.5), y+21.7, status, false, 12.5, p.look.muted)
	y += 50
	if len([]rune(f.query)) < 2 {
		return p.empty("search", "Dateien auf diesem Computer finden", "Gesucht wird auf allen Laufwerken nach dem Namen, mindestens zwei Zeichen. Sie sehen nur, worauf Sie selbst Zugriff haben.", x, y-30, w)
	}
	if len(f.found) == 0 {
		if !f.running {
			p.c.text(x+10, y+14, p.t("Nichts gefunden."), false, 13, p.look.muted)
		}
		return y + 36
	}
	p.c.text(x, y+8, p.t("Ein Klick zeigt die Datei in ihrem Ordner."), false, 12.5, p.look.muted)
	y += 22
	const row = 50.0
	clip := p.c.img.Bounds()
	first := max(0, int((float64(clip.Min.Y)/p.scale-y)/row))
	last := min(len(f.found), int((float64(clip.Max.Y)/p.scale-y)/row)+1)
	for i := first; i < last; i++ {
		file, top := f.found[i], y+row*float64(i)
		if p.click(fmt.Sprintf("file-%d", i), x, top+1, w, row-2, func() {
			if p.host.reveal(file.path) != nil {
				p.say(p.t("Der Ordner ließ sich nicht öffnen."))
			}
		}) {
			p.c.box(p.look.hover, x, top+1, w, row-2, 6)
		}
		icon, size := "file", p.fileSize(file.size)
		if file.dir {
			icon, size = "Dateien", p.t("Ordner")
		}
		p.c.glyph(icon, x+10, top+15, 20, p.look.brandText)
		right := x + w - 10
		date := ""
		if !file.mod.IsZero() {
			date = p.time(&file.mod)
		}
		p.c.text(right-p.c.width(date, false, 12), top+20.5, date, false, 12, p.look.muted)
		p.c.text(right-p.c.width(size, false, 12), top+37.5, size, false, 12, p.look.muted)
		p.c.text(x+42, top+20.5, p.c.cut(filepath.Base(file.path), true, 13, w-190), true, 13, p.look.ink)
		p.c.text(x+42, top+37.5, p.c.cut(filepath.Dir(file.path), false, 12, w-190), false, 12, p.look.muted)
		p.c.box(p.look.line, x, top+row, w, 1, 0)
	}
	return y + row*float64(len(f.found)) + 8
}

func (p *Panel) fileSize(n int64) string {
	switch {
	case n < 1024:
		return fmt.Sprintf("%d Byte", n)
	case n < 1<<20:
		return fmt.Sprintf("%d KB", (n+1023)/1024)
	}
	return p.bytes(n)
}
