package main

import (
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"io"
	"time"
)

// Order ist ein Auftrag des Bastion-Agents auf diesem PC. Er bringt den Server selbst mit, weil der Agent ihn schon kennt.
type Order struct {
	Request
	Thumbprint string `json:"thumbprint"`
}

func (o Order) run(ctx context.Context) error {
	if err := o.validate(); err != nil {
		return err
	}
	url, err := normalizeURL(o.Server)
	if err != nil {
		return err
	}
	return o.runWith(ctx, Server{URL: url, Thumbprint: o.Thumbprint})
}

// orderFromArg: SSH und RDP startet der Agent in der Sitzung des Benutzers, der Auftrag steht in der Befehlszeile.
func orderFromArg(arg string) (Order, error) {
	var o Order
	data, err := base64.StdEncoding.DecodeString(arg)
	if err != nil || json.Unmarshal(data, &o) != nil {
		return o, errors.New("Unbekannter Auftrag.")
	}
	return o, nil
}

// runForAgent: Das VPN läuft als Kindprozess des Agents. Der Auftrag kommt über stdin; schließt der Agent stdin
// (Trennen, Update, Dienst beendet), endet das VPN.
func runForAgent(ctx context.Context, in io.Reader) error {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	dec := json.NewDecoder(in)
	var o Order
	if err := dec.Decode(&o); err != nil {
		return errors.New("Unbekannter Auftrag.")
	}
	if !o.isVPN() {
		return errors.New("Hier ist nur ein VPN möglich.")
	}
	go func() {
		_, _ = io.Copy(io.Discard, io.MultiReader(dec.Buffered(), in))
		cancel()
	}()
	return o.run(ctx)
}

// Rückgabewerte von „ask“, alles andere heißt: Die Frage kam nicht an.
const answerYes, answerNo = 10, 11

const askTime = 36 * time.Second

// ask stellt die Rückfrage des Bastion-Agents. Wer nicht antwortet, hat nicht zugestimmt.
func ask(arg string) int {
	q, err := questionFromArg(arg)
	switch {
	case err != nil:
		return 1
	case q.asked():
		return answerYes
	}
	return answerNo
}

// asked zeigt das Fenster. false heißt abgelehnt oder keine Antwort.
func (q Question) asked() (yes bool) {
	showWindow(q.view(), true, func(w *Window) {
		select {
		case button := <-w.clicks:
			yes = button == 1
		case <-time.After(q.time()):
		}
	})
	return yes
}

// confirmUninstall fragt, ob der Agent wirklich weg soll. Hier hat jemand selbst geklickt, darum wartet das Fenster ohne Frist.
func confirmUninstall() int {
	answer := answerNo
	showWindow(agentRemoveView(), true, func(w *Window) {
		if <-w.clicks == 1 {
			answer = answerYes
		}
	})
	return answer
}
