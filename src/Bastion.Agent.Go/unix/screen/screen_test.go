//go:build unix

package screen

import (
	"context"
	"errors"
	"io"
	"net"
	"os"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"bastion-agent/feature"
	"bastion-agent/unix/window"
)

// browser ist die Gegenstelle hinter dem Relay.
type browser struct {
	feature.Channel
	sync.Mutex
	in   chan []byte
	seen [][]byte
}

func newBrowser() *browser { return &browser{in: make(chan []byte, 10)} }

func (b *browser) Receive(ctx context.Context) ([]byte, error) {
	select {
	case <-ctx.Done():
		return nil, ctx.Err()
	case data, ok := <-b.in:
		if !ok {
			return nil, io.EOF
		}
		return data, nil
	}
}
func (b *browser) Send(kind byte, data []byte) error {
	return b.SendRaw(append([]byte{kind}, data...))
}
func (b *browser) SendRaw(data []byte) error {
	b.Lock()
	defer b.Unlock()
	b.seen = append(b.seen, slices.Clone(data))
	return nil
}
func (b *browser) got(text string) bool {
	b.Lock()
	defer b.Unlock()
	return slices.ContainsFunc(b.seen, func(m []byte) bool { return strings.Contains(string(m), text) })
}

func until(t *testing.T, done func() bool) {
	t.Helper()
	for range 500 {
		if done() {
			return
		}
		time.Sleep(10 * time.Millisecond)
	}
	t.Fatal("zu lange gewartet")
}

// actor spielt den Bildschirmteil.
type actor struct {
	net.Conn
	far    *frames
	code   int
	ended  chan struct{}
	killed bool
}

func (a *actor) restart() bool { return a.code == restartCode }
func (a *actor) kill()         { a.killed = true }
func (a *actor) wait(limit time.Duration) bool {
	select {
	case <-a.ended:
		return true
	case <-time.After(limit):
		return false
	}
}
func (a *actor) exit(code int) {
	a.code = code
	close(a.ended)
	a.far.stream.(net.Conn).Close()
}

func stage(t *testing.T) chan *actor {
	old := launch
	t.Cleanup(func() { launch = old })
	started := make(chan *actor, 5)
	launch = func(context.Context) (helper, error) {
		near, far := net.Pipe()
		a := &actor{Conn: near, far: &frames{stream: far}, ended: make(chan struct{})}
		started <- a
		return a, nil
	}
	return started
}

func begin(b *browser, r order) chan struct{} {
	done := make(chan struct{})
	go func() { serve(context.Background(), r, b, ""); close(done) }()
	return done
}

func TestFernwartung(t *testing.T) {
	started, b := stage(t), newBrowser()
	done := begin(b, order{SessionId: "a1", RequestedBy: "techniker", User: &window.VisitRules{LockAfter: true}})
	first := <-started
	first.far.write([]byte{2, 'b', 'i', 'l', 'd'})
	until(t, func() bool { return b.got("bild") })
	b.in <- []byte{msgCtrlAltDel}
	b.in <- []byte{0x14, 'x'}
	if data, err := first.far.read(); err != nil || string(data) != "\x14x" {
		t.Fatal(data, err)
	}
	// Der Bildschirm wechselt: Der Browser bleibt verbunden.
	first.exit(restartCode)
	second := <-started
	if !b.got("Der Bildschirm wechselt") || len(done) != 0 {
		t.Fatal("kein Wechsel")
	}
	// Eine andere Sitzung gewählt.
	b.in <- []byte{msgSelectSession, 1, 0, 0, 0}
	if _, err := second.far.read(); err == nil {
		t.Fatal("der alte Helfer läuft weiter")
	}
	second.exit(0)
	third := <-started
	close(b.in) // Der Browser geht, danach ist der Bildschirm gesperrt.
	if data, err := third.far.read(); err != nil || len(data) != 1 || data[0] != msgLockScreen {
		t.Fatal(data, err)
	}
	third.exit(0)
	<-done
	if window.Visitors.Any() || third.killed {
		t.Fatal("nicht aufgeräumt")
	}
}

func TestBeendetUndGescheitert(t *testing.T) {
	started, b := stage(t), newBrowser()
	done := begin(b, order{SessionId: "a2", RequestedBy: "techniker"})
	(<-started).exit(1) // abgestürzt
	<-done
	launch = func(context.Context) (helper, error) { return nil, errors.New("kaputt") }
	b = newBrowser()
	done = begin(b, order{SessionId: "a3", RequestedBy: "techniker"})
	until(t, func() bool { return b.got("Fernwartung konnte nicht gestartet werden: kaputt") })
	select {
	case <-done:
		t.Fatal("die Meldung verschwindet sofort")
	case <-time.After(50 * time.Millisecond):
	}
	close(b.in)
	<-done
}

// TestEchterTeil braucht den veröffentlichten .NET-Agent: BASTION_SCREEN nennt seine Programmdatei.
func TestEchterTeil(t *testing.T) {
	program := os.Getenv("BASTION_SCREEN")
	if program == "" {
		t.Skip("ohne BASTION_SCREEN")
	}
	old := Program
	Program = func() string { return program }
	defer func() { Program = old }()
	b := newBrowser()
	done := begin(b, order{SessionId: "a4", RequestedBy: "techniker"})
	until(t, func() bool {
		b.Lock()
		defer b.Unlock()
		for i, m := range b.seen {
			if i > 0 && m[0] == 2 {
				return true
			}
		}
		return false
	})
	b.Lock()
	for _, m := range b.seen[:min(4, len(b.seen))] {
		t.Logf("Art %d, %d Bytes %.80q", m[0], len(m), m[1:])
	}
	b.Unlock()
	close(b.in)
	from := time.Now()
	<-done
	t.Log("beendet nach", time.Since(from))
}
