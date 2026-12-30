package main

import (
	"bytes"
	"cmp"
	"crypto/sha256"
	"crypto/subtle"
	"crypto/tls"
	"crypto/x509"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"golang.org/x/crypto/x509roots/fallback/bundle"

	"bastion-agent/tool"
)

// config liest dieselbe config.json wie der .NET-Agent, dazu ein paar Angaben für kleine Geräte.
type config struct {
	ServerURL                   string `json:"ServerUrl"`
	EnrollmentToken             string
	OwnComputer                 bool   `json:",omitempty"` // Der Installer wurde mit „Das ist mein Computer“ aufgerufen.
	ServerCertificateThumbprint string `json:",omitempty"`
	AllowInsecureHTTP           bool   `json:"AllowInsecureHttp,omitempty"`
	AutoUpdate                  *bool  `json:",omitempty"`
	LogDirectory                string `json:",omitempty"` // z. B. in den Arbeitsspeicher, damit der Flash eines Routers hält
	LogMegabytes                int    `json:",omitempty"`
	ProgramCopy                 string `json:",omitempty"` // von hier kopiert das System das Programm nach dem Einschalten in den Arbeitsspeicher

	dir, file string
	once      sync.Once
	http      *http.Client
	proven    atomic.Pointer[string] // Zertifikat, das der Server nachgewiesen hat, siehe certificate.go
	refused   atomic.Bool
}

// loadConfig sucht die Daten im Ordner BASTION_DATA_DIR, sonst neben der Programmdatei oder dort, wo die Installation sie anlegt.
// Umgebungsvariablen gehen den Angaben darin vor.
func loadConfig() (*config, error) {
	dir := os.Getenv("BASTION_DATA_DIR")
	if dir == "" {
		dir = filepath.Join(filepath.Dir(ownProgram), "data")
		if !tool.IsDir(dir) {
			if p, err := newPlace(""); err == nil && tool.Exists(filepath.Join(p.data, "config.json")) {
				dir = p.data
			}
		}
	}
	// Der .NET-Agent liest auch appsettings.json neben dem Programm. Wer dort etwas eingetragen hat, behält es beim Umstieg.
	c := &config{dir: dir, file: filepath.Join(dir, "config.json")}
	if err := c.read(filepath.Join(filepath.Dir(ownProgram), "appsettings.json")); err != nil {
		return nil, err
	}
	if err := c.read(c.file); err != nil {
		return nil, err
	}
	_ = os.Setenv("BASTION_DATA_DIR", dir) // auch die Programme, die der Agent von sich selbst startet, sollen dieselben Daten finden
	// Bastion__… sind die Namen, die der .NET-Agent kennt.
	for name, field := range map[string]*string{"SERVER_URL ServerUrl": &c.ServerURL, "ENROLLMENT_TOKEN EnrollmentToken": &c.EnrollmentToken, "SERVER_THUMBPRINT ServerCertificateThumbprint": &c.ServerCertificateThumbprint} {
		if v := environment(name); v != "" {
			*field = v
		}
	}
	if v := environment("ALLOW_INSECURE_HTTP AllowInsecureHttp"); v != "" {
		c.AllowInsecureHTTP = v == "1" || strings.EqualFold(v, "true")
	}
	if v := environment("AUTO_UPDATE AutoUpdate"); v != "" {
		on := v == "1" || strings.EqualFold(v, "true")
		c.AutoUpdate = &on
	}
	return c, nil
}

func loadConfigFrom(dir string) (*config, error) {
	c := &config{dir: dir, file: filepath.Join(dir, "config.json")}
	return c, c.read(c.file)
}

// read übernimmt, was in der Datei steht. Fehlt sie, bleibt alles, wie es ist.
func (c *config) read(file string) error {
	data, err := os.ReadFile(file)
	if errors.Is(err, os.ErrNotExist) {
		return nil
	}
	if err != nil {
		return err
	}
	content := struct{ Bastion *config }{c}
	if err := json.Unmarshal(bytes.TrimPrefix(data, []byte("\xef\xbb\xbf")), &content); err != nil {
		return fmt.Errorf("%s ist nicht lesbar: %w", file, err)
	}
	return nil
}

