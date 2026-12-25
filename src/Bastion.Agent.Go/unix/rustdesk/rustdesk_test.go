//go:build linux || darwin

package rustdesk

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"io"
	"net/http"
	"os"
	"strings"
	"testing"

	"bastion-agent/unix/sys"
)

type fake struct {
	options            map[string]string
	password, release  string
	accepts, has, busy bool
	why                string
	uninstalls         int
}

func newFake() *fake {
	return &fake{options: map[string]string{}, release: "1.5.5", accepts: true, has: true}
}

func (f *fake) unsupported() string                            { return f.why }
func (f *fake) installed() bool                                { return f.has }
func (f *fake) kind() string                                   { return "deb" }
func (f *fake) version(context.Context) string                 { return f.release }
func (f *fake) id(context.Context) string                      { return "123456789" }
func (f *fake) option(_ context.Context, key string) string    { return f.options[key] }
func (f *fake) setOption(_ context.Context, key, value string) { f.options[key] = value }
func (f *fake) inUse(context.Context) (bool, error)            { return f.busy, nil }
func (f *fake) install(_ context.Context, _ string) error      { f.has = true; return nil }
func (f *fake) uninstall(context.Context) error                { f.has = false; f.uninstalls++; return nil }
func (f *fake) setPassword(_ context.Context, text string) bool {
	if f.accepts {
		f.password = text
	}
	return f.accepts
}

func rule(unattended, takeOver bool) config {
	c := config{Mode: modeManaged, Unattended: unattended, Host: sys.Ptr("rustdesk.example.com"), Key: sys.Ptr("A+="), TakeOver: takeOver, Version: sys.Ptr("1.5.5")}
	if unattended {
		c.Password = sys.Ptr("geheim")
	}
	return c
}

func setup(t *testing.T, f *fake, owned string) (*manager, func(config) status) {
	dir := t.TempDir()
	old := sys.DataDir
	sys.DataDir = func() string { return dir }
	t.Cleanup(func() { sys.DataDir = old })
	m := &manager{program: f}
	if owned != "" {
		os.WriteFile(m.file(), []byte(owned), 0o600)
	}
	return m, func(c config) status { return m.apply(context.Background(), c, func(status) error { return nil }) }
}

func expect(t *testing.T, got status, state string) {
	t.Helper()
	if got.State != state {
		t.Fatalf("%s statt %s: %s", got.State, state, sys.Val(got.Message))
	}
}

func TestVorhandenesBleibt(t *testing.T) {
	f := newFake()
	f.password = "alt"
	_, apply := setup(t, f, "")
	if got := apply(rule(true, false)); got.State != present || sys.Val(got.Id) != "123456789" || got.Own {
		t.Fatal(got)
	}
	expect(t, apply(config{Mode: modeExisting}), ready)
	expect(t, apply(config{Mode: off}), off)
	if len(f.options) != 0 || f.password != "alt" || !f.has {
		t.Fatal(f)
	}
}

func TestUebernehmenUndZurueck(t *testing.T) {
	f := newFake()
	f.options["custom-rendezvous-server"], f.options["approve-mode"] = "alt.example.com", "password"
	_, apply := setup(t, f, "")
	expect(t, apply(rule(true, true)), ready)
	if f.options["custom-rendezvous-server"] != "rustdesk.example.com" || f.password != "geheim" {
		t.Fatal(f)
	}
	expect(t, apply(config{Mode: off}), off)
	if f.options["custom-rendezvous-server"] != "alt.example.com" || f.options["approve-mode"] != "password" || f.options["key"] != "" || !f.has || f.password == "geheim" {
		t.Fatal(f)
	}
	expect(t, apply(rule(true, false)), present) // wieder fremd
	// Nimmt RustDesk kein neues Passwort an, gilt danach die Abfrage.
	expect(t, apply(rule(true, true)), ready)
	f.accepts = false
	apply(config{Mode: off})
	if f.options["approve-mode"] != "click" {
		t.Fatal(f)
	}
}

