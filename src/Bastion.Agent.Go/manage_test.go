package main

import (
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	"bastion-agent/logs"
)

const opnOld = "<opnsense><interfaces><lan/></interfaces><n>alt</n></opnsense>"

type fakeWall struct {
	*opnManager
	calls   []string
	refuse  string
	offline func(calls []string) bool
	reloads int
}

func newFakeWall(t *testing.T) *fakeWall {
	t.Helper()
	dir := t.TempDir()
	w := &fakeWall{offline: func([]string) bool { return false }}
	w.opnManager = &opnManager{dir: filepath.Join(dir, "opnsense"), config: filepath.Join(dir, "config.xml"), pause: func(time.Duration) { time.Sleep(time.Millisecond) }, patience: 20 * time.Millisecond, deadline: time.Minute}
	if err := os.WriteFile(w.config, []byte(opnOld), 0o600); err != nil {
		t.Fatal(err)
	}
	w.reload = func() { w.reloads++ }
	w.probe = func() error {
		if w.offline(w.calls) {
			return errors.New("weg")
		}
		return nil
	}
	w.helper = func(_ context.Context, step any) ([]json.RawMessage, error) {
		s := step.(map[string]any)
		name, _ := s["name"].(string)
		if s["do"] == "restore" {
			name = "restore"
			data, err := os.ReadFile(s["file"].(string))
			if err != nil {
				return nil, err
			}
			_ = os.WriteFile(w.config, data, 0o600)
		} else if name != "apply" && name != w.refuse {
			_ = os.WriteFile(w.config, []byte("<opnsense><interfaces/>"+name+"</opnsense>"), 0o600)
		}
		w.calls = append(w.calls, name)
		if name == w.refuse {
			return []json.RawMessage{json.RawMessage(`{"ok":false,"validations":{"port":"falsch"}}`)}, nil
		}
		return []json.RawMessage{json.RawMessage(`{"ok":true,"id":"1"}`)}, nil
	}
	return w
}

func (w *fakeWall) do(t *testing.T, plan opnPlan) *opnState {
	t.Helper()
	plan.ID, plan.By, plan.Label = "0123456789", "Test", "Probe"
	plan.Apply = []json.RawMessage{json.RawMessage(`{"name":"apply"}`)}
	if err := w.begin(plan); err != nil {
		t.Fatal(err)
	}
	w.work(w.load(), false)
	return w.load()
}

func (w *fakeWall) now(t *testing.T) string {
	t.Helper()
	data, err := os.ReadFile(w.config)
	if err != nil {
		t.Fatal(err)
	}
	return string(data)
}

func opnSteps(names ...string) (list []json.RawMessage) {
	for _, n := range names {
		list = append(list, json.RawMessage(`{"name":"`+n+`"}`))
	}
	return list
}

func TestOpnsenseAendern(t *testing.T) {
	w := newFakeWall(t)
	s := w.do(t, opnPlan{Steps: opnSteps("a", "b")})
	if s.State != "done" || len(s.Results) != 2 || strings.Join(w.calls, " ") != "a b apply" || s.Before == s.After {
		t.Fatalf("%+v %v", s, w.calls)
	}
	for _, name := range []string{"before.xml", "plan.json"} {
		if _, err := os.Stat(w.file(name)); err == nil {
			t.Error(name + " enthält Geheimnisse und muss danach weg sein")
		}
	}
}

func TestOpnsenseAbgelehnt(t *testing.T) {
	w := newFakeWall(t)
	w.refuse = "a"
	if s := w.do(t, opnPlan{Steps: opnSteps("a", "b")}); s.State != "failed" || s.Reason != "refused" || strings.Join(w.calls, " ") != "a" {
		t.Fatalf("%+v %v", s, w.calls)
	}
	// Der erste Schritt ist schon gespeichert, also muss alles zurück. Übernommen wurde noch nichts.
	w = newFakeWall(t)
	w.refuse = "b"
	s := w.do(t, opnPlan{Steps: opnSteps("a", "b")})
	if s.State != "failed" || strings.Join(w.calls, " ") != "a b restore" || w.now(t) != opnOld {
		t.Fatalf("%+v %v %s", s, w.calls, w.now(t))
	}
	if len(s.Results) != 2 || !strings.Contains(string(s.Results[1]), "falsch") {
		t.Fatalf("Der Server braucht den Grund: %s", s.Results)
	}
}

