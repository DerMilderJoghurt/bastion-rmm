package main

import (
	"fmt"
	"image"
	"math"
	"time"
)

// Neustart nach Updates (ab 1.18.0). Der Agent startet dieses Fenster in der Sitzung des Benutzers, zählt mit, wie oft er schon
// verschoben hat, und startet das Gerät neu. Hier wird nur angezeigt und geantwortet.

// restartState ist die Antwort des Agents auf „restart“.
type restartState struct {
	Quit bool   `json:"quit"`
	ID   string `json:"id"`
	// More: so oft fragt der Agent danach noch. Nach der letzten Frage startet das Gerät mit einer Vorwarnung von selbst neu.
	More  int `json:"more"`
	Every int `json:"every"` // Minuten bis zur nächsten Frage
	Asks  int `json:"asks"`  // so oft darf der Benutzer insgesamt verschieben
	// End: dann startet das Gerät spätestens von selbst neu, Millisekunden seit 1970.
	End int64 `json:"end"`
	// Next: bis dahin reicht das Verschieben, gezählt ab dem Erscheinen der Frage. 0 bei Agents vor 0.95.1.
	Next int64 `json:"next"`
	// Due: Verschieben geht nicht mehr, das Gerät startet nach Ablauf der Zeit neu.
	Due bool `json:"due"`
	// ForJob: kommt von einem Job und nicht nach Updates. Off: herunterfahren statt neu starten. Beides ab Agent 0.97.0.
	ForJob  bool   `json:"forJob"`
	Off     bool   `json:"off"`
	Left    int    `json:"left"`  // Millisekunden
	Total   int    `json:"total"` // Millisekunden
	Company string `json:"company"`
	Color   string `json:"color"`
	LogoID  string `json:"logoId"`
}

type restarter struct {
	client         *agentClient
	english, light bool
	logo           image.Image
	now            func() time.Time
}

func (u *restarter) t(german, english string) string {
	if u.english {
		return english
	}
	return german
}

// span nennt eine Dauer so, wie sie im Satz steht: „15 Minuten“, „1 Stunde“, „4 Stunden“.
func (u *restarter) span(minutes int) string {
	switch {
	case minutes == 1:
		return u.t("1 Minute", "1 minute")
	case minutes == 60:
		return u.t("1 Stunde", "1 hour")
	case minutes > 60 && minutes%60 == 0:
		return fmt.Sprintf(u.t("%d Stunden", "%d hours"), minutes/60)
	}
	return fmt.Sprintf(u.t("%d Minuten", "%d minutes"), minutes)
}

// at nennt die Uhrzeit des Neustarts so, wie sie im Satz steht, an einem anderen Tag mit Datum.
func (u *restarter) at(when, now time.Time) string {
	if when.YearDay() == now.YearDay() && when.Year() == now.Year() {
		return when.Format(u.t("um 15:04 Uhr", "at 15:04"))
	}
	return when.Format(u.t("am 02.01. um 15:04 Uhr", "on 2 January at 15:04"))
}

// postpone beschriftet den Knopf. Wer spät antwortet, gewinnt weniger als die ganze Verzögerung, deshalb steht dort die Uhrzeit.
func (u *restarter) postpone(s restartState) string {
	if s.Next == 0 {
		return fmt.Sprintf(u.t("Um %s verschieben", "Postpone by %s"), u.span(s.Every))
	}
	// Es sind höchstens acht Stunden, ein Datum braucht es auch nach Mitternacht nicht.
	return time.UnixMilli(s.Next).Format(u.t("Bis 15:04 Uhr verschieben", "Postpone until 15:04"))
}

func (u *restarter) remaining(left time.Duration) string {
	seconds := max(1, int(math.Ceil(left.Seconds())))
	switch {
	case seconds == 1:
		return u.t("1 Sekunde", "1 second")
	case seconds <= 90:
		return fmt.Sprintf(u.t("%d Sekunden", "%d seconds"), seconds)
	}
	return u.span((seconds + 59) / 60)
}

func (u *restarter) view(s restartState, left time.Duration) View {
	l := look(u.light, s.Color)
	v := View{Icon: "logo", Title: s.Company, Logo: u.logo, Look: &l, Small: true,
		Progress: min(1, max(0, float64(left.Milliseconds())/float64(max(1, s.Total)))),
		Focus:    hitNone, // Wer gerade tippt, soll das Gerät nicht aus Versehen neu starten.
		Cancel:   hitNone, Open: true}
	at := u.at(time.UnixMilli(s.End), u.now())
	now := u.t("Jetzt neu starten", "Restart now")
	if s.Off {
		now = u.t("Jetzt herunterfahren", "Shut down now")
	}
	if s.ForJob {
		u.job(&v, s, left, at, now)
		return v
	}
	if s.Due {
		v.Heading = u.t("Ihr Computer startet bald neu", "Your computer will restart soon")
		if left <= time.Minute {
			v.Heading = u.t("Ihr Computer startet gleich neu", "Your computer is about to restart")
		}
		v.Text = fmt.Sprintf(u.t("Updates wurden installiert und benötigen einen Neustart. Ihr Computer startet %s von selbst neu. Bitte speichern Sie vorher Ihre Arbeit.",
			"Updates have been installed and require a restart. Your computer will restart by itself %s. Please save your work before then."), at)
		if s.Asks > 0 {
			v.Note = fmt.Sprintf(u.t("%d von %d Mal verschoben.", "Postponed %d of %d times."), s.Asks, s.Asks)
		}
		v.Step = fmt.Sprintf(u.t("Neustart in %s", "Restart in %s"), u.remaining(left))
		v.Buttons = []Button{{u.t("OK", "OK"), false}, {now, true}}
		return v
	}
	v.Heading = u.t("Neustart nach Updates", "Restart after updates")
	v.Text = u.t("Updates wurden installiert und benötigen einen Neustart. Bitte speichern Sie vorher Ihre Arbeit.",
		"Updates have been installed and require a restart. Please save your work first.")
	total := max(s.Asks, s.More+1)
	v.Note = fmt.Sprintf(u.t("%d von %d Mal verschoben. Ihr Computer startet spätestens %s von selbst neu.",
		"Postponed %d of %d times. Your computer will restart by itself %s at the latest."), total-s.More-1, total, at)
	v.Step = fmt.Sprintf(u.t("Wird in %s automatisch verschoben", "Will be postponed automatically in %s"), u.remaining(left))
	v.Buttons = []Button{{u.postpone(s), false}, {now, true}}
	return v
}

