package main

import (
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
)

func init() { setSpeech(false) } // egal, in welcher Sprache der Rechner läuft

func TestSpeech(t *testing.T) {
	if got := removeView(); got.Heading != "Bastion Connect entfernen?" || got.Buttons[1].Label != "Entfernen" {
		t.Error("Deutsch bleibt, wie es ist:", got.Heading, got.Buttons)
	}
	setSpeech(true)
	defer setSpeech(false)
	for german, want := range map[string]string{
		"Bastion Connect wird installiert":                           "Installing Bastion Connect",
		"VPN zum Gerät, seit 09:15":                                  "VPN to the device, since 09:15",
		"SRV-01 ist unter 198.18.3.7 erreichbar.":                    "SRV-01 can be reached at 198.18.3.7.",
		"192.0.2.0/24 hier als 198.18.4.0/24":                        "192.0.2.0/24 here as 198.18.4.0/24",
		"Bastion ist nicht erreichbar: Das Ziel antwortet nicht.":    "Bastion cannot be reached: The target is not responding.",
		"RDP ist auf dem Gerät nicht erreichbar (Port 3389): Nichts": "RDP cannot be reached on the device (port 3389): Nichts",
		"Etwas ganz anderes":                                         "Etwas ganz anderes",
	} {
		if got := tr(german); got != want {
			t.Errorf("%s: %s, erwartet %s", german, got, want)
		}
	}
	v := Question{User: "Erlauben", Label: "VPN ins Agent-Netzwerk", Device: "Fertig"}.view()
	if v.Buttons[0].Label != "Don't allow" || v.Rows[0].Label != "User" || v.Rows[1].Value != "VPN into the agent network" || v.Rows[0].Value != "Erlauben" || v.Rows[2].Value != "Fertig" {
		t.Error("Namen bleiben, der Rest ist Englisch:", v.Buttons, v.Rows)
	}
	if v := (Question{Kind: ownQuestion, User: "Erlauben", Device: "Fertig", Account: "Gerät"}).view(); v.Heading != "Make this one of Erlauben's computers?" || v.Rows[1] != (Row{"This computer", "Fertig"}) || v.Rows[2] != (Row{"Account", "Gerät"}) {
		t.Error(v.Heading, v.Rows)
	}
	if v := startView(Server{URL: "https://rmm.example"}, "0.9.0"); v.Heading != "Update Bastion Connect" || v.Rows[1].Value != version+", currently 0.9.0" {
		t.Error(v.Heading, v.Rows)
	}
	if got := tr(trayTip(make([]OpenVPN, 3))); got != "Bastion VPN: 3 connections" {
		t.Error(got)
	}
}

// Jeder Fehler, den Bastion Connect selbst formuliert, hat eine englische Fassung.
func TestSpeechCoversErrors(t *testing.T) {
	files, _ := filepath.Glob("*.go")
	find := regexp.MustCompile(`(?:errors\.New|fmt\.Errorf|\btr|progress\([.\d]+, |, [.\d]+, )\(?"((?:[^"\\]|\\.)*)"(\+| \+)?`)
	verbs := regexp.MustCompile(`%[dvw]`)
	internal := map[string]bool{"läuft selbstständig weiter": true, "Antwort passt nicht": true, "kein DNS-Server": true, "Unbekanntes Werkzeug.": true, "panel": true, "closed": true, "Bastion VPN": true}
	for _, file := range files {
		if strings.HasSuffix(file, "_test.go") || file == "speech.go" {
			continue
		}
		source, _ := os.ReadFile(file)
		for _, m := range find.FindAllStringSubmatch(string(source), -1) {
			text := verbs.ReplaceAllString(m[1], "%s")
			if m[2] != "" || internal[text] || !regexp.MustCompile(`[a-zäöüß]{3} |[äöüß]|\.$`).MatchString(text) {
				continue // zusammengesetzt oder nur im Programm
			}
			if _, same := english[m[1]]; !same && toEnglish(m[1]) == m[1] {
				t.Errorf("%s: kein Englisch für „%s“", file, text)
			}
		}
	}
	for german, e := range connectEnglish {
		if strings.Count(german, "%s") != strings.Count(e, "%s") {
			t.Errorf("Plätze passen nicht: %s", german)
		}
	}
}
