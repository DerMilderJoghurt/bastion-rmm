//go:build unix

package virt

import (
	"context"
	"errors"
	"slices"
	"strings"
	"testing"

	"bastion-agent/unix/sys"
)

const (
	vmlist = `{"version":7,"ids":{"100":{"node":"pve1","type":"qemu","version":12},"101":{"node":"pve2","type":"lxc","version":3}}}`
	rrd    = "pve2-node/pve1:100:0.1\npve2.3-vm/100:5000:web:running:0:1766600000:4:0.02\npve-vm-9.0/101::db:stopped:0:1766600000:2:\npve2-storage/pve1/local:1:2\n"
	conf   = "cores: 4\nname: web\nparent: vor_update\n\n[PENDING]\ncores: 8\n\n[grundsystem]\ncores: 4\n\n[vor_update]\ncores: 4\nparent: grundsystem\n\n[special:cloudinit]\nx: 1\n"
)

func TestClusterdateien(t *testing.T) {
	if got := parseFiles(vmlist, rrd); !slices.Equal(got, []entry{{"lxc/101", "pve2", "stopped", 3}, {"qemu/100", "pve1", "running", 12}}) {
		t.Error(got)
	}
	for _, x := range [][2]string{{"kein json", rrd}, {"[]", rrd}, {`{"version":1}`, rrd}, {`{"ids":{"100":{"type":"qemu"}}}`, rrd}, {vmlist, "neuer Aufbau"}, {vmlist, ""}} {
		if parseFiles(x[0], x[1]) != nil {
			t.Error("gilt als lesbar:", x)
		}
	}
	if got := parseFiles(`{"version":1,"ids":{}}`, ""); got == nil || len(got) != 0 {
		t.Error("Knoten ohne Gäste")
	}
	count, before := parseConfig(conf)
	_, during := parseConfig("lock: backup\n" + conf + "[vzdump]\ncores: 4\n")
	_, other := parseConfig(strings.Replace(conf, "cores: 4\nname", "cores: 6\nname", 1))
	eq(t, []any{count, before == during, before == other}, []any{2, true, false})
	for _, x := range [][2]string{{"../x", "qemu/100"}, {"..", "qemu/100"}, {"pve1", "docker/100"}, {"pve1", "qemu"}} {
		if n, _ := config(x[0], x[1]); n != nil {
			t.Error("fremder Pfad", x)
		}
	}
}

func TestVergleich(t *testing.T) {
	known := map[string]mark{"a": {"n1", "an", "1"}, "b": {"n1", "an", "1"}}
	for _, x := range []struct {
		known, seen map[string]mark
		changed     bool
		details     string
	}{
		{nil, known, true, ""}, {known, known, false, ""},
		// Umzug oder Start: neue Liste, aber keine neuen Einzelheiten.
		{known, map[string]mark{"a": {"n2", "an", "1"}, "b": {"n1", "aus", "1"}}, true, ""}, {known, map[string]mark{"a": {"n1", "an", "1"}}, true, ""},
		{known, map[string]mark{"a": {"n1", "an", "1"}, "b": {"n1", "an", "1"}, "c": {"n1", "an", "1"}}, true, "c"}, {known, map[string]mark{"a": {"n1", "an", "1"}, "b": {"n1", "an", "2"}}, true, "b"},
		// Wechselt der Agent zwischen den beiden Wegen, fehlt die Prüfsumme. Das ist keine Änderung am Gast.
		{known, map[string]mark{"a": {"n1", "an", ""}, "b": {"n1", "an", ""}}, false, ""},
	} {
		changed, details := compare(x.known, x.seen)
		eq(t, []any{changed, strings.Join(details, ",")}, []any{x.changed, x.details})
	}
	eq(t, marks([]Guest{{Id: "qemu/1", Cpu: 1, Uptime: 5}}), marks([]Guest{{Id: "qemu/1", Cpu: 80, Uptime: 70}}))
}

func TestAbgleich(t *testing.T) {
	entries := []entry{{"qemu/1", "pve1", "running", 1}}
	sums := map[string]string{"qemu/1": "x"}
	var sent []changes
	var asked []string
	var fail error
	w := &watcher{
		read:   func() []entry { return entries },
		config: func(_, id string) (*int, string) { return sys.Ptr(2), sums[id] },
		list: func(context.Context) ([]Guest, string) {
			var l []Guest
			for _, e := range entries {
				l = append(l, Guest{Id: e.id, Node: e.node, Status: e.status})
			}
			return l, ""
		},
		detail: func(_ context.Context, g Guest) sys.Result { asked = append(asked, g.Id); return sys.Text("", "{}") },
		snaps:  func(context.Context, Guest) sys.Result { return sys.Text("", "[]") },
		send:   func(c changes) error { sent = append(sent, c); return fail },
	}
	round := func(sentNow, askedNow int) {
		t.Helper()
		sent, asked = nil, nil
		if err := w.round(context.Background()); err != fail {
			t.Error(err)
		}
		eq(t, []int{len(sent), len(asked)}, []int{sentNow, askedNow})
	}
	round(1, 0)
	if !strings.Contains(sent[0].List, `"snapshots":2`) {
		t.Error(sent[0].List)
	}
	round(0, 0)
	// Zwölf neue: zehn jetzt, zwei eine Runde später.
	for i := range 12 {
		id := "lxc/" + string(rune('a'+i))
		entries, sums[id] = append(entries, entry{id, "pve1", "running", 1}), "y"
	}
	round(1, 10)
	round(1, 2)
	round(0, 0)
	// Eine Meldung, die nicht ankam, kommt noch einmal.
	entries, fail = entries[:1], errors.New("weg")
	round(1, 0)
	round(1, 0)
	fail = nil
	round(1, 0)
	round(0, 0)
	// Ohne die Dateien fragt er nur jedes fünfte Mal.
	w.read, w.rounds = func() []entry { return nil }, 0
	entries[0].status = "stopped"
	round(1, 0)
	entries[0].status = "running"
	for range 4 {
		round(0, 0)
	}
	round(1, 0)
}
