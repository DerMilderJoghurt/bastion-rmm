//go:build unix

package window

import (
	"strings"
	"sync"
	"time"

	"bastion-agent/logs"
)

type (
	// kioskItem ist ein Programm im Kiosk (KioskItemDto).
	kioskItem struct {
		Id        string  `json:"id"`
		Name      string  `json:"name"`
		Source    string  `json:"source"`
		Installed *string `json:"installed"`
		Version   *string `json:"version"`
		State     string  `json:"state"`
		Message   *string `json:"message"`
	}
	kioskGroup struct {
		Id     string      `json:"id"`
		Name   string      `json:"name"`
		Remove bool        `json:"remove"`
		Items  []kioskItem `json:"items"`
	}
	kioskAnswer struct {
		Ok     bool         `json:"ok"`
		Groups []kioskGroup `json:"groups"`
		Error  *string      `json:"error"`
	}
)

// kioskKnown: Fragen mehrere Fenster kurz nacheinander, reicht eine Antwort vom Server.
var kioskKnown struct {
	sync.Mutex
	at     time.Time
	groups []kioskGroup
}

// kiosk nennt, was Benutzer hier selbst installieren dürfen. Das weiß nur der Server.
func kiosk(c caller) kioskAnswer {
	if !shows(partKiosk) {
		return kioskAnswer{Error: no("denied").Error}
	}
	kioskKnown.Lock()
	defer kioskKnown.Unlock()
	if !kioskKnown.at.IsZero() && time.Since(kioskKnown.at) < 2*time.Second {
		return kioskAnswer{Ok: true, Groups: kioskKnown.groups}
	}
	server := online()
	if !server.Connected() {
		return kioskAnswer{Error: no("offline").Error}
	}
	groups := []kioskGroup{}
	if err := server.Invoke(&groups, "KioskList"); err != nil {
		logs.Warn(source, "Kiosk: Der Server nennt die Programme nicht: %v", err)
		return kioskAnswer{Error: no("offline").Error}
	}
	kioskKnown.at, kioskKnown.groups = time.Now(), groups
	return kioskAnswer{Ok: true, Groups: groups}
}

// startKiosk installiert, aktualisiert oder deinstalliert. text ist „install apt:nano“. Ob das hier erlaubt ist, prüft der Server. Er schickt den
// Auftrag dann wie jeden anderen.
func startKiosk(c caller, group, text string) result {
	action, id, ok := strings.Cut(text, " ")
	if !shows(partKiosk) || !ok || action == "" || id == "" || len(text) > 220 || group == "" {
		return no("denied")
	}
	server := online()
	if !server.Connected() {
		return no("offline")
	}
	var problem *string
	if err := server.Invoke(&problem, "KioskStart", c.account, nil, group, id, action); err != nil {
		logs.Warn(source, "Kiosk: „%s“ ließ sich nicht starten: %v", id, err)
		return no("offline")
	}
	kioskKnown.Lock()
	kioskKnown.at = time.Time{}
	kioskKnown.Unlock()
	if problem != nil {
		logs.Info(source, "Kiosk: %s möchte „%s“ (%s): %s", c.account, id, action, *problem)
		return no(*problem)
	}
	logs.Info(source, "Kiosk: %s möchte „%s“ (%s): angenommen", c.account, id, action)
	return yes
}
