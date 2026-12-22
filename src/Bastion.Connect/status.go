package main

import (
	"bufio"
	"context"
	"encoding/json"
	"io"
	"net"
	"slices"
	"sync"
	"time"
)

// Jedes offene VPN beantwortet auf diesem PC, womit es verbunden ist, und lässt sich dort trennen. Das Symbol neben der Uhr
// liest es. So ist es gleich, ob der Agent oder der eigene Dienst das VPN aufgebaut hat.

type VpnStatus struct {
	Device  string    `json:"device"`
	Mode    string    `json:"mode"`
	Address string    `json:"address"`
	Routes  []Route   `json:"routes"`
	Since   time.Time `json:"since"`
}

func (s VpnStatus) label() string {
	if s.Mode == "device" {
		return "VPN zum Gerät"
	}
	return "VPN ins Agent-Netzwerk"
}

const stopLine = "stop"

// shareStatus läuft, bis der listener geschlossen wird. Offene Leser merken am Ende der Verbindung, dass das VPN weg ist.
func shareStatus(ctx context.Context, listener net.Listener, status VpnStatus, stop func()) {
	for {
		conn, err := listener.Accept()
		if err != nil {
			return
		}
		go func() {
			defer context.AfterFunc(ctx, func() { conn.Close() })()
			defer conn.Close()
			if json.NewEncoder(conn).Encode(status) != nil {
				return
			}
			lines := bufio.NewScanner(io.LimitReader(conn, 1024))
			for lines.Scan() {
				if lines.Text() == stopLine {
					stop()
				}
			}
		}()
	}
}

// Watcher kennt alle offenen VPNs dieses PCs.
type Watcher struct {
	dial    func(slot int) (net.Conn, error)
	changed func()

	mu   sync.Mutex
	open map[int]*watched
}

type watched struct {
	conn   net.Conn
	status VpnStatus
}

// OpenVPN ist ein Eintrag der Liste.
type OpenVPN struct {
	Slot int
	VpnStatus
}

func newWatcher(dial func(int) (net.Conn, error), changed func()) *Watcher {
	return &Watcher{dial: dial, changed: changed, open: map[int]*watched{}}
}

// look sucht nach neuen VPNs.
func (w *Watcher) look() {
	for slot := range maxVPNs {
		w.mu.Lock()
		_, known := w.open[slot]
		w.mu.Unlock()
		if known {
			continue
		}
		conn, err := w.dial(slot)
		if err != nil {
			continue
		}
		_ = conn.SetReadDeadline(time.Now().Add(2 * time.Second))
		r := &watched{conn: conn}
		in := io.LimitReader(conn, 64*1024)
		if json.NewDecoder(in).Decode(&r.status) != nil {
			conn.Close()
			continue
		}
		_ = conn.SetReadDeadline(time.Time{})
		w.mu.Lock()
		w.open[slot] = r
		w.mu.Unlock()
		w.changed()
		go func() {
			_, _ = io.Copy(io.Discard, conn) // bis zum Ende des VPNs
			conn.Close()
			w.mu.Lock()
			delete(w.open, slot)
			w.mu.Unlock()
			w.changed()
		}()
	}
}

func (w *Watcher) list() (out []OpenVPN) {
	w.mu.Lock()
	defer w.mu.Unlock()
	for slot, r := range w.open {
		out = append(out, OpenVPN{slot, r.status})
	}
	slices.SortFunc(out, func(a, b OpenVPN) int {
		if c := a.Since.Compare(b.Since); c != 0 {
			return c
		}
		return a.Slot - b.Slot
	})
	return out
}

func (w *Watcher) stop(slot int) {
	w.mu.Lock()
	r := w.open[slot]
	w.mu.Unlock()
	if r != nil {
		go func() { _, _ = io.WriteString(r.conn, stopLine+"\n") }()
	}
}
