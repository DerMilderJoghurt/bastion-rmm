//go:build unix

// Package hatest ist ein nachgebauter Supervisor für die Tests. Er kennt nur, was der Agent fragt, und merkt sich, was der ihm aufträgt.
package hatest

import (
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"slices"
	"strings"
	"sync"
	"testing"

	"bastion-agent/unix/ha"
)

type object = map[string]any

type Supervisor struct {
	mu     sync.Mutex
	Calls  []string          // jeder Auftrag, der etwas ändert, als „METHODE Weg Inhalt“
	Refuse map[string]string // Weg und die Meldung, mit der er abgelehnt wird
	Lines  int               // so lang sind die Protokolle
	Broken string            // App oder Teil, dessen Update ohne Fehler scheitert

	core, supervisor, system, latest string
	apps                             []object
	backups                          []object
	jobs                             map[string]object
}

func New() *Supervisor {
	app := func(slug, name, version, latest, state, repository string) object {
		return object{"slug": slug, "name": name, "description": "Beschreibung von " + name, "version": version, "version_latest": latest, "update_available": version != latest, "state": state, "repository": repository,
			"boot": "auto", "boot_config": "auto", "auto_update": false, "watchdog": true, "protected": true, "ingress": false}
	}
	return &Supervisor{Refuse: map[string]string{}, Lines: 20, core: "2026.12.1", supervisor: "2026.12.0", system: "18.1", latest: "2026.12.3", jobs: map[string]object{},
		apps: []object{app("core_mosquitto", "Mosquitto broker", "6.5.0", "6.5.1", "started", "core"), app("a0d7b954_nodered", "Node-RED", "20.0.0", "20.0.0", "stopped", "a0d7b954"),
			app("abcd1234_bastion_agent", "Bastion Agent", "1.0.0", "1.0.1", "started", "abcd1234")},
		backups: []object{{"slug": "aaaa1111", "name": "Automatische Sicherung", "date": "2026-12-01T03:00:00.123456+00:00", "type": "full", "size": 512.5, "size_bytes": 537395200, "protected": true, "location": nil, "locations": []any{nil, "nas"},
			"content": object{"homeassistant": true, "addons": []string{"core_mosquitto", "weg_app"}, "folders": []string{"ssl"}}}}}
}

// Start stellt ihn für einen Test bereit.
func Start(t *testing.T) *Supervisor {
	s := New()
	server := httptest.NewServer(s)
	before := ha.Base
	ha.Base = server.URL
	ha.Forget()
	t.Setenv("SUPERVISOR_TOKEN", "geheim")
	t.Cleanup(func() { server.Close(); ha.Base = before; ha.Forget() })
	return s
}

// Called liefert die Aufträge bisher.
func (s *Supervisor) Called() []string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return slices.Clone(s.Calls)
}

func (s *Supervisor) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	s.mu.Lock()
	defer s.mu.Unlock()
	content, _ := io.ReadAll(r.Body)
	if r.Header.Get("Authorization") != "Bearer geheim" {
		answer(w, http.StatusUnauthorized, object{"result": "error", "message": "Unauthorized"})
		return
	}
	if r.Method != http.MethodGet {
		s.Calls = append(s.Calls, strings.TrimSpace(r.Method+" "+r.URL.Path+" "+string(content)))
	}
	if text, ok := s.Refuse[r.URL.Path]; ok {
		answer(w, http.StatusBadRequest, object{"result": "error", "message": text})
		return
	}
	if strings.HasSuffix(r.URL.Path, "/logs") {
		w.Header().Set("Content-Type", "text/plain")
		for i := range s.Lines {
			fmt.Fprintf(w, "%s \x1b[32mZeile %d\x1b[0m\n", r.URL.Path, i+1)
		}
		return
	}
	body := object{}
	_ = json.Unmarshal(content, &body)
	data, found := s.get(r.URL.Path)
	if r.Method != http.MethodGet {
		data, found = s.change(r.Method, r.URL.Path, body)
	}
	if !found {
		answer(w, http.StatusNotFound, object{"result": "error", "message": "Not found"})
		return
	}
	answer(w, http.StatusOK, object{"result": "ok", "data": data})
}

func answer(w http.ResponseWriter, status int, body object) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(body)
}

func (s *Supervisor) app(slug string) object {
	if slug == "self" {
		slug = "abcd1234_bastion_agent"
	}
	for _, a := range s.apps {
		if a["slug"] == slug {
			return a
		}
	}
	return nil
}

