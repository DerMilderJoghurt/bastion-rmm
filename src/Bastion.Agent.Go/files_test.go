package main

import (
	"archive/zip"
	"bytes"
	"context"
	"encoding/binary"
	"encoding/json"
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	"bastion-agent/tool"
)

// wire ist ein Kanal ohne Netz: Der Test spielt den Browser. Alle Pfade liegen im Ordner des Tests.
type wire struct {
	in  chan []byte
	out chan []byte
}

func (w *wire) Receive(ctx context.Context) ([]byte, error) {
	select {
	case m := <-w.in:
		return m, nil
	case <-ctx.Done():
		return nil, ctx.Err()
	}
}
func (w *wire) SendRaw(data []byte) error { w.out <- slices.Clone(data); return nil }
func (w *wire) SendText(s string) error   { return w.SendRaw([]byte(s)) }
func (w *wire) Send(kind byte, data []byte) error {
	return w.SendRaw(append([]byte{kind}, data...))
}
func (w *wire) SendID(kind byte, id uint32, data []byte) error {
	return w.Send(kind, append(binary.LittleEndian.AppendUint32(nil, id), data...))
}

type browser struct {
	t    *testing.T
	wire *wire
	id   uint32
}

func openFiles(t *testing.T) *browser {
	ctx, stop := context.WithCancel(context.Background())
	w := &wire{make(chan []byte), make(chan []byte, 1000)}
	ended := make(chan error, 1)
	go func() { ended <- filesChannel(ctx, nil, w, "") }()
	t.Cleanup(func() { stop(); <-ended })
	return &browser{t: t, wire: w}
}

func (b *browser) send(r map[string]any) uint32 {
	b.id++
	r["id"] = b.id
	data, _ := json.Marshal(r)
	b.wire.in <- append([]byte{fileRequestKind}, data...)
	return b.id
}

// next liefert die nächste Antwort oder ein Stück einer Datei.
func (b *browser) next() (fileResponse, []byte) {
	b.t.Helper()
	select {
	case m := <-b.wire.out:
		if m[0] == fileDownload {
			return fileResponse{ID: binary.LittleEndian.Uint32(m[1:])}, m[5:]
		}
		var r fileResponse
		if err := json.Unmarshal(m[1:], &r); err != nil {
			b.t.Fatal(err)
		}
		return r, nil
	case <-time.After(10 * time.Second):
		b.t.Fatal("keine Antwort")
		panic("")
	}
}

func (b *browser) ask(r map[string]any) (fileResponse, []byte) {
	b.t.Helper()
	b.send(r)
	var content []byte
	for {
		answer, data := b.next()
		content = append(content, data...)
		if answer.Done {
			return answer, content
		}
	}
}

func (b *browser) ok(r map[string]any) (fileResponse, []byte) {
	b.t.Helper()
	answer, data := b.ask(r)
	if !answer.Ok {
		b.t.Fatalf("%v: %s", r["op"], answer.Error)
	}
	return answer, data
}

func put(t *testing.T, path, text string) string {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(text), 0o640); err != nil {
		t.Fatal(err)
	}
	return path
}

func names(r fileResponse) (list []string) {
	for _, e := range *r.Entries {
		list = append(list, e.Name)
	}
	return
}

func TestRemovable(t *testing.T) {
	for path, want := range map[string]bool{"/": false, "//": false, "/x/..": false, "": false, ".": false, "x": false, "/x": true, "/x/y": true} {
		if got := removable(path) == nil; got != want {
			t.Errorf("%q: %v", path, got)
		}
	}
}