func TestEigenes(t *testing.T) {
	f := newFake()
	f.accepts = false
	m, apply := setup(t, f, `{"Installed":true}`)
	expect(t, apply(rule(true, false)), waiting)
	f.accepts = true
	if got := apply(rule(true, false)); got.State != ready || !got.Own || f.options["approve-mode"] != "password" || f.options["verification-method"] != "use-permanent-password" {
		t.Fatal(got)
	}
	// Dasselbe noch einmal setzt kein Passwort, eine Änderung am Gerät wird aber zurückgestellt.
	f.password, f.options["approve-mode"] = "", ""
	apply(rule(true, false))
	if f.password != "" || f.options["approve-mode"] != "password" {
		t.Fatal(f)
	}
	apply(rule(false, false))
	if f.options["approve-mode"] != "click" {
		t.Fatal(f)
	}
	if m.release(context.Background()) != nil || f.uninstalls != 1 || sys.IsFile(m.file()) {
		t.Fatal(f)
	}
}

func TestFremdesNurAufWunschEntfernen(t *testing.T) {
	f := newFake()
	_, apply := setup(t, f, "")
	apply(config{Mode: off})
	if !f.has {
		t.Fatal("entfernt")
	}
	expect(t, apply(config{Mode: modeRemove}), off)
	apply(config{Mode: modeRemove}) // schon weg
	if f.has || f.uninstalls != 1 {
		t.Fatal(f)
	}
}

func TestUpdate(t *testing.T) {
	f := newFake()
	f.busy = true
	m, apply := setup(t, f, `{"Installed":true}`)
	newer := rule(true, false)
	newer.Version, newer.Packages = sys.Ptr("1.6.0"), []Package{{"deb", "https://boese.example.com/rustdesk.deb", "00", 1}}
	if got := apply(newer); got.State != ready || !strings.Contains(sys.Val(got.Message), "1.6.0 wartet") || !m.updatePending {
		t.Fatal(got)
	}
	f.busy = false
	if got := apply(newer); got.State != ready || !strings.Contains(sys.Val(got.Message), "Installation gescheitert") || sys.Val(got.Id) == "" { // die bisherige läuft weiter
		t.Fatal(sys.Val(got.Message))
	}
}

func TestGescheitert(t *testing.T) {
	f := newFake()
	f.has = false
	m, apply := setup(t, f, "")
	c := rule(true, false)
	c.Packages = []Package{{"deb", "https://boese.example.com/rustdesk.deb", "00", 1}}
	if got := apply(c); got.State != failed || !strings.Contains(sys.Val(got.Message), "Hersteller") || sys.IsFile(m.file()) {
		t.Fatal(got)
	}
	f.why = "ohne Oberfläche"
	expect(t, apply(c), unsupported)
}

type answer func(*http.Request) *http.Response

func (a answer) RoundTrip(r *http.Request) (*http.Response, error) { return a(r), nil }

func TestDownload(t *testing.T) {
	client := &http.Client{Transport: answer(func(*http.Request) *http.Response {
		return &http.Response{StatusCode: 200, Body: io.NopCloser(strings.NewReader("setup"))}
	})}
	file := t.TempDir() + "/setup.deb"
	sum := sha256.Sum256([]byte("setup"))
	if err := download(context.Background(), client, Package{Url: downloadPrefix + "1.5.5/x.deb", Sha256: hex.EncodeToString(sum[:])}, file); err != nil || sys.File(file) != "setup" {
		t.Fatal(err)
	}
	if download(context.Background(), client, Package{Url: downloadPrefix + "1.5.5/x.deb", Sha256: strings.Repeat("0", 64)}, file) == nil {
		t.Fatal("falsche Prüfsumme")
	}
}

func TestKleines(t *testing.T) {
	for _, c := range []struct {
		installed, wanted string
		want              bool
	}{{"1.5.4", "1.5.5", true}, {"1.5.5", "1.5.5", false}, {"1.10.0", "1.5.5", false}, {"", "1.5.5", false}, {"1.5", "1.5.0", true}} {
		if older(c.installed, c.wanted) != c.want {
			t.Error(c)
		}
	}
	for line, want := range map[string]bool{"/usr/share/rustdesk/rustdesk --cm": true, "rustdesk --cm-no-ui": true, "/Applications/RustDesk.app/Contents/MacOS/RustDesk --cm": true,
		"/usr/share/rustdesk/rustdesk --tray": false, "grep rustdesk --cm": false} {
		if connectionWindow.MatchString(line) != want {
			t.Error(line)
		}
	}
	// Dieselbe Prüfsumme wie im .NET-Agent.
	sum := sha256.Sum256([]byte("True\nrustdesk.example.com\nA+=\ngeheim"))
	if fingerprint(rule(true, false)) != hex.EncodeToString(sum[:]) {
		t.Error("Prüfsumme")
	}
}
