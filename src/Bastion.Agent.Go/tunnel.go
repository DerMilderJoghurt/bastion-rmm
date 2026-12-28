package main

import (
	"bytes"
	"compress/flate"
	"compress/gzip"
	"compress/zlib"
	"context"
	"crypto/tls"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
)

// „URL im Agentennetz öffnen“: nimmt HTTP-Anfragen vom Server entgegen, stellt sie an das Ziel im Netz des Geräts und schickt die Antworten
// zurück. Weiterleitungen und Cookies erledigt der Browser über den Server. Siehe RemoteTunnelProtocol in RemoteChannelProtocol.cs.
const (
	tunnelHead     = 0x80
	tunnelBody     = 0x81
	tunnelEnd      = 0x82
	tunnelCancel   = 0x83
	tunnelResponse = 0x90
	tunnelContent  = 0x91
	tunnelDone     = 0x92
	tunnelError    = 0x93

	tunnelChunk = 64 * 1024
	tunnelMax   = 32
	tunnelConns = 6
)

type tunnelRequest struct {
	Method  string     `json:"method"`
	Path    string     `json:"path"`
	Headers [][]string `json:"headers"`
	HasBody bool       `json:"hasBody"`
	Origin  string     `json:"origin"`
}

type tunnelPending struct {
	body   *io.PipeWriter
	cancel context.CancelFunc
}

func tunnelTarget(text string) (*url.URL, error) {
	text = strings.TrimSpace(text)
	if !strings.Contains(text, "://") {
		text = "http://" + text
	}
	u, err := url.Parse(text)
	if err != nil || len(text) > 2000 || u.Scheme != "http" && u.Scheme != "https" || u.Hostname() == "" || u.User != nil {
		return nil, errors.New("ungültiges Ziel für den Tunnel")
	}
	return u, nil
}

func tunnelChannel(ctx context.Context, _ feature.Host, c feature.Channel, option string) error {
	target, err := tunnelTarget(option)
	if err != nil {
		return err
	}
	ctx, stop := context.WithCancel(ctx)
	defer stop()
	logs.Info("Tunnel", "Tunnel zu %s geöffnet", target.Host)
	defer logs.Info("Tunnel", "Tunnel zu %s geschlossen", target.Host)
	transport := &http.Transport{
		// Geräte im Netz haben meist selbst ausgestellte Zertifikate und manche nur noch alte Verfahren.
		TLSClientConfig:     &tls.Config{InsecureSkipVerify: true, MinVersion: tls.VersionTLS10},
		DialContext:         (&net.Dialer{Timeout: 10 * time.Second}).DialContext,
		TLSHandshakeTimeout: 15 * time.Second,
		IdleConnTimeout:     30 * time.Second,
		DisableCompression:  true,
		// Mehr öffnet auch ein Browser nicht. Kleine Geräte lehnen weitere Verbindungen ab, dann fehlen einzelne Skripte und Stylesheets.
		MaxConnsPerHost: tunnelConns,
	}
	defer transport.CloseIdleConnections()

	var mu sync.Mutex
	requests := map[uint32]*tunnelPending{}
	var failed atomic.Int32
	finish := func(id uint32) {
		mu.Lock()
		defer mu.Unlock()
		if p := requests[id]; p != nil {
			p.cancel()
			delete(requests, id)
		}
	}
	for {
		m, err := c.Receive(ctx)
		if err != nil {
			return err
		}
		if len(m) < 5 {
			continue
		}
		id := binary.LittleEndian.Uint32(m[1:])
		mu.Lock()
		p, count := requests[id], len(requests)
		mu.Unlock()
		switch m[0] {
		case tunnelHead:
			var head tunnelRequest
			if json.Unmarshal(m[5:], &head) != nil {
				return errors.New("unverständliche Anfrage")
			}
			if count >= tunnelMax || p != nil {
				_ = c.SendID(tunnelError, id, []byte("Zu viele gleichzeitige Anfragen."))
				continue
			}
			p = &tunnelPending{}
			var part context.Context
			part, p.cancel = context.WithCancel(ctx)
			var body io.Reader
			if head.HasBody {
				var reader *io.PipeReader
				reader, p.body = io.Pipe()
				body = reader
				context.AfterFunc(part, func() { reader.CloseWithError(context.Canceled) })
			}
			mu.Lock()
			requests[id] = p
			mu.Unlock()
			go func() {
				defer finish(id)
				if err := tunnelServe(part, transport, c, id, target, &head, body); err != nil && part.Err() == nil {
					asked := target
					if u, err := tunnelTarget(head.Origin); err == nil {
						asked = u
					}
					reason := tunnelReason(asked, err)
					if failed.Add(1) <= 20 { // ohne die Angaben hinter „?“, dort können Tokens stehen
						path, _, _ := strings.Cut(head.Path, "?")
						logs.Info("Tunnel", "%s %s nicht geladen: %s", head.Method, path, reason)
					}
					_ = c.SendID(tunnelError, id, []byte(reason))
				}
			}()
		case tunnelBody:
			if p != nil && p.body != nil {
				_, _ = p.body.Write(m[5:]) // wartet, wenn das Ziel langsam liest
			}
		case tunnelEnd:
			if p != nil && p.body != nil {
				p.body.Close()
			}
		case tunnelCancel:
			finish(id)
		}
	}
}

