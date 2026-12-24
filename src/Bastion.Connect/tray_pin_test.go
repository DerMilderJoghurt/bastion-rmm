package main

import "testing"

func TestPinStep(t *testing.T) {
	for _, c := range []struct {
		name             string
		pinned           bool
		promoted, before int
		seen             bool
		set, keep        int
	}{
		{"einschalten, war hinter dem Pfeil", true, 0, -1, true, 1, 0},
		{"einschalten, noch nie festgelegt", true, -1, -1, false, 1, 0},
		{"einschalten, war schon sichtbar", true, 1, -1, true, -1, 1},
		{"von einer älteren Fassung hervorgeholt", true, 1, -1, false, -1, 0},
		{"bleibt an", true, 1, 0, true, -1, -1},
		{"Benutzer hat es zurückgelegt", true, 0, 0, true, 1, -1},
		{"ausschalten, war hinter dem Pfeil", false, 1, 0, true, 0, pinForget},
		{"ausschalten, war sichtbar", false, 1, 1, true, -1, pinForget},
		{"ausschalten, liegt schon hinten", false, 0, 0, true, -1, pinForget},
		{"war nie an", false, 1, -1, true, -1, -1},
	} {
		if set, keep := pinStep(c.pinned, c.promoted, c.before, c.seen); set != c.set || keep != c.keep {
			t.Errorf("%s: %d, %d statt %d, %d", c.name, set, keep, c.set, c.keep)
		}
	}
}