// job beschriftet das Fenster für Neustart und Herunterfahren aus einem Job (ab 1.20.0). Um Updates geht es dabei nicht.
func (u *restarter) job(v *View, s restartState, left time.Duration, at, now string) {
	pick := func(restart, restartEnglish, off, offEnglish string) string {
		if s.Off {
			return u.t(off, offEnglish)
		}
		return u.t(restart, restartEnglish)
	}
	if s.Due {
		v.Heading = pick("Ihr Computer startet bald neu", "Your computer will restart soon", "Ihr Computer fährt bald herunter", "Your computer will shut down soon")
		if left <= time.Minute {
			v.Heading = pick("Ihr Computer startet gleich neu", "Your computer is about to restart", "Ihr Computer fährt gleich herunter", "Your computer is about to shut down")
		}
		v.Text = fmt.Sprintf(pick("Ihr Computer startet %s von selbst neu. Bitte speichern Sie vorher Ihre Arbeit.", "Your computer will restart by itself %s. Please save your work before then.",
			"Ihr Computer fährt %s von selbst herunter. Bitte speichern Sie vorher Ihre Arbeit.", "Your computer will shut down by itself %s. Please save your work before then."), at)
		if s.Asks > 0 {
			v.Note = fmt.Sprintf(u.t("%d von %d Mal verschoben.", "Postponed %d of %d times."), s.Asks, s.Asks)
		}
		v.Step = fmt.Sprintf(pick("Neustart in %s", "Restart in %s", "Herunterfahren in %s", "Shutdown in %s"), u.remaining(left))
		v.Buttons = []Button{{u.t("OK", "OK"), false}, {now, true}}
		return
	}
	v.Heading = pick("Ihr Computer soll neu starten", "Your computer needs to restart", "Ihr Computer soll herunterfahren", "Your computer needs to shut down")
	v.Text = u.t("Bitte speichern Sie vorher Ihre Arbeit.", "Please save your work first.")
	total := max(s.Asks, s.More+1)
	v.Note = fmt.Sprintf(pick("%d von %d Mal verschoben. Ihr Computer startet spätestens %s von selbst neu.", "Postponed %d of %d times. Your computer will restart by itself %s at the latest.",
		"%d von %d Mal verschoben. Ihr Computer fährt spätestens %s von selbst herunter.", "Postponed %d of %d times. Your computer will shut down by itself %s at the latest."), total-s.More-1, total, at)
	v.Step = fmt.Sprintf(u.t("Wird in %s automatisch verschoben", "Will be postponed automatically in %s"), u.remaining(left))
	v.Buttons = []Button{{u.postpone(s), false}, {now, true}}
}

func runRestart() int {
	l := deviceLook()
	u := &restarter{now: time.Now, client: &agentClient{dial: dialAgent}, english: l.English, light: l.Light}
	for {
		var s restartState
		if u.client.call("restart", "", &s) != nil {
			return 1
		}
		if s.Quit {
			return 0
		}
		var answer struct {
			Data string `json:"data"`
		}
		u.logo = nil
		if s.LogoID != "" && u.client.call("restartlogo", s.ID, &answer) == nil {
			u.logo = decodeLogo(answer.Data)
		}
		if !u.show(s) {
			return 1
		}
	}
}

// show fragt, bis es eine Antwort gibt oder der Agent die Frage zurückzieht. false: Agent oder Bildschirm sind weg.
func (u *restarter) show(s restartState) (ok bool) {
	until := time.Now().Add(time.Duration(s.Left) * time.Millisecond)
	showQuestion(u.view(s, time.Until(until)), func(w *Window) {
		tick := time.NewTicker(time.Second)
		defer tick.Stop()
		for {
			select {
			case button := <-w.clicks:
				if button >= 0 {
					ok = u.client.act("restartanswer", s.ID+map[bool]string{true: ":yes", false: ":no"}[button == 1]) == nil
				}
				return
			case <-tick.C:
			}
			var now restartState
			if u.client.call("restart", "", &now) != nil {
				return
			}
			if now.Quit || now.ID != s.ID {
				ok = true
				return
			}
			w.Show(u.view(s, time.Until(until)))
		}
	})
	return
}
