package feature

import "testing"

func TestUninstallGoesOnAfterFailure(t *testing.T) {
	saved := registry.uninstall
	t.Cleanup(func() { registry.uninstall = saved })
	registry.uninstall = nil
	ran := false
	OnUninstall(func() { panic("kaputt") })
	OnUninstall(func() { ran = true })
	if failed := Uninstall(); !ran || len(failed) != 1 || failed[0] != "kaputt" {
		t.Fatalf("lief %v, Fehler %q", ran, failed)
	}
}
