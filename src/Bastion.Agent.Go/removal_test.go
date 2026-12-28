package main

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"bastion-agent/tool"
)

func TestRemovalReport(t *testing.T) {
	var got []removalReport
	answers := []int{http.StatusServiceUnavailable, http.StatusNoContent, http.StatusNotFound}
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		var report removalReport
		if r.URL.Path != uninstalledPath || json.NewDecoder(r.Body).Decode(&report) != nil {
			t.Error(r.URL.Path)
		}
		got = append(got, report)
		w.WriteHeader(answers[len(got)-1])
	}))
	defer server.Close()
	c := &config{dir: t.TempDir(), AllowInsecureHTTP: true}
	if err := c.saveRemoval(&removalTicket{"id", "beleg", server.URL}); err != nil {
		t.Fatal(err)
	}
	if mode := modeOf(t, c.path(removalFile)); mode != 0o600 {
		t.Error("Rechte", mode)
	}
	ticket := c.loadRemoval()
	if ticket == nil || ticket.Ticket != "beleg" {
		t.Fatal(ticket)
	}
	// Nach einem Fehler des Servers noch einmal, danach ist Schluss.
	code := 1
	if err := ticket.report(c, []removalLeft{{leftData, "/x"}}, &code, []string{"a", "b"}, 10*time.Second); err != nil {
		t.Fatal(err)
	}
	if len(got) != 2 || got[1].Ok || *got[1].Code != 1 || *got[1].Log != "a\nb" || got[1].Left[0].Kind != leftData {
		t.Error(got)
	}
	// Ein Beleg, den der Server nicht mehr kennt, hilft auch beim zweiten Mal nicht.
	if err := ticket.report(c, nil, nil, nil, 10*time.Second); err == nil || len(got) != 3 || !got[2].Ok || got[2].Log != nil {
		t.Error(err, len(got))
	}
}

func TestRemovalWithoutTicket(t *testing.T) {
	c := &config{dir: t.TempDir()}
	for _, text := range []string{"", "{", `{"agentId":"x"}`} {
		_ = os.WriteFile(c.path(removalFile), []byte(text), 0o600)
		if c.loadRemoval() != nil {
			t.Error(text)
		}
	}
}

func TestRemains(t *testing.T) {
	folder := t.TempDir()
	unit := filepath.Join(folder, "bastion-agent.service")
	p := &place{program: filepath.Join(folder, "bastion-agent", "bastion-agent"), data: filepath.Join(folder, "daten")}
	service := &serviceSetup{files: []serviceFile{{path: unit}}}
	if left, _ := p.remains(service, 0); len(left) != 0 {
		t.Error(left)
	}
	for _, path := range []string{unit, p.program, filepath.Join(p.data, "fremd")} {
		_ = os.MkdirAll(filepath.Dir(path), 0o700)
		_ = os.WriteFile(path, nil, 0o600)
	}
	left, _ := p.remains(service, 0)
	kinds := []string{}
	for _, l := range left {
		kinds = append(kinds, l.Kind)
	}
	// Das Programm geht im zweiten Anlauf, ein Ordner mit fremdem Namen wird nie samt Inhalt gelöscht.
	if strings.Join(kinds, " ") != "service data" || tool.Exists(p.program) || !tool.Exists(filepath.Join(p.data, "fremd")) {
		t.Error(left)
	}
}
