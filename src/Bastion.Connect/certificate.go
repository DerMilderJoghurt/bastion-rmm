package main

import (
	"context"
	"crypto/ed25519"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"io"
	"net/http"
	"net/url"
	"strings"
	"time"
)

func thumbprintOf(cs tls.ConnectionState) string {
	if len(cs.PeerCertificates) == 0 {
		return ""
	}
	sum := sha256.Sum256(cs.PeerCertificates[0].Raw)
	return hex.EncodeToString(sum[:])
}

// tlsConfig: Ein selbstsigniertes Zertifikat gilt nur mit genau dem Fingerabdruck, der im Setup steckt. Ohne Fingerabdruck zählt die übliche Prüfung.
// Passt beides nicht, darf der Server zeigen, dass das neue Zertifikat seines ist (ab 1.24).
func tlsConfig(s Server) *tls.Config {
	want := strings.ToLower(s.Thumbprint)
	if want == "" && s.Sign == "" {
		return &tls.Config{MinVersion: tls.VersionTLS12}
	}
	return &tls.Config{
		MinVersion:         tls.VersionTLS12,
		InsecureSkipVerify: true,
		VerifyConnection: func(cs tls.ConnectionState) error {
			sum := thumbprintOf(cs)
			if sum == "" {
				return errors.New("Der Server zeigt kein Zertifikat.")
			}
			if want != "" && sum == want || want == "" && usual(s, cs) == nil || proves(s, sum) {
				return nil
			}
			return errors.New("Das Zertifikat des Servers ist nicht das erwartete.")
		},
	}
}

func usual(s Server, cs tls.ConnectionState) error {
	u, err := url.Parse(s.URL)
	if err != nil {
		return err
	}
	options := x509.VerifyOptions{DNSName: u.Hostname(), Intermediates: x509.NewCertPool()}
	for _, cert := range cs.PeerCertificates[1:] {
		options.Intermediates.AddCert(cert)
	}
	_, err = cs.PeerCertificates[0].Verify(options)
	return err
}

// proves: Der Server unterschreibt eine Zufallszahl zusammen mit dem Fingerabdruck seines Zertifikats. Wer nur dazwischen sitzt, hat ein anderes Zertifikat,
// und die Unterschrift passt nicht dazu. Dasselbe steht in ServerCertificateProof.cs.
func proves(s Server, sum string) bool {
	public, err := base64.StdEncoding.DecodeString(s.Sign)
	if err != nil || len(public) != ed25519.PublicKeySize || !strings.HasPrefix(s.URL, "https://") {
		return false
	}
	raw := make([]byte, 32)
	rand.Read(raw)
	nonce := hex.EncodeToString(raw)
	ctx, stop := context.WithTimeout(context.Background(), 8*time.Second)
	defer stop()
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, s.URL+"/api/server/certificate?nonce="+nonce, nil)
	if err != nil {
		return false
	}
	client := http.Client{CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
		Transport: &http.Transport{Proxy: http.ProxyFromEnvironment, DisableKeepAlives: true, TLSClientConfig: &tls.Config{MinVersion: tls.VersionTLS12, InsecureSkipVerify: true,
			VerifyConnection: func(cs tls.ConnectionState) error {
				if thumbprintOf(cs) != sum {
					return errors.New("Das Zertifikat wechselt.")
				}
				return nil
			}}}}
	response, err := client.Do(request)
	if err != nil {
		return false
	}
	defer response.Body.Close()
	answer, _ := io.ReadAll(io.LimitReader(response.Body, 1024))
	signature, err := base64.StdEncoding.DecodeString(strings.TrimSpace(string(answer)))
	return response.StatusCode == http.StatusOK && err == nil && ed25519.Verify(public, []byte("bastion-server-certificate:v1\n"+nonce+"\n"+sum), signature)
}