func TestFilesListAndChange(t *testing.T) {
	dir, b := t.TempDir(), openFiles(t)
	put(t, dir+"/b.txt", "zwei")
	put(t, dir+"/.versteckt", "")
	put(t, dir+"/Ordner/tief/a.txt", "eins")
	if err := os.Symlink("Ordner", dir+"/Verweis"); err != nil {
		t.Fatal(err)
	}
	r, _ := b.ok(map[string]any{"op": "list", "path": dir})
	if got := strings.Join(names(r), " "); got != "Ordner Verweis .versteckt b.txt" {
		t.Error(got)
	}
	if e := *r.Entries; !e[1].Dir || !e[2].Hidden || e[3].Size != 4 {
		t.Errorf("%+v", e)
	}

	if r, _ = b.ok(map[string]any{"op": "mkdir", "path": dir, "name": "neu"}); r.Path != dir+"/neu" {
		t.Error(r.Path)
	}
	for _, name := range []string{"..", "a/b", "", "x\x00"} {
		if r, _ := b.ask(map[string]any{"op": "mkdir", "path": dir, "name": name}); r.Ok {
			t.Errorf("%q angelegt", name)
		}
	}
	b.ok(map[string]any{"op": "rename", "path": dir + "/b.txt", "name": "c.txt"})
	if r, _ := b.ask(map[string]any{"op": "rename", "path": dir + "/c.txt", "name": "neu"}); r.Error != "Gibt es schon." {
		t.Error(r.Error)
	}
	b.ok(map[string]any{"op": "delete", "path": dir + "/Verweis"})
	if !tool.Exists(dir + "/Ordner/tief/a.txt") {
		t.Error("Mit dem Verweis ist auch das Ziel weg")
	}
	if r, _ := b.ask(map[string]any{"op": "list", "path": dir + "/fehlt"}); r.Error != "Nicht gefunden." {
		t.Error(r.Error)
	}
	if r, _ := b.ask(map[string]any{"op": "list"}); r.Error != "Pfad fehlt." {
		t.Error(r.Error)
	}
	if r, _ := b.ask(map[string]any{"op": "unbekannt", "path": dir}); r.Ok {
		t.Error("unbekannte Anfrage angenommen")
	}
}

func TestFilesTransfer(t *testing.T) {
	dir, b := t.TempDir(), openFiles(t)
	content := bytes.Repeat([]byte("0123456789abcdef"), 40_000) // mehr als zwei Stücke
	upload := func(name string, overwrite bool, data []byte) fileResponse {
		id := b.send(map[string]any{"op": "upload", "path": dir, "name": name, "size": len(data), "overwrite": overwrite})
		r, _ := b.next()
		for len(data) > 0 && r.Ok {
			n := min(len(data), fileChunk)
			b.wire.in <- append(binary.LittleEndian.AppendUint32([]byte{fileUploadChunk}, id), data[:n]...)
			if data = data[n:]; len(data) == 0 {
				r, _ = b.next()
			}
		}
		return r
	}
	if r := upload("groß.bin", false, content); !r.Ok || !r.Done {
		t.Fatal(r.Error)
	}
	_, got := b.ok(map[string]any{"op": "download", "path": dir + "/groß.bin"})
	if !bytes.Equal(got, content) {
		t.Errorf("%d statt %d Bytes", len(got), len(content))
	}
	if r := upload("groß.bin", false, []byte("x")); r.Ok {
		t.Error("ungefragt überschrieben")
	}
	_ = os.Chmod(dir+"/groß.bin", 0o600)
	if r := upload("groß.bin", true, []byte("kurz")); !r.Ok {
		t.Error(r.Error)
	}
	if info, _ := os.Stat(dir + "/groß.bin"); info.Size() != 4 || info.Mode().Perm() != 0o600 {
		t.Error("ersetzt mit", info.Size(), info.Mode())
	}

	// Abgebrochen: Es bleibt nichts liegen.
	id := b.send(map[string]any{"op": "upload", "path": dir, "name": "halb", "size": 10})
	b.next()
	b.wire.in <- append(binary.LittleEndian.AppendUint32([]byte{fileUploadChunk}, id), "abc"...)
	b.wire.in <- binary.LittleEndian.AppendUint32([]byte{fileCancel}, id)
	r, _ := b.ok(map[string]any{"op": "list", "path": dir})
	if len(*r.Entries) != 1 {
		t.Error(names(r))
	}
	if err := unixPipe(dir + "/pipe"); err == nil {
		if r, _ := b.ask(map[string]any{"op": "download", "path": dir + "/pipe"}); r.Ok {
			t.Error("Pipe geladen")
		}
	}
}

