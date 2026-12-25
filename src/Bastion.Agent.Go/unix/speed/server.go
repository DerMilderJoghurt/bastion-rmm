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
	"sync"
	"time"
)

const speedPath = "/api/agent/speedtest"

// server ist der eigene Bastion-Server als Gegenstelle.
type server struct {
	client *http.Client
	url    string
	login  http.Header
}

func (s server) send(ctx context.Context, method, path string, body io.Reader) (*http.Response, error) {
	request, err := http.NewRequestWithContext(ctx, method, s.url+path, body)
	if err != nil {
		return nil, err
	}
	for name, values := range s.login {
		request.Header[name] = values
	}
	reply, err := s.client.Do(request)
	if err != nil {
		return nil, err
	}
	if reply.StatusCode == http.StatusConflict {
		reply.Body.Close()
		return nil, errors.New("Der Server misst gerade mit einem anderen Gerät. Bitte gleich noch einmal versuchen.")
	}
	if reply.StatusCode < 200 || reply.StatusCode > 299 {
		reply.Body.Close()
		return nil, fmt.Errorf("der Server antwortet mit %s", reply.Status)
	}
	return reply, nil
}

// measure misst Antwortzeit und beide Richtungen, jede so lange wie length. Mehrere Verbindungen nebeneinander, weil eine einzelne schnelle
// Leitungen selten ausfüllt.
func measure(ctx context.Context, s server, p *progress, streams int, length time.Duration) error {
	latency, err := s.latency(ctx)
	if err != nil {
		return err
	}
	p.set(func(p *progress) { p.latency, p.phase = latency, "download" })
	if err = s.download(ctx, p, streams, length); err != nil {
		return err
	}
	p.set(func(p *progress) { p.phase = "upload" })
	return s.upload(ctx, p, streams, length)
}

// latency ist der kleinste Wert aus zehn Anfragen über eine schon offene Verbindung.
func (s server) latency(ctx context.Context) (float64, error) {
	best := time.Hour
	for i := range 11 {
		start := time.Now()
		reply, err := s.send(ctx, http.MethodGet, "", nil)
		if err != nil {
			return 0, err
		}
		_, _ = io.Copy(io.Discard, io.LimitReader(reply.Body, 1<<16))
		reply.Body.Close()
		if i > 0 {
			best = min(best, time.Since(start))
		}
	}
	return max(0.1, millis(best)), nil
}

// parallel startet work für jede Verbindung und liefert den ersten Fehler, wenn alle fertig sind.
func parallel(streams int, work func(i int) error) <-chan error {
	done := make(chan error, 1)
	errs := make([]error, streams)
	var group sync.WaitGroup
	for i := range streams {
		group.Go(func() { errs[i] = work(i) })
	}
	go func() { group.Wait(); done <- errors.Join(errs...) }()
	return done
}

func (s server) download(ctx context.Context, p *progress, streams int, length time.Duration) error {
	limited, stop := context.WithCancel(ctx)
	defer stop()
	done := parallel(streams, func(int) error {
		reply, err := s.send(limited, http.MethodGet, "/down", nil)
		if err == nil {
			defer reply.Body.Close()
			buffer := make([]byte, 128<<10)
			for err == nil {
				var n int
				n, err = reply.Body.Read(buffer)
				p.bytesDown.Add(int64(n))
			}
		}
		// Wer von hier aus beendet wird, hat seine Arbeit getan.
		if err == io.EOF || limited.Err() != nil && ctx.Err() == nil {
			return nil
		}
		return err
	})
	// Die ersten Augenblicke zählen nicht: Da wird jede Verbindung erst schneller.
	start, warm := time.Now(), length/5
	var skipped int64
	var from time.Duration
	clock := time.NewTicker(tick)
	defer clock.Stop()
	for time.Since(start) < length {
		select {
		case err := <-done:
			return err
		case <-clock.C:
		}
		bytes, at := p.bytesDown.Load(), time.Since(start)
		p.set(func(p *progress) {
			if from == 0 && at >= warm {
				skipped, from = bytes, at
			} else if at > from {
				p.down = rate(bytes-skipped, at-from)
			}
			p.percent = min(50, int(50*at/length))
		})
	}
	stop()
	return <-done
}

func (s server) upload(ctx context.Context, p *progress, streams int, length time.Duration) error {
	type counted struct {
		Bytes   int64   `json:"bytes"`
		Seconds float64 `json:"seconds"`
	}
	seen := make([]counted, streams)
	done := parallel(streams, func(i int) error {
		reply, err := s.send(ctx, http.MethodPost, "/up", newNoise(length, func(n int) { p.bytesUp.Add(int64(n)) }))
		if err != nil {
			return err
		}
		defer reply.Body.Close()
		return json.NewDecoder(io.LimitReader(reply.Body, 1<<16)).Decode(&seen[i])
	})
	start := time.Now()
	clock := time.NewTicker(tick)
	defer clock.Stop()
	for running := true; running; {
		select {
		case err := <-done:
			if err != nil {
				return err
			}
			running = false
		case <-clock.C:
			at := time.Since(start)
			p.set(func(p *progress) { p.up, p.percent = rate(p.bytesUp.Load(), at), 50+min(49, int(50*at/length)) })
		}
	}
	// Gesendet ist noch nicht angekommen: Was in Zwischenspeichern hängt, macht die Leitung nicht schneller. Es zählt, was der Server gesehen
	// hat.
	var total counted
	for _, c := range seen {
		total.Bytes, total.Seconds = total.Bytes+c.Bytes, max(total.Seconds, c.Seconds)
	}
	if total.Seconds <= 0.1 {
		p.set(func(p *progress) { p.up = 0 })
		return errors.New("Das Senden ließ sich nicht messen.")
	}
	p.set(func(p *progress) { p.up = int64(float64(total.Bytes) * 8 / total.Seconds) })
	return nil
}

// noise sind zufällige Daten, damit unterwegs nichts gepackt wird.
type noise struct {
	data  []byte
	at    int
	until time.Time
	sent  func(int)
}

func newNoise(length time.Duration, sent func(int)) *noise {
	n := &noise{data: make([]byte, 64<<10), until: time.Now().Add(length), sent: sent}
	_, _ = rand.Read(n.data)
	return n
}

func (n *noise) Read(b []byte) (int, error) {
	if time.Now().After(n.until) {
		return 0, io.EOF
	}
	count := copy(b, n.data[n.at:])
	n.at = (n.at + count) % len(n.data)
	n.sent(count)
	return count, nil
}
