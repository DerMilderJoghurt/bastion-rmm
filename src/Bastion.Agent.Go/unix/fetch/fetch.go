// Package fetch ruft Adressen aus dem Internet ab, auch solche, die eine fremde App vorgibt: nur https, nur öffentliche
// Adressen, feste Grenze für Größe und Zeit, Weiterleitungen nur auf https.
package fetch

import (
	"context"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"os"
	"strings"
	"time"
)

const Agent = "Bastion-Agent"

var client = &http.Client{
	Transport: &http.Transport{TLSHandshakeTimeout: 10 * time.Second, IdleConnTimeout: 30 * time.Second, DialContext: dialPublic},
	CheckRedirect: func(r *http.Request, via []*http.Request) error {
		if len(via) > 4 {
			return errors.New("Zu viele Weiterleitungen.")
		}
		return check(r.URL)
	},
}

func check(u *url.URL) error {
	host := u.Hostname()
	if _, err := netip.ParseAddr(host); u.Scheme != "https" || err == nil || u.User != nil || !strings.Contains(host, ".") || u.Port() != "" && u.Port() != "443" {
		return errors.New("Die Adresse ist nicht erlaubt.")
	}
	return nil
}

// Der Name wird hier aufgelöst und nur zu öffentlichen Adressen verbunden, damit eine App nicht ins eigene Netz zeigen kann.
func dialPublic(ctx context.Context, _, address string) (net.Conn, error) {
	host, port, err := net.SplitHostPort(address)
	if err != nil {
		return nil, err
	}
	all, err := net.DefaultResolver.LookupNetIP(ctx, "ip", host)
	if err != nil {
		return nil, err
	}
	last := errors.New("Die Adresse zeigt nicht ins Internet.")
	for _, ip := range all {
		if ip = ip.Unmap(); !Public(ip) {
			continue
		}
		conn, err := (&net.Dialer{Timeout: 10 * time.Second}).DialContext(ctx, "tcp", net.JoinHostPort(ip.String(), port))
		if err == nil {
			return conn, nil
		}
		last = err
	}
	return nil, last
}

var shared = netip.MustParsePrefix("100.64.0.0/10")

func Public(ip netip.Addr) bool {
	if ip.Is6() {
		return netip.MustParsePrefix("2000::/3").Contains(ip)
	}
	return !ip.IsLoopback() && !ip.IsPrivate() && !ip.IsLinkLocalUnicast() && !shared.Contains(ip) && ip.As4()[0] != 0 && ip.As4()[0] < 224
}

// Get lädt den Inhalt einer öffentlichen Adresse.
func Get(ctx context.Context, address string, limit int64, timeout time.Duration) ([]byte, error) {
	u, err := url.Parse(address)
	if err != nil {
		return nil, errors.New("Die Adresse ist nicht erlaubt.")
	}
	if err := check(u); err != nil {
		return nil, err
	}
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	return read(ctx, client, address, limit)
}

// API fragt eine Adresse, die im Programm fest steht. Hier gilt auch ein eingerichteter Proxy.
func API(ctx context.Context, address string, limit int64, timeout time.Duration) ([]byte, error) {
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	return read(ctx, http.DefaultClient, address, limit)
}

func open(ctx context.Context, c *http.Client, address string) (*http.Response, error) {
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, address, nil)
	if err != nil {
		return nil, err
	}
	request.Header.Set("User-Agent", Agent)
	answer, err := c.Do(request)
	if err != nil {
		return nil, err
	}
	if answer.StatusCode != http.StatusOK {
		answer.Body.Close()
		return nil, fmt.Errorf("Der Server antwortet mit %s.", answer.Status)
	}
	return answer, nil
}

func read(ctx context.Context, c *http.Client, address string, limit int64) ([]byte, error) {
	answer, err := open(ctx, c, address)
	if err != nil {
		return nil, err
	}
	defer answer.Body.Close()
	data, err := io.ReadAll(io.LimitReader(answer.Body, limit+1))
	if err == nil && int64(len(data)) > limit {
		err = errors.New("Die Antwort ist zu groß.")
	}
	return data, err
}

// Save lädt eine fest im Programm stehende Adresse in eine Datei.
func Save(ctx context.Context, address, file string, limit int64, timeout time.Duration) error {
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	answer, err := open(ctx, http.DefaultClient, address)
	if err != nil {
		return err
	}
	defer answer.Body.Close()
	out, err := os.OpenFile(file, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return err
	}
	n, err := io.Copy(out, io.LimitReader(answer.Body, limit+1))
	if err == nil && n > limit {
		err = errors.New("Die Antwort ist zu groß.")
	}
	return errors.Join(err, out.Close())
}
