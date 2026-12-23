package main

import (
	"context"
	"fmt"
	"image/png"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"testing"
	"time"
)

func TestNameFilter(t *testing.T) {
	for _, c := range []struct {
		query, name string
		want        bool
	}{
		{"rechnung", "Rechnung-2026.pdf", true}, {"2026 rech", "Rechnung-2026.pdf", true}, {"angebot", "Rechnung.pdf", false},
		{"*.pdf", "Rechnung.PDF", true}, {"*.pdf", "Rechnung.pdf.zip", false}, {"r*.p?f rechnung", "Rechnung.pdf", true},
		{"[1]*", "[1] Liste.txt", true}, {"", "x", false},
	} {
		if nameFilter(c.query)(c.name) != c.want {
			t.Error(c)
		}
	}
}

func searchTree(t *testing.T) string {
	root := t.TempDir()
	for _, f := range []string{"eigen/Rechnung-1.pdf", "eigen/Bild.png", "daten/Rechnungen/Rechnung-2.pdf", "daten/fremd/Rechnung-3.pdf", "aus/Rechnung-4.pdf"} {
		at := filepath.Join(root, filepath.FromSlash(f))
		if err := os.MkdirAll(filepath.Dir(at), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(at, []byte("Beispiel"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	return root
}

func TestFindFiles(t *testing.T) {
	root := searchTree(t)
	_ = os.Symlink(filepath.Join(root, "daten"), filepath.Join(root, "eigen", "Rechnung-Verknüpfung")) // zählt selbst, sein Inhalt nicht
	var got []string
	find := func(ctx context.Context, limit int) {
		got = nil
		findFiles(ctx, []string{filepath.Join(root, "eigen"), root}, func(p string) bool { return filepath.Base(p) == "aus" }, nameFilter("rechnung"), func(f foundFile) bool {
			got = append(got, filepath.Base(f.path))
			return len(got) < limit
		})
	}
	find(context.Background(), 100)
	if want := []string{"Rechnung-1.pdf", "Rechnung-Verknüpfung", "Rechnungen", "Rechnung-2.pdf", "Rechnung-3.pdf"}; len(got) != len(want) || got[0] != want[0] || !slices.Contains(got, "Rechnung-3.pdf") || slices.Contains(got, "Rechnung-4.pdf") {
		t.Fatal(got)
	}
	if find(context.Background(), 2); len(got) != 2 {
		t.Fatal(got)
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if find(ctx, 100); len(got) != 0 {
		t.Fatal(got)
	}
}

// Was der Benutzer nicht lesen darf, taucht nicht auf. Als root dürfte er alles, deshalb läuft der Test dann nicht.
func TestSearchKeepsToOwnRights(t *testing.T) {
	root := searchTree(t)
	closed := filepath.Join(root, "daten", "fremd")
	if err := os.Chmod(closed, 0); err != nil {
		t.Fatal(err)
	}
	defer os.Chmod(closed, 0o755)
	if _, err := os.ReadDir(closed); err == nil {
		t.Skip("dieses Konto darf alles lesen")
	}
	findFiles(context.Background(), []string{root}, func(string) bool { return false }, nameFilter("rechnung-3"), func(f foundFile) bool {
		t.Error("fremde Datei gefunden: ", f.path)
		return true
	})
}

func (h *fakeHost) until(t *testing.T, done func() bool) {
	t.Helper()
	limit := time.After(10 * time.Second)
	for !done() {
		select {
		case f := <-h.posts:
			f()
		case <-limit:
			t.Fatal("dauert zu lange")
		}
	}
}

func TestPanelSearchesFiles(t *testing.T) {
	root := searchTree(t)
	p, h := samplePanel(t)
	p.places = func() ([]string, func(string) bool) {
		return []string{root}, func(string) bool { return false }
	}
	p.render(1000, 700, 1)
	p.clickOn(t, "nav-search")
	if !p.typing {
		t.Fatal("Eingabe nicht bereit")
	}
	for _, r := range "rechnung-" {
		p.typed(r)
	}
	h.until(t, func() bool { return len(p.files.found) > 0 && !p.files.running })
	if len(p.files.found) != 4 {
		t.Fatal(p.files.found)
	}
	p.render(1000, 700, 1)
	p.clickOn(t, "file-0")
	if filepath.Base(h.launched) != "Rechnung-4.pdf" {
		t.Fatal(h.launched)
	}
	p.typing = true
	p.backspace()
	if len(p.files.found) != 0 || !p.files.running {
		t.Fatal("alte Treffer nach einer neuen Eingabe")
	}
	p.render(1000, 700, 1)
	p.clickOn(t, "search-clear")
	if p.files.running || p.files.query != "" {
		t.Fatal("Suche läuft nach dem Leeren weiter")
	}
	if out := os.Getenv("BASTION_UI_OUT"); out != "" {
		p.files = fileSearch{query: "rechnung"}
		p.search["search"] = "rechnung"
		for i := range 30 {
			p.files.found = append(p.files.found, foundFile{path: fmt.Sprintf("/home/erika/Dokumente/Rechnungen/Rechnung-2026-%03d.pdf", i+1), size: int64(i+1) * 73211, mod: time.Date(2026, 1, 4, 18, 30, 0, 0, time.UTC), dir: i == 2})
		}
		for _, light := range []bool{false, true} {
			p.light, p.look = light, look(light, "")
			f, _ := os.Create(filepath.Join(out, fmt.Sprintf("panel-treffer-%v.png", light)))
			_ = png.Encode(f, p.render(2000, 1400, 2))
			f.Close()
		}
	}
}

func TestPanelSortsFiles(t *testing.T) {
	p, h := samplePanel(t)
	day := func(d int) time.Time { return time.Date(2026, 1, d, 8, 0, 0, 0, time.UTC) }
	p.section, p.search["search"] = "search", "datei"
	p.files = fileSearch{query: "datei", found: []foundFile{{path: "/b/Datei-2.txt", size: 30, mod: day(3)}, {path: "/c/datei-1.txt", size: 20, mod: day(1)}, {path: "/a/Datei-3", dir: true, size: 4096, mod: day(2)}}}
	p.render(1000, 700, 1)
	order := func() (out string) {
		for _, f := range p.files.found {
			out += regexp.MustCompile(`\d`).FindString(filepath.Base(f.path))
		}
		return out
	}
	for _, c := range []struct{ click, want string }{{"name", "123"}, {"name", "321"}, {"folder", "321"}, {"size", "213"}, {"size", "312"}, {"date", "231"}, {"date", "132"}} {
		if p.clickOn(t, "sort-"+c.click); order() != c.want {
			t.Error(c, order())
		}
	}
	if saved := savedOrder(); saved != (searchOrder{"date", false}) {
		t.Fatal("Reihenfolge nicht gemerkt: ", saved)
	}
	p.clickOn(t, "copy-0")
	if h.copied != "/c/datei-1.txt" || h.launched != "" {
		t.Fatal(h.copied, h.launched)
	}
}
