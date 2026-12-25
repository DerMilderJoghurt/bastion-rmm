package main

import (
	"errors"
	"net/http"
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
