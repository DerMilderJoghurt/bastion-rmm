//go:build unix

package parts

import (
	"context"
	"encoding/json"
	"errors"
	"testing"
	"time"

	"bastion-agent/feature"
	"bastion-agent/unix/sys"
)

func TestEinzelheitenErsetzen(t *testing.T) {
	got := merge(`{"a":{"x":1},"b":{"x":1},"weg":{"x":1}}`, map[string]string{"b": `{"x":2}`, "neu": "[]", "fremd": "{}", "a": "kaputt{"}, []string{"a", "b", "neu"})
	if got != `{"a":{"x":1},"b":{"x":2},"neu":[]}` || merge("", nil, nil) != "{}" {
		t.Error(got)
	}
}

func TestLuecken(t *testing.T) {
	gap := true
	Area("test.gap", func(ctx context.Context) (any, error) {
		if gap {
			sys.Note(ctx)
		}
		return "x", nil
	})
	collect, _ := feature.FindArea("test.gap")
	missing := func() bool {
		v, err := collect()
		_, is := errors.AsType[feature.Incomplete](err)
		if v != "x" || err != nil && !is {
			t.Error(v, err)
		}
		return is
	}
	for n := range 5 {
		// Nach drei Läufen ist es auf diesem Gerät eben so.
		if missing() != (n < maxGaps) {
			t.Error("Lauf", n)
		}
	}
	gap = false
	missing()
	gap = true
	if !missing() {
		t.Error("zählt nicht neu")
	}
}

func TestLangsames(t *testing.T) {
	runs, gap := 0, false
	SlowArea("test.slow", 6, func(ctx context.Context) (any, error) {
		runs++
		if gap {
			sys.Note(ctx)
		}
		return map[string]int{"a": runs}, nil
	})
	collect, _ := feature.FindArea("test.slow")
	want := func(text string) {
		t.Helper()
		v, _ := collect()
		if got, _ := json.Marshal(v); string(got) != text {
			t.Errorf("%s statt %s", got, text)
		}
	}
	want(`{"a":1}`)
	want(`{"a":1}`)
	Merge("test.slow", map[string]string{"b": "2"}, []string{"a", "b"})
	want(`{"a":1,"b":2}`)
	Forget()
	want(`{"a":2}`)
	// Was Lücken hat, merkt er sich nicht.
	Forget()
	gap = true
	want(`{"a":3}`)
	want(`{"a":4}`)
}

func TestAuftragMitLuecke(t *testing.T) {
	Actions(sys.Actions{"test.list": func(ctx context.Context, r sys.Request) sys.Result {
		sys.Note(ctx)
		return sys.Ok(r.User + r.Args["x"])
	}}, "test.list")
	run, _ := feature.FindAction("test.list")
	if got := run(context.Background(), nil, feature.Request{RequestedBy: "Muster"}); !got.Ok || got.Message != "Muster" || len(got.Partial) != 1 {
		t.Error(got)
	}
}

func TestPutReplacesOneEntry(t *testing.T) {
	slow.Lock()
	slow.known["test.put"] = stored{time.Now(), `{"a":{"x":1},"b":{"x":2}}`}
	slow.Unlock()
	Put("test.put", "a", `{"x":3}`)
	Put("test.put", "b", `kaputt`)
	Put("test.put", "", `{}`)
	Put("test.fehlt", "a", `{}`)
	slow.Lock()
	defer slow.Unlock()
	if got := slow.known["test.put"].text; got != `{"a":{"x":3},"b":{"x":2}}` {
		t.Error(got)
	}
	if _, ok := slow.known["test.fehlt"]; ok {
		t.Error("Bereich ohne Stand darf nicht mit einem einzelnen Eintrag beginnen")
	}
	delete(slow.known, "test.put")
}
