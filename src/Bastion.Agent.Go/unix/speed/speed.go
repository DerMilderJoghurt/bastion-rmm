//go:build unix

// Package speed misst auf Anforderung, wie schnell die Leitung ist: gegen den eigenen Server oder mit Measurement Lab. Es läuft auf Linux,
// macOS und FreeBSD. Von selbst startet der Agent nie eine Messung.
package speed

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"math"
	"net/http"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

const (
	source = "Speedtest"
	// streams sind die Verbindungen bei „Mehrfach“. „Einzeln“ zeigt, was ein einzelner Download schafft, „Mehrfach“, was die ganze Leitung hergibt.
	streams = 4
	// So lange läuft jede Richtung höchstens.
	duration = 10 * time.Second
	longest  = 60 * time.Second
	tick     = 200 * time.Millisecond

	ownServer = "server"
	mlab      = "mlab"
)

func init() { feature.RegisterAction("net.speed", action) }

// result ist Stand oder Ergebnis eines Speedtests. Der Server liest es mit großen Anfangsbuchstaben. Raten in Bit pro Sekunde, während
// der Messung der bisherige Schnitt.
type result struct {
	Id, Target         string
	StartedUtc         time.Time
	FinishedUtc        *time.Time
	Phase              string // connect, download oder upload
	Percent            int
	Down, Up           *int64
	LatencyMs          *float64
	BytesDown, BytesUp int64
	Place              *string
	Error              *string
	Streams            int
	Cancelled          bool
}

// progress ist der Fortschritt einer Messung. Die gelesenen Bytes zählen mehrere Verbindungen zugleich.
type progress struct {
	bytesDown, bytesUp atomic.Int64

	mu      sync.Mutex
	phase   string
	percent int
	down    int64
	up      int64
	latency float64
	place   string
}

func (p *progress) set(change func(*progress)) {
	p.mu.Lock()
	defer p.mu.Unlock()
	change(p)
}

func (p *progress) fill(r result) result {
	p.mu.Lock()
	defer p.mu.Unlock()
	r.Phase, r.Percent, r.BytesDown, r.BytesUp, r.Place = p.phase, p.percent, p.bytesDown.Load(), p.bytesUp.Load(), sys.Str(p.place)
	if p.down > 0 {
		r.Down = sys.Ptr(p.down)
	}
	if p.up > 0 {
		r.Up = sys.Ptr(p.up)
	}
	if p.latency > 0 {
		r.LatencyMs = sys.Ptr(p.latency)
	}
	return r
}

func rate(bytes int64, took time.Duration) int64 { return int64(float64(bytes) * 8 / took.Seconds()) }

func millis(d time.Duration) float64 { return math.Round(float64(d.Microseconds())/100) / 10 }

// run ist die laufende oder die letzte Messung. Es gibt immer nur eine zugleich.
type run struct {
	base      result
	progress  *progress
	stop      context.CancelFunc
	done      chan struct{}
	cancelled bool
	final     *result
}

func (r *run) state() result {
	if r.final != nil {
		return *r.final
	}
	state := r.progress.fill(r.base)
	state.Cancelled = r.cancelled
	return state
}

var current struct {
	sync.Mutex
	run *run
}