func tunnelReason(target *url.URL, err error) string {
	var wrong *net.OpError
	if errors.As(err, &wrong) && wrong.Op == "dial" {
		return fmt.Sprintf("%s nicht erreichbar: %s", target.Host, netReason(err))
	}
	return fmt.Sprintf("%s: %s", target.Host, netReason(err))
}

var tunnelSkip = map[string]bool{"host": true, "connection": true, "keep-alive": true, "proxy-connection": true, "transfer-encoding": true, "te": true, "trailer": true, "upgrade": true, "accept-encoding": true, "cookie2": true, "content-length": true}

func tunnelServe(ctx context.Context, transport http.RoundTripper, c feature.Channel, id uint32, target *url.URL, head *tunnelRequest, body io.Reader) error {
	// Anderer Host nach einer Umleitung: gleiche Rechte wie das Ziel, der Benutzer könnte ihn ebenso direkt eingeben.
	if u, err := tunnelTarget(head.Origin); head.Origin != "" && err == nil {
		target = u
	}
	path, err := url.Parse("/" + strings.TrimLeft(head.Path, "/"))
	if err != nil {
		return errors.New("ungültige Adresse")
	}
	path.Scheme, path.Host = target.Scheme, target.Host
	r, err := http.NewRequestWithContext(ctx, head.Method, path.String(), body)
	if err != nil {
		return errors.New("ungültige Anfrage")
	}
	r.Header.Set("User-Agent", "") // sonst nennt Go sich selbst, wenn der Browser nichts mitschickt
	for _, h := range head.Headers {
		if len(h) != 2 {
			continue
		}
		name := strings.ToLower(h[0])
		if name == "content-length" && body != nil {
			// Viele Webserver in Geräten können keine Anfrage ohne Länge.
			if n, err := strconv.ParseInt(h[1], 10, 64); err == nil && n >= 0 {
				r.ContentLength = n
				if n == 0 {
					r.Body = http.NoBody
				}
			}
		}
		if !tunnelSkip[name] {
			if name == "user-agent" {
				r.Header.Del("User-Agent")
			}
			r.Header.Add(h[0], h[1])
		}
	}
	r.Header.Set("Accept-Encoding", "gzip, deflate")
	response, err := transport.RoundTrip(r)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	content := decoded(response)
	headers := [][2]string{}
	for name, values := range response.Header {
		for _, v := range values {
			headers = append(headers, [2]string{name, v})
		}
	}
	data, _ := json.Marshal(map[string]any{"status": response.StatusCode, "headers": headers})
	if err := c.SendID(tunnelResponse, id, data); err != nil {
		return err
	}
	buffer := make([]byte, tunnelChunk)
	for {
		n, err := content.Read(buffer)
		if n > 0 {
			if err := c.SendID(tunnelContent, id, buffer[:n]); err != nil {
				return err
			}
		}
		if errors.Is(err, io.EOF) {
			return c.SendID(tunnelDone, id, nil)
		}
		if err != nil {
			return err
		}
	}
}

// decoded packt die Antwort aus, damit der Server Adressen darin umschreiben kann.
func decoded(r *http.Response) io.Reader {
	kind := strings.ToLower(strings.TrimSpace(r.Header.Get("Content-Encoding")))
	if kind != "gzip" && kind != "x-gzip" && kind != "deflate" {
		return r.Body
	}
	start := make([]byte, 2)
	n, _ := io.ReadFull(r.Body, start)
	whole := io.MultiReader(bytes.NewReader(start[:n]), r.Body)
	if n < 2 {
		return whole // HEAD, 304 oder leer
	}
	var out io.Reader
	var err error
	if kind == "deflate" {
		if start[0]&0x0f == 8 && (uint(start[0])<<8|uint(start[1]))%31 == 0 {
			out, err = zlib.NewReader(whole)
		} else {
			out = flate.NewReader(whole) // manche Server lassen den Vorspann weg
		}
	} else {
		out, err = gzip.NewReader(whole)
	}
	if err != nil {
		return whole
	}
	r.Header.Del("Content-Encoding")
	r.Header.Del("Content-Length")
	return out
}
