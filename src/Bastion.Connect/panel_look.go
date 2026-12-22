package main

import (
	"encoding/json"
	"os"
	"path/filepath"
)

// panelLook ist, was der Benutzer im Agent-Fenster umgeschaltet hat.
type panelLook struct {
	English bool `json:"english"`
	Light   bool `json:"light"`
}

func lookPath() string {
	dir, err := os.UserConfigDir()
	if err != nil {
		return ""
	}
	return filepath.Join(dir, "Bastion", "agent-window.json")
}

func savedLook() (l panelLook, ok bool) {
	data, err := os.ReadFile(lookPath())
	return l, err == nil && json.Unmarshal(data, &l) == nil
}

func (l panelLook) save() {
	path := lookPath()
	if path == "" || os.MkdirAll(filepath.Dir(path), 0o700) != nil {
		return
	}
	data, _ := json.Marshal(l)
	_ = os.WriteFile(path, data, 0o600)
}
