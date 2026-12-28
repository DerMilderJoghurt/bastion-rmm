package main

import (
	"encoding/json"
	"os"
	"path/filepath"
)

// panelLook ist, was der Benutzer im Agent-Fenster umgeschaltet hat.
type panelLook struct{ English, Light bool }

func lookPath() string {
	dir, err := os.UserConfigDir()
	if err != nil {
		return ""
	}
	return filepath.Join(dir, "Bastion", "agent-window.json")
}

// lookChoice ist die gespeicherte Auswahl. Was der Benutzer nie umgeschaltet hat, fehlt (ab 1.20.1) und richtet sich weiter nach dem
// System: Wer nur dunkel wählt, legt damit nicht die Sprache fest.
type lookChoice struct {
	English *bool `json:"english,omitempty"`
	Light   *bool `json:"light,omitempty"`
}

func savedLook() (c lookChoice) {
	if data, err := os.ReadFile(lookPath()); err != nil || json.Unmarshal(data, &c) != nil {
		return lookChoice{}
	}
	return c
}

// deviceLook richtet sich nach dem System, bis der Benutzer selbst umschaltet.
func deviceLook() panelLook { return systemLook().chosen() }

func (l panelLook) chosen() panelLook {
	c := savedLook()
	if c.English != nil {
		l.English = *c.English
	}
	if c.Light != nil {
		l.Light = *c.Light
	}
	return l
}

func (l panelLook) save() {
	setSpeech(l.English)
	l.keep(systemLook())
}

// keep merkt sich, was von der bisherigen Anzeige abweicht.
func (l panelLook) keep(system panelLook) {
	c, before := savedLook(), system.chosen()
	if l.English != before.English {
		c.English = &l.English
	}
	if l.Light != before.Light {
		c.Light = &l.Light
	}
	saveSetting(lookPath(), c)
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
