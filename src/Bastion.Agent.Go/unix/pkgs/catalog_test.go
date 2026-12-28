//go:build unix

package pkgs

import (
	"context"
	"encoding/base64"
	"io"
	"slices"
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/sys"

	"github.com/andybalholm/brotli"
)

func TestAptFeeds(t *testing.T) {
	day := func(path string) time.Time {
		if path == "" || strings.HasSuffix(path, "fehlt") {
			return time.Time{}
		}
		return time.Date(2026, 12, map[bool]int{true: 27, false: 1}[strings.Contains(path, "updates")], 0, 0, 0, 0, time.UTC)
	}
	feeds := aptFeeds(`Ubuntu|http://archive.example/ubuntu/|noble|noble|noble|main|amd64|/l/noble_main
Ubuntu|http://archive.example/ubuntu/|noble-updates|noble|noble-updates|main|amd64|/l/noble-updates_main
Ubuntu|http://archive.example/ubuntu/|noble-backports|noble|noble-backports|main|amd64|/l/noble-backports_main
Ubuntu|http://archive.example/ubuntu/|noble|noble|noble|main|i386|/l/noble_main_i386
Firma|https://max:geheim@pakete.example/priv/abc123/ubuntu/|stable|$(CODENAME)|stable|main|amd64|/l/firma
Firma|https://pakete.example/x/|./||||amd64|/l/flach
Firma|https://pakete.example/y/|./||||amd64|/l/fehlt
`, "amd64", "Ubuntu 24.04", day)
	eq(t, list(feeds, func(f Feed) string { return f.Label + " " + f.Stamp }), "Ubuntu noble/main 2026-12-27T00:00:00Z | pakete.example stable/main 2026-12-01T00:00:00Z | pakete.example . 2026-12-01T00:00:00Z")
	eq(t, []any{feeds[0].Id, len(feeds[0].files), feeds[0].Foreign, feeds[1].Foreign}, []any{"apt|Ubuntu|noble|main", 2, false, true})
	if all := sys.JSON(feeds); strings.Contains(all, "geheim") || strings.Contains(all, "abc123") {
		t.Error("Zugangsdaten in der Liste: " + all)
	}
}

func TestDnfFeeds(t *testing.T) {
	feeds := dnfFeeds("repo id                 repo name\nfedora                  Fedora 43 - x86_64\nupdates-testing         Test\nfirma-tools             Werkzeuge der Firma\n", "Fedora 43",
		func(repo string) (string, string) { return "0123456789abcdef", "2026-12-27" })
	eq(t, list(feeds, func(f Feed) string { return f.Id + " " + f.Label }), "dnf|Fedora 43|fedora Fedora 43 - x86_64 | dnf|Fedora 43|updates-testing Test | dnf|Fedora 43|firma-tools|0123456789abcdef Werkzeuge der Firma")
	eq(t, []any{feeds[0].Foreign, feeds[2].Foreign}, []any{false, true})
	eq(t, stamp(revision("<repomd><revision>1766800000</revision></repomd>")), "2025-12-27T01:46:40Z")
	eq(t, revision("<revision>abc</revision>").IsZero(), true)
	eq(t, systemName("NAME=\"Debian GNU/Linux\"\nVERSION_ID=\"13\"\n"), "Debian 13")
}

func TestComparePackages(t *testing.T) {
	versions := []string{"1.10-1", "1:0.9-1", "1.9-2", "1.9~rc1-1", "1.9-10", "1.9+dfsg-1"}
	slices.SortFunc(versions, comparePackages)
	eq(t, strings.Join(versions, " "), "1.9~rc1-1 1.9-2 1.9-10 1.9+dfsg-1 1.10-1 1:0.9-1")
	eq(t, []any{comparePackages("1.0", "1.0"), comparePackages("1.01", "1.1")}, []any{0, 0})
}

func TestCatalog(t *testing.T) {
	if main() != "apt" {
		t.Skip("nur mit APT")
	}
	r := Catalog(context.Background(), sys.Request{Args: map[string]string{}})
	var feeds []Feed
	if !r.Ok || sys.Unmarshal([]byte(*r.Output), &feeds) != nil {
		t.Fatal(r.Message)
	}
	if len(feeds) == 0 {
		t.Skip("keine Paketlisten am Gerät")
	}
	r = Catalog(context.Background(), sys.Request{Args: map[string]string{"feed": feeds[0].Id}})
	if !r.Ok {
		t.Fatal(r.Message)
	}
	data, _ := base64.StdEncoding.DecodeString(*r.Output)
	text, err := io.ReadAll(brotli.NewReader(strings.NewReader(string(data))))
	if err != nil || strings.Count(string(text), "\n") == 0 || strings.Count(strings.SplitN(string(text), "\n", 2)[0], "\t") != 2 {
		t.Error(err, len(text))
	}
	eq(t, Catalog(context.Background(), sys.Request{Args: map[string]string{"feed": "apt|gibtesnicht"}}).Ok, false)
}

// Klappt das Auffrischen nicht, zählen die Listen, die schon da sind.
func TestCatalogFresh(t *testing.T) {
	if main() != "apt" {
		t.Skip("nur mit APT")
	}
	ctx, stop := context.WithCancel(context.Background())
	stop()
	freshen(ctx, "apt")
	eq(t, Catalog(context.Background(), sys.Request{Args: map[string]string{"fresh": "0"}}).Ok, true)
}
