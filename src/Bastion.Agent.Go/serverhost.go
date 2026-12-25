package main

import (
	"context"
	"errors"
	"net/http"
	"net/url"
	"strings"
	"time"

	"github.com/coder/websocket"

	"bastion-agent/feature"
)

// Server nennt den Zugang zum eigenen Server samt geprüftem Zertifikat, für Funktionen, die mehr brauchen als Download.
func (a *agent) Server() (client *http.Client, base string, login http.Header, err error) {
	state := a.cfg.loadState()
	if state == nil {
		return nil, "", nil, errors.New("Der Agent ist nicht angemeldet.")
	}
	address, err := a.cfg.server(state.ServerURL)
	if err != nil {
		return nil, "", nil, err
	}
	return a.cfg.client(), address.String(), state.headers(), nil
}

// Relay öffnet die Verbindung zum Browser für eine Sitzung, die der Server nennt. end schließt sie wieder. limit ist die größte Nachricht, die
// der Browser schicken darf.
func (a *agent) Relay(ctx context.Context, session string, limit int64) (link feature.Channel, end func(), err error) {
	client, base, login, err := a.Server()
	if err != nil {
		return nil, nil, err
	}
	if !guid.MatchString(session) {
		return nil, nil, errors.New("ungültige Sitzung")
	}
	address, err := url.Parse(base)
	if err != nil {
		return nil, nil, err
	}
	soon, enough := context.WithTimeout(ctx, 30*time.Second)
	defer enough()
	path := "/relay/" + strings.ToLower(strings.ReplaceAll(session, "-", "")) + "/agent"
	ws, _, err := websocket.Dial(soon, socketURL(address, path), &websocket.DialOptions{HTTPClient: client, HTTPHeader: login, CompressionMode: websocket.CompressionDisabled})
	if err != nil {
		return nil, nil, err
	}
	ws.SetReadLimit(limit)
	open, stop := context.WithCancel(ctx)
	go keepAlive(open, ws)
	return &channel{ws: ws, ctx: ctx}, func() {
		stop()
		_ = ws.Close(websocket.StatusNormalClosure, "Sitzung beendet")
	}, nil
}
