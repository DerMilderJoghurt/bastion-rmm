package main

import "testing"

// Der Katalog von Debian „main“ hat gepackt rund 2 Millionen Zeichen und kam mit der Vorgabe nie an.
func TestOutputLimit(t *testing.T) {
	for kind, want := range map[string]int{"apps.catalog": maxListOutput, "sw.list": maxListOutput, "log": maxLogOutput, "svc.list": maxOutput} {
		if got := outputLimit(kind); got != want {
			t.Errorf("%s: %d statt %d", kind, got, want)
		}
	}
}
