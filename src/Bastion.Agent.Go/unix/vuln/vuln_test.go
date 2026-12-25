//go:build unix

package vuln

import (
	"context"
	"encoding/binary"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"testing"
	"time"
	"unicode/utf16"

	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
)

func TestOrdnerWerdenGeprueft(t *testing.T) {
	for text, want := range map[string]string{
		" /srv//archiv/ ": "/srv/archiv", `"/srv/a"`: "/srv/a", "node_modules": "node_modules", "node_modules/": "node_modules", "/home/*/Downloads": "/home/*/Downloads", "/": "/",
		`C:\Users\*\Downloads`: "", "daten/archiv": "", "//nas/x": "", "/a/../b": "", "*": "", "a\x00b": "", "": "", "~/x": "", "%HOME%": "",
	} {
		if got := cleanPattern(text); got != want {
			t.Errorf("%q: %q statt %q", text, got, want)
		}
	}
	for _, c := range []struct {
		pattern, folder string
		ignoreCase, hit bool
	}{
		{"/home/*/Downloads", "/home/erika/Downloads", false, true},
		{"/home/*/Downloads", "/home/erika/a/Downloads", false, false}, // * bleibt in einer Ebene
		{"/srv/daten", "/srv/daten2", false, false},
		{"/srv/daten", "/srv/daten/archiv", false, false}, // den Ordner darüber hat die Suche schon ausgelassen
		{"node_modules", "/srv/app/node_modules", false, true},
		{"node_modules", "/srv/app/my_node_modules", false, false},
		{"/srv/Archiv", "/srv/archiv", false, false},
		{"/srv/Archiv", "/srv/archiv", true, true},
		{"/a.b", "/aXb", false, false},
		{"/", "/", false, true},
	} {
		if got := pattern(c.pattern, c.ignoreCase).MatchString(c.folder); got != c.hit {
			t.Errorf("%s auf %s: %v", c.pattern, c.folder, got)
		}
	}
}

func TestEingehaengteOrdner(t *testing.T) {
	got := foreignMounts("/dev/sda1 / ext4 rw 0 0\noverlay / overlay rw 0 0\nproc /proc proc rw 0 0\n/dev/sdb1 /daten xfs rw 0 0\nnas:/x /mnt/nas\\040daten nfs4 rw 0 0\n/dev/loop1 /snap/core/1 squashfs ro 0 0")
	if !slices.Equal(got, []string{"/proc", "/mnt/nas daten", "/snap/core/1"}) {
		t.Error(got)
	}
}

func TestVersionenVergleichen(t *testing.T) {
	for _, c := range []struct {
		file, entry string
		same, known bool
	}{{"24.8.0.0", "24.08", true, true}, {"142.0.7444.60", "142.0.7444.60", true, true}, {"142.0.7444.99", "142.0.7444.60", false, true}, {"3.0.1", "2024.1", false, false}, {"7", "7.0", true, true}, {"7", "7.1", false, true}} {
		if same, known := sameVersion(c.file, c.entry); same != c.same || known != c.known {
			t.Errorf("%s und %s: %v %v", c.file, c.entry, same, known)
		}
	}
}

func put(t *testing.T, size int, parts ...string) string {
	path := filepath.Join(parts...)
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, make([]byte, size), 0o644); err != nil {
		t.Fatal(err)
	}
	return path
}

func TestAbgelegteDateien(t *testing.T) {
	root := t.TempDir()
	file := put(t, 20_000, root, "Downloads", "putty-0.78-installer.exe")
	copyOf := put(t, 20_000, root, "alt", "putty-0.78-installer.exe")
	put(t, 20_000, root, ".cache", "anderes-1.2.exe")
	put(t, 20_000, root, "Beispiel.app", "innen-1.2.exe")
	put(t, 100, root, "klein-1.2.exe")
	put(t, 20_000, root, "ausgenommen", "weg-1.2.exe")
	put(t, 1, root, "Werkzeug-2.1.0.AppImage")
	put(t, 1, root, "Vorhanden-3.0.AppImage")
	if err := os.Symlink(root, filepath.Join(root, "kreis")); err != nil {
		t.Fatal(err)
	}
	last := progress{}
	s := search{limit: time.Minute, software: []pkgs.Software{{Name: "vorhanden", Version: sys.Ptr("3.0")}}, ignore: []*regexp.Regexp{pattern("ausgenommen", false)}, report: func(_ int, p progress) {
		if p.Part < last.Part {
			t.Error("Fortschritt läuft rückwärts")
		}
		last = p
	}}
	found, err := s.run(context.Background(), root)
	if err != nil || len(found) != 2 || last.Part != 1 {
		t.Fatalf("%v %+v", err, found)
	}
	i := slices.IndexFunc(found, func(f Found) bool { return f.Kind == "setup" })
	if p := found[i]; p.Name != "putty" || p.Version != "0.78" || p.Copies != 1 || len(p.Others) != 1 || !slices.Contains([]string{file, copyOf}, p.Path) {
		t.Errorf("%+v", p)
	}
	if p := found[1-i]; p.Kind != "portable" || p.Name != "Werkzeug" || p.Version != "2.1.0" {
		t.Errorf("%+v", p)
	}
	if !slices.Equal(s.skipped, []string{filepath.Join(root, "ausgenommen")}) {
		t.Error(s.skipped)
	}
	item := request{Key: "file|" + file, Kind: "setup", Name: "putty", Version: "0.78", Path: &file}
	state := func(i request) string { return check(context.Background(), []request{i})[0].State }
	if state(item) != confirmed {
		t.Error("nicht bestätigt")
	}
	if item.Version = "0.79"; state(item) != differs {
		t.Error("andere Version nicht erkannt")
	}
	if _ = os.Remove(file); state(item) != missing {
		t.Error("fehlt, aber nicht gemeldet")
	}
	// Die Zeit reicht nicht: Der Hinweis sagt es, was da ist, zählt trotzdem.
	s = search{limit: -1, report: func(int, progress) {}}
	if _, err := s.run(context.Background(), root); err == nil || !strings.Contains(err.Error(), "bevor alle Ordner") {
		t.Error(err)
	}
}

