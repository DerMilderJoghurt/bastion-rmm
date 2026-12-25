//go:build unix

package speed

import (
	"context"
	"crypto/rand"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/coder/websocket"

	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// client misst mit Measurement Lab. Eine einzelne Verbindung misst das Protokoll ndt7 (github.com/m-lab/ndt-server/blob/main/spec/ndt7-protocol.md),
// mehrere zugleich throughput1 (github.com/m-lab/msak). M-Lab erlaubt das ausdrücklich in eigenen Programmen, höchstens 40 Messungen am Tag
// je Anschluss und nur mit Zustimmung (measurementlab.net/aup).
type client struct {
	agent, version string
	// Nur für Tests: Adresse, die den Messserver nennt, und Server außerhalb von M-Lab.
	locate  string
	anyHost bool
}

type method struct{ path, protocol, down, up string }

var (
	single = method{"ndt/ndt7", "net.measurementlab.ndt.v7", "wss:///ndt/v7/download", "wss:///ndt/v7/upload"}
	multi  = method{"msak/throughput1", "net.measurementlab.throughput.v1", "wss:///throughput/v1/download", "wss:///throughput/v1/upload"}
)

const (
	// Eine Richtung dauert zehn Sekunden, nach dreizehn darf jede Seite abbrechen.
	give = 13 * time.Second
	// Einzeln werden die Nachrichten bis 16 MB groß, mehrfach bis 1 MB.
	maxSingle, maxMulti = 1 << 24, 1 << 20
)

var errAborted = errors.New("Der Messserver von M-Lab hat die Messung abgebrochen.")

type station struct{ down, up, place string }

func (c *client) run(ctx context.Context, p *progress, streams int) error {
	m := single
	if streams > 1 {
		m = multi
	}
	s, err := c.find(ctx, m)
	if err != nil {
		return err
	}
	if streams > 1 {
		s.down, s.up = streamURL(s.down, streams, c.version), streamURL(s.up, streams, c.version)
	}
	p.set(func(p *progress) { p.place, p.phase = s.place, "download" })
	if err = c.download(ctx, m, s.down, streams, p); err != nil {
		return err
	}
	p.set(func(p *progress) { p.phase, p.percent = "upload", 50 })
	return c.upload(ctx, m, s.up, streams, p)
}

func (c *client) find(ctx context.Context, m method) (*station, error) {
	ctx, stop := context.WithTimeout(ctx, 15*time.Second)
	defer stop()
	at := tool.FirstOf(c.locate, "https://locate.measurementlab.net/v2/nearest/"+m.path+"?client_name=bastion-rmm")
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, at, nil)
	if err != nil {
		return nil, err
	}
	request.Header.Set("User-Agent", c.agent)
	reply, err := http.DefaultClient.Do(request)
	if err != nil {
		return nil, err
	}
	defer reply.Body.Close()
	switch {
	case reply.StatusCode == http.StatusNoContent, reply.StatusCode == http.StatusTooManyRequests:
		return nil, errors.New("M-Lab hat gerade keinen freien Messserver, oder von diesem Anschluss wurde heute schon zu oft gemessen. Bitte später noch einmal versuchen.")
	case reply.StatusCode < 200 || reply.StatusCode > 299:
		return nil, fmt.Errorf("M-Lab nennt keinen Messserver (Fehler %d).", reply.StatusCode)
	}
	data, err := io.ReadAll(io.LimitReader(reply.Body, 1<<20))
	if err != nil {
		return nil, err
	}
	if s := parseStation(data, m, c.anyHost); s != nil {
		return s, nil
	}
	return nil, errors.New("M-Lab nennt keinen Messserver, den der Agent nutzen kann.")
}

