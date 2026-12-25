package main

import (
	"context"
	"errors"
	"io/fs"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
	"syscall"
	"time"
)

// Durchsuchen, Speicheranalyse und Aufräumen. Verweisen folgt der Agent nicht und er bleibt auf dem Laufwerk, auf dem er beginnt.

type scanEntry struct {
	info    fs.FileInfo
	descend bool
	mount   bool
	size    int64
}

func deviceOf(info fs.FileInfo) uint64 {
	if s, ok := info.Sys().(*syscall.Stat_t); ok {
		return uint64(s.Dev)
	}
	return 0
}

func readFolder(dir string, device uint64) ([]scanEntry, error) {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return nil, err
	}
	list := make([]scanEntry, 0, len(entries))
	for _, e := range entries {
		info, err := e.Info()
		if err != nil {
			continue
		}
		s := scanEntry{info: info}
		if info.IsDir() {
			s.mount = deviceOf(info) != device
			s.descend = !s.mount
		} else if info.Mode().IsRegular() {
			s.size = info.Size()
			// Lückenhafte Dateien belegen weniger, als ihre Größe sagt.
			if b, ok := info.Sys().(*syscall.Stat_t); ok {
				s.size = min(s.size, int64(b.Blocks)*512)
			}
		}
		list = append(list, s)
	}
	return list, nil
}

// ---- Suche ----

type fileSearch struct {
	Text       string     `json:"text"`
	Extensions []string   `json:"extensions"`
	MinSize    *int64     `json:"minSize"`
	MaxSize    *int64     `json:"maxSize"`
	After      *time.Time `json:"after"`
	Before     *time.Time `json:"before"`
	Folders    *bool      `json:"folders"`

	words      []string
	extensions map[string]bool
}

func (f *fileSearch) prepare() (*fileSearch, error) {
	f.words = strings.Fields(strings.ToLower(f.Text))
	f.extensions = map[string]bool{}
	for _, e := range f.Extensions {
		if e = strings.ToLower(strings.TrimLeft(strings.TrimSpace(e), ".")); e != "" {
			f.extensions[e] = true
		}
	}
	if len(f.words) > 20 || len(f.extensions) > 200 || len(f.Text) > 5000 {
		return nil, errors.New("Die Suche ist zu lang.")
	}
	if len(f.words) == 0 && len(f.extensions) == 0 && f.MinSize == nil && f.MaxSize == nil && f.After == nil && f.Before == nil {
		return nil, errors.New("Bitte einen Namen eingeben oder einen Filter wählen.")
	}
	return f, nil
}