func TestSetupNamen(t *testing.T) {
	for name, want := range map[string]bool{"npp.8.6.Installer.x64": true, "ChromeSetup": true, "setup": true, "unins000": true, "firefox": false, "Updates": false, "putty_update": true, "Grundinstallation": false} {
		if got := setupWords.MatchString(name); got != want {
			t.Errorf("%s: %v", name, got)
		}
	}
	if got := plainName("7-Zip 24.08 (x64)"); got != "7zip" {
		t.Error(got)
	}
}

// block baut einen Block der Versionsangaben.
func block(key string, value []byte, inside ...[]byte) []byte {
	pad := func(b []byte) []byte {
		for len(b)%4 != 0 {
			b = append(b, 0)
		}
		return b
	}
	b := make([]byte, 6)
	for _, u := range append(utf16.Encode([]rune(key)), 0) {
		b = binary.LittleEndian.AppendUint16(b, u)
	}
	b = append(pad(b), value...)
	for _, i := range inside {
		b = append(pad(b), i...)
	}
	binary.LittleEndian.PutUint16(b, uint16(len(b)))
	binary.LittleEndian.PutUint16(b[2:], uint16(len(value)))
	return b
}

func text(s string) (b []byte) {
	for _, u := range append(utf16.Encode([]rune(s)), 0) {
		b = binary.LittleEndian.AppendUint16(b, u)
	}
	return b
}

func TestVersionsangaben(t *testing.T) {
	fixed := make([]byte, 52)
	copy(fixed, []byte{0xbd, 4, 0xef, 0xfe})
	binary.LittleEndian.PutUint32(fixed[8:], 24<<16|8)
	data := block("VS_VERSION_INFO", fixed, block("VarFileInfo", nil, block("Translation", []byte{1, 2, 3, 4})),
		block("StringFileInfo", nil, block("040704b0", nil, block("ProductName", text("Prüfprogramm")), block("CompanyName", text("Muster GmbH")), block("ProductVersion", text("24.8")))))
	out := map[string]string{}
	readVersion(data, out, 0)
	if out["fixed"] != "24.8.0.0" || out["ProductName"] != "Prüfprogramm" || out["CompanyName"] != "Muster GmbH" || out["ProductVersion"] != "24.8" {
		t.Error(out)
	}
	for n := range data { // Abgeschnittenes darf nichts umwerfen.
		readVersion(data[:n], map[string]string{}, 0)
	}
}

func TestEchtesProgramm(t *testing.T) {
	path := os.Getenv("BASTION_TEST_PE")
	if path == "" {
		t.Skip("BASTION_TEST_PE nicht gesetzt")
	}
	for _, p := range filepath.SplitList(path) {
		if f := executable(p); f != nil {
			t.Logf("%s|%s|%s|%s|%s", f.Kind, f.Name, f.Version, sys.Val(f.Publisher), f.Path)
		} else {
			t.Logf("-|%s", p)
		}
	}
}

func TestEchterScan(t *testing.T) {
	if os.Getenv("BASTION_TEST_REAL") == "" {
		t.Skip("BASTION_TEST_REAL nicht gesetzt")
	}
	ctx := context.Background()
	s := search{limit: time.Minute, software: pkgs.Installed(ctx), skip: skipPaths(), report: func(int, progress) {}}
	begun := time.Now()
	found, err := s.run(ctx, "/")
	t.Logf("%d Dateien, %d Ordner, %d Funde in %s, %v", s.files, s.folders, len(found), time.Since(begun), err)
	for _, f := range found[:min(len(found), 15)] {
		t.Logf("%s %s %s %s", f.Kind, f.Name, f.Version, f.Path)
	}
	for _, a := range check(ctx, []request{{Key: "1", Kind: "package", Name: "bash", Version: "0"}, {Key: "2", Kind: "package", Name: "gibt-es-nicht", Version: "0"}, {Key: "3", Kind: "os"}}) {
		t.Logf("%+v", a)
	}
}