func parseStation(data []byte, m method, anyHost bool) *station {
	var found struct {
		Results []struct {
			Location struct{ City, Country string }
			Urls     map[string]string
		}
	}
	if sys.Unmarshal(data, &found) != nil {
		return nil
	}
	good := func(text string) bool {
		at, err := url.Parse(text)
		if err != nil || at.Host == "" {
			return false
		}
		host := strings.ToLower(at.Hostname())
		return anyHost || at.Scheme == "wss" && (strings.HasSuffix(host, ".measurement-lab.org") || strings.HasSuffix(host, ".measurementlab.net"))
	}
	for _, r := range found.Results {
		s := station{down: r.Urls[m.down], up: r.Urls[m.up]}
		if !good(s.down) || !good(s.up) {
			continue
		}
		s.place = strings.Trim(r.Location.City+", "+r.Location.Country, ", ")
		if len(s.place) > 100 {
			s.place = ""
		}
		return &s
	}
	return nil
}

// streamURL: Alle Verbindungen gehen zum selben Server und gehören dort zu einer Messung.
func streamURL(at string, streams int, version string) string {
	join := "?"
	if strings.Contains(at, "?") {
		join = "&"
	}
	return fmt.Sprintf("%s%sstreams=%d&cc=bbr&bytes=0&duration=%d&client_name=bastion-rmm&client_version=%s", at, join, streams, duration.Milliseconds(), url.QueryEscape(version))
}

func (c *client) connect(ctx context.Context, m method, at string, count int) ([]*websocket.Conn, error) {
	limited, stop := context.WithTimeout(ctx, 10*time.Second)
	defer stop()
	sockets := make([]*websocket.Conn, count)
	err := <-parallel(count, func(i int) error {
		socket, _, err := websocket.Dial(limited, at, &websocket.DialOptions{Subprotocols: []string{m.protocol}, HTTPHeader: http.Header{"User-Agent": {c.agent}}})
		if err == nil {
			socket.SetReadLimit(-1)
			sockets[i] = socket
		}
		return err
	})
	if err == nil {
		return sockets, nil
	}
	closeAll(sockets)
	if limited.Err() != nil && ctx.Err() == nil {
		return nil, errors.New("Der Messserver von M-Lab antwortet nicht.")
	}
	// Mehrere Verbindungen scheitern meist alle am selben. Ein Grund reicht.
	first, _, _ := strings.Cut(err.Error(), "\n")
	return nil, errors.New(first)
}

func closeAll(sockets []*websocket.Conn) {
	for _, s := range sockets {
		if s != nil {
			_ = s.CloseNow()
		}
	}
}

func (c *client) download(ctx context.Context, m method, at string, streams int, p *progress) error {
	sockets, err := c.connect(ctx, m, at, streams)
	if err != nil {
		return err
	}
	defer closeAll(sockets)
	limited, stop := context.WithTimeout(ctx, give)
	defer stop()
	start := time.Now()
	var mu sync.Mutex
	var best int64
	done := parallel(streams, func(i int) error {
		read(limited, sockets[i], func(n int) { p.bytesDown.Add(int64(n)) }, func(note []byte) {
			if n := number(note, "MinRTT"); n > 0 {
				mu.Lock()
				if best == 0 || n < best {
					best = n
				}
				p.set(func(p *progress) { p.latency = max(0.1, millis(time.Duration(best)*time.Microsecond)) })
				mu.Unlock()
			}
		})
		return nil
	})
	// Der Server beendet jede Verbindung nach der gewünschten Zeit. Mehrere zählen nur, solange alle laufen.
	longest := give
	if streams > 1 {
		longest = duration
	}
	clock := time.NewTicker(tick)
	defer clock.Stop()
	for running := true; running && time.Since(start) < longest; {
		select {
		case <-done:
			running = false
		case <-clock.C:
		}
		took := time.Since(start)
		p.set(func(p *progress) { p.down, p.percent = rate(p.bytesDown.Load(), took), min(50, int(50*took/duration)) })
	}
	if ctx.Err() != nil {
		return ctx.Err()
	}
	if time.Since(start) < time.Second || p.bytesDown.Load() == 0 {
		return errAborted
	}
	return nil
}

