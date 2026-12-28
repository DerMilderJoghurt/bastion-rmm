package feature

import (
	"errors"
	"testing"
)

func TestUninstallGoesOnAfterFailure(t *testing.T) {
	saved := registry.uninstall
	t.Cleanup(func() { registry.uninstall = saved })
	registry.uninstall = nil
	ran := false
	OnUninstall(func() error { panic("kaputt") })
	OnUninstall(func() error { return errors.New("blieb") })
	OnUninstall(func() error { ran = true; return nil })
	if failed := Uninstall(); !ran || len(failed) != 2 || failed[0] != "kaputt" || failed[1] != "blieb" {
		t.Fatalf("lief %v, Fehler %q", ran, failed)
	}
}
