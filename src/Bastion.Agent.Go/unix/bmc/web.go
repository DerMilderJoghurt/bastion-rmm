//go:build unix

package bmc

import (
	"bytes"
	"context"
	"crypto/sha256"
	"crypto/tls"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/netip"
	"slices"
	"strings"
	"syscall"
	"time"
)

const (
	redfishRoot     = "/redfish/v1/"
	redfishSessions = "/redfish/v1/SessionService/Sessions"
	mostBytes       = 6 << 20
	mostHops        = 2
	redfishLimit    = 40 * time.Second // Alte Karten brauchen für manche Seiten sehr lange.
	ribclLimit      = 90 * time.Second
	connectLimit    = 15 * time.Second
)

// card ist die verschlüsselte Verbindung zu einer Fernwartungskarte.
type card struct {
	ctx            context.Context
	to             netip.AddrPort
	user, password string
	wanted, seen   string // Fingerabdruck (SHA-256) aus dem Check und der, den die Karte gezeigt hat
	client         *http.Client
	token          string
	basic          bool
}

// secureError: Die Karte nahm die Verbindung an, aber die Verschlüsselung kam nicht zustande.
type secureError struct{ error }

func newCard(ctx context.Context, to netip.AddrPort, user, password, certificate string) *card {
	c := &card{ctx: ctx, to: to, user: user, password: password}
	c.wanted = strings.Map(func(r rune) rune {
		if strings.ContainsRune("0123456789ABCDEF", r) {
			return r
		}
		return -1
	}, strings.ToUpper(certificate))
	c.client = &http.Client{
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
		Transport:     &http.Transport{DialTLSContext: c.dial, MaxConnsPerHost: 1, IdleConnTimeout: 2 * time.Minute},
	}
	return c
}

func (c *card) close() { c.client.CloseIdleConnections() }

func (c *card) dial(ctx context.Context, _, _ string) (net.Conn, error) {
	ctx, stop := context.WithTimeout(ctx, connectLimit)
	defer stop()
	plain, err := (&net.Dialer{}).DialContext(ctx, "tcp", c.to.String())
	if err != nil {
		return nil, err
	}
	config := &tls.Config{
		// Fernwartungskarten weisen sich fast immer mit einem selbst ausgestellten Zertifikat aus. Deshalb merkt sich
		// Bastion seinen Fingerabdruck, den prüft VerifyConnection.
		InsecureSkipVerify: true,
		// iLO 3 und iDRAC 6 können oft nur TLS 1.0 und keine neueren Verfahren. Genommen wird immer das Beste, das beide Seiten kennen.
		MinVersion: tls.VersionTLS10,
		VerifyConnection: func(s tls.ConnectionState) error {
			if len(s.PeerCertificates) == 0 {
				return errors.New("kein Zertifikat")
			}
			sum := sha256.Sum256(s.PeerCertificates[0].Raw)
			c.seen = strings.ToUpper(hex.EncodeToString(sum[:]))
			if c.wanted != "" && c.wanted != c.seen {
				return errors.New("anderes Zertifikat")
			}
			return nil
		},
	}
	for _, s := range append(tls.CipherSuites(), tls.InsecureCipherSuites()...) {
		if !strings.Contains(s.Name, "RC4") {
			config.CipherSuites = append(config.CipherSuites, s.ID)
		}
	}
	safe := tls.Client(plain, config)
	if err := safe.HandshakeContext(ctx); err != nil {
		plain.Close()
		if ctx.Err() != nil {
			return nil, ctx.Err()
		}
		return nil, secureError{err}
	}
	return safe, nil
}

// changed: Die Karte hat ein anderes Zertifikat gezeigt als bisher. Dann geht nichts mehr an sie, auch kein Kennwort.
func (c *card) changed() bool { return c.wanted != "" && c.seen != "" && c.seen != c.wanted }

// explain sagt, warum schon die erste Seite nicht kam.
func (c *card) explain(err error) error {
	if c.changed() {
		return cardError{text: "Die Karte zeigt ein anderes Zertifikat als bisher. Bastion meldet sich erst wieder an, wenn es im Check bestätigt ist.", certificate: c.seen}
	}
	text, secure := "Die Karte antwortet an Port %d nicht", secureError{}
	if errors.Is(err, syscall.ECONNREFUSED) {
		text = "Die Karte nimmt an Port %d keine Verbindung an"
	} else if errors.As(err, &secure) {
		text = "Die verschlüsselte Verbindung zu Port %d kam nicht zustande"
	}
	return cardError{text: fmt.Sprintf(text, c.to.Port()), other: true}
}