func (c *client) upload(ctx context.Context, m method, at string, streams int, p *progress) error {
	sockets, err := c.connect(ctx, m, at, streams)
	if err != nil {
		return err
	}
	defer closeAll(sockets)
	limited, stop := context.WithTimeout(ctx, give)
	defer stop()
	most, size := maxSingle, 1<<13
	if streams > 1 {
		most, size = maxMulti, 1<<10
	}
	data := make([]byte, most)
	_, _ = rand.Read(data)
	// Was der Server je Verbindung empfangen hat, nicht was hier abgeschickt wurde.
	seen := make([]atomic.Int64, streams)
	received := func() (total int64, all bool) {
		all = true
		for i := range seen {
			n := seen[i].Load()
			total, all = total+n, all && n > 0
		}
		return
	}
	start := time.Now()
	sending := make([]time.Duration, streams)
	done := parallel(streams, func(i int) error {
		socket, size, sent := sockets[i], size, 0
		reading := make(chan struct{})
		go func() {
			defer close(reading)
			read(limited, socket, func(int) {}, func(note []byte) {
				if n := receivedRate(note); n > 0 {
					seen[i].Store(n)
				}
			})
		}()
		for time.Since(start) < duration {
			// Der Server darf früher schließen, sobald das Ergebnis feststeht.
			if socket.Write(limited, websocket.MessageBinary, data[:size]) != nil {
				break
			}
			sent += size
			p.bytesUp.Add(int64(size))
			if size < most && size < sent/16 {
				size *= 2
			}
		}
		sending[i] = time.Since(start)
		// Der letzte Stand des Servers kommt noch. Schließt er nicht selbst, macht es der Agent.
		select {
		case <-reading:
		case <-time.After(time.Second):
			_ = socket.Close(websocket.StatusNormalClosure, "")
			<-reading
		}
		return nil
	})
	clock := time.NewTicker(tick)
	defer clock.Stop()
	for running := true; running; {
		select {
		case <-done:
			running = false
		case <-clock.C:
			took := time.Since(start)
			total, all := received()
			p.set(func(p *progress) {
				if p.percent = 50 + min(49, int(50*took/duration)); all {
					p.up = total
				} else if took <= duration {
					p.up = rate(p.bytesUp.Load(), took)
				}
			})
		}
	}
	if ctx.Err() != nil {
		return ctx.Err()
	}
	took := slices.Max(sending)
	if took < time.Second || p.bytesUp.Load() == 0 {
		return errAborted
	}
	total, _ := received()
	if total == 0 {
		total = rate(p.bytesUp.Load(), took)
	}
	p.set(func(p *progress) { p.up = total })
	return nil
}

// read liest bis zum Ende der Messung. Binäre Nachrichten sind Messdaten, Textnachrichten der Stand aus Sicht des Servers.
func read(ctx context.Context, socket *websocket.Conn, count func(int), note func([]byte)) {
	buffer := make([]byte, 128<<10)
	for {
		kind, body, err := socket.Reader(ctx)
		if err != nil {
			return
		}
		var text []byte
		for {
			n, err := body.Read(buffer)
			count(n)
			if kind == websocket.MessageText && len(text) < 64<<10 {
				text = append(text, buffer[:n]...)
			}
			if err == io.EOF {
				break
			}
			if err != nil {
				return
			}
		}
		if kind == websocket.MessageText {
			note(text)
		}
	}
}

// number ist eine Zahl aus dem Teil „TCPInfo“ einer Nachricht des Servers.
func number(note []byte, name string) int64 {
	var m struct {
		TCPInfo map[string]json.RawMessage
	}
	var n int64
	if json.Unmarshal(note, &m) != nil || json.Unmarshal(m.TCPInfo[name], &n) != nil {
		return 0
	}
	return n
}

// receivedRate sind Bit pro Sekunde aus einer Nachricht: throughput1 nennt sie in „Application“, ndt7 in „TCPInfo“.
func receivedRate(note []byte) int64 {
	var m struct {
		Application struct{ BytesReceived int64 }
		ElapsedTime int64
	}
	if json.Unmarshal(note, &m) == nil && m.Application.BytesReceived > 0 && m.ElapsedTime > 0 {
		return rate(m.Application.BytesReceived, time.Duration(m.ElapsedTime)*time.Microsecond)
	}
	if bytes, took := number(note, "BytesReceived"), number(note, "ElapsedTime"); bytes > 0 && took > 0 {
		return rate(bytes, time.Duration(took)*time.Microsecond)
	}
	return 0
}
