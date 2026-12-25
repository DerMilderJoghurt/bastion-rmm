package main

import (
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/hex"
	"encoding/pem"
	"io/fs"
	"math/big"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"
	"testing"
	"time"

	"bastion-agent/tool"
)

// issue stellt mit einem eigenen Aussteller ein Zertifikat aus.
func issue(t *testing.T, names []string, ips []net.IP) (root []byte, cert tls.Certificate) {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	ca := &x509.Certificate{SerialNumber: big.NewInt(1), Subject: pkix.Name{CommonName: "Test-Aussteller"}, NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().Add(time.Hour), IsCA: true, BasicConstraintsValid: true, KeyUsage: x509.KeyUsageCertSign}
	own, err := x509.CreateCertificate(rand.Reader, ca, ca, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	leaf := &x509.Certificate{SerialNumber: big.NewInt(2), NotBefore: ca.NotBefore, NotAfter: ca.NotAfter, DNSNames: names, IPAddresses: ips, ExtKeyUsage: []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth}}
	der, err := x509.CreateCertificate(rand.Reader, leaf, ca, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	return pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: own}), tls.Certificate{Certificate: [][]byte{der}, PrivateKey: key}
}

// Der Aussteller gilt am besten für das ganze Programm, Go liest die des Systems nur einmal. Darum läuft dieser Test in einem eigenen Prozess.
func TestServerCertificateNamesTheServer(t *testing.T) {
	if os.Getenv("BASTION_TEST_TLS") == "" {
		if tool.Exists("/System/Library") {
			t.Skip("Am Mac entscheidet der Schlüsselbund.")
		}
		root, good := issue(t, []string{"rmm.example.com"}, []net.IP{net.IPv4(127, 0, 0, 1)})
		otherRoot, other := issue(t, []string{"other.example.com"}, nil)
		dir := t.TempDir()
		roots := put(t, dir+"/roots.pem", string(root)+string(otherRoot))
		serve := func(cert tls.Certificate) string {
			s := httptest.NewUnstartedServer(http.HandlerFunc(func(http.ResponseWriter, *http.Request) {}))
			s.TLS = &tls.Config{Certificates: []tls.Certificate{cert}}
			s.StartTLS()
			t.Cleanup(s.Close)
			return s.URL
		}
		sum := sha256.Sum256(other.Certificate[0])
		run := exec.Command(os.Args[0], "-test.run=^TestServerCertificateNamesTheServer$", "-test.v")
		run.Env = append(os.Environ(), "BASTION_TEST_TLS="+serve(good)+" "+serve(other)+" "+hex.EncodeToString(sum[:]), "SSL_CERT_FILE="+roots, "SSL_CERT_DIR="+dir, "NO_PROXY=*")
		if out, err := run.CombinedOutput(); err != nil {
			t.Fatal(string(out))
		}
		return
	}
	f := strings.Fields(os.Getenv("BASTION_TEST_TLS"))
	get := func(c *config, url string) error {
		r, err := c.client().Get(url)
		if err == nil {
			r.Body.Close()
		}
		return err
	}
	if err := get(&config{}, f[0]); err != nil {
		t.Error("richtiges Zertifikat abgelehnt:", err)
	}
	if err := get(&config{}, f[1]); err == nil || !strings.Contains(err.Error(), "127.0.0.1") {
		t.Error("Zertifikat für einen anderen Namen angenommen:", err)
	}
	if err := get(&config{ServerCertificateThumbprint: f[2]}, f[1]); err != nil {
		t.Error("hinterlegter Fingerabdruck abgelehnt:", err)
	}
	if err := get(&config{ServerCertificateThumbprint: f[2]}, f[0]); err == nil {
		t.Error("falscher Fingerabdruck angenommen")
	}
}

// Der Kern nimmt nur 32 Bit: 4294967295 wäre dort -1, und das heißt „alle Prozesse“. killProcess bekommt hier absichtlich nur harmlose Zahlen.
func TestProcessNumbersFit(t *testing.T) {
	for text, want := range map[string]int{"42": 42, " 7 ": 7, "-1": -1, "2147483647": 1<<31 - 1, "2147483648": 0, "4294967295": 0, "4294967297": 0, "99999999999999999999": 0, "-9999999999": 0, "x": 0} {
		if got := tool.Int(text); got != want {
			t.Error(text, got)
		}
	}
	for _, pid := range []string{"0", "1", "-1", ""} {
		if r := killProcess(map[string]string{"pid": pid}); r.Ok || !strings.Contains(r.Message, "kann man nicht beenden") {
			t.Error(pid, r.Message)
		}
	}
}

func modeOf(t *testing.T, path string) fs.FileMode {
	t.Helper()
	info, err := os.Stat(path)
	if err != nil {
		t.Fatal(err)
	}
	return info.Mode().Perm()
}

func textOf(t *testing.T, path string) string {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	return string(data)
}

