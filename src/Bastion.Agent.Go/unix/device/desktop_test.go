//go:build linux

package device

import (
	"context"
	"os"
	"path/filepath"
	"testing"
	"time"

	"bastion-agent/feature"
)

type inventoryHost struct {
	feature.Host
	asked chan bool
}

func (h inventoryHost) WantInventory() { h.asked <- HasDesktop() }

// Auf einem Server ohne Desktop wird später einer installiert und wieder entfernt.
func TestReportsNewDesktop(t *testing.T) {
	folder := filepath.Join(t.TempDir(), "xsessions")
	savedFolders, savedPause := sessionFolders, desktopCheck
	sessionFolders, desktopCheck = []string{folder}, 10*time.Millisecond
	h := inventoryHost{asked: make(chan bool, 4)}
	ctx, stop := context.WithCancel(context.Background())
	ended := make(chan struct{})
	go func() { watchDesktop(ctx, h); close(ended) }()
	defer func() {
		stop()
		<-ended
		sessionFolders, desktopCheck = savedFolders, savedPause
	}()
	select {
	case <-h.asked:
		t.Fatal("ohne Änderung kein Inventar")
	case <-time.After(60 * time.Millisecond):
	}
	session := filepath.Join(folder, "xfce.desktop")
	if err := os.Mkdir(folder, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(session, nil, 0o644); err != nil {
		t.Fatal(err)
	}
	expect := func(want bool) {
		t.Helper()
		select {
		case got := <-h.asked:
			if got != want {
				t.Fatalf("Desktop: %v", got)
			}
		case <-time.After(5 * time.Second):
			t.Fatal("kein neues Inventar angefordert")
		}
	}
	expect(true)
	if err := os.Remove(session); err != nil {
		t.Fatal(err)
	}
	expect(false)
}
