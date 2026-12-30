package main

import (
	"context"
	"crypto/ed25519"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"io"
	"net/http"
	"strings"
	"time"

	"bastion-agent/logs"
)

// Das Zertifikat des Servers darf wechseln, ohne dass ein Gerät die Verbindung verliert (ab 0.108.0). Sieht der Agent eines, das er nicht kennt, schickt er eine
// Zufallszahl. Der Server unterschreibt sie zusammen mit dem Fingerabdruck seines Zertifikats, mit dem Schlüssel, den der Agent beim ersten Verbinden gemerkt hat.
// Wer nur dazwischen sitzt, hat ein anderes Zertifikat, und die Unterschrift passt nicht dazu. Dasselbe steht in ServerCertificateValidator.cs.

const certificatePath = "/api/server/certificate"

func thumbprintOf(state tls.ConnectionState) string {
	sum := sha256.Sum256(state.PeerCertificates[0].Raw)
	return hex.EncodeToString(sum[:])
}

func (c *config) isProven(thumbprint string) bool {
	if known := c.proven.Load(); known != nil && *known == thumbprint {
		return true
	}
	if state := c.loadState(); state != nil && state.ServerCertificate != nil && hexOnly(*state.ServerCertificate) == thumbprint {
		c.proven.Store(&thumbprint)
		return true
	}
	return false
}

// pinned nennt den Fingerabdruck für Programme, die der Agent startet. Leer = die übliche Prüfung genügt.
func (c *config) pinned() string {
	if state := c.loadState(); state != nil && state.ServerCertificate != nil && *state.ServerCertificate != "" {
		return hexOnly(*state.ServerCertificate)
	}
	return hexOnly(c.ServerCertificateThumbprint)
}

// proveCertificate lässt sich zeigen, dass ein unbekanntes Zertifikat vom eigenen Server stammt, und merkt es sich dann. Geheimes schickt der Agent dabei nicht.
func (c *config) proveCertificate(ctx context.Context, address string) bool {
	c.refused.Store(false)
	state := c.loadState()
	base, err := c.server(address)
	if err != nil || base.Scheme != "https" || state == nil || state.UpdatePublicKey == nil {
		return false
	}
	public, err := base64.StdEncoding.DecodeString(*state.UpdatePublicKey)
	if err != nil || len(public) != ed25519.PublicKeySize {
		return false
	}
	raw := make([]byte, 32)
	rand.Read(raw)
	nonce, seen := hex.EncodeToString(raw), ""
	ctx, stop := context.WithTimeout(ctx, 15*time.Second)
	defer stop()
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, base.String()+certificatePath+"?nonce="+nonce, nil)
	if err != nil {
		return false
	}
	client := http.Client{CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
		Transport: &http.Transport{Proxy: http.ProxyFromEnvironment, DisableKeepAlives: true, TLSClientConfig: &tls.Config{MinVersion: tls.VersionTLS12, InsecureSkipVerify: true,
			VerifyConnection: func(state tls.ConnectionState) error {
				if len(state.PeerCertificates) == 0 {
					return errors.New("der Server zeigt kein Zertifikat")
				}
				seen = thumbprintOf(state)
				return nil
			}}}}
	response, err := client.Do(request)
	if err != nil {
		logs.Debug("Verbindung", "Zertifikat unter %s nicht geprüft: %v", address, err)
		return false
	}
	defer response.Body.Close()
	answer, _ := io.ReadAll(io.LimitReader(response.Body, 1024))
	signature, err := base64.StdEncoding.DecodeString(strings.TrimSpace(string(answer)))
	if response.StatusCode != http.StatusOK || err != nil || !ed25519.Verify(public, []byte("bastion-server-certificate:v1\n"+nonce+"\n"+seen), signature) {
		logs.Warn("Verbindung", "Unter %s steht ein unbekanntes Zertifikat, und der Server kann nicht zeigen, dass es seines ist", address)
		return false
	}
	logs.Info("Verbindung", "Der Server hat ein neues Zertifikat und hat gezeigt, dass es seines ist: %s", seen)
	c.proven.Store(&seen)
	if state = c.loadState(); state != nil {
		state.ServerCertificate = &seen
		if err := c.saveState(state); err != nil {
			logs.Warn("Verbindung", "Zertifikat des Servers nicht gespeichert: %v", err)
		}
	}
	return true
}
