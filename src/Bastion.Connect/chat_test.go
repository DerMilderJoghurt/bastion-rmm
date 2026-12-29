package main

import (
	"bufio"
	"bytes"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"image"
	"image/color"
	"io"
	"math"
	"net"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"
	"unicode/utf16"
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

func fileAgent(t *testing.T, content []byte) (*agentClient, chan []byte) {
	t.Helper()
	sent := make(chan []byte, 8)
	return &agentClient{dial: func() (net.Conn, error) {
		near, far := net.Pipe()
		go func() {
			defer far.Close()
			in := bufio.NewReader(far)
			for {
				line, err := in.ReadBytes('\n')
				if err != nil {
					return
				}
				var r map[string]any
				_ = json.Unmarshal(line, &r)
				if r["op"] == "chat" {
					_, _ = far.Write([]byte(`{"canWrite":true,"fileMb":1,"messages":[]}` + "\n"))
					continue
				}
				switch r["op"] {
				case "chatfile":
					_, _ = far.Write([]byte(`{"ok":true}` + "\n"))
					data := make([]byte, int(r["size"].(float64)))
					_, _ = io.ReadFull(in, data)
					sent <- data
					_, _ = far.Write([]byte(`{"ok":true}` + "\n"))
				case "chatget":
					_, _ = fmt.Fprintf(far, `{"ok":true,"size":%d}`+"\n", len(content))
					_, _ = far.Write(content)
				default:
					_, _ = far.Write([]byte(`{"ok":true}` + "\n"))
				}
			}
		}()
		return near, nil
	}}, sent
}

func (p *Panel) until(t *testing.T, h *fakeHost, done func() bool) {
	t.Helper()
	for end := time.After(5 * time.Second); !done(); {
		select {
		case f := <-h.posts:
			f()
		case <-end:
			t.Fatal("dauert zu lange")
		}
	}
}

func testPicture(w, h int) []byte {
	img := image.NewRGBA(image.Rect(0, 0, w, h))
	for y := range h {
		for x := range w {
			img.Set(x, y, color.RGBA{uint8(40 + x*180/w), uint8(90 + y*120/h), 150, 255})
		}
	}
	return encodePNG(img)
}

func TestChatFiles(t *testing.T) {
	p, h := chatPanel(t)
	folder := t.TempDir()
	p.downloads = func() string { return folder }
	picture := testPicture(900, 500)
	client, sent := fileAgent(t, picture)
	p.client = client
	p.chat.view.FileMB = 1
	p.showChat(chatView{CanWrite: true, Online: true, FileMB: 1, Typing: []string{"Tina Technik"}, Messages: []chatBubble{
		{ID: 5, Author: "Tina Technik", Text: "Anleitung.pdf", At: time.Now(), File: &chatFile{ID: "a", Name: "Anleitung zum Einrichten.pdf", Size: 1_400_000}},
		{ID: 6, Mine: true, Text: "Fehler.png", At: time.Now(), File: &chatFile{ID: "b", Name: "../Fehler.png", Size: 5000, Image: true}},
	}}, true)
	p.render(1500, 1050, 1.5)
	p.until(t, h, func() bool { return p.chat.pictures["b"].img != nil })
	// Anhängen: aus der Zwischenablage, als Datei, zu groß.
	h.picture = picture
	p.typing = true
	p.shortcut('v', false)
	big, small := filepath.Join(folder, "gross.bin"), filepath.Join(folder, "Notiz.txt")
	_ = os.WriteFile(big, make([]byte, 1<<20+1), 0o600)
	_ = os.WriteFile(small, []byte("Hallo"), 0o600)
	h.files = []string{big, small, folder}
	p.render(1500, 1050, 1.5)
	p.clickOn(t, "chat-attach")
	if len(p.chat.attached) != 2 || p.toast == "" {
		t.Fatal(len(p.chat.attached), p.toast)
	}
	p.until(t, h, func() bool { return p.chat.attached[0].small != nil })
	p.toast = ""
	save(t, "chat-dateien", p.render(1500, 1050, 1.5))
	p.enter()
	p.until(t, h, func() bool { return len(p.chat.attached) == 0 && !p.chat.sending })
	if first, second := <-sent, <-sent; !bytes.Equal(first, picture) || string(second) != "Hallo" {
		t.Fatal("Inhalt verfälscht")
	}
	// Speichern überschreibt nichts und bleibt im Ordner.
	for range 2 {
		p.saveFile(*p.chat.list[len(p.chat.list)-1].File)
		p.until(t, h, func() bool { return p.chat.saved["b"] != "" && !p.chat.loading["b"] })
		if path := p.chat.saved["b"]; filepath.Dir(path) != folder {
			t.Fatal(path)
		} else if data, _ := os.ReadFile(path); !bytes.Equal(data, picture) {
			t.Fatal("Inhalt verfälscht")
		}
		delete(p.chat.saved, "b")
	}
	if found, _ := filepath.Glob(filepath.Join(folder, "*Fehler*.png")); len(found) != 2 {
		t.Fatal(found)
	}
	p.render(1500, 1050, 1.5)
	p.clickOn(t, "chat-6")
	p.until(t, h, func() bool { return p.viewer != nil && p.viewer.img != nil && p.viewer.img.Bounds().Dx() > 800 })
	save(t, "chat-bild-gross", p.render(1500, 1050, 1.5))
	if !p.escape() || p.viewer != nil {
		t.Fatal("Esc schließt das Bild")
	}
}

func TestSafeName(t *testing.T) {
	for in, want := range map[string]string{`..\..\boot.ini`: "_.._boot.ini", "a/b.txt": "a_b.txt", "": "Datei", "...": "Datei", "Rechnung\u202egpj.exe": "Rechnung_gpj.exe"} {
		if got := safeName(in); got != want {
			t.Errorf("%q: %q statt %q", in, got, want)
		}
	}
}

func TestClipboardImage(t *testing.T) {
	d := make([]byte, 40+12+2*2*4)
	binary.LittleEndian.PutUint32(d, 40)
	binary.LittleEndian.PutUint32(d[4:], 2)
	binary.LittleEndian.PutUint32(d[8:], 2)
	binary.LittleEndian.PutUint16(d[14:], 32)
	binary.LittleEndian.PutUint32(d[16:], 3)
	for i, mask := range []uint32{0xff0000, 0xff00, 0xff} {
		binary.LittleEndian.PutUint32(d[40+4*i:], mask)
	}
	copy(d[52:], []byte{1, 2, 3, 0}) // unten links
	img := decodeDIB(d)
	if img == nil || img.At(0, 1) != (color.NRGBA{3, 2, 1, 255}) {
		t.Fatal(img)
	}
	for n := range len(d) {
		decodeDIB(d[:n])
	}
	if got := pickedFiles(utf16.Encode([]rune("C:\\Daten\x00a.txt\x00b.txt\x00\x00"))); len(got) != 2 || !strings.HasSuffix(got[1], "b.txt") {
		t.Fatal(got)
	}
	if got := pickedFiles(utf16.Encode([]rune("C:\\Daten\\a.txt\x00\x00"))); len(got) != 1 {
		t.Fatal(got)
	}
}

func TestNoticeOpensChatSection(t *testing.T) {
	p, h := chatPanel(t)
	p.section = "device"
	near, far := net.Pipe()
	p.client = &agentClient{dial: func() (net.Conn, error) { return near, nil }}
	go func() {
		in := bufio.NewReader(far)
		for {
			if _, err := in.ReadBytes('\n'); err != nil {
				return
			}
			state := strings.Replace(sampleState, `"vpn"]`, `"vpn","chat"]`, 1)
			_, _ = far.Write([]byte(strings.ReplaceAll(state, "\n", "") + "\n"))
		}
	}()
	go p.answerNotice()
	p.until(t, h, func() bool { return h.raised && p.section == "chat" && p.wish == "" })
}

func TestWindowStartsWithDevice(t *testing.T) {
	p, _ := chatPanel(t)
	p.mode, p.section, p.search["chat"] = "", "chat", "angefangen"
	p.state.Sections = []string{"hardware", "device", "chat"}
	p.vpns = []OpenVPN{{}} // auch mit offenem VPN
	if got := p.firstSection(); got != "device" {
		t.Fatal(got)
	}
	p.open(p.firstSection())
	if p.section != "device" || p.search["chat"] != "angefangen" {
		t.Fatal(p.section, p.search["chat"])
	}
	p.state.Sections = []string{"hardware", "chat"} // „Ihr Gerät“ ist ausgeschaltet
	if got := p.firstSection(); got != "hardware" {
		t.Fatal(got)
	}
	if p.wish = "chat"; p.firstSection() != "chat" {
		t.Fatal("Eine Meldung öffnet den Chat")
	}
	p.wish, p.mode, p.section = "", "chat", "chat"
	if p.firstSection() != "chat" {
		t.Fatal("Das Fenster nur mit dem Chat bleibt beim Chat")
	}
}

// Gelöscht: Auch das schon Gezeigte verschwindet, ein älterer Agent (Start 0) ändert nichts.
func TestDeletedChat(t *testing.T) {
	p, _ := samplePanel(t)
	p.showChat(chatView{Start: 4, Messages: []chatBubble{{ID: 4, Text: "Alt"}, {ID: 5, Text: "Alt"}}}, false)
	if p.showChat(chatView{}, false); len(p.chat.list) != 2 {
		t.Fatal(p.chat.list)
	}
	if p.showChat(chatView{Start: math.MaxInt64}, false); len(p.chat.list) != 0 {
		t.Fatal(p.chat.list)
	}
	p.showChat(chatView{Start: 4, Messages: []chatBubble{{ID: 4}}}, false)
	if p.showChat(chatView{Start: 9, Messages: []chatBubble{{ID: 9, Text: "Neu"}}}, false); len(p.chat.list) != 1 || p.chat.list[0].Text != "Neu" {
		t.Fatal(p.chat.list)
	}
}
