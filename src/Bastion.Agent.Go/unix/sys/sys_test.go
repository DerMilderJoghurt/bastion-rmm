//go:build unix

package sys

import (
	"context"
	"strings"
	"testing"
	"time"
)

func TestAusgabe(t *testing.T) {
	o := NewOutput(200)
	for _, part := range []string{"Start\r\n(Lese ... 5%\r", "(Lese ... 60%\r", "(Lese ... fertig)\nEnde"} {
		o.Add(part)
	}
	o.Line("[ende] Exit-Code 0")
	if got := o.String(); got != "Start\n(Lese ... fertig)\nEnde\n[ende] Exit-Code 0\n" {
		t.Errorf("%q", got)
	}
	o = NewOutput(10)
	o.Add("0123456789abc")
	if o.String() != "3456789abc" {
		t.Error(o.String())
	}
	o.Clear()
	o.Add("\x1b[32mok\x1b[0m\n-\n\\\nx")
	if o.String() != "ok\nx" {
		t.Errorf("%q", o.String())
	}
}

func TestProgramme(t *testing.T) {
	ctx := context.Background()
	o := NewOutput(1000)
	code, out := Command{File: "/bin/sh", Args: []string{"-c", "echo eins; echo zwei >&2; exit 3"}, Timeout: 20 * time.Second}.Stream(ctx, o.Add)
	if code != 3 || len(out) != 10 || o.String() != out {
		t.Errorf("%d %q %q", code, out, o)
	}
	begun := time.Now()
	if code, out = Run(ctx, 300*time.Millisecond, "/bin/sh", "-c", "sleep 30 & sleep 30"); code != -1 || out != Timeout || time.Since(begun) > 4*time.Second {
		t.Errorf("%d %q nach %v", code, out, time.Since(begun))
	}
	if code, _ = Run(ctx, time.Second, "/gibt/es/nicht"); code != -1 {
		t.Error(code)
	}
	if _, out = (Command{File: "/usr/bin/printf", Args: []string{`a\000b\377`}}).Run(ctx); out != "ab\uFFFD" {
		t.Errorf("%q", out)
	}
	if _, out = (Command{File: "/bin/cat", Stdin: "geheim"}).Run(ctx); out != "geheim" {
		t.Error(out)
	}
}

func TestLuecken(t *testing.T) {
	outer, any := Watch(context.Background())
	inner, here := Watch(outer)
	Note(context.Background())
	if any() || here() {
		t.Error("fremde Lücke")
	}
	Read(inner, time.Second, "/bin/false")
	if !any() || !here() {
		t.Error("Lücke fehlt")
	}
	_, other := Watch(outer)
	if other() {
		t.Error("Lücke des Nachbarn")
	}
}

func TestTexte(t *testing.T) {
	if Single(" a\tb\n") != "a b" || UserText("a\x00\tb\nc", 3) != "ab" || Short(strings.Repeat("ä", 5), 3) != "äää …" {
		t.Error(Single(" a\tb\n"), UserText("a\x00\tb\nc", 3), Short(strings.Repeat("ä", 5), 3))
	}
}