// environment sucht „SERVER_URL ServerUrl“ als BASTION_SERVER_URL, sonst als Bastion__ServerUrl.
func environment(names string) string {
	own, dotnet, _ := strings.Cut(names, " ")
	return cmp.Or(os.Getenv("BASTION_"+own), os.Getenv("Bastion__"+dotnet))
}

func (c *config) save() error {
	data, _ := json.MarshalIndent(map[string]any{"Bastion": c}, "", "  ")
	return writeFile(c.file, data, 0o600)
}

func (c *config) path(parts ...string) string {
	return filepath.Join(append([]string{c.dir}, parts...)...)
}

// server prüft die Adresse. Ohne TLS nur, wenn es ausdrücklich erlaubt ist.
func (c *config) server(address string) (*url.URL, error) {
	u, err := url.Parse(strings.TrimSpace(address))
	if err != nil || u.Host == "" || u.Scheme != "https" && u.Scheme != "http" {
		return nil, fmt.Errorf("ungültige Server-Adresse „%s“", address)
	}
	if u.Scheme == "http" && !c.AllowInsecureHTTP {
		return nil, errors.New("die Server-Adresse muss mit https:// beginnen")
	}
	u.Path, u.RawQuery, u.Fragment = strings.TrimRight(u.Path, "/"), "", ""
	return u, nil
}

// client baut Verbindungen zum Server auf. Ein hinterlegter Fingerabdruck ersetzt die übliche Prüfung des Zertifikats.
func (c *config) client() *http.Client {
	c.once.Do(func() { c.http = c.newClient() })
	return c.http
}

