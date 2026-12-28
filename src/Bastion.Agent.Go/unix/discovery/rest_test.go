//go:build unix

package discovery

import (
	"context"
	"encoding/json"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"strconv"
	"strings"
	"testing"
)

func soapOrder(t *testing.T, server *httptest.Server, bodies ...string) restOrder {
	t.Helper()
	host, port, _ := net.SplitHostPort(server.Listener.Addr().String())
	n, _ := strconv.Atoi(port)
	calls := make([]map[string]any, len(bodies))
	for i, b := range bodies {
		calls[i] = map[string]any{"Method": "POST", "Path": "/sdk", "Body": b, "Seconds": 5, "MaxBytes": 1000, "Must": i == 0}
	}
	raw, _ := json.Marshal(map[string]any{"Host": host, "Access": map[string]any{"Tls": true, "Port": n, "User": "leser", "Password": "beispiel", "Soap": "urn:vim25/6.0"}, "Calls": calls})
	var order restOrder
	if json.Unmarshal(raw, &order) != nil || !order.valid() {
		t.Fatal("Der Auftrag gilt als ungültig")
	}
	return order
}

func TestSoapKeepsTheSession(t *testing.T) {
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		body, _ := io.ReadAll(r.Body)
		if _, _, basic := r.BasicAuth(); basic || r.Header.Get("SOAPAction") != `"urn:vim25/6.0"` || !strings.HasPrefix(r.Header.Get("Content-Type"), "text/xml") {
			t.Error("Kopfzeilen passen nicht")
		}
		if string(body) == "Login" {
			// ESXi setzt den Wert in Anführungszeichen.
			w.Header().Set("Set-Cookie", `vmware_soap_session="abc-123"; Path=/; HttpOnly; Secure`)
			return
		}
		if c, err := r.Cookie("vmware_soap_session"); err != nil || c.Value != "abc-123" {
			w.WriteHeader(http.StatusInternalServerError)
			_, _ = io.WriteString(w, "NotAuthenticated")
			return
		}
		_, _ = io.WriteString(w, "ok:"+string(body))
	}))
	defer server.Close()

	got := runRest(context.Background(), soapOrder(t, server, "Login", "Lesen"))
	if got.State != sshOk || len(got.Results) != 2 || got.Results[1].Body != "ok:Lesen" || got.Certificate == nil {
		t.Fatalf("%+v", got)
	}

	order := soapOrder(t, server, "Login")
	order.Access.Certificate = strings.Repeat("0", 64)
	if got := runRest(context.Background(), order); got.State != sshHostKey || len(got.Results) != 0 {
		t.Errorf("Ein fremdes Zertifikat gilt: %+v", got)
	}
}

func TestSoapStopsAfterAFailedLogin(t *testing.T) {
	calls := 0
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		calls++
		w.WriteHeader(http.StatusInternalServerError)
		_, _ = io.WriteString(w, "InvalidLogin")
	}))
	defer server.Close()
	got := runRest(context.Background(), soapOrder(t, server, "Login", "Lesen", "Logout"))
	if got.State != sshOk || calls != 1 || len(got.Results) != 1 || got.Results[0].Status != 500 || got.Results[0].Body != "InvalidLogin" {
		t.Fatalf("%d Aufrufe, %+v", calls, got)
	}
}

func TestSoapAllowsOnlyItsPath(t *testing.T) {
	body := "x"
	for path, want := range map[string]bool{"/sdk": true, "/sdk/": false, "/ui": false, "/rest/system": false} {
		if c := (restCall{Method: "POST", Path: path, Body: &body}); c.valid(true) != want {
			t.Errorf("%s: %v", path, !want)
		}
	}
	if (&restCall{Method: "POST", Path: "/sdk", Body: &body}).valid(false) || (&restCall{Method: "GET", Path: "/sdk"}).valid(true) {
		t.Error("/sdk gilt auch ohne SOAP")
	}
	for action, want := range map[string]bool{"urn:vim25/7.0": true, "urn:vim25\r\nX: 1": false, "vim25": false} {
		if soapAction.MatchString(action) != want {
			t.Errorf("%q: %v", action, !want)
		}
	}
}
