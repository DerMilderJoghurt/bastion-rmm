package main

import (
	"fmt"
	"image"
	"math"
	"strings"
	"time"
)

// Nachricht an den Benutzer (ab 1.12.0). Der Agent startet dieses Fenster in der Sitzung des Benutzers und merkt sich, was daraus
// wird: angezeigt, mit OK bestätigt oder beantwortet. Hinter „Antworten“ steckt der Chat.

// message ist die Antwort des Agents auf „notice“.
type message struct {
	Quit    bool      `json:"quit"`
	ID      string    `json:"id"`
	Title   string    `json:"title"`
	Text    string    `json:"text"`
	Author  string    `json:"author"`
	Reply   bool      `json:"reply"`
	At      time.Time `json:"at"`
	Left    int       `json:"left"`  // Millisekunden
	Total   int       `json:"total"` // Millisekunden, 0 = bleibt bis OK
	Company string    `json:"company"`
	Color   string    `json:"color"`
	LogoID  string    `json:"logoId"`
}

const messageLines = 11 // passt auch auf kleine, stark vergrößerte Bildschirme

type messenger struct {
	client         *agentClient
	english, light bool
	logo           image.Image
}

func (u *messenger) t(german, english string) string {
	if u.english {
		return english
	}
	return german
}

func (u *messenger) view(m message, left time.Duration) View {
	u = &messenger{english: englishText(m.Text, englishText(m.Title, u.english)), light: u.light, logo: u.logo} // Knöpfe in der Sprache der Nachricht
	l := look(u.light, m.Color)
	at := m.At.Local()
	sent := at.Format("15:04")
	if now := time.Now(); at.Format("2006-01-02") != now.Format("2006-01-02") {
		sent = at.Format(u.t("02.01.2006, 15:04", "2006-01-02, 15:04"))
	}
	note := fmt.Sprintf(u.t("Gesendet um %s", "Sent at %s"), sent)
	if strings.Contains(sent, ",") {
		note = fmt.Sprintf(u.t("Gesendet am %s", "Sent on %s"), sent)
	}
	if m.Author != "" {
		note += " · " + m.Author
	}
	v := View{Icon: "logo", Heading: m.Title, Title: m.Company, Logo: u.logo, Look: &l, Small: true, Text: m.Text, Lines: messageLines, Note: note, Progress: -1,
		Focus:  hitNone, // Wer gerade tippt, soll sie nicht aus Versehen mit der Leertaste bestätigen.
		Cancel: hitNone, Open: true, Buttons: []Button{{u.t("OK", "OK"), true}}}
	if m.Reply {
		v.Buttons = []Button{{u.t("Antworten", "Reply"), false}, {u.t("OK", "OK"), true}}
	}
	if m.Total > 0 {
		v.Progress = min(1, max(0, float64(left.Milliseconds())/float64(m.Total)))
		seconds := max(1, int(math.Ceil(left.Seconds())))
		switch {
		case seconds == 1:
			v.Step = u.t("Schließt sich in 1 Sekunde", "Closes in 1 second")
		case seconds <= 90:
			v.Step = fmt.Sprintf(u.t("Schließt sich in %d Sekunden", "Closes in %d seconds"), seconds)
		default:
			v.Step = fmt.Sprintf(u.t("Schließt sich in %d Minuten", "Closes in %d minutes"), (seconds+59)/60)
		}
	}
	return v
}

func runMessage() int {
	l := deviceLook()
	u := &messenger{client: &agentClient{dial: dialAgent}, english: l.English, light: l.Light}
	for {
		var m message
		if u.client.call("notice", "", &m) != nil {
			return 1
		}
		if m.Quit {
			return 0
		}
		var answer struct {
			Data string `json:"data"`
		}
		u.logo = nil
		if m.LogoID != "" && u.client.call("noticelogo", m.ID, &answer) == nil {
			u.logo = decodeLogo(answer.Data)
		}
		if !u.show(m) {
			return 1
		}
	}
}

// show zeigt eine Nachricht, bis sie erledigt ist. false: Agent oder Bildschirm sind weg. Der Agent zeigt sie dann später noch einmal.
func (u *messenger) show(m message) (ok bool) {
	until := time.Now().Add(time.Duration(m.Left) * time.Millisecond)
	showQuestion(u.view(m, time.Until(until)), func(w *Window) {
		tick := time.NewTicker(time.Second)
		defer tick.Stop()
		for {
			select {
			case button := <-w.clicks:
				switch {
				case button < 0:
					return
				case button == 0 && m.Reply:
					openChat(u.client, "noticereply", m.ID)
					ok = true
				default:
					ok = u.client.act("noticeok", m.ID) == nil
				}
				return
			case <-tick.C:
			}
			var now message
			if u.client.call("notice", "", &now) != nil {
				return
			}
			if now.Quit || now.ID != m.ID { // abgelaufen oder in einer anderen Sitzung schon bestätigt
				ok = true
				return
			}
			if m.Total > 0 {
				w.Show(u.view(m, time.Until(until)))
			}
		}
	})
	return
}
