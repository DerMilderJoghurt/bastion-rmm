//go:build unix

package basics

import (
	"context"
	"encoding/json"
	"path/filepath"
	"testing"

	"bastion-agent/unix/sys"
)

func TestPathFacts(t *testing.T) {
	dir := t.TempDir()
	missing := filepath.Join(dir, "fehlt")
	items, _ := json.Marshal([]string{"file|" + dir, "file|" + missing, `file|c:\windows`, `registry|hklm\software`})
	r := pathFacts(context.Background(), sys.Request{Args: map[string]string{"items": string(items)}})
	if !r.Ok || r.Output == nil {
		t.Fatalf("abgelehnt: %+v", r)
	}
	var got map[string]pathFact
	if err := json.Unmarshal([]byte(*r.Output), &got); err != nil {
		t.Fatal(err)
	}
	for item, want := range map[string]bool{"file|" + dir: true, "file|" + missing: false, `file|c:\windows`: false, `registry|hklm\software`: false} {
		if f := got[item]; f.Yes == nil || *f.Yes != want {
			t.Errorf("%s: %+v", item, f)
		}
	}
	if r := pathFacts(context.Background(), sys.Request{Args: map[string]string{"items": "x"}}); r.Ok {
		t.Error("kaputte Liste angenommen")
	}
}
