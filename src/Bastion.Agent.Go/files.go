package main

import (
	"archive/zip"
	"compress/flate"
	"context"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"os/user"
	"path/filepath"
	"slices"
	"sort"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"
	"unicode"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Dateibrowser, Aufbau der Nachrichten siehe RemoteFilesProtocol in RemoteChannelProtocol.cs. Was jemand lesen und was er ändern darf, prüft der Server am Relay.
const (
	fileRequestKind  = 0x40
	fileUploadChunk  = 0x41
	fileCancel       = 0x42
	fileResponseKind = 0x50
	fileDownload     = 0x51

	fileChunk     = 256 * 1024
	fileMaxUpload = 4 << 30
	fileMaxList   = 10_000
	fileMaxUsage  = 1000
	fileMaxHits   = 1000
	uploadSuffix  = ".bastion-upload"
)

type fileRequest struct {
	ID        uint32      `json:"id"`
	Op        string      `json:"op"`
	Path      *string     `json:"path"`
	Name      string      `json:"name"`
	Size      int64       `json:"size"`
	Overwrite bool        `json:"overwrite"`
	Paths     []string    `json:"paths"`
	Target    *string     `json:"target"`
	ReadOnly  *bool       `json:"readOnly"`
	Hidden    *bool       `json:"hidden"`
	Search    *fileSearch `json:"search"`
	Refresh   bool        `json:"refresh"`
	Sub       string      `json:"sub"`     // beim Hochladen ganzer Ordner der Unterordner von Path
	Folders   []string    `json:"folders"` // Unterordner von Path, mit „/“ getrennt
}

type fileResponse struct {
	ID         uint32          `json:"id"`
	Ok         bool            `json:"ok"`
	Error      string          `json:"error,omitempty"`
	Path       string          `json:"path,omitempty"`
	Entries    *[]fileEntry    `json:"entries,omitempty"`
	Size       int64           `json:"size"`
	Done       bool            `json:"done"`
	User       *string         `json:"user,omitempty"`
	Properties *fileProperties `json:"properties,omitempty"`
	Drives     []drive         `json:"drives,omitempty"`
	Scan       *fileScan       `json:"scan,omitempty"`
	Cleanup    *[]cleanupItem  `json:"cleanup,omitempty"`
}

type fileEntry struct {
	Name     string     `json:"name"`
	Dir      bool       `json:"dir"`
	Size     int64      `json:"size"`
	Modified *time.Time `json:"modified,omitempty"`
	Hidden   bool       `json:"hidden"`
	Path     string     `json:"path,omitempty"`
	Mount    bool       `json:"mount"`
}

type fileScan struct {
	Files      int64      `json:"files"`
	Folders    int64      `json:"folders"`
	Unreadable int64      `json:"unreadable"`
	More       int64      `json:"more"`
	MoreSize   int64      `json:"moreSize"`
	At         *time.Time `json:"at,omitempty"`
	Current    string     `json:"current,omitempty"`
}

type fileProperties struct {
	Path       string       `json:"path"`
	Dir        bool         `json:"dir"`
	Size       int64        `json:"size"`
	Files      int64        `json:"files"`
	Folders    int64        `json:"folders"`
	Created    *time.Time   `json:"created,omitempty"`
	Modified   *time.Time   `json:"modified,omitempty"`
	Accessed   *time.Time   `json:"accessed,omitempty"`
	Attributes string       `json:"attributes"`
	Owner      string       `json:"owner,omitempty"`
	Incomplete bool         `json:"incomplete"`
	SizeKnown  bool         `json:"sizeKnown"`
	ReadOnly   bool         `json:"readOnly"`
	Hidden     bool         `json:"hidden"`
	Group      string       `json:"group,omitempty"`
	Mode       string       `json:"mode,omitempty"`
	Access     []fileAccess `json:"access,omitempty"`
	CanHide    bool         `json:"canHide"`
}

type fileAccess struct {
	Account   string `json:"account"`
	Rights    string `json:"rights"`
	Allow     bool   `json:"allow"`
	Inherited bool   `json:"inherited"`
}

type cleanupItem struct {
	Key    string `json:"key"`
	Size   *int64 `json:"size,omitempty"`
	Files  int64  `json:"files"`
	Failed int64  `json:"failed"`
	Error  string `json:"error,omitempty"`
}

type upload struct {
	file           *os.File
	target         string
	size, received int64
	overwrite      bool
}

type filesSession struct {
	c        feature.Channel
	ctx      context.Context
	mu       sync.Mutex
	running  map[uint32]context.CancelFunc
	uploads  map[uint32]*upload // nur in der Empfangsschleife benutzt
	analysis *spaceAnalysis
}

func filesChannel(ctx context.Context, _ feature.Host, c feature.Channel, option string) error {
	ctx, stop := context.WithCancel(ctx)
	defer stop()
	s := &filesSession{c: c, ctx: ctx, running: map[uint32]context.CancelFunc{}, uploads: map[uint32]*upload{}}
	defer func() {
		for id := range s.uploads {
			s.dropUpload(id)
		}
	}()
	for {
		m, err := c.Receive(ctx)
		if err != nil {
			return err
		}
		switch {
		case m[0] == fileRequestKind:
			var r fileRequest
			if json.Unmarshal(m[1:], &r) != nil {
				return errors.New("unverständliche Anfrage")
			}
			if strings.HasPrefix(option, "user:") {
				s.reply(fileResponse{ID: r.ID, Error: "Dateien in der Sitzung eines Benutzers gibt es nur unter Windows.", Done: true})
				continue
			}
			s.handle(&r)
		case m[0] == fileUploadChunk && len(m) >= 5:
			s.chunk(binary.LittleEndian.Uint32(m[1:]), m[5:])
		case m[0] == fileCancel && len(m) >= 5:
			id := binary.LittleEndian.Uint32(m[1:])
			s.dropUpload(id)
			s.mu.Lock()
			if cancel := s.running[id]; cancel != nil {
				cancel()
			}
			s.mu.Unlock()
		}
	}
}

func (s *filesSession) reply(r fileResponse) {
	data, err := json.Marshal(r)
	if err == nil {
		err = s.c.Send(fileResponseKind, data)
	}
	if err != nil && s.ctx.Err() == nil {
		logs.Debug("Dateibrowser", "Antwort nicht gesendet: %v", err)
	}
}

// work erledigt etwas nebenher, damit der Browser währenddessen weiter blättern oder abbrechen kann.
func (s *filesSession) work(id uint32, do func(ctx context.Context) (fileResponse, error)) {
	ctx, cancel := context.WithCancel(s.ctx)
	s.mu.Lock()
	s.running[id] = cancel
	s.mu.Unlock()
	go func() {
		defer func() {
			if p := recover(); p != nil {
				logs.Error("Dateibrowser", "%v", p)
				s.reply(fileResponse{ID: id, Error: "Die Anfrage ist gescheitert.", Done: true})
			}
			s.mu.Lock()
			delete(s.running, id)
			s.mu.Unlock()
			cancel()
		}()
		r, err := do(ctx)
		if ctx.Err() != nil {
			return // abgebrochen, darauf wartet niemand mehr
		}
		r.ID, r.Ok, r.Done = id, err == nil, true
		if err != nil {
			r = fileResponse{ID: id, Error: fileError(err), Done: true}
		}
		s.reply(r)
	}()
}

// fileError übersetzt die häufigen Fehler des Systems.
func fileError(err error) string {
	switch {
	case errors.Is(err, fs.ErrNotExist):
		return "Nicht gefunden."
	case errors.Is(err, fs.ErrPermission):
		return "Zugriff verweigert."
	case errors.Is(err, fs.ErrExist):
		return "Gibt es schon."
	case errors.Is(err, syscall.EROFS):
		return "Dieses Laufwerk lässt sich nur lesen."
	case errors.Is(err, syscall.ENOSPC):
		return "Kein Platz mehr auf dem Laufwerk."
	case errors.Is(err, syscall.ENOTEMPTY):
		return "Der Ordner ist nicht leer."
	case strings.Contains(err.Error(), "path escapes from parent"): // so meldet es os.Root, eine eigene Variable gibt es dafür nicht
		return "Im Ziel liegt eine Verknüpfung auf einen anderen Ort. Dorthin schreibt Bastion nichts."
	}
	return tool.Clean(err.Error())
}

func fullPath(path *string) (string, error) {
	if path == nil || strings.TrimSpace(*path) == "" || strings.ContainsRune(*path, 0) {
		return "", errors.New("Pfad fehlt.")
	}
	return filepath.Clean("/" + *path), nil
}

func safeName(name string) (string, error) {
	name = strings.TrimSpace(name)
	if name == "" || name == "." || name == ".." || len(name) > 255 || strings.ContainsAny(name, "/\\\x00") {
		return "", errors.New("Ungültiger Name.")
	}
	return name, nil
}

func (r *fileRequest) sources() ([]string, error) {
	paths := r.Paths
	if len(paths) == 0 && r.Path != nil {
		paths = []string{*r.Path}
	}
	var list []string
	for _, p := range paths {
		full, err := fullPath(&p)
		if err != nil {
			return nil, err
		}
		if !slices.Contains(list, full) {
			list = append(list, full)
		}
	}
	if len(list) == 0 {
		return nil, errors.New("Nichts ausgewählt.")
	}
	if len(list) > 10_000 {
		return nil, errors.New("Zu viele Einträge auf einmal.")
	}
	return list, nil
}

func (s *filesSession) handle(r *fileRequest) {
	if err := s.dispatch(r); err != nil {
		s.reply(fileResponse{ID: r.ID, Error: fileError(err), Done: true})
	}
}

func (s *filesSession) dispatch(r *fileRequest) error {
	// Alle Anfragen außer diesen nennen einen Pfad.
	path, err := fullPath(r.Path)
	switch r.Op {
	case "roots", "home", "copy", "move", "zip", "downloadzip", "search", "cleanup", "cleanuprun":
	default:
		if err != nil {
			return err
		}
	}
	switch r.Op {
	case "roots":
		s.work(r.ID, func(context.Context) (fileResponse, error) {
			drives := collectDrives()
			if system() == "homeassistant" {
				drives = haFolders()
			}
			if !slices.ContainsFunc(drives, func(d drive) bool { return d.Name == "/" }) {
				drives = append([]drive{{Name: "/", IsSystem: true}}, drives...)
			}
			entries := []fileEntry{}
			for _, d := range drives {
				entries = append(entries, fileEntry{Name: d.Name, Dir: true, Size: d.TotalBytes})
			}
			return fileResponse{Entries: &entries, Drives: drives}, nil
		})
	case "home":
		home := "/root"
		if system() == "homeassistant" {
			home = haHome()
		}
		if !tool.IsDir(home) {
			home = "/"
		}
		s.reply(fileResponse{ID: r.ID, Ok: true, Done: true, Path: home, User: tool.Ptr("")})
	case "list":
		s.work(r.ID, func(context.Context) (fileResponse, error) {
			entries, err := listFiles(path)
			return fileResponse{Path: path, Entries: &entries}, err
		})
	case "download":
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) { return s.download(ctx, r.ID, path) })
	case "upload":
		return s.beginUpload(r, path)
	case "uploadcheck":
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			entries, err := existingFiles(ctx, path, r.Folders, r.Paths)
			return fileResponse{Path: path, Entries: &entries}, err
		})
	case "mkdirs":
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			made, err := makeFolders(ctx, path, r.Folders)
			if made > 0 {
				logs.Info("Dateibrowser", "%d Ordner angelegt in %s", made, path)
			}
			return fileResponse{Path: path, Size: int64(made)}, err
		})
	case "mkdir":
		name, err := safeName(r.Name)
		if err != nil {
			return err
		}
		created := filepath.Join(path, name)
		if err := os.Mkdir(created, 0o755); err != nil {
			return err
		}
		logs.Info("Dateibrowser", "Ordner angelegt %s", created)
		s.reply(fileResponse{ID: r.ID, Ok: true, Done: true, Path: created})
	case "rename":
		name, err := safeName(r.Name)
		if err != nil {
			return err
		}
		target := filepath.Join(filepath.Dir(path), name)
		if path == "/" {
			return errors.New("Ungültiger Pfad.")
		}
		if _, err := os.Lstat(target); err == nil {
			return fs.ErrExist
		}
		if err := os.Rename(path, target); err != nil {
			return err
		}
		logs.Info("Dateibrowser", "%s umbenannt in %s", path, target)
		s.reply(fileResponse{ID: r.ID, Ok: true, Done: true, Path: target})
	case "delete":
		if err := removable(path); err != nil {
			return err
		}
		s.work(r.ID, func(context.Context) (fileResponse, error) {
			if _, err := os.Lstat(path); err != nil {
				return fileResponse{}, err
			}
			s.setAnalysis(nil)
			if err := os.RemoveAll(path); err != nil {
				return fileResponse{}, err
			}
			logs.Info("Dateibrowser", "Gelöscht %s", path)
			return fileResponse{}, nil
		})
	case "copy", "move":
		sources, err := r.sources()
		if err != nil {
			return err
		}
		target, err := fullPath(r.Target)
		if err != nil {
			return err
		}
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			count, err := transfer(ctx, sources, target, r.Op == "move", r.Overwrite)
			if err != nil {
				return fileResponse{}, err
			}
			logs.Info("Dateibrowser", "%d Einträge %s nach %s", count, map[string]string{"copy": "kopiert", "move": "verschoben"}[r.Op], target)
			return fileResponse{Path: target, Size: int64(count)}, nil
		})
	case "zip":
		sources, err := r.sources()
		if err != nil {
			return err
		}
		target, err := fullPath(r.Target)
		if err != nil {
			return err
		}
		name, err := safeName(r.Name)
		if err != nil {
			return err
		}
		if !strings.HasSuffix(strings.ToLower(name), ".zip") {
			name += ".zip"
		}
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			path, err := freeName(target, name, false)
			if err != nil {
				return fileResponse{}, err
			}
			file, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
			if err != nil {
				return fileResponse{}, err
			}
			skipped, err := writeZip(ctx, sources, file, path)
			if closing := file.Close(); err == nil {
				err = closing
			}
			if err != nil {
				os.Remove(path)
				return fileResponse{}, err
			}
			logs.Info("Dateibrowser", "ZIP erstellt %s", path)
			return fileResponse{Path: path, Size: int64(skipped)}, nil
		})
	case "downloadzip":
		sources, err := r.sources()
		if err != nil {
			return err
		}
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			s.reply(fileResponse{ID: r.ID, Ok: true, Size: -1})
			out := &chunkWriter{s: s, id: r.ID, ctx: ctx}
			skipped, err := writeZip(ctx, sources, out, "")
			if err == nil {
				err = out.flush()
			}
			if err != nil {
				return fileResponse{}, err
			}
			logs.Info("Dateibrowser", "Als ZIP heruntergeladen %s", strings.Join(sources[:min(len(sources), 5)], ", "))
			result := fileResponse{Size: out.total}
			if skipped > 0 {
				result.Error = fmt.Sprintf("%d Dateien ließen sich nicht lesen.", skipped)
			}
			return result, nil
		})
	case "usage":
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) { return s.usage(ctx, r, path) })
	case "search":
		if r.Search == nil {
			r.Search = &fileSearch{}
		}
		filter, err := r.Search.prepare()
		if err != nil {
			return err
		}
		roots := []string{path}
		if r.Path == nil {
			roots = nil
			drives := collectDrives()
			if system() == "homeassistant" {
				drives = haFolders()
				drives = drives[:len(drives)-1] // ohne den Container der App selbst
			}
			for _, d := range drives {
				roots = append(roots, d.Name)
			}
			if len(roots) == 0 {
				roots = []string{"/"}
			}
		}
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			scan := searchFiles(ctx, roots, filter, func(hits []fileEntry, at fileScan) {
				s.reply(fileResponse{ID: r.ID, Ok: true, Entries: &hits, Scan: &at})
			})
			return fileResponse{Scan: &scan}, nil
		})
	case "properties", "size":
		limit := time.Duration(0)
		if r.Op == "size" {
			limit = 2 * time.Minute
		}
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			p, err := propertiesOf(ctx, path, limit)
			return fileResponse{Path: path, Properties: p}, err
		})
	case "attrs":
		info, err := os.Lstat(path)
		if err != nil {
			return err
		}
		if r.Hidden != nil && *r.Hidden != strings.HasPrefix(info.Name(), ".") {
			return errors.New("Versteckt heißt hier: Der Name beginnt mit einem Punkt. Bitte umbenennen.")
		}
		if r.ReadOnly != nil {
			mode, err := setReadOnly(path, *r.ReadOnly)
			if err != nil {
				return err
			}
			logs.Info("Dateibrowser", "Rechte von %s sind jetzt %o", path, mode)
		}
		p, err := propertiesOf(s.ctx, path, 0)
		if err != nil {
			return err
		}
		s.reply(fileResponse{ID: r.ID, Ok: true, Done: true, Path: path, Properties: p})
	case "cleanup":
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			items := cleanup(ctx, []string{"temp"}, false)
			return fileResponse{Cleanup: &items}, nil
		})
	case "cleanuprun":
		s.setAnalysis(nil)
		s.work(r.ID, func(ctx context.Context) (fileResponse, error) {
			items := cleanup(ctx, r.Paths, true)
			logs.Info("Dateibrowser", "Aufgeräumt %s", strings.Join(r.Paths, ", "))
			return fileResponse{Cleanup: &items}, nil
		})
	default:
		return errors.New("Unbekannte Anfrage.")
	}
	return nil
}