// send schickt eine Anfrage und liest die Antwort ganz. Zu lange Antworten kommen leer zurück.
func (c *card) send(ctx context.Context, limit time.Duration, method, path, kind string, body []byte) (*http.Response, []byte, error) {
	ctx, stop := context.WithTimeout(ctx, limit)
	defer stop()
	request, err := http.NewRequestWithContext(ctx, method, "https://"+c.to.String()+path, bytes.NewReader(body))
	if err != nil {
		return nil, nil, err
	}
	request.Header.Set("User-Agent", "Bastion")
	request.Header.Set("Accept", "application/json")
	if kind != "" {
		request.Header.Set("Content-Type", kind)
	} else {
		request.Header["OData-Version"] = []string{"4.0"}
		if c.token != "" {
			request.Header.Set("X-Auth-Token", c.token)
		} else if c.basic {
			request.SetBasicAuth(c.user, c.password)
		}
	}
	response, err := c.client.Do(request)
	if err != nil {
		return nil, nil, err
	}
	defer response.Body.Close()
	data, err := io.ReadAll(io.LimitReader(response.Body, mostBytes+1))
	if len(data) > mostBytes {
		data = nil
	}
	return response, data, err
}

// ---- Redfish ----

func moved(status int) bool { return slices.Contains([]int{301, 302, 307, 308}, status) }

func (c *card) turnedDown() error {
	return cardError{text: "Die Karte lehnt die Anmeldung ab. Stimmen Benutzer und Kennwort, und darf der Benutzer sich über Redfish anmelden?"}
}

// redfish liest die Karte. Geschrieben wird nur die eigene Anmeldung und am Ende ihre Abmeldung.
func (c *card) redfish() (*machine, error) {
	// Die Startseite gibt es ohne Anmeldung.
	status, root, err := c.page(redfishRoot, false)
	if err != nil {
		return nil, c.explain(err)
	}
	if status != 200 || !root.object() {
		return nil, cardError{text: fmt.Sprintf("An Port %d antwortet kein Redfish", c.to.Port()), other: true}
	}
	session, err := c.login()
	if err != nil {
		return nil, err
	}
	if session != "" {
		// Auch nach einem Abbruch, sonst sind irgendwann alle Sitzungen der Karte belegt.
		defer c.send(context.WithoutCancel(c.ctx), 5*time.Second, http.MethodDelete, session, "", nil)
	}
	m, err := (&redfish{get: func(path string) (int, page, error) { return c.page(path, true) }}).read(root)
	if m != nil {
		m.way, m.certificate = "Redfish", c.seen
	}
	return m, err
}

// login meldet sich einmal für alle Abfragen an. Sonst stünde jede einzelne im Protokoll der Karte.
func (c *card) login() (string, error) {
	body, _ := json.Marshal(map[string]string{"UserName": c.user, "Password": c.password})
	for _, path := range []string{redfishSessions, redfishSessions + "/", "/redfish/v1/Sessions/"} {
		response, text, err := c.send(c.ctx, redfishLimit, http.MethodPost, path, "application/json", body)
		if err != nil {
			break
		}
		status, token := response.StatusCode, response.Header.Get("X-Auth-Token")
		if (status == 200 || status == 201) && token != "" {
			c.token = token
			return local(response.Header.Get("Location")), nil
		}
		if status == 401 || status == 403 || status == 400 && bytes.Contains(bytes.ToLower(text), []byte("unauthorized")) {
			return "", c.turnedDown()
		}
		// Weitergeleitet oder nicht gefunden: Manche Karten bestehen auf dem Schrägstrich am Ende, andere kennen nur die alte Adresse.
		if !moved(status) && status != 404 && status != 405 {
			break
		}
	}
	// Keine Sitzungen oder alle vergeben.
	c.basic = true
	return "", nil
}

// page holt eine Seite. Status 0 = gar keine Antwort, mit quiet ohne Fehler.
func (c *card) page(path string, quiet bool) (int, page, error) {
	for hop := 0; ; hop++ {
		response, data, err := c.send(c.ctx, redfishLimit, http.MethodGet, path, "", nil)
		if err != nil {
			if quiet {
				err = nil
			}
			return 0, page{}, err
		}
		status := response.StatusCode
		if next := local(response.Header.Get("Location")); moved(status) && hop < mostHops && next != "" {
			path = next
			continue
		}
		// Ohne Sitzung merkt man ein falsches Kennwort erst hier.
		if status == 401 && c.basic {
			return status, page{}, c.turnedDown()
		}
		if status != 200 {
			return status, page{}, nil
		}
		var v any
		reader := json.NewDecoder(bytes.NewReader(bytes.TrimPrefix(data, []byte("\ufeff"))))
		reader.UseNumber()
		if reader.Decode(&v) != nil {
			return 0, page{}, nil
		}
		return status, page{v}, nil
	}
}
