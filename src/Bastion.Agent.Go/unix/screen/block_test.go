//go:build unix

package screen

import (
	"errors"
	"sync/atomic"
	"testing"
	"time"
)

type fakeInputs struct {
	on   atomic.Bool
	err  error
	exit func()
}

func (f *fakeInputs) grab() error {
	if f.err == nil {
		f.on.Store(true)
	}
	return f.err
}
func (f *fakeInputs) free() { f.on.Store(false) }

func fakeLock(t *testing.T) *fakeInputs {
	oldOpen, oldThere, oldPatience, oldAsk, oldRenew := openInputs, inputsThere, lockPatience, lockAsk, lockRenew
	t.Cleanup(func() {
		openInputs, inputsThere, lockPatience, lockAsk, lockRenew = oldOpen, oldThere, oldPatience, oldAsk, oldRenew
	})
	f := &fakeInputs{}
	openInputs = func(exit func()) inputs { f.exit = exit; return f }
	inputsThere = func() bool { return true }
	return f
}

func (b *browser) last(kind byte) []byte {
	b.Lock()
	defer b.Unlock()
	for i := len(b.seen) - 1; i >= 0; i-- {
		if b.seen[i][0] == kind {
			return b.seen[i]
		}
	}
	return nil
}
func (b *browser) state(want byte) func() bool {
	return func() bool { m := b.last(msgInputState); return len(m) > 1 && m[1] == want }
}

func TestInputLock(t *testing.T) {
	f, started, b := fakeLock(t), stage(t), newBrowser()
	done := begin(b, order{SessionId: "1"})
	close((<-started).ended)
	until(t, b.state(inputFree)) // der Browser erfährt, dass es geht
	b.in <- []byte{msgInputLock, 1}
	until(t, b.state(inputOn))
	if !f.on.Load() {
		t.Fatal("nicht gesperrt")
	}
	f.exit() // Strg+Alt+Entf am Gerät
	until(t, func() bool { return b.got("Strg+Alt+Entf") && !f.on.Load() })
	b.in <- []byte{msgInputLock, 1}
	until(t, f.on.Load)
	b.in <- []byte{msgInputLock, lockOff}
	until(t, func() bool { return !f.on.Load() })
	b.in <- []byte{msgInputLock, 1}
	until(t, f.on.Load)
	close(b.in) // Browser weg
	<-done
	if f.on.Load() {
		t.Fatal("nach dem Ende noch gesperrt")
	}
}

func TestInputLockNeedsBrowser(t *testing.T) {
	f, started, b := fakeLock(t), stage(t), newBrowser()
	lockPatience, lockAsk, lockRenew = 300*time.Millisecond, 20*time.Millisecond, 20*time.Millisecond
	done := begin(b, order{SessionId: "1"})
	close((<-started).ended)
	b.in <- []byte{msgInputLock, 1}
	until(t, f.on.Load)
	for range 25 { // solange Antworten kommen, bleibt die Sperre
		b.in <- []byte{msgInputLock, lockAlive}
		time.Sleep(20 * time.Millisecond)
	}
	if !f.on.Load() {
		t.Fatal("trotz Antworten freigegeben")
	}
	until(t, func() bool { return !f.on.Load() && b.got("unterbrochen") })
	close(b.in)
	<-done
}

func TestInputLockRefused(t *testing.T) {
	f, started, b := fakeLock(t), stage(t), newBrowser()
	f.err = errors.New("Kein Eingabegerät")
	done := begin(b, order{SessionId: "1"})
	close((<-started).ended)
	b.in <- []byte{msgInputLock, 1}
	until(t, func() bool { return b.got("Kein Eingabegerät") && b.state(inputFree)() })
	close(b.in)
	<-done

	b = newBrowser() // Wer nur zusieht, bekommt die Sperre nicht angeboten.
	done = begin(b, order{SessionId: "2", ViewOnly: true})
	close((<-started).ended)
	close(b.in)
	<-done
	if b.last(msgInputState) != nil {
		t.Fatal("Sperre beim Zusehen angeboten")
	}
}