func listFiles(dir string) ([]fileEntry, error) {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return []fileEntry{}, err
	}
	list := []fileEntry{}
	for _, e := range entries {
		info, err := e.Info()
		if err != nil {
			continue // gerade gelöscht
		}
		f := entryOf(info)
		if info.Mode()&os.ModeSymlink != 0 {
			// Ein Verweis auf einen Ordner lässt sich öffnen wie der Ordner selbst.
			if real, err := os.Stat(filepath.Join(dir, e.Name())); err == nil {
				f.Dir = real.IsDir()
				if !f.Dir {
					f.Size = real.Size()
				}
			}
		}
		if list = append(list, f); len(list) == fileMaxList {
			break
		}
	}
	sort.SliceStable(list, func(a, b int) bool {
		if list[a].Dir != list[b].Dir {
			return list[a].Dir
		}
		return strings.ToLower(list[a].Name) < strings.ToLower(list[b].Name)
	})
	return list, nil
}

func entryOf(info fs.FileInfo) fileEntry {
	f := fileEntry{Name: info.Name(), Dir: info.IsDir(), Hidden: strings.HasPrefix(info.Name(), "."), Modified: tool.Ptr(info.ModTime().UTC())}
	if info.Mode().IsRegular() {
		f.Size = info.Size()
	}
	return f
}

