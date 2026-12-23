package main

import (
	"encoding/json"
	"errors"
	"net"
	"slices"
	"strings"
	"testing"
	"time"
)

func chatPanel(t *testing.T) (*Panel, *fakeHost) {
	p, h := samplePanel(t)
	p.state.Sections = append(p.state.Sections, "chat")
	p.open("chat")
	now := time.Now()
	at := func(minutes int) time.Time { return now.Add(time.Duration(minutes-30) * time.Minute) }
	p.showChat(chatView{Provider: "Beispiel IT-Service", CanWrite: true, Online: true, Read: 2, Messages: []chatBubble{
		{ID: 1, Author: "Tina Technik", Text: "Guten Morgen, das Update für die Warenwirtschaft ist fertig. Darf ich den PC um 12 Uhr neu starten?", At: at(-24 * 60)},
		{ID: 2, Mine: true, Author: "Erika Beispiel", Text: "Ja, ab 12 Uhr passt es. 👍", At: at(1)},
		{ID: 3, Auto: true, Text: "Danke, wir melden uns werktags innerhalb einer Stunde.", At: at(2)},
		{ID: 4, Mine: true, Text: "Noch eine Frage: https://beispiel.example/" + strings.Repeat("sehr-lang/", 12), At: at(3)},
	}}, true)
	return p, h
}

func TestChatSection(t *testing.T) {
	p, h := chatPanel(t)
	for _, light := range []bool{false, true} {
		p.light, p.look = light, look(light, p.state.Color)
		p.search["chat"] = ""
		delete(p.inputs, "chat")
		save(t, "chat-"+map[bool]string{true: "hell", false: "dunkel"}[light], p.render(1500, 1050, 1.5))
	}
	if name, provider := p.partner(); name != "Tina Technik" || provider != "Beispiel IT-Service" {
		t.Fatal(name, provider)
	}
	if !p.typing || slices.ContainsFunc(p.hits, func(h hit) bool { return h.id == "chat-send" }) {
		t.Fatal("leer lässt sich nichts senden")
	}
	p.render(1000, 700, 1)
	p.clickOn(t, "chat-2")
	if !strings.HasPrefix(h.copied, "Ja, ab 12 Uhr") {
		t.Fatal(h.copied)
	}
	for _, r := range "Danke" {
		p.typed(r)
	}
	p.render(1000, 700, 1)
	if !slices.ContainsFunc(p.hits, func(h hit) bool { return h.id == "chat-send" }) {
		t.Fatal("Senden fehlt")
	}
	// Ohne Verbindung bleibt der Text stehen, damit er nicht verloren geht.
	p.enter()
	id := p.chat.draft
	for p.chat.sending {
		(<-h.posts)()
	}
	if p.search["chat"] != "Danke" || p.toast == "" {
		t.Fatal(p.search["chat"], p.toast)
	}
	p.enter()
	if p.chat.draft != id {
		t.Fatal("dieselbe Nachricht braucht dieselbe Kennung")
	}
	p.chat.view.CanWrite = false
	p.render(1000, 700, 1)
	save(t, "chat-beendet", p.render(1500, 1050, 1.5))
}

func TestChatScrollsOnlyWhenAtTheEnd(t *testing.T) {
	p, _ := chatPanel(t)
	add := func(id int64) {
		p.showChat(chatView{CanWrite: true, Online: true, Messages: []chatBubble{{ID: id, Author: "Tina Technik", Text: "Zeile\nZeile\nZeile", At: time.Now()}}}, true)
		p.render(1000, 700, 1)
	}
	for id := int64(5); id < 30; id++ {
		add(id)
	}
	end := func() float64 { return p.content - p.view }
	if d := end() - p.scroll["chat"]; d < -1 || d > 1 || end() < 100 {
		t.Fatal("nicht am Ende", p.scroll["chat"], end())
	}
	p.wheel(10)
	p.render(1000, 700, 1)
	before, read := p.scroll["chat"], p.chat.read
	add(30)
	if p.scroll["chat"] != before || p.chat.read != read {
		t.Fatal("Neues schiebt das Gelesene weg oder gilt als gelesen", before, p.scroll["chat"], p.chat.read)
	}
	p.wheel(-1000)
	add(31)
	if d := end() - p.scroll["chat"]; d < -1 || d > 1 || p.chat.read != 31 {
		t.Fatal("wieder unten folgt der Chat", p.scroll["chat"], end(), p.chat.read)
	}
	add(31)
	if n := len(p.chat.list); n != 31 {
		t.Fatal("doppelt", n)
	}
}

func TestChatWindowAlone(t *testing.T) {
	p, _ := chatPanel(t)
	p.mode, p.state.Sections = "chat", []string{"chat"}
	save(t, "chat-fenster", p.render(1500, 1050, 1.5))
	p.render(int(panelMinW), int(panelMinH), 1)
	p.render(1, 1, 1)
}

func TestChatNoticeLooks(t *testing.T) {
	n := &chatToast{light: true, state: chatNotice{ID: 4, Author: "Tina Technik", Provider: "Beispiel IT-Service", Count: 1, Color: "#0d9488",
		Text: "Guten Morgen, das Update für die Warenwirtschaft ist fertig. Darf ich den PC um 12 Uhr neu starten?"}}
	none := Pointer{Hover: hitNone}
	pic := n.draw(none, 2, false)
	if len(pic.Buttons) != 2 || pic.Close.Empty() || pic.Buttons[0].Overlaps(pic.Buttons[1]) || !pic.Buttons[1].In(pic.Image.Bounds()) {
		t.Fatal(pic.Buttons, pic.Close)
	}
	save(t, "chat-meldung", pic.Image)
	n.light, n.state.Count, n.state.Text = false, 3, strings.Repeat("Ein langer Text. ", 40)
	save(t, "chat-meldung-lang", n.draw(none, 2, false).Image)
	if h := n.draw(none, 1, false).Image.Bounds().Dy(); h > 230 {
		t.Fatal("zu hoch", h)
	}
	lock := &chatToast{lock: true, state: chatNotice{Company: "Muster GmbH"}}
	if pic = lock.draw(none, 2, false); len(pic.Buttons) != 0 || !pic.Close.Empty() {
		t.Fatal("auf dem Sperrbildschirm gibt es nichts zu bedienen")
	}
	save(t, "chat-gesperrt", pic.Image)
}

func TestChatRequestCarriesText(t *testing.T) {
	near, far := net.Pipe()
	c := &agentClient{dial: func() (net.Conn, error) { return near, nil }}
	got := make(chan map[string]string, 1)
	go func() {
		var r map[string]string
		_ = json.NewDecoder(far).Decode(&r)
		got <- r
		_, _ = far.Write([]byte(`{"ok":false,"error":"wait"}` + "\n"))
		far.Close()
	}()
	var r actionResult
	if err := c.send("chatsend", "a", "Hallo\nWelt", &r); err != nil || r.OK || r.Error != "wait" {
		t.Fatal(err, r)
	}
	if m := <-got; m["op"] != "chatsend" || m["id"] != "a" || m["text"] != "Hallo\nWelt" {
		t.Fatal(m)
	}
	if errors.Is(c.act("x", ""), nil) {
		t.Fatal("eine geschlossene Verbindung ist ein Fehler")
	}
}

func TestInitials(t *testing.T) {
	for name, want := range map[string]string{"Tina Technik": "TT", "Beispiel IT-Service GmbH": "BI", "ömer": "Ö", "": "", "– x": "X"} {
		if got := initials(name); got != want {
			t.Error(name, got, want)
		}
	}
}
