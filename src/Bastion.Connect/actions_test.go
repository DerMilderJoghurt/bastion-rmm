package main

import (
	"bufio"
	"encoding/json"
	"fmt"
	"image/png"
	"net"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"
)

func sampleActions() []UserAction {
	at := time.Date(2026, 12, 28, 14, 5, 0, 0, time.Local)
	return []UserAction{
		{ID: "a", Label: "Drucker reparieren", Hint: "Startet die Druckerwarteschlange neu. Offene Druckaufträge bleiben erhalten.", State: "done", At: &at},
		{ID: "b", Label: "Neuen Drucker verbinden", Hint: "Der Drucker erscheint nach etwa einer Minute.", State: "ready", Questions: []UserQuestion{
			{Key: "raum", Label: "Raum", Type: "text", Required: true}, {Key: "art", Label: "Welcher Drucker?", Type: "choice", Choices: []string{"Schwarzweiß", "Farbe", "Etiketten"}, Required: true},
			{Key: "standard", Label: "Als Standarddrucker einrichten", Type: "switch", Usual: "ja"}, {Key: "bis", Label: "Nur bis", Type: "date"}}},
		{ID: "c", Label: "Netzlaufwerke neu verbinden", State: "failed", At: &at}, {ID: "d", Label: "Programm freigeben lassen", State: "approval"}}
}

func TestActions(t *testing.T) {
	p, _ := samplePanel(t)
	p.state.Sections = []string{"device", "software", "actions"}
	p.section, p.actions.list, p.actions.loaded = "actions", sampleActions(), true
	asked := make(chan string, 10)
	p.client.dial = func() (net.Conn, error) {
		a, b := net.Pipe()
		go func() {
			in := bufio.NewReader(b)
			for {
				line, err := in.ReadString('\n')
				if err != nil {
					return
				}
				asked <- line
				fmt.Fprintln(b, `{"ok":true,"actions":[]}`)
			}
		}()
		return a, nil
	}
	has := func(id string) bool { return slices.ContainsFunc(p.hits, func(h hit) bool { return h.id == id }) }
	save := func(name string) {
		img := p.render(1590, 1215, 1.5)
		if out := os.Getenv("BASTION_UI_OUT"); out != "" {
			f, _ := os.Create(filepath.Join(out, name))
			_ = png.Encode(f, img)
			f.Close()
		}
	}
	save("actions.png")
	if !has("action-a") || !has("action-b") || !has("action-c") || has("action-d") {
		t.Fatal("falsche Knöpfe", p.hits)
	}
	p.clickOn(t, "action-b")
	save("actions-offen.png")
	p.clickOn(t, "action-go")
	if p.actions.wrong == "" || p.actions.open != "b" {
		t.Fatal("ohne Raum darf es nicht losgehen")
	}
	p.render(1590, 1215, 1.5)
	p.clickOn(t, "action-field-raum")
	for _, r := range "Büro $1" {
		p.typed(r)
	}
	p.render(1590, 1215, 1.5)
	p.clickOn(t, "action-go")
	if !strings.HasPrefix(p.actions.wrong, "In Textfeldern") {
		t.Fatal("Sonderzeichen müssen auffallen: ", p.actions.wrong)
	}
	p.focusSearch()
	for _, r := range "Büro 1" {
		p.typed(r)
	}
	p.render(1590, 1215, 1.5)
	p.clickOn(t, "action-field-bis")
	for _, r := range "3.1.2027" {
		p.typed(r)
	}
	p.light, p.look = true, look(true, "")
	save("actions-hell.png")
	p.clickOn(t, "action-choice-art-1")
	p.clickOn(t, "action-choice-standard-1")
	p.render(1590, 1215, 1.5)
	p.clickOn(t, "action-go")
	var line string
	select {
	case line = <-asked:
	case <-time.After(5 * time.Second):
		t.Fatal("nichts gesendet")
	}
	var r struct{ Op, ID, Text string }
	answers := map[string]string{}
	if json.Unmarshal([]byte(line), &r) != nil || json.Unmarshal([]byte(r.Text), &answers) != nil {
		t.Fatal(line)
	}
	if r.Op != "actionstart" || r.ID != "b" || answers["raum"] != "Büro 1" || answers["art"] != "Farbe" || answers["standard"] != "nein" || answers["bis"] != "2027-01-03" {
		t.Fatal(line)
	}
	if p.actions.open != "" || len(p.search) != 0 && p.search[actionPrefix+"raum"] != "" {
		t.Fatal("die Antworten müssen weg sein")
	}
}
