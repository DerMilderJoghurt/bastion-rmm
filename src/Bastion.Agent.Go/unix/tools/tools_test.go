//go:build unix

package tools

import (
	"archive/zip"
	"context"
	"crypto/ed25519"
	"encoding/base64"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"bastion-agent/feature"
)

func TestVersionen(t *testing.T) {
	for text, want := range map[string]bool{"1.12.0-0a1b2c": true, "1.12": true, "1.11.9": false, "2.0": true, "": false, "abc": false, "1": false, "1.12.0.1": true} {
		if AtLeast(text, 1, 12, 0) != want {
			t.Error(text)
		}
	}
	if folderName("1.2.0-ab/../c ü") != "1.2.0-ab_.._c__" {
		t.Error(folderName("1.2.0-ab/../c ü"))
	}
}

func pack(t *testing.T, files map[string]string) string {
	path := filepath.Join(t.TempDir(), "p.zip")
	f, _ := os.Create(path)
	z := zip.NewWriter(f)
	for name, text := range files {
		h := &zip.FileHeader{Name: name, Method: zip.Deflate}
		h.SetMode(0o755)
		if strings.HasSuffix(name, ".txt") {
			h.SetMode(0o666)
		}
		w, _ := z.CreateHeader(h)
		_, _ = w.Write([]byte(text))
	}
	_ = z.Close()
	_ = f.Close()
	return path
}

func TestEntpacken(t *testing.T) {
	target := filepath.Join(t.TempDir(), "ziel")
	if err := extract(pack(t, map[string]string{"a/b": "x", "c.txt": "y"}), target); err != nil {
		t.Fatal(err)
	}
	b, _ := os.Stat(target + "/a/b")
	c, _ := os.Stat(target + "/c.txt")
	if b.Mode() != 0o755 || c.Mode() != 0o644 {
		t.Error(b.Mode(), c.Mode())
	}
	if extract(pack(t, map[string]string{"../raus": "x"}), target+"2") == nil {
		t.Error("Pfad nach draußen")
	}
}

type server struct {
	feature.Host
	dir, zip, path string
}

func (s *server) DataDir() string { return s.dir }
func (s *server) Download(_ context.Context, path, target, _ string) error {
	s.path = path
	data, err := os.ReadFile(s.zip)
	if err != nil {
		return err
	}
	return os.WriteFile(target, data, 0o600)
}

func TestEinrichten(t *testing.T) {
	dir := t.TempDir()
	oldRoot, oldKey := Root, publicKey
	defer func() { Root, publicKey = oldRoot, oldKey }()
	Root = func() string { return dir + "/tools" }
	public, private, _ := ed25519.GenerateKey(nil)
	publicKey = func() string { return base64.StdEncoding.EncodeToString(public) }
	offer := func(version string) Offer {
		o := Offer{Name: Screen, Version: version, RuntimeIdentifier: "linux-x64", Sha256: "AB"}
		o.Signature = base64.StdEncoding.EncodeToString(ed25519.Sign(private, payload(o)))
		return o
	}
	s := &server{dir: dir, zip: pack(t, map[string]string{ScreenFile: "#!/bin/sh\necho 1.0\n"})}
	var i installer
	if err := i.install(t.Context(), s, offer("1.0.0-ab")); err != nil {
		t.Fatal(err)
	}
	if Version(Screen) != "1.0.0-ab" || Find(Screen, ScreenFile) == "" || s.path != "/api/agent/tools/screen/linux-x64?version=1.0.0-ab" {
		t.Error(Version(Screen), s.path)
	}
	s.zip = pack(t, map[string]string{ScreenFile: "#!/bin/sh\necho kaputt; exit 3\n"})
	if err := i.install(t.Context(), s, offer("2.0.0")); err == nil || Version(Screen) != "1.0.0-ab" {
		t.Error("Was nicht startet, darf nicht aktiv werden", err)
	}
	bad := offer("3.0.0")
	bad.Version = "4.0.0"
	if err := i.install(t.Context(), s, bad); err == nil || !strings.Contains(err.Error(), "Signatur") {
		t.Error(err)
	}
	s.zip = pack(t, map[string]string{ScreenFile: "#!/bin/sh\n"})
	if err := i.install(t.Context(), s, offer("5.0.0")); err != nil {
		t.Fatal(err)
	}
	if entries, _ := os.ReadDir(dir + "/tools/screen"); len(entries) != 3 { // Ordner, current, source
		t.Error(entries)
	}
}