// Verknüpfungen, die jemand im Zielordner angelegt hat, führen nie nach draußen.
func TestFilesStayInTarget(t *testing.T) {
	dir, b := t.TempDir(), openFiles(t)
	secret := put(t, dir+"/fremd/geheim", "alt")
	put(t, dir+"/quelle/geheim", "neu")
	put(t, dir+"/quelle/ordner/datei", "neu")
	put(t, dir+"/ziel/.keep", "")
	link := func(old, name string) {
		if err := os.Symlink(old, name); err != nil {
			t.Fatal(err)
		}
	}
	link(secret, dir+"/ziel/geheim")
	link(dir+"/fremd", dir+"/ziel/ordner")

	if r, _ := b.ask(map[string]any{"op": "copy", "paths": []string{dir + "/quelle/geheim"}, "target": dir + "/ziel", "overwrite": true}); !r.Ok {
		t.Error(r.Error)
	}
	if textOf(t, secret) != "alt" || textOf(t, dir+"/ziel/geheim") != "neu" {
		t.Error("durch die Verknüpfung geschrieben")
	}
	if r, _ := b.ask(map[string]any{"op": "copy", "paths": []string{dir + "/quelle/ordner"}, "target": dir + "/ziel", "overwrite": true}); r.Ok || !strings.Contains(r.Error, "Verknüpfung") {
		t.Error(r.Ok, r.Error)
	}
	if tool.Exists(dir + "/fremd/datei") {
		t.Error("in den verknüpften Ordner kopiert")
	}

	// „Schreibgeschützt“ träfe bei einer Verknüpfung ihr Ziel.
	link(secret, dir+"/ziel/verweis")
	_ = os.Chmod(secret, 0o600)
	for _, on := range []bool{true, false} {
		if r, _ := b.ask(map[string]any{"op": "attrs", "path": dir + "/ziel/verweis", "readOnly": on}); r.Ok {
			t.Error("Verknüpfung geändert")
		}
	}
	if modeOf(t, secret) != 0o600 {
		t.Error(modeOf(t, secret))
	}
	b.ok(map[string]any{"op": "attrs", "path": secret, "readOnly": true})
	if modeOf(t, secret) != 0o400 {
		t.Error(modeOf(t, secret))
	}
	b.ok(map[string]any{"op": "attrs", "path": secret, "readOnly": false})
	if modeOf(t, secret) != 0o600 {
		t.Error(modeOf(t, secret))
	}
}

// Während des Hochladens legt jemand eine Verknüpfung an die Stelle der halbfertigen Datei. Rechte und Besitzer der ersetzten Datei dürfen
// dann nicht bei ihrem Ziel ankommen.
func TestUploadKeepsMetaOnOwnFile(t *testing.T) {
	dir, b := t.TempDir(), openFiles(t)
	secret := put(t, dir+"/geheim", "alt")
	_ = os.Chmod(secret, 0o600)
	old := put(t, dir+"/ziel/bericht", "alt")
	_ = os.Chmod(old, 0o666)
	root := os.Geteuid() == 0
	if root {
		if err := os.Chown(old, 12345, 12345); err != nil {
			t.Fatal(err)
		}
	}
	id := b.send(map[string]any{"op": "upload", "path": dir + "/ziel", "name": "bericht", "size": 3, "overwrite": true})
	b.next()
	half, _ := filepath.Glob(dir + "/ziel/bericht.*")
	if len(half) != 1 {
		t.Fatal(half)
	}
	if err := os.Rename(half[0], dir+"/weg"); err != nil {
		t.Fatal(err)
	}
	if err := os.Symlink(secret, half[0]); err != nil {
		t.Fatal(err)
	}
	b.wire.in <- append([]byte{fileUploadChunk, byte(id), byte(id >> 8), byte(id >> 16), byte(id >> 24)}, "neu"...)
	b.next()
	info, err := os.Stat(secret)
	if err != nil {
		t.Fatal(err)
	}
	if owner := info.Sys().(*syscall.Stat_t).Uid; info.Mode().Perm() != 0o600 || owner != uint32(os.Geteuid()) || textOf(t, secret) != "alt" {
		t.Error("Rechte oder Besitzer des Ziels geändert:", info.Mode(), owner)
	}
}

// Kopien behalten Rechte, Besitzer und Datum, auch Ordner.
func TestCopyKeepsMeta(t *testing.T) {
	dir := t.TempDir()
	file := put(t, dir+"/a/b/x", "eins")
	old := time.Now().Add(-48 * time.Hour).Truncate(time.Second)
	_ = os.Chmod(file, 0o604)
	_ = os.Chmod(dir+"/a/b", 0o711|os.ModeSticky)
	if os.Geteuid() == 0 {
		_ = os.Chown(file, 12345, 12346)
		_ = os.Chown(dir+"/a/b", 12345, 12346)
	}
	for _, path := range []string{file, dir + "/a/b", dir + "/a"} {
		if err := os.Chtimes(path, old, old); err != nil {
			t.Fatal(err)
		}
	}
	if err := copyTree(context.Background(), dir+"/a", dir+"/kopie"); err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"", "/b", "/b/x"} {
		want, _ := os.Stat(dir + "/a" + name)
		got, err := os.Stat(dir + "/kopie" + name)
		if err != nil {
			t.Fatal(err)
		}
		w, g := want.Sys().(*syscall.Stat_t), got.Sys().(*syscall.Stat_t)
		if got.Mode() != want.Mode() || !got.ModTime().Equal(want.ModTime()) || g.Uid != w.Uid || g.Gid != w.Gid {
			t.Error(name, got.Mode(), want.Mode(), got.ModTime(), want.ModTime(), g.Uid, w.Uid)
		}
	}
}
