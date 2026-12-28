package main

import (
	"encoding/base64"
	"encoding/json"
	"errors"
	"strings"
	"time"
)

// Inhalte der Fenster, getrennt vom Ablauf unter Windows, damit sie sich prüfen lassen.

func startView(server Server, installed string) View {
	v := View{Icon: "logo", Heading: appName + " installieren", Progress: -1, Focus: 1,
		Text:    "Damit öffnest du SSH, RDP und VPN zu deinen Geräten direkt aus Bastion.",
		Rows:    []Row{{"Server", server.URL}, {"Version", version}},
		Note:    "Windows fragt danach einmal nach Administratorrechten.",
		Buttons: []Button{{"Abbrechen", false}, {"Installieren", true}}}
	switch installed {
	case "":
	case version:
		v.Heading, v.Buttons[1].Label = appName+" reparieren", "Neu installieren"
		v.Text = "Diese Version ist schon installiert. Du kannst sie noch einmal einrichten."
	default:
		v.Heading, v.Buttons[1].Label = appName+" aktualisieren", "Aktualisieren"
		v.Rows[1].Value = tr(version + ", bisher " + installed)
	}
	return v.spoken()
}

func progressView(heading string, progress float64, step string) View {
	return View{Icon: "logo", Heading: heading, Progress: progress, Step: step, Cancel: -1,
		Text: "Das dauert nur einen Moment."}.spoken()
}

func installedView(server Server) View {
	return View{Icon: "ok", Heading: appName + " ist installiert", Progress: -1, Buttons: []Button{{"Fertig", true}},
		Text: "Klicke in Bastion noch einmal auf den gewünschten Punkt im Menü „VPN“. Dein Browser fragt beim ersten Mal, ob er den Link öffnen darf.",
		Rows: []Row{{"Server", server.URL}, {"Version", version}}}.spoken()
}

func removeView() View {
	return View{Icon: "logo", Heading: appName + " entfernen?", Progress: -1, Focus: 0, Buttons: []Button{{"Abbrechen", false}, {"Entfernen", true}},
		Text: "Offene Verbindungen werden dabei getrennt. SSH, RDP und VPN aus Bastion gehen von diesem PC aus danach nur noch, wenn hier ein Bastion-Agent läuft."}.spoken()
}

// agentRemoveView fragt nach, bevor sich der Bastion-Agent über die Programmliste von Windows entfernt.
func agentRemoveView() View {
	return View{Icon: "logo", Title: agentName, Heading: agentName + " deinstallieren?", Progress: -1, Focus: 0,
		Buttons: []Button{{"Abbrechen", false}, {"Deinstallieren", true}},
		Text:    "Überwachung, Fernwartung und Updates über Bastion gehen auf diesem Gerät danach nicht mehr.",
		Note:    "Windows kann danach noch nach Administratorrechten fragen."}.spoken()
}

func removedView() View {
	return View{Icon: "ok", Heading: appName + " wurde entfernt", Progress: -1, Buttons: []Button{{"Fertig", true}},
		Text: "Das Setup kannst du jederzeit wieder in Bastion herunterladen."}.spoken()
}

func errorView(heading string, err error) View {
	return View{Icon: "error", Heading: heading, Text: err.Error(), Progress: -1, Buttons: []Button{{"Schließen", false}}}.spoken()
}

// Question stellt der Bastion-Agent, bevor jemand diesen PC zum ersten Mal für eine Verbindung nutzt.
type Question struct {
	User   string `json:"user"`
	Label  string `json:"label"`
	Device string `json:"device"`
	// Kind „own“ fragt, ob dieser Computer dem Benutzer gehören soll (ab 1.21.0). Seconds ist die Zeit für die Antwort.
	Kind    string `json:"kind"`
	Account string `json:"account"`
	Seconds int    `json:"seconds"`
}

const ownQuestion = "own"

func (q Question) time() time.Duration {
	if q.Seconds <= 0 {
		return askTime
	}
	return time.Duration(min(max(q.Seconds, 5), 120)) * time.Second
}

func questionFromArg(arg string) (q Question, err error) {
	data, err := base64.StdEncoding.DecodeString(arg)
	if err != nil || json.Unmarshal(data, &q) != nil || q.User == "" {
		return q, errors.New("Unbekannter Auftrag.")
	}
	return q, nil
}

func (q Question) view() View {
	if q.Kind == ownQuestion {
		return View{Icon: "ask", Heading: strings.Replace(tr("Soll das ein Computer von %s werden?"), "%s", q.User, 1), Progress: -1, Focus: 0,
			Buttons: []Button{{"Nicht erlauben", false}, {"Erlauben", true}},
			Text:    "Stimme nur zu, wenn du gerade selbst in Bastion darauf geklickt hast.",
			Rows:    []Row{{"Benutzer", q.User}, {"Dieser Computer", q.Device}, {"Konto", q.Account}},
			Note:    "Danach darf dieser Benutzer von hier aus SSH, RDP und VPN öffnen, ohne dass der Computer noch einmal fragt."}.spoken()
	}
	return View{Icon: "ask", Heading: "Verbindung von diesem PC aus erlauben?", Progress: -1, Focus: 0,
		Buttons: []Button{{"Nicht erlauben", false}, {"Erlauben", true}},
		Text:    "Stimme nur zu, wenn du gerade selbst in Bastion darauf geklickt hast.",
		Rows:    []Row{{"Benutzer", q.User}, {"Verbindung", tr(q.Label)}, {"Gerät", q.Device}},
		Note:    "Danach darf dieser Benutzer von hier aus SSH, RDP und VPN öffnen, ohne dass der PC noch einmal fragt."}.spoken()
}
