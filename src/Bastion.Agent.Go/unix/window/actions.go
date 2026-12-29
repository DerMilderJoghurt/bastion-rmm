//go:build unix

package window

import (
	"encoding/json"
	"sync"
	"time"

	"bastion-agent/logs"
)

type (
	// userQuestion fragt der Knopf vor dem Start (UserQuestionDto).
	userQuestion struct {
		Key      string   `json:"key"`
		Label    string   `json:"label"`
		Type     string   `json:"type"`
		Choices  []string `json:"choices"`
		Usual    string   `json:"usual"`
		Required bool     `json:"required"`
	}
	// userAction ist ein Knopf, hinter dem ein Workflow steht (UserActionDto).
	userAction struct {
		Id        string         `json:"id"`
		Label     string         `json:"label"`
		Hint      string         `json:"hint"`
		State     string         `json:"state"`
		At        *string        `json:"at"`
		Questions []userQuestion `json:"questions"`
	}
	actionList struct {
		Ok      bool         `json:"ok"`
		Actions []userAction `json:"actions"`
		Error   *string      `json:"error"`
	}
)

var actionsKnown struct {
	sync.Mutex
	at   time.Time
	list []userAction
}

// actions nennt die Workflows, die Benutzer hier selbst starten dürfen. Das weiß nur der Server.
func actions() actionList {
	if !shows(partActions) {
		return actionList{Error: no("denied").Error}
	}
	actionsKnown.Lock()
	defer actionsKnown.Unlock()
	if !actionsKnown.at.IsZero() && time.Since(actionsKnown.at) < 2*time.Second {
		return actionList{Ok: true, Actions: actionsKnown.list}
	}
	server := online()
	if !server.Connected() {
		return actionList{Error: no("offline").Error}
	}
	list := []userAction{}
	if err := server.Invoke(&list, "ActionList"); err != nil {
		logs.Warn(source, "Knöpfe: Der Server nennt sie nicht: %v", err)
		return actionList{Error: no("offline").Error}
	}
	actionsKnown.at, actionsKnown.list = time.Now(), list
	return actionList{Ok: true, Actions: list}
}

// startAction drückt einen Knopf. Ob das hier erlaubt ist und ob die Antworten passen, prüft der Server. Ins Log kommen die Antworten nicht.
func startAction(c caller, id, text string) result {
	answers := map[string]string{}
	if !shows(partActions) || id == "" || len(id) > 40 || len(text) > 20000 || text != "" && json.Unmarshal([]byte(text), &answers) != nil {
		return no("denied")
	}
	if answers == nil {
		answers = map[string]string{}
	}
	server := online()
	if !server.Connected() {
		return no("offline")
	}
	var problem *string
	if err := server.Invoke(&problem, "ActionStart", c.account, id, answers); err != nil {
		logs.Warn(source, "Knöpfe: %s ließ sich nicht starten: %v", id, err)
		return no("offline")
	}
	actionsKnown.Lock()
	actionsKnown.at = time.Time{}
	actionsKnown.Unlock()
	if problem != nil {
		logs.Info(source, "Knöpfe: %s hat %s gedrückt: %s", c.account, id, *problem)
		return no(*problem)
	}
	logs.Info(source, "Knöpfe: %s hat %s gedrückt: angenommen", c.account, id)
	return yes
}
