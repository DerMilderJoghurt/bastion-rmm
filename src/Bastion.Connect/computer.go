package main

import (
	"bytes"
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"os/user"
	"runtime"
	"strings"
	"time"
)

// Eigene Computer (ab 1.21.0): Dieser Computer steht in Bastion im Profil des Benutzers. Eingetragen wird er bei der Installation mit dem Setup
// aus dem eigenen Profil oder über „Diesen Computer hinzufügen“, dann mit Rückfrage.

const computersPath = "/connect/computers"

type hello struct {
	Claim   string `json:"claim,omitempty"`
	Key     string `json:"key"`
	Name    string `json:"name"`
	System  string `json:"system"`
	Version string `json:"version"`
	Refused bool   `json:"refused,omitempty"`
}

func newKey() string {
	key := make([]byte, 32)
	_, _ = rand.Read(key)
	return hex.EncodeToString(key)
}

func computerName() string {
	name, _ := os.Hostname()
	return strings.TrimSuffix(name, ".local") // so hängt es macOS an
}

func computerSystem() string {
	if runtime.GOOS == "darwin" {
		return "macos"
	}
	return runtime.GOOS
}

// talk fragt den Server ohne WebSocket. Weiterleitungen gibt es dabei nicht, das Ticket bleibt bei diesem Server.
func (s Server) talk(ctx context.Context, method, ticket string, body, answer any) error {
	ctx, stop := context.WithTimeout(ctx, 15*time.Second)
	defer stop()
	var content io.Reader
	if body != nil {
		data, _ := json.Marshal(body)
		content = bytes.NewReader(data)
	}
	request, err := http.NewRequestWithContext(ctx, method, s.URL+computersPath, content)
	if err != nil {
		return err
	}
	request.Header.Set("User-Agent", "Bastion-Connect/"+version)
	request.Header.Set("Content-Type", "application/json")
	if ticket != "" {
		request.Header.Set("Authorization", "Bearer "+ticket)
	}
	client := http.Client{Transport: &http.Transport{Proxy: http.ProxyFromEnvironment, TLSClientConfig: tlsConfig(s.Thumbprint), DisableKeepAlives: true},
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
	response, err := client.Do(request)
	if err != nil {
		return fmt.Errorf("Bastion ist nicht erreichbar: %w", err)
	}
	defer response.Body.Close()
	data, _ := io.ReadAll(io.LimitReader(response.Body, 64*1024))
	switch {
	case response.StatusCode == http.StatusUnauthorized:
		return errors.New("Der Link ist abgelaufen. Bitte in Bastion noch einmal klicken.")
	case response.StatusCode/100 != 2:
		var why struct {
			Message string `json:"message"`
		}
		if json.Unmarshal(data, &why) == nil && why.Message != "" {
			return errors.New(why.Message)
		}
		return fmt.Errorf("Bastion hat den Computer nicht eingetragen (Code %d).", response.StatusCode)
	case answer != nil:
		return json.Unmarshal(data, answer)
	}
	return nil
}

func (s Server) hello() hello {
	return hello{Key: s.Key, Name: computerName(), System: computerSystem(), Version: version}
}

// claimComputer trägt den Computer nach der Installation ein. Wem er gehört, steht im Anspruch aus dem Setup.
func claimComputer(s Server, claim string) error {
	if claim == "" {
		return nil
	}
	h := s.hello()
	h.Claim = claim
	return s.talk(context.Background(), http.MethodPost, "", h, nil)
}

// addThisComputer fragt nach „Diesen Computer hinzufügen“ hier am Bildschirm nach. Was schiefgeht, steht im Fenster und auf der Webseite.
func addThisComputer(ctx context.Context, r Request) error {
	server, err := findServer(r.Server)
	if err != nil {
		return err
	}
	const failed = "Das hat nicht geklappt"
	if server.Key == "" { // vor 1.21.0 eingerichtet und seitdem nur das Programm getauscht
		showError(failed, errors.New("Bei der Installation ist keine Kennung für diesen Computer entstanden. Bitte das Setup noch einmal ausführen."))
		return nil
	}
	var who struct {
		User string `json:"user"`
	}
	if err := server.talk(ctx, http.MethodGet, r.Ticket, nil, &who); err != nil {
		showError(failed, err)
		return nil
	}
	h := server.hello()
	h.Refused = !(Question{Kind: ownQuestion, User: who.User, Device: h.Name, Account: accountName()}).asked()
	if err := server.talk(ctx, http.MethodPost, r.Ticket, h, nil); err != nil && !h.Refused {
		showError(failed, err)
	}
	return nil
}

func accountName() string {
	if u, err := user.Current(); err == nil {
		return u.Username
	}
	return ""
}