func TestFilesCopyMoveZip(t *testing.T) {
	dir, b := t.TempDir(), openFiles(t)
	put(t, dir+"/a/x.tar.gz", "eins")
	put(t, dir+"/a/unter/y", "zwei")
	put(t, dir+"/ziel/.keep", "")
	_ = os.Chmod(dir+"/a/unter", 0o500)
	// Ohne Root lässt sich der Testordner sonst nicht aufräumen, die Kopien sind ebenfalls schreibgeschützt.
	t.Cleanup(func() {
		_ = filepath.WalkDir(dir, func(path string, entry fs.DirEntry, _ error) error {
			if entry != nil && entry.IsDir() {
				_ = os.Chmod(path, 0o700)
			}
			return nil
		})
	})
	copied := func(op string, sources ...string) fileResponse {
		r, _ := b.ask(map[string]any{"op": op, "paths": sources, "target": dir + "/ziel"})
		return r
	}
	for range 2 {
		if r := copied("copy", dir+"/a", dir+"/a/x.tar.gz"); !r.Ok || r.Size != 2 {
			t.Fatalf("%+v", r)
		}
	}
	for _, path := range []string{"a/unter/y", "a - Kopie/unter/y", "x.tar.gz", "x.tar - Kopie.gz"} {
		if !tool.Exists(dir + "/ziel/" + path) {
			t.Error(path, "fehlt")
		}
	}
	if info, _ := os.Stat(dir + "/ziel/a/unter"); info.Mode().Perm() != 0o500 {
		t.Error(info.Mode())
	}
	if r, _ := b.ask(map[string]any{"op": "copy", "paths": []string{dir + "/a"}, "target": dir + "/a/unter"}); r.Ok {
		t.Error("in sich selbst kopiert")
	}
	if r := copied("move", dir+"/a"); !r.Ok || tool.Exists(dir+"/a") || !tool.Exists(dir+"/ziel/a - Kopie (2)/x.tar.gz") {
		t.Error(r.Error)
	}

	b.ok(map[string]any{"op": "zip", "paths": []string{dir + "/ziel"}, "target": dir + "/ziel", "name": "alles"})
	z, err := zip.OpenReader(dir + "/ziel/alles.zip")
	if err != nil {
		t.Fatal(err)
	}
	var packed []string
	for _, f := range z.File {
		packed = append(packed, f.Name)
	}
	z.Close()
	if !slices.Contains(packed, "ziel/a/unter/y") || slices.Contains(packed, "ziel/alles.zip") {
		t.Error(packed)
	}
	r, data := b.ok(map[string]any{"op": "downloadzip", "paths": []string{dir + "/ziel/a"}})
	if in, err := zip.NewReader(bytes.NewReader(data), int64(len(data))); err != nil || len(in.File) != 4 || r.Size != int64(len(data)) {
		t.Error(err, r.Size, len(data))
	}
}

