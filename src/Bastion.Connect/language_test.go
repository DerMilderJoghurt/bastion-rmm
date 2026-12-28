package main

import (
	"errors"
	"os"
	"path/filepath"
	"testing"
)

func TestEnglishText(t *testing.T) {
	for text, want := range map[string]bool{
		"Wir haben Ihre Anfrage als erledigt markiert. Ist noch etwas offen, melden Sie sich einfach wieder.": false,
		"We have marked your request as done. If something is still open, simply write to us again.":          true,
		"Danke für Ihre Nachricht. Wir melden uns so schnell wie möglich.":                                    false,
		"Bitte neu starten": false, "Please restart your computer": true, "Hallo": false, "Hello": true, "Geht wieder?": false,
		"Hi Jörg, the printer is working again.":                       true,
		"Bitte auf „Restart now“ klicken, dann ist das Update fertig.": false,
	} {
		for _, device := range []bool{false, true} {
			if englishText(text, device) != want {
				t.Error(text, device)
			}
		}
	}
	for _, text := range []string{"", "OK", "12345", "Outlook 365", "👍", "was so in will"} { // sagt nichts, dann gilt das Gerät
		if englishText(text, false) || !englishText(text, true) {
			t.Error(text)
		}
	}
}

// Text und Knöpfe stehen in derselben Sprache, egal worauf das Agent-Fenster steht.
func TestButtonsFollowText(t *testing.T) {
	german, foreign := "Der Server ist gleich wieder da.", "The server is back in a moment."
	for _, device := range []bool{false, true} {
		u := &messenger{english: device}
		if v := u.view(message{Title: "Info", Text: german, Reply: true}, 0); v.Buttons[0].Label != "Antworten" {
			t.Error(device, v.Buttons)
		}
		if v := u.view(message{Title: "Info", Text: foreign, Reply: true}, 0); v.Buttons[0].Label != "Reply" {
			t.Error(device, v.Buttons)
		}
		n := &chatToast{english: device, state: chatNotice{Text: german}}
		if n.t("Später", "Later") != "Später" {
			t.Error("Chat deutsch", device)
		}
		if n.state.Text = foreign; n.t("Später", "Later") != "Later" {
			t.Error("Chat englisch", device)
		}
		n.lock = true // ohne den Text: Dort zählt das Gerät
		if (n.t("de", "en") == "en") != device {
			t.Error("gesperrt", device)
		}
	}
}

// Wer nur hell und dunkel umschaltet, legt damit nicht die Sprache fest und umgekehrt.
func TestLookKeepsOnlyChoices(t *testing.T) {
	dir := t.TempDir()
	for _, name := range []string{"XDG_CONFIG_HOME", "HOME", "AppData"} {
		t.Setenv(name, dir)
	}
	system := panelLook{English: true}
	if l := system.chosen(); l != system {
		t.Fatal("ohne Auswahl", l)
	}
	panelLook{English: true, Light: true}.keep(system)
	if l := (panelLook{}).chosen(); l != (panelLook{Light: true}) {
		t.Fatal("nur hell gewählt", l)
	}
	panelLook{Light: true}.keep(system)
	if l := (panelLook{English: true}).chosen(); l != (panelLook{Light: true}) {
		t.Fatal("dazu Deutsch gewählt", l)
	}
	// Einstellungen bis 1.20.0 enthalten immer beides und gelten weiter.
	if err := os.MkdirAll(filepath.Dir(lookPath()), 0o700); err != nil {
		t.Fatal(err)
	}
	_ = os.WriteFile(lookPath(), []byte(`{"english":true,"light":false}`), 0o600)
	if l := (panelLook{Light: true}).chosen(); l != (panelLook{English: true}) {
		t.Fatal("alte Datei", l)
	}
}

// Meldungen des Servers im Kiosk folgen der Sprache des Fensters. Unbekanntes von einem neueren Server bleibt stehen.
func TestKioskMessages(t *testing.T) {
	p := &Panel{english: true}
	if p.t("Es fehlen Rechte.") != "Permissions are missing." || p.t("Etwas ganz Neues.") != "Etwas ganz Neues." {
		t.Error(p.t("Es fehlen Rechte."))
	}
	if err := errors.New("Das waren gerade sehr viele Aufträge. Bitte versuchen Sie es später noch einmal."); p.actionError(err) == err.Error() {
		t.Error("Auftrag nicht übersetzt")
	}
	if p.english = false; p.t("Es fehlen Rechte.") != "Es fehlen Rechte." {
		t.Error("deutsch")
	}
}