func TestOpnsenseNichtErreichbar(t *testing.T) {
	w := newFakeWall(t)
	w.offline = func([]string) bool { return true }
	if s := w.do(t, opnPlan{Steps: opnSteps("a")}); s.State != "failed" || s.Reason != "offline" || len(w.calls) != 0 {
		t.Fatalf("Ohne Verbindung darf nichts geändert werden: %+v %v", s, w.calls)
	}
	w = newFakeWall(t)
	w.offline = func(calls []string) bool { return slices.Contains(calls, "a") && !slices.Contains(calls, "restore") }
	if s := w.do(t, opnPlan{Steps: opnSteps("a")}); s.State != "undone" || s.Reason != "unreachable" || w.now(t) != opnOld || strings.Join(w.calls, " ") != "a apply restore apply" || w.reloads != 0 {
		t.Fatalf("%+v %v", s, w.calls)
	}
	// Bleibt der Server auch danach weg, lädt die Firewall alles neu.
	w = newFakeWall(t)
	w.offline = func(calls []string) bool { return len(calls) > 0 }
	if s := w.do(t, opnPlan{Steps: opnSteps("a")}); s.State != "undone" || w.reloads != 1 {
		t.Fatalf("%+v %d", s, w.reloads)
	}
}

func TestOpnsenseBestaetigen(t *testing.T) {
	for answer, want := range map[string]string{"keep": "done", "undo": "undone", "": "undone"} {
		w := newFakeWall(t)
		if answer == "" {
			w.deadline = 5 * time.Millisecond
		} else {
			w.probe = func() error {
				if len(w.calls) == 2 {
					_ = writeFile(w.file(answer), []byte("0123456789"), 0o600)
				}
				return nil
			}
		}
		if s := w.do(t, opnPlan{Steps: opnSteps("a"), Confirm: true}); s.State != want || (w.now(t) == opnOld) != (want == "undone") {
			t.Errorf("%q: %+v", answer, s)
		}
	}
}

func TestOpnsenseSicherungEinspielen(t *testing.T) {
	w := newFakeWall(t)
	other := "<opnsense><interfaces><lan/></interfaces><n>andere</n></opnsense>"
	pack := func(s string) string { return base64.StdEncoding.EncodeToString(logs.Gzip([]byte(s))) }
	if s := w.do(t, opnPlan{Config: pack(other)}); s.State != "done" || w.now(t) != other || w.reloads != 1 {
		t.Fatalf("%+v %s", s, w.now(t))
	}
	for _, bad := range []string{pack("<pfsense><interfaces><lan/></interfaces></pfsense>"), pack("kein XML"), "%%%"} {
		if w.begin(opnPlan{ID: "0123456789", Config: bad}) == nil {
			t.Error("Das ist keine Sicherung einer OPNsense")
		}
	}
}

func TestOpnsenseNachNeustart(t *testing.T) {
	for phase, want := range map[string]string{"save": "undone", "apply": "done", "probe": "done", "undo": "undone"} {
		w := newFakeWall(t)
		_ = w.begin(opnPlan{ID: "0123456789", Steps: opnSteps("a")})
		_ = writeFile(w.file("before.xml"), []byte(opnOld), 0o600)
		_ = os.WriteFile(w.config, []byte("<opnsense>neu</opnsense>"), 0o600)
		s := w.load()
		s.Phase, s.Before, s.Pid = phase, sha([]byte(opnOld)), 1
		w.work(s, true)
		if got := w.load(); got.State != want || (w.now(t) == opnOld) != (want == "undone") {
			t.Errorf("%s: %+v", phase, got)
		}
	}
}

func TestOpnsenseKaputteSicherung(t *testing.T) {
	w := newFakeWall(t)
	w.offline = func(calls []string) bool {
		if len(calls) > 0 {
			_ = os.WriteFile(w.file("before.xml"), []byte("halb"), 0o600)
		}
		return len(calls) > 0
	}
	if s := w.do(t, opnPlan{Steps: opnSteps("a")}); s.State != "broken" || w.now(t) == "halb" {
		t.Fatalf("Eine beschädigte Sicherung darf nicht eingespielt werden: %+v", s)
	}
}

func TestOpnsenseZeilen(t *testing.T) {
	lines := opnLines(strings.NewReader("Warnung\n@bastion {\"a\":\"x\\u0000y\"}\nnoch was\n@bastion kaputt\n@bastion {\"b\":2}"))
	if len(lines) != 2 || string(lines[0]) != `{"a":"xy"}` {
		t.Fatalf("%s", lines)
	}
}

func TestOpnsenseHilfsprogramm(t *testing.T) {
	php, err := exec.LookPath("php")
	if err != nil {
		t.Skip("PHP fehlt hier")
	}
	if out, err := exec.Command(php, "-l", "opnsense.php").CombinedOutput(); err != nil {
		t.Fatalf("%s", out)
	}
}