func action(_ context.Context, h feature.Host, r feature.Request) feature.Result {
	switch r.Args["op"] {
	case "state":
		current.Lock()
		defer current.Unlock()
		if current.run == nil {
			return feature.Done("")
		}
		return answer("", current.run.state())
	case "start":
		target := r.Args["target"]
		if target != ownServer && target != mlab {
			return feature.Failed("Diese Gegenstelle kennt der Agent nicht.")
		}
		current.Lock()
		defer current.Unlock()
		if current.run != nil && current.run.final == nil {
			return feature.Failed("Auf diesem Gerät läuft schon ein Speedtest.")
		}
		id := make([]byte, 16)
		_, _ = rand.Read(id)
		n := &run{base: result{Id: hex.EncodeToString(id), Target: target, StartedUtc: time.Now().UTC(), Streams: streams}, progress: &progress{phase: "connect"}, done: make(chan struct{})}
		if r.Args["single"] == "1" {
			n.base.Streams = 1
		}
		ctx, stop := context.WithTimeout(context.Background(), longest)
		n.stop = stop
		current.run = n
		go n.work(ctx, h)
		return answer("Speedtest gestartet.", n.state())
	case "stop":
		current.Lock()
		n := current.run
		if n == nil || n.final != nil {
			current.Unlock()
			return feature.Failed("Auf diesem Gerät läuft gerade kein Speedtest.")
		}
		n.cancelled = true
		n.stop()
		current.Unlock()
		// Erst antworten, wenn wirklich nichts mehr übertragen wird.
		select {
		case <-n.done:
		case <-time.After(10 * time.Second):
			return feature.Failed("Der Speedtest ließ sich nicht sofort beenden. Er hört spätestens nach einer Minute auf.")
		}
		current.Lock()
		defer current.Unlock()
		return answer("Speedtest abgebrochen.", n.state())
	}
	return feature.Failed("Unbekannter Auftrag.")
}

func answer(message string, v any) feature.Result {
	text := sys.JSON(v)
	return feature.Result{Ok: true, Message: message, Output: &text}
}

func (n *run) work(ctx context.Context, h feature.Host) {
	defer n.stop()
	err := errors.New("die Messung ist abgebrochen")
	func() {
		defer func() {
			if e := recover(); e != nil {
				logs.Warn(source, "Speedtest fehlgeschlagen: %v", e)
			}
		}()
		if n.base.Target == mlab {
			err = (&client{agent: "bastion-rmm/" + h.Version(), version: h.Version()}).run(ctx, n.progress, n.base.Streams)
		} else {
			err = own(ctx, h, n.progress, n.base.Streams)
		}
	}()
	end := n.progress.fill(n.base)
	end.FinishedUtc, end.Percent = sys.Ptr(time.Now().UTC()), 100
	if ctx.Err() != nil && err != nil {
		end.Error = sys.Ptr("Die Messung hat zu lange gedauert.")
	} else if err != nil {
		end.Error = sys.Ptr(err.Error())
	}
	current.Lock()
	if n.cancelled {
		// Auch ein Test, der im letzten Augenblick noch fertig wurde, gilt nach dem Abbrechen als abgebrochen.
		end.Cancelled, end.Error, end.Down, end.Up, end.LatencyMs = true, sys.Ptr("Abgebrochen"), nil, nil, nil
	}
	n.final = &end
	current.Unlock()
	close(n.done)
	note := ""
	if end.Error != nil {
		note = ", abgebrochen: " + *end.Error
	}
	logs.Info(source, "Speedtest (%s): %.1f Mbit/s laden, %.1f Mbit/s senden%s", end.Target, float64(sys.Val(end.Down))/1e6, float64(sys.Val(end.Up))/1e6, note)
	// Ist der Server gerade nicht da, holt er das Ergebnis beim nächsten Nachfragen ab.
	if err = h.Invoke(nil, "ReportSpeedTest", end); err != nil {
		logs.Debug(source, "Speedtest nicht gemeldet: %v", err)
	}
}

// serverHost bietet der Kern zusätzlich zu feature.Host.
type serverHost interface {
	Server() (client *http.Client, base string, login http.Header, err error)
}

func own(ctx context.Context, h feature.Host, p *progress, streams int) error {
	host, ok := h.(serverHost)
	if !ok {
		return errors.New("Dieser Agent kann nicht mit dem eigenen Server messen.")
	}
	client, base, login, err := host.Server()
	if err != nil {
		return err
	}
	return measure(ctx, server{client, base + speedPath, login}, p, streams, duration)
}
