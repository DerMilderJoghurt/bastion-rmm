//go:build linux || darwin

package areas

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// Der Server verwirft Bereiche, deren Kennung er nicht kennt, ohne etwas zu melden.
func TestServerKnowsEveryArea(t *testing.T) {
	var source strings.Builder
	files, _ := filepath.Glob("../../../Bastion.Shared/Contracts/*.cs")
	if len(files) == 0 {
		t.Skip("ohne den Quelltext des Servers nicht prüfbar")
	}
	for _, name := range files {
		text, err := os.ReadFile(name)
		if err != nil {
			t.Fatal(err)
		}
		source.Write(text)
	}
	for kind := range known {
		if !strings.Contains(source.String(), `"`+kind+`"`) {
			t.Errorf("der Server kennt %s nicht", kind)
		}
	}
}
