//go:build unix

package basics

import (
	"context"
	"encoding/json"
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"strings"

	"bastion-agent/unix/sys"
)

// maxPaths begrenzt die Pfade je Auftrag, wie PathFactDto.Max.
const maxPaths = 100

type pathFact struct {
	Yes     *bool   `json:"yes"`
	Problem *string `json:"problem,omitempty"`
}

// pathFacts sieht für Bedingungen nach, ob es genau genannte Dateien und Ordner gibt. Inhalte meldet es nie, eine Registrierung gibt es hier nicht.
func pathFacts(_ context.Context, r sys.Request) sys.Result {
	var items []string
	if err := json.Unmarshal([]byte(r.Args["items"]), &items); err != nil {
		return sys.Fail("Die Liste der Pfade ist nicht lesbar.")
	}
	result := map[string]pathFact{}
	for i, item := range items {
		if i == maxPaths {
			break
		}
		result[item] = lookUp(item)
	}
	data, err := json.Marshal(result)
	if err != nil {
		return sys.Fail("Das Ergebnis ist nicht lesbar.")
	}
	text := string(data)
	return sys.Result{Ok: true, Output: &text}
}

func lookUp(item string) pathFact {
	yes, no := true, false
	path, ok := strings.CutPrefix(item, "file|")
	if !ok || !filepath.IsAbs(path) {
		// Ein Pfad mit Laufwerk oder ein Schlüssel meint Windows.
		return pathFact{Yes: &no}
	}
	_, err := os.Stat(path)
	switch {
	case err == nil:
		return pathFact{Yes: &yes}
	case errors.Is(err, fs.ErrNotExist):
		return pathFact{Yes: &no}
	}
	why := err.Error()
	return pathFact{Problem: &why}
}