func (s *Supervisor) get(path string) (any, bool) {
	part := func(version, latest string, more object) (any, bool) {
		o := object{"version": version, "version_latest": latest, "update_available": version != latest}
		for k, v := range more {
			o[k] = v
		}
		return o, true
	}
	switch path {
	case "/info":
		return object{"hostname": "homeassistant", "state": "running", "machine": "raspberrypi5-64", "arch": "aarch64", "channel": "stable", "timezone": "Europe/Berlin", "docker": "29.1.3", "hassos": s.system, "operating_system": "Home Assistant OS " + s.system}, true
	case "/core/info":
		return part(s.core, s.latest, object{"port": 8123})
	case "/supervisor/info":
		return part(s.supervisor, "2026.12.0", nil)
	case "/os/info":
		return part(s.system, "18.1", object{"board": "rpi5-64", "boot": "A", "data_disk": "Muster-SSD", "version_pending": nil})
	case "/host/info":
		return object{"hostname": "homeassistant", "kernel": "6.12.62-haos", "operating_system": "Home Assistant OS " + s.system, "chassis": "embedded", "disk_total": 116.7, "disk_used": 30.2, "disk_free": 81.6, "disk_life_time": 10,
			"boot_timestamp": int64(1766600000000000), "timezone": "Europe/Berlin", "features": []string{"reboot", "shutdown"}}, true
	case "/dns/info":
		return object{"servers": []string{}, "locals": []string{"dns://192.0.2.1"}}, true
	case "/network/info":
		return object{"interfaces": []any{}, "docker": object{"dns": "172.30.32.3"}}, true
	case "/host/services":
		return object{"services": []any{}}, true
	case "/addons":
		return object{"addons": s.apps}, true
	case "/store/repositories":
		return []object{{"slug": "a0d7b954", "name": "Home Assistant Community Apps"}, {"slug": "abcd1234", "name": "Bastion RMM"}}, true
	case "/backups":
		return object{"backups": s.backups}, true
	case "/resolution/info":
		return object{"unhealthy": []any{}, "unsupported": []string{"software"}, "issues": []object{{"type": "no_current_backup", "context": "system", "reference": nil}, {"type": "device_access_missing", "context": "addon", "reference": "core_mosquitto"}},
			"suggestions": []object{{"type": "create_full_backup", "context": "system", "reference": nil}}}, true
	case "/core/stats", "/supervisor/stats":
		return object{"cpu_percent": 3.5, "memory_usage": 419430400, "memory_limit": int64(8589934592)}, true
	}
	if id, ok := strings.CutPrefix(path, "/jobs/"); ok {
		job := s.jobs[id]
		return job, job != nil
	}
	if rest, ok := strings.CutPrefix(path, "/addons/"); ok {
		slug, what, _ := strings.Cut(rest, "/")
		a := s.app(slug)
		if a == nil {
			return nil, false
		}
		switch what {
		case "info":
			return a, true
		case "stats":
			return object{"cpu_percent": 0.5, "memory_usage": 10485760}, true
		}
	}
	return nil, false
}

func (s *Supervisor) change(method, path string, body object) (any, bool) {
	job := func(name, reference string) (any, bool) {
		id := fmt.Sprintf("job%d", len(s.jobs)+1)
		s.jobs[id] = object{"name": name, "uuid": id, "reference": reference, "progress": 100, "stage": nil, "done": true, "errors": []any{}}
		return object{"job_id": id}, true
	}
	switch path {
	case "/refresh_updates", "/core/restart", "/core/start", "/core/stop", "/core/rebuild", "/core/options", "/supervisor/restart", "/host/reboot", "/host/shutdown", "/os/update":
		return object{}, true
	case "/supervisor/update":
		s.supervisor = "2026.12.0"
		return object{}, true
	case "/core/update":
		if s.Broken != ha.Core {
			s.core = s.latest
		}
		return job("home_assistant_core_update", "")
	case "/backups/new/full", "/backups/new/partial":
		slug := fmt.Sprintf("bbbb%04d", len(s.Calls))
		kind := path[strings.LastIndex(path, "/")+1:]
		addons := body["addons"]
		if addons == nil {
			addons = []string{}
		}
		s.backups = append(s.backups, object{"slug": slug, "name": body["name"], "date": "2026-12-25T20:00:00+00:00", "type": kind, "size_bytes": 1048576, "protected": false, "location": nil, "locations": []any{nil},
			"content": object{"homeassistant": body["homeassistant"] == true || kind == "full", "addons": addons, "folders": []string{}}})
		return job("backup_manager_"+kind+"_backup", slug)
	}
	if slug, ok := strings.CutPrefix(path, "/backups/"); ok && method == http.MethodDelete {
		before := len(s.backups)
		s.backups = slices.DeleteFunc(s.backups, func(b object) bool { return b["slug"] == slug })
		return object{}, len(s.backups) < before
	}
	if rest, ok := strings.CutPrefix(path, "/store/addons/"); ok {
		slug, _, _ := strings.Cut(rest, "/")
		a := s.app(slug)
		if a == nil {
			return nil, false
		}
		if s.Broken != slug {
			a["version"], a["update_available"] = a["version_latest"], false
		}
		return job("app_update", slug)
	}
	if rest, ok := strings.CutPrefix(path, "/addons/"); ok {
		slug, what, _ := strings.Cut(rest, "/")
		a := s.app(slug)
		if a == nil {
			return nil, false
		}
		switch what {
		case "start", "restart":
			a["state"] = "started"
		case "stop":
			a["state"] = "stopped"
		case "options":
			if boot, ok := body["boot"]; ok {
				a["boot"] = boot
			}
		case "uninstall":
			s.apps = slices.DeleteFunc(s.apps, func(x object) bool { return x["slug"] == slug })
		}
		return object{}, true
	}
	return nil, false
}
