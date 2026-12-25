//go:build unix

package virt

import (
	"context"
	"fmt"
	"slices"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

// Sieht auf einem Proxmox-Host jede Minute nach, ob eine VM oder ein Container neu, weg, umgezogen, gestartet oder beendet ist, und meldet nur
// Änderungen. Nachgesehen wird sparsam über Dateien im Arbeitsspeicher. Erst wenn sich etwas geändert hat, läuft pvesh.

const (
	// Geht das sparsame Nachsehen nicht, fragt der Agent nur jedes fünfte Mal richtig.
	rarely = 5
	// Einzelheiten je Runde, der Rest kommt eine Minute später.
	maxDetails = 10
)

// mark ist, woran sich eine Änderung zeigt: was in der Liste steht (Knoten, Name, Zustand) und was die Einzelheiten betrifft (Konfiguration
// und Snapshots, leer = hier nicht zu erkennen). Auslastung und Laufzeit gehören nicht dazu, sie ändern sich ständig.
type mark struct{ node, state, config string }

// changes ist GuestChangesDto.
type changes struct {
	Kind      string            `json:"kind"`
	List      string            `json:"list"`
	Details   map[string]string `json:"details"`
	Snapshots map[string]string `json:"snapshots"`
}

type watcher struct {
	known  map[string]mark
	sums   map[string]entrySum
	rounds int
	send   func(changes) error
	read   func() []entry
	config func(node, id string) (*int, string)
	list   func(ctx context.Context) ([]Guest, string)
	detail func(ctx context.Context, g Guest) sys.Result
	snaps  func(ctx context.Context, g Guest) sys.Result
}

type entrySum struct {
	version int64
	sum     string
}

func watch(ctx context.Context, h feature.Host) {
	if !IsProxmox() {
		return
	}
	w := &watcher{read: readFiles, config: config, list: Guests, detail: GuestDetails, snaps: GuestSnapshots, send: func(c changes) error { return h.Invoke(nil, "ReportGuests", c) }}
	failures, pause, connected := 0, 0, false
	for tick := time.NewTicker(time.Minute); ; {
		select {
		case <-ctx.Done():
			tick.Stop()
			return
		case <-tick.C:
		}
		if !h.Connected() {
			connected = false
			continue
		}
		if !connected {
			connected, pause = true, 0
		}
		if pause > 0 {
			pause--
			continue
		}
		if err := w.round(ctx); err == nil {
			failures = 0
		} else {
			// Nach Fehlern immer seltener, höchstens jede Stunde. Ein älterer Server kennt die Meldung gar nicht.
			if failures++; failures == 1 {
				logs.Debug("Proxmox", "VMs und Container nicht abgeglichen: %v", err)
			}
			pause = min(60, 1<<min(6, failures))
		}
	}
}

func (w *watcher) round(ctx context.Context) error {
	seen := w.cheap()
	var list []Guest
	if seen == nil {
		w.rounds++
		if w.rounds%rarely != 1 {
			return nil
		}
		var problem string
		if list, problem = w.list(ctx); problem != "" {
			return nil
		}
		list = withSnapshots(list, w.config)
		seen = marks(list)
	}
	changed, details := compare(w.known, seen)
	if !changed {
		return nil
	}
	if list == nil {
		var problem string
		if list, problem = w.list(ctx); problem != "" {
			return nil
		}
		list = withSnapshots(list, w.config)
	}
	ids, more, snapshots := []string{}, map[string]string{}, map[string]string{}
	now := details[:min(len(details), maxDetails)]
	for _, g := range list {
		ids = append(ids, g.Id)
		if !slices.Contains(now, g.Id) {
			continue
		}
		if got := w.detail(ctx, g); got.Ok && sys.Val(got.Output) != "" {
			more[g.Id] = *got.Output
		}
		if got := w.snaps(ctx, g); got.Ok && sys.Val(got.Output) != "" {
			snapshots[g.Id] = *got.Output
		}
	}
	parts.Merge("pve.details", more, ids)
	parts.Merge("pve.snaps", snapshots, ids)
	if err := w.send(changes{"pve.list", sys.JSON(list), more, snapshots}); err != nil {
		return err
	}
	logs.Debug("Proxmox", "VMs und Container abgeglichen: %d gemeldet, %d mit Einzelheiten", len(ids), len(more))
	// Was für diese Runde zu viel war, gilt weiter als neu.
	for _, id := range details[len(now):] {
		if old, ok := w.known[id]; ok {
			m := seen[id]
			m.config = old.config
			seen[id] = m
		} else {
			delete(seen, id)
		}
	}
	w.known = seen
	return nil
}

// cheap liest die Dateien von Proxmox. Eine Konfiguration liest es nur neu, wenn Proxmox eine neue Fassung nennt.
func (w *watcher) cheap() map[string]mark {
	guests := w.read()
	if guests == nil {
		return nil
	}
	seen, sums := map[string]mark{}, map[string]entrySum{}
	for _, g := range guests {
		old, ok := w.sums[g.id]
		if !ok || old.version != g.version || old.sum == "" {
			_, sum := w.config(g.node, g.id)
			old = entrySum{g.version, sum}
		}
		sums[g.id] = old
		seen[g.id] = mark{g.node, fmt.Sprintf("%d|%s", g.version, g.status), old.sum}
	}
	w.sums = sums
	return seen
}

func marks(list []Guest) map[string]mark {
	seen := map[string]mark{}
	for _, g := range list {
		seen[g.Id] = mark{node: g.Node, state: fmt.Sprintf("%s|%s|%s|%d", g.Name, g.Status, sys.Val(g.Lock), sys.Val(g.Snapshots))}
	}
	return seen
}

// compare: Was hat sich geändert, und zu wem fehlen dadurch Einzelheiten? Beim ersten Mal kommt nur die Liste, die Einzelheiten liefert das
// Inventar nach dem Start.
func compare(known, seen map[string]mark) (changed bool, details []string) {
	if known == nil {
		return true, nil
	}
	for id, now := range seen {
		old, ok := known[id]
		if !ok || now.config != "" && old.config != "" && now.config != old.config {
			details = append(details, id)
		}
		changed = changed || !ok || old.node != now.node || old.state != now.state
	}
	for id := range known {
		if _, ok := seen[id]; !ok {
			changed = true
		}
	}
	slices.Sort(details)
	return changed || len(details) > 0, details
}

// withSnapshots ergänzt die Zahl der Snapshots.
func withSnapshots(list []Guest, config func(node, id string) (*int, string)) []Guest {
	for i := range list {
		list[i].Snapshots, _ = config(list[i].Node, list[i].Id)
	}
	return list
}
