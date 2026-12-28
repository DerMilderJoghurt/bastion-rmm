//go:build linux

package srv

import (
	"os"
	"strings"

	"bastion-agent/unix/sys"
)

// remember schreibt einen Wert in die eigene Datei von Bastion. Andere Dateien der Konfiguration bleiben unberührt.
func remember(path, name, value string) error {
	lines := []string{"# Von Bastion angelegt. Diese Werte gewinnen gegen die übrigen Dateien.", "[mysqld]"}
	done := false
	if text := sys.File(path); text != "" {
		lines = strings.Split(strings.TrimRight(text, "\n"), "\n")
	}
	for i, l := range lines {
		if k, _, ok := strings.Cut(l, "="); ok && strings.TrimSpace(k) == name {
			lines[i], done = name+" = "+value, true
		}
	}
	if !done {
		lines = append(lines, name+" = "+value)
	}
	if err := os.WriteFile(path+".neu", []byte(strings.Join(lines, "\n")+"\n"), 0o644); err != nil {
		return err
	}
	return os.Rename(path+".neu", path)
}
