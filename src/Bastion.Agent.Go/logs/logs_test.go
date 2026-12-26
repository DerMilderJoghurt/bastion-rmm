package logs

import (
	"fmt"
	"testing"
	"time"
)

func TestRepeated(t *testing.T) {
	l := &logger{problems: map[string]*problem{}}
	start := time.Now()
	drop := func(minute int) {
		l.note("WARN", "Verbindung", fmt.Sprintf("read tcp 192.0.2.7:%d: connection reset by peer", 50000+minute), start.Add(time.Duration(minute)*time.Minute))
	}
	drop(0)
	drop(20)
	if got := l.repeated(start.Add(20 * time.Minute)); len(got) != 0 {
		t.Errorf("zweimal ist noch keine Wiederholung: %+v", got)
	}
	drop(40)
	got := l.repeated(start.Add(40 * time.Minute))
	if len(got) != 1 || got[0].Count != 3 || got[0].Level != "warn" || !got[0].LastUtc.Equal(start.Add(40*time.Minute)) {
		t.Errorf("dreimal in einer Stunde: %+v", got)
	}
	// Eine Stunde nach dem ersten Mal zählt es nicht mehr mit, auch wenn es weitergeht.
	drop(70)
	drop(90)
	if got := l.repeated(start.Add(90 * time.Minute)); len(got) != 1 || got[0].Count != 3 {
		t.Errorf("nur die letzte Stunde zählt: %+v", got)
	}
	if got := l.repeated(start.Add(125 * time.Minute)); len(got) != 0 {
		t.Errorf("nach einer Stunde vorbei: %+v", got)
	}
	l.note("WARN", "Inventar", "drives nicht gelesen", start)
	if got := l.repeated(start); len(got) != 1 {
		t.Errorf("beim Inventar zählt schon ein Fehler: %+v", got)
	}
}

func TestResolve(t *testing.T) {
	before := log
	t.Cleanup(func() { log = before })
	log = &logger{problems: map[string]*problem{}}
	for range 3 {
		Warn("Verbindung", "Server nicht erreichbar")
		Warn("Update", "Signatur ungültig")
	}
	Resolve("Verbindung")
	if got := Repeated(); len(got) != 1 || got[0].Source != "Update" {
		t.Errorf("nur die Verbindung ist erledigt: %+v", got)
	}
	for range 3 {
		Warn("Checks", "nicht gespeichert")
	}
	Settle()
	if got := Repeated(); len(got) != 1 || got[0].Source != "Update" {
		t.Errorf("nur das gescheiterte Update bleibt: %+v", got)
	}
}
