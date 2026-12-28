package main

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

func TestAddLink(t *testing.T) {
	ticket := strings.Repeat("ab", 32)
	link := "bastion-connect://open?server=https%3A%2F%2Frmm.example&mode=device&ticket=" + ticket
	if r, err := parseLink(link); err != nil || r.Add {
		t.Fatal(r, err)
	}
	if r, err := parseLink(link + "&add=1"); err != nil || !r.Add || r.Ticket != ticket {
		t.Fatal(r, err)
	}
	if _, err := parseLink("bastion-connect://open?add=1"); err == nil {
		t.Fatal("ohne Ticket")
	}
}

// Die Kennung bleibt bei jeder Aktualisierung, der Anspruch kommt nie in die Einstellungen.
func TestComputerKey(t *testing.T) {
	a := settings{}.with(Server{URL: "https://a.example", Claim: "geheim"})
	key := a.Servers[0].Key
	if len(key) != 64 || strings.Trim(key, "0123456789abcdef") != "" || a.Servers[0].Claim != "" {
		t.Fatal(a)
	}
	b := a.with(Server{URL: "https://b.example"}).with(Server{URL: "https://a.example", Key: "untergeschoben"})
	if b.Servers[0].Key != key || b.Servers[1].Key == key || len(b.Servers[1].Key) != 64 {
		t.Fatal(b)
	}
}

func TestClaimComputer(t *testing.T) {
	var got hello
	status, answer := http.StatusNoContent, ""
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != computersPath {
			t.Error(r.URL.Path)
		}
		if r.Method == http.MethodGet {
			if r.Header.Get("Authorization") != "Bearer t" {
				t.Error("Ticket fehlt")
			}
			_, _ = w.Write([]byte(`{"user":"technik"}`))
			return
		}
		got = hello{}
		_ = json.NewDecoder(r.Body).Decode(&got)
		w.WriteHeader(status)
		_, _ = w.Write([]byte(answer))
	}))
	defer server.Close()
	s := Server{URL: server.URL, Key: newKey()}
	if err := claimComputer(s, ""); err != nil || got.Key != "" {
		t.Fatal("ohne Anspruch fragt niemand", err)
	}
	if err := claimComputer(s, "c"); err != nil || got.Claim != "c" || got.Key != s.Key || got.Name == "" || got.Version != version || got.Refused {
		t.Fatal(got, err)
	}
	if status, answer = http.StatusConflict, `{"message":"Schon vergeben."}`; claimComputer(s, "c").Error() != "Schon vergeben." {
		t.Fatal("Meldung des Servers")
	}
	if status, answer = http.StatusBadGateway, "<html>"; !strings.Contains(claimComputer(s, "c").Error(), "502") {
		t.Fatal("Code")
	}
	if status = http.StatusUnauthorized; !strings.Contains(claimComputer(s, "c").Error(), "abgelaufen") {
		t.Fatal("abgelaufen")
	}
	var who struct{ User string }
	if err := s.talk(context.Background(), http.MethodGet, "t", nil, &who); err != nil || who.User != "technik" {
		t.Fatal(who, err)
	}
}

func TestQuestionTime(t *testing.T) {
	for seconds, want := range map[int]time.Duration{0: askTime, -1: askTime, 1: 5 * time.Second, 58: 58 * time.Second, 9999: 120 * time.Second} {
		if got := (Question{Seconds: seconds}).time(); got != want {
			t.Error(seconds, got)
		}
	}
}
