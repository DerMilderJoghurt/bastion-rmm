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
	setSpeech(l.English)
	saveSetting(lookPath(), l)
}

func saveSetting(path string, value any) {
	if path == "" || os.MkdirAll(filepath.Dir(path), 0o700) != nil {
		return
	}
	data, _ := json.Marshal(value)
	_ = os.WriteFile(path, data, 0o600)
}

// searchOrder ist die Reihenfolge der Treffer in der Dateisuche. Sie hat eine eigene Datei: Solange agent-window.json fehlt,
// richten sich Sprache und Farben nach dem System.
type searchOrder struct {
	By   string `json:"by"` // name, folder, size, date oder leer = wie gefunden
	Down bool   `json:"down"`
}

func orderPath() string {
	if path := lookPath(); path != "" {
		return filepath.Join(filepath.Dir(path), "agent-window-search.json")
	}
	return ""
}

func savedOrder() (o searchOrder) {
	if data, err := os.ReadFile(orderPath()); err == nil {
		_ = json.Unmarshal(data, &o)
	}
	return o
}