// ---- Herunterladen ----

type chunkWriter struct {
	s      *filesSession
	id     uint32
	ctx    context.Context
	buffer []byte
	total  int64
}

func (w *chunkWriter) Write(p []byte) (int, error) {
	n := len(p)
	for len(p) > 0 {
		part := min(len(p), fileChunk-len(w.buffer))
		w.buffer = append(w.buffer, p[:part]...)
		p = p[part:]
		if len(w.buffer) == fileChunk {
			if err := w.flush(); err != nil {
				return 0, err
			}
		}
	}
	return n, nil
}

func (w *chunkWriter) flush() error {
	if err := w.ctx.Err(); err != nil || len(w.buffer) == 0 {
		return err
	}
	w.total += int64(len(w.buffer))
	err := w.s.c.SendID(fileDownload, w.id, w.buffer)
	w.buffer = w.buffer[:0]
	return err
}

func openRegular(path string) (*os.File, fs.FileInfo, error) {
	// Erst nachsehen: Das Öffnen einer Pipe oder eines Geräts bliebe hängen.
	info, err := os.Stat(path)
	if err != nil {
		return nil, nil, err
	}
	if !info.Mode().IsRegular() {
		return nil, nil, errors.New("Das ist keine normale Datei.")
	}
	file, err := os.Open(path)
	return file, info, err
}

