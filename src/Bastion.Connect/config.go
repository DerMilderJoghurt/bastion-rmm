package main

import (
	"bytes"
	"encoding/binary"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"net/url"
	"os"
	"strings"
	"time"
)

// Server ist ein Bastion-Server, dem dieses Programm vertraut. Nur die Installation trägt ihn ein:
// Eine fremde Webseite kann das Programm zwar aufrufen, aber zu keinem anderen Server schicken.
type Server struct {
	URL        string `json:"url"`
	Thumbprint string `json:"thumbprint"`
	// Key ist die zufällige Kennung dieses Computers bei diesem Server. Er erkennt ihn daran wieder, öffnen lässt sich damit nichts.
	Key string `json:"key,omitempty"`
	// Sign ist der öffentliche Schlüssel des Servers. Damit zeigt er, dass ein neues Zertifikat seines ist, siehe certificate.go.
	Sign string `json:"sign,omitempty"`
	// Claim steckt nur im Setup aus dem eigenen Profil und kommt nie in die Einstellungen, siehe computer.go.
	Claim string `json:"claim,omitempty"`
}

type settings struct {
	Servers []Server `json:"servers"`
}

func normalizeURL(raw string) (string, error) {
	u, err := url.Parse(strings.TrimSpace(raw))
	if err != nil || (u.Scheme != "https" && u.Scheme != "http") || u.Host == "" || u.User != nil || u.RawQuery != "" || u.Fragment != "" {
		return "", errors.New("Ungültige Adresse des Servers.")
	}
	return strings.ToLower(u.Scheme) + "://" + strings.ToLower(u.Host) + strings.TrimRight(u.Path, "/"), nil
}

func loadSettings() settings {
	var s settings
	if data, err := os.ReadFile(settingsPath()); err == nil {
		_ = json.Unmarshal(data, &s)
	}
	return s
}

func (s settings) with(server Server) settings {
	server.Key, server.Claim = "", ""
	out := settings{Servers: []Server{server}}
	for _, old := range s.Servers {
		if old.URL != server.URL {
			out.Servers = append(out.Servers, old)
		} else {
			out.Servers[0].Key = old.Key
		}
	}
	if out.Servers[0].Key == "" {
		out.Servers[0].Key = newKey()
	}
	return out
}

func findServer(raw string) (Server, error) {
	want, err := normalizeURL(raw)
	if err != nil {
		return Server{}, err
	}
	for _, s := range loadSettings().Servers {
		if s.URL == want {
			return s, nil
		}
	}
	if s, ok := askKnown(want); ok {
		return s, nil
	}
	return Server{}, errors.New(appName + " kennt den Server " + want + " nicht. Bitte das Setup von dort herunterladen und ausführen.")
}

// askKnown fragt die bekannten Server, ob die Adresse zu ihnen gehört (ab 1.23.0): Ein Bastion kann zwei Adressen haben und sie tauschen.
// Geglaubt wird nur einem Server, den die Installation eingetragen hat.
func askKnown(want string) (Server, bool) {
	list := loadSettings()
	if !strings.HasPrefix(want, "https://") {
		return Server{}, false
	}
	for _, s := range list.Servers {
		if !strings.HasPrefix(s.URL, "https://") || !knows(s, want) {
			continue
		}
		added := Server{URL: want, Thumbprint: s.Thumbprint, Key: s.Key, Sign: s.Sign}
		list.Servers = append(list.Servers, added)
		list.remember()
		return added, true
	}
	return Server{}, false
}

// remember schreibt die Liste. Das darf nur ein Administrator, also klappt es bei einer VPN-Verbindung. Sonst fragt das Programm beim nächsten Mal wieder.
func (s settings) remember() {
	data, err := json.MarshalIndent(s, "", "  ")
	if err != nil {
		return
	}
	tmp := settingsPath() + ".neu"
	if os.WriteFile(tmp, append(data, '\n'), 0o644) != nil || os.Rename(tmp, settingsPath()) != nil {
		_ = os.Remove(tmp)
	}
}

func knows(s Server, address string) bool {
	client := http.Client{Transport: &http.Transport{Proxy: http.ProxyFromEnvironment, TLSClientConfig: tlsConfig(s), DisableKeepAlives: true}, Timeout: 10 * time.Second,
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
	response, err := client.Get(s.URL + "/api/connect/knows?address=" + url.QueryEscape(address))
	if err != nil {
		return false
	}
	defer response.Body.Close()
	answer, _ := io.ReadAll(io.LimitReader(response.Body, 64))
	return response.StatusCode == http.StatusOK && strings.TrimSpace(string(answer)) == "yes"
}

var setupMagic = []byte("BASTION-CONNECT1")

// setupServer liest die Adresse, die der Server beim Herunterladen an das Programm gehängt hat.
func setupServer(exe []byte) (Server, error) {
	missing := errors.New("In diesem Setup fehlt die Adresse des Servers. Bitte in Bastion neu herunterladen.")
	rest, ok := bytes.CutSuffix(exe, setupMagic)
	if !ok || len(rest) < 4 {
		return Server{}, missing
	}
	n := int(binary.LittleEndian.Uint32(rest[len(rest)-4:]))
	rest = rest[:len(rest)-4]
	if n > 4096 || n > len(rest) {
		return Server{}, missing
	}
	var s Server
	if json.Unmarshal(rest[len(rest)-n:], &s) != nil {
		return Server{}, missing
	}
	u, err := normalizeURL(s.URL)
	s.URL = u
	return s, err
}