func TestFilesSearchAndUsage(t *testing.T) {
	dir, b := t.TempDir(), openFiles(t)
	put(t, dir+"/Rechnung 2026.PDF", strings.Repeat("x", 9000))
	put(t, dir+"/tief/tiefer/rechnung.txt", strings.Repeat("x", 5000))
	put(t, dir+"/tief/.geheim/rechnung.log", "")
	search := func(filter map[string]any) (found []string) {
		b.send(map[string]any{"op": "search", "path": dir, "search": filter})
		for {
			r, _ := b.next()
			if r.Entries != nil {
				for _, e := range *r.Entries {
					rel, _ := filepath.Rel(dir, e.Path)
					found = append(found, rel)
				}
			}
			if r.Done {
				slices.Sort(found)
				return
			}
		}
	}
	if got := search(map[string]any{"text": "RECHN"}); len(got) != 3 {
		t.Error(got)
	}
	if got := search(map[string]any{"text": "rechnung*", "extensions": []string{".pdf", "txt"}}); len(got) != 2 {
		t.Error(got)
	}
	if got := search(map[string]any{"minSize": 6000}); len(got) != 1 || got[0] != "Rechnung 2026.PDF" {
		t.Error(got)
	}
	if got := search(map[string]any{"text": "tief", "folders": true}); len(got) != 2 {
		t.Error(got)
	}
	if r, _ := b.ask(map[string]any{"op": "search", "path": dir, "search": map[string]any{}}); r.Ok {
		t.Error("Suche ohne Filter angenommen")
	}

	r, _ := b.ok(map[string]any{"op": "usage", "path": dir})
	if r.Size != 14000 || (*r.Entries)[0].Size != 9000 || (*r.Entries)[1].Size != 5000 || r.Scan.Files != 3 || r.Scan.Folders != 3 {
		t.Errorf("%d %+v %+v", r.Size, r.Entries, r.Scan)
	}
	if r, _ = b.ok(map[string]any{"op": "usage", "path": dir + "/tief"}); r.Size != 5000 {
		t.Error(r.Size)
	}
	if r, _ = b.ok(map[string]any{"op": "size", "path": dir}); r.Properties.Size != 14000 || r.Properties.Files != 3 {
		t.Errorf("%+v", r.Properties)
	}
	if r, _ = b.ok(map[string]any{"op": "attrs", "path": dir + "/Rechnung 2026.PDF", "readOnly": true}); !r.Properties.ReadOnly || r.Properties.Mode != "r--r----- (440)" {
		t.Errorf("%+v", r.Properties)
	}
}

// Geprüft wird nur die Auswahl, gelöscht wird hier nichts.
func TestCleanupKeepsRecentFiles(t *testing.T) {
	dir := t.TempDir()
	put(t, dir+"/frisch ausgepackt", "x")
	past := time.Now().AddDate(0, 0, -30)
	_ = os.Chtimes(dir+"/frisch ausgepackt", past, past)
	old(context.Background(), dir, time.Now().AddDate(0, 0, -7), func(path string, _ int64) { t.Error("nennt", path) })
	found := 0
	old(context.Background(), dir, time.Now().Add(time.Hour), func(string, int64) { found++ })
	if found != 1 {
		t.Error(found)
	}
}

func TestFileErrors(t *testing.T) {
	if got := fileError(&os.PathError{Op: "open", Path: "/x", Err: os.ErrPermission}); got != "Zugriff verweigert." {
		t.Error(got)
	}
	if got := fileError(errors.New("a\x00b")); strings.ContainsRune(got, 0) {
		t.Errorf("%q", got)
	}
}

func TestUploadFolders(t *testing.T) {
	root, outside, ctx := t.TempDir(), t.TempDir(), context.Background()
	_ = os.Symlink(outside, filepath.Join(root, "weg"))
	if made, err := makeFolders(ctx, root, []string{"Fotos/2026", "Fotos/2026/Mai", "Leer"}); err != nil || made != 4 {
		t.Error(made, err)
	}
	for _, bad := range []string{"../x", "a//b", "/etc", "a/../../x", "weg/x", "a\\b", "", "a\x01"} {
		if _, err := makeFolders(ctx, root, []string{bad}); err == nil {
			t.Errorf("%q angenommen", bad)
		}
	}
	if entries, _ := os.ReadDir(outside); len(entries) != 0 {
		t.Error("außerhalb angelegt")
	}
	_ = os.WriteFile(filepath.Join(root, "Fotos", "2026", "a.jpg"), []byte("abc"), 0o644)
	found, err := existingFiles(ctx, root, []string{"Fotos"}, []string{"Fotos/2026/a.jpg", "Fotos/2026/neu.jpg", "Fotos/2026/Mai", "../x"})
	if err != nil || len(found) != 2 || found[0].Name != "Fotos/2026/a.jpg" || found[0].Size != 3 || !found[1].Dir {
		t.Errorf("%+v %v", found, err)
	}
	if _, err := existingFiles(ctx, root, []string{"Fotos/2026/a.jpg"}, nil); err == nil {
		t.Error("Datei als Ordner angenommen")
	}
}
