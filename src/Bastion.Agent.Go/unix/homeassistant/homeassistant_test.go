//go:build unix

package homeassistant

import (
	"encoding/json"
	"strings"
	"testing"

	"bastion-agent/feature"
	"bastion-agent/unix/ha/hatest"
)

func find(t *testing.T, run func() (any, error), title string) row {
	t.Helper()
	rows, err := run()
	if err != nil {
		t.Fatal(err)
	}
	for _, r := range rows.([]row) {
		if r["title"] == title {
			return r
		}
	}
	text, _ := json.Marshal(rows)
	t.Fatalf("%s fehlt in %s", title, text)
	return nil
}

func TestBereiche(t *testing.T) {
	hatest.Start(t)
	if r := find(t, overview, "Home Assistant Core"); r["value"] != "2026.12.1" || r["state"] != "Neu: 2026.12.3" || r["tone"] != "warn" {
		t.Error(r)
	}
	if r := find(t, overview, "Home Assistant OS"); r["state"] != "Aktuell" {
		t.Error(r)
	}
	if r := find(t, overview, "Gerät"); r["value"] != "Raspberry Pi 5" {
		t.Error(r)
	}
	if r := find(t, apps, "Mosquitto broker"); r["newer"] != "6.5.1" || r["state"] != "Läuft" || r["source"] != "Home Assistant" || r["own"] != nil {
		t.Error(r)
	}
	if r := find(t, apps, "Bastion Agent"); r["own"] != "1" || r["source"] != "Bastion RMM" {
		t.Error(r)
	}
	r := find(t, backups, "Automatische Sicherung")
	if r["content"] != "Home Assistant\nMosquitto broker\nweg_app\nOrdner ssl" || r["place"] != "Auf dem Gerät\nnas" || r["size"] != int64(537395200) || r["state"] != "Verschlüsselt" {
		t.Error(r)
	}
	if r := find(t, issues, "Es gibt keine aktuelle Sicherung"); r["hint"] != "Vollständige Sicherung anlegen" || r["place"] != "Gerät" {
		t.Error(r)
	}
	if r := find(t, issues, "Eine App kommt nicht an ein Gerät"); r["subject"] != "Mosquitto broker" || r["place"] != "App" {
		t.Error(r)
	}
	if r := find(t, issues, "Fremde Container auf dem Gerät"); r["state"] != "Nicht unterstützt" {
		t.Error(r)
	}
}

func act(t *testing.T, area, op, data string) feature.Result {
	return change(t.Context(), nil, feature.Request{Args: map[string]string{"area": area, "op": op, "data": data}})
}

func TestSicherungBrauchtInhalt(t *testing.T) {
	s := hatest.Start(t)
	for _, data := range []string{`{}`, `{"apps":[]}`, `{"apps":["../x"]}`, `{"apps":"x"}`} {
		if act(t, "ha.backups", "create", data).Ok {
			t.Error(data)
		}
	}
	if len(s.Called()) != 0 {
		t.Error(s.Called())
	}
}

type host struct {
	feature.Host
	wanted chan bool
}

func (h host) WantInventory() { h.wanted <- true }

func TestSicherungNenntEinSchnellesErgebnis(t *testing.T) {
	s := hatest.Start(t)
	h := host{wanted: make(chan bool, 2)}
	create := func() feature.Result {
		r := change(t.Context(), h, feature.Request{Args: map[string]string{"area": "ha.backups", "op": "create", "data": `{"name":"Vor dem Umbau","full":true}`}})
		<-h.wanted
		return r
	}
	if r := create(); !r.Ok || r.Output == nil || !strings.Contains(*r.Output, "Vor dem Umbau") {
		t.Error(r)
	}
	s.Refuse["/backups/new/full"] = "not enough free space (0.4GB) left on the device"
	if r := create(); r.Ok || r.Message != "Auf dem Gerät ist zu wenig Speicherplatz frei." {
		t.Error(r)
	}
}

func TestProtokollQuellen(t *testing.T) {
	hatest.Start(t)
	for ident, path := range map[string]string{"core": "/core/logs", "host": "/host/logs", "core_mosquitto": "/addons/core_mosquitto/logs"} {
		r := act(t, "ha.apps", "log", `{"ident":"`+ident+`","lines":10}`)
		if !r.Ok || r.Output == nil || !strings.HasPrefix(*r.Output, `{"text":"`+path+" Zeile 11\\n") {
			t.Error(ident, r.Message, r.Output)
		}
	}
	if act(t, "ha.apps", "log", `{"ident":"../jobs/info"}`).Ok {
		t.Error("fremder Weg angenommen")
	}
}

func TestLangesProtokollBehältDasEnde(t *testing.T) {
	s := hatest.Start(t)
	s.Lines = 5000
	r := act(t, "ha.system", "log", `{"ident":"core","lines":5000}`)
	if !r.Ok || len(*r.Output) > maxLog || len(*r.Output) < maxLog/2 || !strings.HasSuffix(*r.Output, `Zeile 5000"}`) {
		t.Error(r.Message, len(*r.Output))
	}
}

func TestAppStoppenAberNichtSichSelbst(t *testing.T) {
	s := hatest.Start(t)
	r := act(t, "ha.apps", "stop", `{"ident":"core_mosquitto"}`)
	if !r.Ok || r.Output == nil || !strings.Contains(*r.Output, `"state":"Gestoppt"`) {
		t.Error(r)
	}
	if act(t, "ha.apps", "stop", `{"ident":"abcd1234_bastion_agent"}`).Ok || len(s.Called()) != 1 {
		t.Error(s.Called())
	}
}
