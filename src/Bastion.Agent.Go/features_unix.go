//go:build linux || darwin

package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"strings"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/tool"
	"bastion-agent/unix/device"
	"bastion-agent/unix/firewall"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/people"
	"bastion-agent/unix/rustdesk"
	"bastion-agent/unix/screen"
	"bastion-agent/unix/sessions"
	"bastion-agent/unix/tools"
	"bastion-agent/unix/window"
)

// Was die Pakete unter unix/ vom Kern wissen müssen und nicht über das Paket feature bekommen.

var running atomic.Pointer[agent]

func init() {
	device.VirtualKind = func() string { return virtualKind() }
	sessions.BootTime = bootTime
	tools.Busy = screen.Busy
	window.Device = func() window.Base {
		memory, _ := memoryState()
		return window.Base{Os: osDescription(), OsVersion: reportedVersion(), Architecture: architecture(), Cpu: cpuModel(), Memory: memory, Drives: cap32(collectDrives())}
	}
	window.Uninstalling = func() bool { a := running.Load(); return a != nil && tool.Exists(a.cfg.path(uninstallMark)) }
	window.Thumbprint = func() string {
		if a := running.Load(); a != nil {
			return hexOnly(a.cfg.ServerCertificateThumbprint)
		}
		return ""
	}
	if completeHere() {
		feature.Complete()
	}
	if feature.IsComplete() {
		feature.RegisterAction("sys.list", systemAreas)
		likeOldAgent()
	}
	feature.OnUninstall(func() error {
		ctx, stop := context.WithTimeout(context.Background(), 3*time.Minute)
		defer stop()
		if err := rustdesk.Release(ctx); err != nil {
			return fmt.Errorf("RustDesk ließ sich nicht entfernen: %w", err)
		}
		return nil
	})
	feature.OnUninstall(func() error { people.Release(context.Background()); return nil })
	feature.OnUninstall(func() error { window.Unregister(); return nil })
	feature.OnRefresh(func() { parts.Forget() })
	feature.OnStart(func(_ context.Context, h feature.Host) {
		if a, ok := h.(*agent); ok {
			running.Store(a)
		}
	})
	// Eine Änderung an der Firewall bleibt nur, wenn danach eine neue Verbindung zum Server gelingt.
	firewall.Probe = func(ctx context.Context) error {
		a := running.Load()
		if a == nil {
			return errors.New("Der Agent läuft noch nicht.")
		}
		done := make(chan error, 1)
		go func() { done <- tryConnection(a.cfg) }()
		select {
		case err := <-done:
			return err
		case <-ctx.Done():
			return errors.New("Der Server hat nicht rechtzeitig geantwortet.")
		}
	}
}

// systemAreas liest die Bereiche des Reiters „System“ frisch, einen oder alle. Was sich gemerkt wurde, gilt dabei nicht, das Ergebnis dagegen
// auch für die nächsten Inventare.
func systemAreas(_ context.Context, _ feature.Host, r feature.Request) feature.Result {
	kind := r.Args["kind"]
	if kind != "" && !strings.HasPrefix(kind, "sys.") {
		return feature.Failed("Diesen Bereich kennt der Agent nicht.")
	}
	found, last := map[string]json.RawMessage{}, errors.New("Das gibt es auf diesem Gerät nicht.")
	var partial []string
	for _, area := range areas() {
		if !strings.HasPrefix(area.kind, "sys.") || kind != "" && area.kind != kind {
			continue
		}
		parts.Forget(area.kind)
		text, err := area.json()
		if err != nil {
			last = err
		}
		if text == "" || !json.Valid([]byte(text)) {
			continue
		}
		found[area.kind] = json.RawMessage(text)
		if err != nil {
			partial = append(partial, area.kind)
		}
	}
	if len(found) == 0 {
		return feature.Failed(last.Error())
	}
	answer := feature.Answer("", found)
	answer.Partial = partial
	return answer
}