func (s *filesSession) download(ctx context.Context, id uint32, path string) (fileResponse, error) {
	file, info, err := openRegular(path)
	if err != nil {
		return fileResponse{}, err
	}
	defer file.Close()
	s.reply(fileResponse{ID: id, Ok: true, Path: path, Size: info.Size()})
	out := &chunkWriter{s: s, id: id, ctx: ctx}
	if _, err = io.Copy(out, file); err == nil {
		err = out.flush()
	}
	if err == nil {
		logs.Info("Dateibrowser", "Heruntergeladen %s", path)
	}
	return fileResponse{Path: path, Size: out.total}, err
}

// ---- Hochladen ----

func (s *filesSession) beginUpload(r *fileRequest, dir string) error {
	name, err := safeName(r.Name)
	if err != nil {
		return err
	}
	if r.Size < 0 || r.Size > fileMaxUpload {
		return errors.New("Die Datei ist zu groß (höchstens 4 GB).")
	}
	if s.uploads[r.ID] != nil {
		return errors.New("Diese Übertragung läuft schon.")
	}
	if r.Sub != "" {
		if dir, err = insideFolder(dir, r.Sub); err != nil {
			return err
		}
	}
	if !tool.IsDir(dir) {
		return errNoFolder
	}
	target := filepath.Join(dir, name)
	if info, err := os.Stat(target); err == nil && info.IsDir() {
		return errors.New("Hier gibt es schon einen Ordner mit diesem Namen.")
	} else if err == nil && !r.Overwrite {
		return errors.New("Eine Datei mit diesem Namen gibt es schon.")
	}
	file, err := os.OpenFile(fmt.Sprintf("%s.%d%s", target, r.ID, uploadSuffix), os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	s.uploads[r.ID] = &upload{file: file, target: target, size: r.Size, overwrite: r.Overwrite}
	s.reply(fileResponse{ID: r.ID, Ok: true})
	if r.Size == 0 {
		s.finishUpload(r.ID)
	}
	return nil
}

func (s *filesSession) chunk(id uint32, data []byte) {
	u := s.uploads[id]
	if u == nil {
		return // abgebrochen, der Browser schickt noch, was unterwegs war
	}
	u.received += int64(len(data))
	_, err := u.file.Write(data)
	if err == nil && u.received > u.size {
		err = errors.New("Es kamen mehr Daten als angekündigt.")
	}
	if err != nil {
		s.dropUpload(id)
		s.reply(fileResponse{ID: id, Error: fileError(err), Done: true})
		return
	}
	if u.received == u.size {
		s.finishUpload(id)
	}
}

func (s *filesSession) finishUpload(id uint32) {
	u := s.uploads[id]
	temp := u.file.Name()
	// Eine ersetzte Datei behält ihre Rechte und ihren Besitzer. Gesetzt wird beides an der offenen Datei, nicht über den Pfad: Wem der Ordner
	// gehört, der könnte sonst inzwischen eine Verknüpfung an ihre Stelle legen und bekäme eine Datei des Systems.
	if info, old := os.Stat(u.target); old == nil {
		_ = u.file.Chmod(info.Mode().Perm())
		if s, ok := info.Sys().(*syscall.Stat_t); ok {
			_ = u.file.Chown(int(s.Uid), int(s.Gid))
		}
	}
	err := u.file.Close()
	if err == nil {
		if _, there := os.Lstat(u.target); there == nil && !u.overwrite {
			err = fs.ErrExist
		} else {
			err = os.Rename(temp, u.target)
		}
	}
	delete(s.uploads, id)
	if err != nil {
		os.Remove(temp)
		s.reply(fileResponse{ID: id, Error: fileError(err), Done: true})
		return
	}
	logs.Info("Dateibrowser", "Hochgeladen %s", u.target)
	s.reply(fileResponse{ID: id, Ok: true, Done: true, Path: u.target, Size: u.size})
}

func (s *filesSession) dropUpload(id uint32) {
	if u := s.uploads[id]; u != nil {
		u.file.Close()
		os.Remove(u.file.Name())
		delete(s.uploads, id)
	}
}

// ---- Ganze Ordner hochladen ----

var errNoFolder = errors.New("Der Zielordner fehlt.")

// insideFolder prüft einen Pfad aus dem Browser wie „Fotos/2026“ Teil für Teil. Verknüpfungen auf andere Orte zählen nicht als Unterordner,
// sonst landete etwas außerhalb des Ziels.
func insideFolder(root, sub string) (string, error) {
	parts := strings.Split(sub, "/")
	if len(sub) > 4096 || len(parts) > 100 {
		return "", errors.New("Ungültiger Pfad.")
	}
	path := root
	for _, part := range parts {
		name, err := safeName(part)
		if err != nil || strings.ContainsFunc(part, unicode.IsControl) {
			return "", errors.New("Ungültiger Pfad.")
		}
		path = filepath.Join(path, name)
		if info, err := os.Lstat(path); err == nil && info.Mode()&fs.ModeSymlink != 0 && tool.IsDir(path) {
			return "", fmt.Errorf("„%s“ ist auf dem Gerät eine Verknüpfung auf einen anderen Ort. Dorthin lädt Bastion nichts hoch.", part)
		}
	}
	return path, nil
}

// existingFiles nennt, was es von den Dateien schon gibt. Der Name ist dabei der Pfad ab root.
func existingFiles(ctx context.Context, root string, folders, files []string) ([]fileEntry, error) {
	if !tool.IsDir(root) {
		return nil, errNoFolder
	}
	for _, folder := range folders {
		path, err := insideFolder(root, folder)
		if err != nil {
			return nil, err
		}
		if info, err := os.Stat(path); err == nil && !info.IsDir() {
			return nil, fmt.Errorf("„%s“ ist auf dem Gerät eine Datei und kein Ordner.", folder)
		}
	}
	found := []fileEntry{}
	for _, file := range files {
		if ctx.Err() != nil {
			return nil, ctx.Err()
		}
		// Ungültige Namen meldet das Hochladen der einen Datei, die anderen gehen trotzdem.
		path, err := insideFolder(root, file)
		if err != nil {
			continue
		}
		if info, err := os.Stat(path); err == nil && info.IsDir() {
			found = append(found, fileEntry{Name: file, Dir: true})
		} else if err == nil {
			found = append(found, fileEntry{Name: file, Size: info.Size(), Modified: tool.Ptr(info.ModTime().UTC())})
		}
	}
	return found, nil
}

// makeFolders legt fehlende Unterordner an, Eltern zuerst.
func makeFolders(ctx context.Context, root string, folders []string) (made int, err error) {
	if !tool.IsDir(root) {
		return 0, errNoFolder
	}
	for _, folder := range folders {
		parts := strings.Split(folder, "/")
		for i := range parts {
			if ctx.Err() != nil {
				return made, ctx.Err()
			}
			path, err := insideFolder(root, strings.Join(parts[:i+1], "/"))
			if err != nil {
				return made, err
			}
			if tool.IsDir(path) {
				continue
			}
			if err := os.Mkdir(path, 0o755); err != nil {
				return made, err
			}
			made++
		}
	}
	return made, nil
}

// ---- Kopieren und Verschieben ----

func freeName(dir, name string, isDir bool) (string, error) {
	candidate := filepath.Join(dir, name)
	if _, err := os.Lstat(candidate); errors.Is(err, fs.ErrNotExist) {
		return candidate, nil
	}
	stem, ext := name, ""
	if !isDir {
		ext = filepath.Ext(name)
		if stem = strings.TrimSuffix(name, ext); stem == "" { // .profile hat keine Endung
			stem, ext = name, ""
		}
	}
	for i := 1; i < 10_000; i++ {
		copied := stem + " - Kopie"
		if i > 1 {
			copied += fmt.Sprintf(" (%d)", i)
		}
		candidate = filepath.Join(dir, copied+ext)
		if _, err := os.Lstat(candidate); errors.Is(err, fs.ErrNotExist) {
			return candidate, nil
		}
	}
	return "", errors.New("Kein freier Name im Zielordner.")
}

// removable lehnt alles ab, was kein Eintrag unterhalb von / ist.
func removable(path string) error {
	if clean := filepath.Clean(path); !filepath.IsAbs(clean) || clean == "/" {
		return errors.New("Ein Laufwerk lässt sich nicht löschen.")
	}
	return nil
}

func isInside(path, dir string) bool {
	return path == dir || strings.HasPrefix(path, strings.TrimSuffix(dir, "/")+"/")
}

func transfer(ctx context.Context, sources []string, target string, move, overwrite bool) (int, error) {
	if !tool.IsDir(target) {
		return 0, errors.New("Zielordner nicht gefunden.")
	}
	real, err := filepath.EvalSymlinks(target)
	if err != nil {
		return 0, err
	}
	for i, source := range sources {
		if err := ctx.Err(); err != nil {
			return i, err
		}
		info, err := os.Lstat(source)
		if err != nil {
			return i, err
		}
		if source == "/" {
			return i, errors.New("Ein Laufwerk lässt sich nicht kopieren oder verschieben.")
		}
		name := filepath.Base(source)
		if info.IsDir() && (isInside(target, source) || isInside(real, source)) {
			return i, fmt.Errorf("„%s“ lässt sich nicht in sich selbst kopieren oder verschieben.", name)
		}
		same := filepath.Dir(source) == target || filepath.Dir(source) == real
		if move && same {
			continue // schon da
		}
		dest := filepath.Join(target, name)
		if !overwrite || same {
			if dest, err = freeName(target, name, info.IsDir()); err != nil {
				return i, err
			}
		}
		if move {
			if old, err := os.Lstat(dest); err != nil || !old.IsDir() && !info.IsDir() {
				if os.Rename(source, dest) == nil {
					continue
				}
			}
			// Anderes Laufwerk oder der Ordner besteht schon: kopieren, dann die Quelle löschen.
		}
		if err := copyTree(ctx, source, dest); err != nil {
			return i, err
		}
		if move {
			if err := os.RemoveAll(source); err != nil {
				return i, err
			}
		}
	}
	return len(sources), nil
}

// setReadOnly ändert die Rechte an der geöffneten Datei. Über den Pfad träfe es bei einer Verknüpfung ihr Ziel, und zwar mit den Rechten der
// Verknüpfung, also für alle beschreibbar.
func setReadOnly(path string, on bool) (fs.FileMode, error) {
	if info, err := os.Lstat(path); err != nil {
		return 0, err
	} else if !info.Mode().IsRegular() && !info.IsDir() { // Geräte, Pipes und Sockets gar nicht erst öffnen
		return 0, errors.New("Das geht nur bei Dateien und Ordnern. Bei einer Verknüpfung bitte das Ziel ändern.")
	}
	file, err := os.OpenFile(path, os.O_RDONLY|syscall.O_NOFOLLOW|syscall.O_NONBLOCK, 0)
	if err != nil {
		return 0, err
	}
	defer file.Close()
	info, err := file.Stat()
	if err != nil {
		return 0, err
	}
	mode := info.Mode().Perm() | 0o200
	if on {
		mode = info.Mode().Perm() &^ 0o222
	}
	return mode, file.Chmod(mode | info.Mode()&specialBits)
}

const specialBits = os.ModeSetuid | os.ModeSetgid | os.ModeSticky

// copyTree kopiert Dateien, Ordner und Verweise samt Rechten, Besitzer und Datum. Geschrieben wird nur unterhalb des Zielordners: Der Agent
// läuft als root, und wem ein Ordner gehört, der kann darin jederzeit eine Verknüpfung auf einen anderen Ort anlegen.
func copyTree(ctx context.Context, source, dest string) error {
	root, err := os.OpenRoot(filepath.Dir(dest))
	if err != nil {
		return err
	}
	defer root.Close()
	type folder struct {
		path       string
		info, made fs.FileInfo
	}
	var folders []folder
	err = filepath.WalkDir(source, func(path string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if err := ctx.Err(); err != nil {
			return err
		}
		info, err := d.Info()
		if err != nil {
			return err
		}
		rel, _ := filepath.Rel(source, path)
		to := filepath.Join(filepath.Base(dest), rel)
		switch {
		case d.IsDir():
			if err := root.MkdirAll(to, 0o700); err != nil {
				return err
			}
			made, err := root.Stat(to)
			if err != nil {
				return err
			}
			folders = append(folders, folder{to, info, made})
			return nil
		case info.Mode()&os.ModeSymlink != 0:
			link, err := os.Readlink(path)
			if err != nil {
				return err
			}
			_ = root.Remove(to)
			return root.Symlink(link, to)
		case info.Mode().IsRegular():
			return copyFile(ctx, path, root, to)
		}
		return nil // Pipes, Sockets und Geräte
	})
	// Rechte der Ordner zuletzt, sonst ließe sich ein schreibgeschützter nicht füllen.
	for _, f := range slices.Backward(folders) {
		file, err := root.Open(f.path)
		if err != nil {
			continue
		}
		if now, err := file.Stat(); err == nil && os.SameFile(now, f.made) {
			keepMeta(file, f.info)
			_ = root.Chtimes(f.path, f.info.ModTime(), f.info.ModTime())
		}
		file.Close()
	}
	return err
}

func copyFile(ctx context.Context, source string, root *os.Root, dest string) error {
	in, err := os.OpenFile(source, os.O_RDONLY|syscall.O_NOFOLLOW|syscall.O_NONBLOCK, 0)
	if err != nil {
		return err
	}
	defer in.Close()
	// Besitzer und Rechte gehören zu dem, was wirklich gelesen wird, auch wenn unter dem Namen inzwischen etwas anderes liegt.
	info, err := in.Stat()
	if err != nil {
		return err
	}
	if !info.Mode().IsRegular() {
		return errors.New("Das ist keine normale Datei.")
	}
	full := filepath.Join(root.Name(), dest)
	if old, err := os.Stat(full); err == nil && os.SameFile(old, info) {
		return errors.New("Quelle und Ziel sind dieselbe Datei.")
	}
	// Eine Verknüpfung wird ersetzt wie beim Hochladen, nicht ihr Ziel überschrieben.
	if old, err := root.Lstat(dest); err == nil && old.Mode()&os.ModeSymlink != 0 {
		if tool.IsDir(full) {
			return fs.ErrExist
		}
		if err := root.Remove(dest); err != nil {
			return err
		}
	}
	out, err := root.OpenFile(dest, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o600)
	if err != nil {
		return err
	}
	if _, err = io.Copy(out, &stoppable{in, ctx}); err == nil {
		keepMeta(out, info)
	}
	if closing := out.Close(); err == nil {
		err = closing
	}
	if err != nil {
		_ = root.Remove(dest)
		return err
	}
	_ = root.Chtimes(dest, info.ModTime(), info.ModTime())
	return nil
}

func keepMeta(file *os.File, info fs.FileInfo) {
	if s, ok := info.Sys().(*syscall.Stat_t); ok {
		_ = file.Chown(int(s.Uid), int(s.Gid))
	}
	_ = file.Chmod(info.Mode() & (os.ModePerm | specialBits))
}

type stoppable struct {
	io.Reader
	ctx context.Context
}

func (s *stoppable) Read(p []byte) (int, error) {
	if err := s.ctx.Err(); err != nil {
		return 0, err
	}
	return s.Reader.Read(p)
}

// ---- ZIP ----

// writeZip packt die Quellen und liefert, wie viele Dateien sich nicht lesen ließen. own ist die ZIP-Datei selbst, falls sie im gepackten Ordner entsteht.
func writeZip(ctx context.Context, sources []string, out io.Writer, own string) (skipped int, err error) {
	z := zip.NewWriter(out)
	z.RegisterCompressor(zip.Deflate, func(w io.Writer) (io.WriteCloser, error) { return flate.NewWriter(w, flate.BestSpeed) })
	for _, source := range sources {
		if source == "/" {
			return skipped, errors.New("Ein ganzes Laufwerk lässt sich nicht packen.")
		}
		if _, err := os.Lstat(source); err != nil {
			return skipped, err
		}
		base := filepath.Dir(source)
		err := filepath.WalkDir(source, func(path string, d fs.DirEntry, err error) error {
			if ctx.Err() != nil {
				return ctx.Err()
			}
			if path == own {
				return nil
			}
			if err != nil {
				skipped++
				return nil
			}
			rel, _ := filepath.Rel(base, path)
			if d.IsDir() {
				_, err := z.Create(rel + "/")
				return err
			}
			if path != source && d.Type()&fs.ModeSymlink != 0 {
				return nil
			}
			in, info, err := openRegular(path)
			if err != nil {
				skipped++
				return nil
			}
			defer in.Close()
			header, _ := zip.FileInfoHeader(info)
			header.Name, header.Method = rel, zip.Deflate
			entry, err := z.CreateHeader(header)
			if err != nil {
				return err
			}
			read := &readErrors{Reader: &stoppable{in, ctx}}
			if _, err = io.Copy(entry, read); err != nil && read.failed && ctx.Err() == nil {
				skipped++ // mitten in der Datei gescheitert, die übrigen kommen trotzdem
				return nil
			}
			return err
		})
		if err != nil {
			return skipped, err
		}
	}
	return skipped, z.Close()
}

type readErrors struct {
	io.Reader
	failed bool
}

func (r *readErrors) Read(p []byte) (int, error) {
	n, err := r.Reader.Read(p)
	r.failed = err != nil && err != io.EOF
	return n, err
}

// ---- Eigenschaften ----

func propertiesOf(ctx context.Context, path string, count time.Duration) (*fileProperties, error) {
	info, err := os.Lstat(path)
	if err != nil {
		return nil, err
	}
	if info.Mode()&os.ModeSymlink != 0 {
		if real, err := os.Stat(path); err == nil {
			info = real
		}
	}
	p := &fileProperties{Path: path, Dir: info.IsDir(), Modified: tool.Ptr(info.ModTime().UTC()), SizeKnown: !info.IsDir() || count > 0, ReadOnly: info.Mode().Perm()&0o222 == 0, Hidden: strings.HasPrefix(filepath.Base(path), ".")}
	if link, err := os.Readlink(path); err == nil {
		p.Attributes = "Verweis auf " + tool.Clean(link)
	}
	if !p.Dir {
		p.Size = info.Size()
	} else if count > 0 {
		deadline := time.Now().Add(count)
		_ = filepath.WalkDir(path, func(at string, d fs.DirEntry, err error) error {
			if ctx.Err() != nil || time.Now().After(deadline) {
				p.Incomplete = true
				return fs.SkipAll
			}
			if err != nil || at == path {
				return nil
			}
			if d.IsDir() {
				p.Folders++
				return nil
			}
			p.Files++
			if i, err := d.Info(); err == nil && i.Mode().IsRegular() {
				p.Size += i.Size()
			}
			return nil
		})
	}
	mode := info.Mode().Perm().String()[1:]
	p.Mode = fmt.Sprintf("%s (%o)", mode, info.Mode().Perm())
	if s, ok := info.Sys().(*syscall.Stat_t); ok {
		p.Accessed = tool.Ptr(accessTime(s).UTC())
		uid, gid := strconv.Itoa(int(s.Uid)), strconv.Itoa(int(s.Gid))
		p.Owner, p.Group = uid, gid
		if u, err := user.LookupId(uid); err == nil {
			p.Owner = u.Username
		}
		if g, err := user.LookupGroupId(gid); err == nil {
			p.Group = g.Name
		}
	}
	p.Access = []fileAccess{{Account: "Besitzer: " + p.Owner, Rights: rightsText(mode[:3], p.Dir), Allow: true}, {Account: "Gruppe: " + p.Group, Rights: rightsText(mode[3:6], p.Dir), Allow: true}, {Account: "Andere", Rights: rightsText(mode[6:9], p.Dir), Allow: true}}
	return p, nil
}

func rightsText(rwx string, dir bool) string {
	var parts []string
	pick := func(folder, file string) {
		if dir {
			parts = append(parts, folder)
		} else {
			parts = append(parts, file)
		}
	}
	if rwx[0] == 'r' {
		pick("Auflisten", "Lesen")
	}
	if rwx[1] == 'w' {
		pick("Schreiben", "Schreiben")
	}
	if rwx[2] != '-' {
		pick("Öffnen", "Ausführen")
	}
	if len(parts) == 0 {
		return "Keine"
	}
	return strings.Join(parts, ", ")
}
