//go:build unix

package screen

import (
	"sync"
	"time"

	"bastion-agent/logs"
)

// Eingabe am Gerät sperren, siehe InputLock in RemoteDesktopProtocol.cs. Unter Windows macht das der Helfer, unter Linux dieser Dienst: Er
// nimmt die Eingabegeräte selbst in Beschlag. Endet er, gibt der Kernel sie sofort wieder frei. Auf dem Mac geht es nicht verlässlich.
const (
	msgInputState = 0x09
	msgInputLock  = 0x21
	inputFree     = 1
	inputOn       = 2
	lockOff       = 0
	lockAlive     = 2
)

// So lange darf der Browser schweigen, und so oft fragt der Agent nach. Für Tests änderbar.
var (
	lockPatience = 20 * time.Second
	lockAsk      = 5 * time.Second
	lockRenew    = 2 * time.Second
)

// inputs sind die Eingabegeräte. Für Tests austauschbar.
type inputs interface {
	// grab nimmt alle Geräte in Beschlag, auch neu angesteckte. Mehrfach aufrufbar.
	grab() error
	// free gibt alle frei.
	free()
}

var (
	openInputs  = newInputs
	inputsThere = hasInputs
)

type blocker struct {
	sync.Mutex
	tell func(state byte, reason string)
	// changed hält jeden Wechsel fest, für die Meldung am Gerät und das Protokoll.
	changed func(on bool, reason string)
	held    inputs
	alive   time.Time
	stop    chan struct{}
}

// message verarbeitet msgInputLock.
func (b *blocker) message(data []byte) {
	if len(data) < 2 {
		return
	}
	switch data[1] {
	case lockAlive:
		b.Lock()
		b.alive = time.Now()
		b.Unlock()
	case lockOff:
		b.release(nil, "")
	default:
		b.lock()
	}
}

// announce sagt dem Browser, dass es die Sperre hier gibt und ob sie an ist.
func (b *blocker) announce() {
	b.Lock()
	state := byte(inputFree)
	if b.held != nil {
		state = inputOn
	}
	b.Unlock()
	b.tell(state, "")
}

func (b *blocker) lock() {
	b.Lock()
	if b.held != nil {
		b.Unlock()
		b.tell(inputOn, "")
		return
	}
	stop := make(chan struct{})
	held := openInputs(func() {
		go b.drop(stop, "Am Gerät wurde Strg+Alt+Entf gedrückt. Maus und Tastatur sind dort wieder frei.")
	})
	if err := held.grab(); err != nil {
		held.free()
		b.Unlock()
		logs.Warn(source, "Eingabe am Gerät nicht gesperrt: %v", err)
		b.tell(inputFree, err.Error())
		return
	}
	b.held, b.stop, b.alive = held, stop, time.Now()
	b.Unlock()
	b.changed(true, "")
	b.tell(inputOn, "")
	go b.watch(stop, time.NewTicker(lockAsk), time.NewTicker(lockRenew), lockPatience)
}

// watch hält die Sperre und lässt sie fallen, wenn der Browser nicht mehr antwortet.
func (b *blocker) watch(stop chan struct{}, ask, renew *time.Ticker, patience time.Duration) {
	defer ask.Stop()
	defer renew.Stop()
	for {
		select {
		case <-stop:
			return
		case <-renew.C:
			b.Lock()
			silent := time.Since(b.alive) > patience
			if b.stop == stop && !silent {
				_ = b.held.grab() // neu angesteckte Geräte
			}
			b.Unlock()
			if silent {
				b.drop(stop, "Die Verbindung zum Browser war unterbrochen. Maus und Tastatur am Gerät sind wieder frei.")
				return
			}
		case <-ask.C:
			// Steht die Leitung, wartet das Senden. Die Sperre muss trotzdem fallen können.
			go b.tell(inputOn, "")
		}
	}
}

// drop löst genau die Sperre, zu der stop gehört.
func (b *blocker) drop(stop chan struct{}, reason string) { b.release(stop, reason) }

func (b *blocker) release(only chan struct{}, reason string) {
	b.Lock()
	if only != nil && b.stop != only {
		b.Unlock()
		return
	}
	held := b.held
	if held != nil {
		close(b.stop)
		b.held, b.stop = nil, nil
		held.free()
	}
	b.Unlock()
	if held != nil {
		b.changed(false, reason)
	}
	b.tell(inputFree, reason)
}

// end gibt am Ende der Sitzung alles frei, ohne noch etwas zu senden.
func (b *blocker) end() {
	b.Lock()
	defer b.Unlock()
	if b.held != nil {
		close(b.stop)
		b.held.free()
		b.held, b.stop = nil, nil
		b.changed(false, "")
	}
}