func (f *fileSearch) matches(name string, dir bool, size int64, modified time.Time) bool {
	if dir {
		if len(f.extensions) > 0 || f.MinSize != nil || f.MaxSize != nil || f.Folders != nil && !*f.Folders {
			return false
		}
	} else if f.Folders != nil && *f.Folders {
		return false
	}
	name = strings.ToLower(name)
	if len(f.extensions) > 0 && !f.extensions[strings.TrimPrefix(filepath.Ext(name), ".")] {
		return false
	}
	for _, w := range f.words {
		if strings.ContainsAny(w, "*?") {
			if ok, err := path.Match(strings.NewReplacer("[", `\[`, "]", `\]`, `\`, `\\`).Replace(w), name); err != nil || !ok {
				return false
			}
		} else if !strings.Contains(name, w) {
			return false
		}
	}
	return (f.MinSize == nil || size >= *f.MinSize) && (f.MaxSize == nil || size <= *f.MaxSize) &&
		(f.After == nil || !modified.Before(*f.After)) && (f.Before == nil || modified.Before(*f.Before))
}

func searchFiles(ctx context.Context, roots []string, f *fileSearch, report func([]fileEntry, fileScan)) fileScan {
	var scan fileScan
	batch := []fileEntry{}
	hits := 0
	last := time.Now()
	flush := func(current string) {
		at := scan
		at.Current = current
		report(batch, at)
		batch, last = []fileEntry{}, time.Now()
	}
	type folder struct {
		path   string
		device uint64
		hidden bool
	}
	for _, root := range roots {
		info, err := os.Stat(root)
		if err != nil {
			continue
		}
		// Obere Ebenen zuerst: Was jemand sucht, liegt selten zwanzig Ordner tief.
		open := []folder{{root, deviceOf(info), false}}
		for len(open) > 0 && hits < fileMaxHits {
			if ctx.Err() != nil {
				return scan
			}
			at := open[0]
			open = open[1:]
			if time.Since(last) > 400*time.Millisecond {
				flush(at.path)
			}
			if at.path == "/proc" || at.path == "/sys" || at.path == "/dev" {
				continue
			}
			entries, err := readFolder(at.path, at.device)
			if err != nil {
				scan.Unreadable++
				continue
			}
			for _, e := range entries {
				name := e.info.Name()
				if e.info.IsDir() {
					scan.Folders++
				} else {
					scan.Files++
				}
				full := filepath.Join(at.path, name)
				hidden := at.hidden || strings.HasPrefix(name, ".")
				if f.matches(name, e.info.IsDir(), e.size, e.info.ModTime()) {
					h := entryOf(e.info)
					h.Path, h.Hidden = full, hidden
					batch = append(batch, h)
					if hits++; hits >= fileMaxHits {
						scan.More = 1
						break
					}
				}
				if e.descend {
					open = append(open, folder{full, at.device, hidden})
				}
			}
		}
	}
	if len(batch) > 0 {
		flush("")
	}
	return scan
}

// ---- Speicheranalyse ----

type spaceFolder struct {
	name                             string
	parent                           *spaceFolder
	children                         map[string]*spaceFolder
	size, files, folders, unreadable int64
}

type spaceAnalysis struct {
	path       string
	device     uint64
	root       *spaceFolder
	at         time.Time
	incomplete bool
}

func (s *filesSession) setAnalysis(a *spaceAnalysis) {
	s.mu.Lock()
	s.analysis = a
	s.mu.Unlock()
}

func (s *filesSession) usage(ctx context.Context, r *fileRequest, path string) (fileResponse, error) {
	s.mu.Lock()
	a := s.analysis
	s.mu.Unlock()
	if r.Refresh || a == nil || a.find(path) == nil {
		var err error
		if a, err = analyse(ctx, path, 30*time.Minute, func(scan fileScan, size int64) {
			s.reply(fileResponse{ID: r.ID, Ok: true, Path: path, Size: size, Scan: &scan})
		}); err != nil {
			return fileResponse{}, err
		}
		s.setAnalysis(a)
	}
	entries, total, scan, err := a.show(path)
	if err != nil {
		return fileResponse{}, err
	}
	result := fileResponse{Path: path, Entries: &entries, Size: total, Scan: &scan}
	if a.incomplete {
		result.Error = "Nach 30 Minuten beendet, Werte unvollständig."
	}
	return result, nil
}

func analyse(ctx context.Context, path string, budget time.Duration, progress func(fileScan, int64)) (*spaceAnalysis, error) {
	info, err := os.Stat(path)
	if err != nil {
		return nil, err
	}
	if !info.IsDir() {
		return nil, errors.New("Ordner nicht gefunden.")
	}
	a := &spaceAnalysis{path: path, device: deviceOf(info), root: &spaceFolder{}, at: time.Now().UTC()}
	type step struct {
		folder *spaceFolder
		path   string
	}
	all := []*spaceFolder{a.root}
	open := []step{{a.root, path}}
	begun, last := time.Now(), time.Now()
	var files, size int64
	for len(open) > 0 {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		if time.Since(begun) > budget {
			a.incomplete = true
			break
		}
		at := open[len(open)-1]
		open = open[:len(open)-1]
		if time.Since(last) > 500*time.Millisecond {
			last = time.Now()
			progress(fileScan{Files: files, Folders: int64(len(all) - 1), Current: at.path}, size)
		}
		entries, err := readFolder(at.path, a.device)
		if err != nil {
			if at.folder == a.root {
				return nil, err
			}
			at.folder.unreadable = 1
			continue
		}
		for _, e := range entries {
			if !e.info.IsDir() {
				at.folder.size += e.size
				at.folder.files++
				files++
				size += e.size
			} else if e.descend {
				child := &spaceFolder{name: e.info.Name(), parent: at.folder}
				if at.folder.children == nil {
					at.folder.children = map[string]*spaceFolder{}
				}
				at.folder.children[child.name] = child
				all = append(all, child)
				open = append(open, step{child, filepath.Join(at.path, child.name)})
			}
		}
	}
	// Eltern stehen immer vor ihren Kindern, rückwärts ist also jeder Ordner fertig, bevor er weitergezählt wird.
	for i := len(all) - 1; i > 0; i-- {
		f, p := all[i], all[i].parent
		p.size += f.size
		p.files += f.files
		p.folders += f.folders + 1
		p.unreadable += f.unreadable
	}
	return a, nil
}

func (a *spaceAnalysis) find(path string) *spaceFolder {
	if !isInside(path, a.path) {
		return nil
	}
	at := a.root
	for _, part := range strings.Split(strings.TrimPrefix(path, a.path), "/") {
		if part == "" {
			continue
		}
		if at = at.children[part]; at == nil {
			return nil
		}
	}
	return at
}

func (a *spaceAnalysis) show(path string) ([]fileEntry, int64, fileScan, error) {
	folder := a.find(path)
	entries, err := readFolder(path, a.device)
	if err != nil {
		return nil, 0, fileScan{}, err
	}
	list := []fileEntry{}
	for _, e := range entries {
		f := entryOf(e.info)
		f.Size, f.Mount = e.size, e.mount
		if child := folder.children[f.Name]; child != nil && f.Dir {
			f.Size = child.size
		}
		list = append(list, f)
	}
	sort.SliceStable(list, func(x, y int) bool { return list[x].Size > list[y].Size })
	scan := fileScan{Files: folder.files, Folders: folder.folders, Unreadable: folder.unreadable, At: &a.at}
	for _, f := range list[min(len(list), fileMaxUsage):] {
		scan.More++
		scan.MoreSize += f.Size
	}
	return list[:min(len(list), fileMaxUsage)], folder.size, scan, nil
}

// ---- Aufräumen ----

// cleanup misst oder löscht alte Dateien in den Ordnern für Vorübergehendes. Bei Firewalls und Routern liegt dort der Betriebszustand, deshalb bleibt es dort aus.
func cleanup(ctx context.Context, areas []string, remove bool) []cleanupItem {
	items := []cleanupItem{}
	if isFirewall() || system() == "openwrt" {
		return items
	}
	for _, key := range areas {
		if key != "temp" {
			items = append(items, cleanupItem{Key: key, Error: "Diesen Bereich gibt es hier nicht."})
			continue
		}
		var size int64
		item := cleanupItem{Key: key}
		for _, root := range []string{"/tmp", "/var/tmp"} {
			old(ctx, root, time.Now().AddDate(0, 0, -7), func(path string, bytes int64) {
				if remove && os.Remove(path) != nil {
					item.Failed++
					return
				}
				item.Files++
				size += bytes
			})
		}
		item.Size = &size
		items = append(items, item)
	}
	return items
}

// old nennt Dateien, die seit dem Zeitpunkt weder geändert noch angelegt wurden.
func old(ctx context.Context, root string, before time.Time, found func(string, int64)) {
	top, err := os.Lstat(root)
	if err != nil || !top.IsDir() {
		return
	}
	_ = filepath.WalkDir(root, func(at string, d fs.DirEntry, err error) error {
		if ctx.Err() != nil {
			return fs.SkipAll
		}
		if err != nil {
			return nil
		}
		info, err := d.Info()
		if err != nil {
			return nil
		}
		if d.IsDir() {
			if deviceOf(info) != deviceOf(top) {
				return fs.SkipDir
			}
			return nil
		}
		// Das Statusdatum ändert sich auch, wenn jemand eine Datei mit altem Datum gerade erst ausgepackt hat.
		if s, ok := info.Sys().(*syscall.Stat_t); ok && info.Mode().IsRegular() && info.ModTime().Before(before) && changeTime(s).Before(before) {
			found(at, info.Size())
		}
		return nil
	})
}