func (c *config) newClient() *http.Client {
	return &http.Client{Transport: &serverTransport{verify: c.verify}, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
}

// serverTransport hat je Gegenstelle eigene Verbindungen, damit die Prüfung des Zertifikats weiß, wer gemeint ist. Aus der Verbindung selbst
// geht das nicht hervor: Für eine IP-Adresse schickt TLS keinen Namen mit, und ohne ihn gälte jedes Zertifikat eines bekannten Ausstellers.
type serverTransport struct {
	verify func(host string, state tls.ConnectionState) error
	mu     sync.Mutex
	hosts  map[string]*http.Transport
}

func (s *serverTransport) RoundTrip(r *http.Request) (*http.Response, error) {
	return s.to(r.URL.Hostname()).RoundTrip(r)
}

func (s *serverTransport) to(host string) *http.Transport {
	s.mu.Lock()
	defer s.mu.Unlock()
	if t := s.hosts[host]; t != nil {
		return t
	}
	t := http.DefaultTransport.(*http.Transport).Clone()
	t.TLSHandshakeTimeout = 20 * time.Second
	t.ResponseHeaderTimeout = 60 * time.Second
	t.ForceAttemptHTTP2 = false
	t.TLSClientConfig = &tls.Config{MinVersion: tls.VersionTLS12, NextProtos: []string{"http/1.1"}, InsecureSkipVerify: true,
		VerifyConnection: func(state tls.ConnectionState) error { return s.verify(cmp.Or(state.ServerName, host), state) }}
	if s.hosts == nil {
		s.hosts = map[string]*http.Transport{}
	}
	s.hosts[host] = t
	return t
}

func (c *config) verify(host string, state tls.ConnectionState) error {
	err := c.check(host, state)
	if err != nil && len(state.PeerCertificates) > 0 {
		if c.isProven(thumbprintOf(state)) {
			return nil
		}
		c.refused.Store(true)
	}
	return err
}

func (c *config) check(host string, state tls.ConnectionState) error {
	if len(state.PeerCertificates) == 0 {
		return errors.New("der Server zeigt kein Zertifikat")
	}
	leaf := state.PeerCertificates[0]
	if pinned := hexOnly(c.ServerCertificateThumbprint); pinned != "" {
		sum := sha256.Sum256(leaf.Raw)
		if subtle.ConstantTimeCompare([]byte(hex.EncodeToString(sum[:])), []byte(pinned)) != 1 {
			return errors.New("das Zertifikat des Servers passt nicht zum hinterlegten Fingerabdruck")
		}
		return nil
	}
	options := x509.VerifyOptions{DNSName: host, Intermediates: x509.NewCertPool()}
	for _, cert := range state.PeerCertificates[1:] {
		options.Intermediates.AddCert(cert)
	}
	_, err := leaf.Verify(options)
	var unknown x509.UnknownAuthorityError
	var noRoots x509.SystemRootsError
	if err == nil || !errors.As(err, &unknown) && !errors.As(err, &noRoots) {
		return err
	}
	// Älteren NAS und Routern fehlen heutige Aussteller. Dann gilt die mitgelieferte Liste von Mozilla.
	options.Roots = x509.NewCertPool()
	for root := range bundle.Roots() {
		cert, parse := x509.ParseCertificate(root.Certificate)
		if parse != nil {
			continue
		}
		if root.Constraint != nil {
			options.Roots.AddCertWithConstraint(cert, root.Constraint)
		} else {
			options.Roots.AddCert(cert)
		}
	}
	_, err = leaf.Verify(options)
	return err
}

func hexOnly(s string) string {
	return strings.Map(func(r rune) rune {
		if r >= '0' && r <= '9' || r >= 'a' && r <= 'f' {
			return r
		}
		return -1
	}, strings.ToLower(s))
}

// ---- Zugangsdaten ----

type agentState struct {
	AgentID         string `json:"AgentId"`
	AgentSecret     string
	ServerURL       string  `json:"ServerUrl"`
	UpdatePublicKey *string `json:",omitempty"`
	// Adressen des Servers, die Hauptadresse zuerst, siehe address.go.
	Addresses []string `json:",omitempty"`
	// Fingerabdruck des Zertifikats, das der Server zuletzt nachgewiesen hat, siehe certificate.go.
	ServerCertificate *string `json:",omitempty"`
}

func (c *config) loadState() *agentState {
	data, err := os.ReadFile(c.path("state.json"))
	if err != nil {
		return nil
	}
	s := &agentState{}
	if json.Unmarshal(data, s) != nil || s.AgentID == "" || s.AgentSecret == "" || s.ServerURL == "" {
		return nil
	}
	return s
}

func (c *config) saveState(s *agentState) error {
	data, _ := json.MarshalIndent(s, "", "  ")
	return writeFile(c.path("state.json"), data, 0o600)
}

func (s *agentState) headers() http.Header {
	return http.Header{"X-Bastion-Agent-Id": {s.AgentID}, "X-Bastion-Agent-Secret": {s.AgentSecret}}
}

// writeFile schreibt erst daneben und benennt dann um, damit nach einem Stromausfall keine halbe Datei übrig bleibt.
func writeFile(path string, data []byte, mode os.FileMode) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o700); err != nil {
		return err
	}
	tmp := path + ".tmp"
	f, err := os.OpenFile(tmp, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, mode)
	if err != nil {
		return err
	}
	_ = f.Chmod(mode)
	_, err = f.Write(data)
	if err == nil {
		err = f.Sync()
	}
	if closing := f.Close(); err == nil {
		err = closing
	}
	if err == nil {
		err = os.Rename(tmp, path)
	}
	if err != nil {
		os.Remove(tmp)
	}
	return err
}

// ---- Prozessnummer, für den Wächter eines Updates und gegen zwei Agents zugleich ----

func (c *config) pidFile() string { return c.path("agent.pid") }

func writePid(c *config) { _ = writeFile(c.pidFile(), []byte(strconv.Itoa(os.Getpid())), 0o644) }

func removePid(c *config) {
	if readPid(c) == os.Getpid() {
		os.Remove(c.pidFile())
	}
}

func readPid(c *config) int {
	data, err := os.ReadFile(c.pidFile())
	if err != nil {
		return 0
	}
	pid, _ := strconv.Atoi(strings.TrimSpace(string(data)))
	return pid
}

func otherInstance(c *config) int {
	if pid := readPid(c); pid > 1 && pid != os.Getpid() && isAgentProcess(pid) {
		return pid
	}
	return 0
}

// ownRid nennt das Paket, aus dem dieser Agent stammt. „go-“ trennt es vom .NET-Agent für dasselbe System.
func ownRid() string {
	if rid != "" {
		return rid
	}
	return "go-" + runtime.GOOS + "-" + architecture()
}

// architecture nennt die Architektur so wie .NET.
func architecture() string {
	switch runtime.GOARCH {
	case "amd64":
		return "x64"
	case "386":
		return "x86"
	}
	return runtime.GOARCH
}
