package main

import (
	"context"
	"crypto/sha256"
	"crypto/tls"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/netip"
	"strings"
	"sync"
	"time"

	"github.com/coder/websocket"
)

// Link ist die Verbindung über den Bastion-Server zu einem Agent. Darin laufen viele Datenströme.
type Link struct {
	ws     *websocket.Conn
	ctx    context.Context
	cancel context.CancelFunc
	Config Config
	Hello  Hello
	names  chan bool // der Server schaltet die Namen im VPN um

	mu      sync.Mutex
	nextID  uint32
	streams map[uint32]*Stream
	pings   map[uint32]func()
}

// Dial löst das Ticket ein und wartet, bis sich der Agent gemeldet hat.
func Dial(parent context.Context, server Server, ticket string) (*Link, error) {
	transport := &http.Transport{Proxy: http.ProxyFromEnvironment, TLSClientConfig: tlsConfig(server.Thumbprint)}
	ctx, cancel := context.WithTimeout(parent, 70*time.Second)
	defer cancel()
	header := http.Header{"Authorization": {"Bearer " + ticket}, "User-Agent": {"Bastion-Connect/" + version}}
	if server.Key != "" {
		header.Set("X-Bastion-Computer", server.Key)
	}
	ws, resp, err := websocket.Dial(ctx, server.URL+"/connect/ws", &websocket.DialOptions{HTTPClient: &http.Client{Transport: transport}, HTTPHeader: header})
	if err != nil {
		if resp != nil && resp.StatusCode == http.StatusUnauthorized {
			return nil, errors.New("Der Link ist abgelaufen. Bitte in Bastion noch einmal klicken.")
		}
		if resp != nil && resp.StatusCode == http.StatusForbidden {
			return nil, errors.New("Bastion hat die Verbindung abgelehnt. Der Grund steht in Bastion.")
		}
		return nil, fmt.Errorf("Bastion ist nicht erreichbar: %w", err)
	}
	ws.SetReadLimit(256 * 1024)

	l := &Link{ws: ws, streams: map[uint32]*Stream{}, pings: map[uint32]func(){}, names: make(chan bool, 1)}
	l.ctx, l.cancel = context.WithCancel(parent)
	if err := l.expect(ctx, frameConfig, &l.Config); err == nil {
		err = l.expect(ctx, frameHello, &l.Hello)
		if err == nil {
			go l.readLoop()
			go l.keepAlive()
			return l, nil
		}
	}
	l.Close()
	return nil, errors.New("Das Gerät hat sich nicht gemeldet.")
}

// tlsConfig: Ein selbstsigniertes Zertifikat gilt nur mit genau dem Fingerabdruck, der im Setup steckt.
func tlsConfig(thumbprint string) *tls.Config {
	if thumbprint == "" {
		return &tls.Config{MinVersion: tls.VersionTLS12}
	}
	want := strings.ToLower(thumbprint)
	return &tls.Config{
		MinVersion:         tls.VersionTLS12,
		InsecureSkipVerify: true,
		VerifyConnection: func(cs tls.ConnectionState) error {
			sum := sha256.Sum256(cs.PeerCertificates[0].Raw)
			if hex.EncodeToString(sum[:]) != want {
				return errors.New("Das Zertifikat des Servers ist nicht das erwartete.")
			}
			return nil
		},
	}
}

func (l *Link) expect(ctx context.Context, kind byte, into any) error {
	_, msg, err := l.ws.Read(ctx)
	if err != nil {
		return err
	}
	if len(msg) < 5 || msg[0] != kind {
		return errors.New("unerwartete Nachricht")
	}
	return json.Unmarshal(msg[5:], into)
}

// maxPayload ist weit mehr, als eine einzelne Nachricht je enthält.
const maxPayload = 16 << 20

func (l *Link) send(kind byte, id uint32, payload []byte) error {
	if len(payload) > maxPayload {
		return errors.New("Nachricht zu groß")
	}
	msg := make([]byte, 5+len(payload))
	msg[0] = kind
	binary.LittleEndian.PutUint32(msg[1:], id)
	copy(msg[5:], payload)
	err := l.ws.Write(l.ctx, websocket.MessageBinary, msg)
	if err != nil {
		l.cancel()
	}
	return err
}

// Report meldet der Webseite den Stand.
func (l *Link) Report(s State) { _ = l.send(frameState, 0, toJSON(s)) }

// Done ist zu, sobald die Verbindung endet.
func (l *Link) Done() <-chan struct{} { return l.ctx.Done() }

func (l *Link) Close() {
	_ = l.ws.Close(websocket.StatusNormalClosure, "")
	l.cancel()
}

func (l *Link) keepAlive() {
	t := time.NewTicker(20 * time.Second)
	defer t.Stop()
	for {
		select {
		case <-l.ctx.Done():
			return
		case <-t.C:
			ctx, cancel := context.WithTimeout(l.ctx, 20*time.Second)
			err := l.ws.Ping(ctx)
			cancel()
			if err != nil {
				l.cancel()
				return
			}
		}
	}
}

func (l *Link) readLoop() {
	defer func() {
		l.cancel()
		l.mu.Lock()
		open := l.streams
		l.streams = map[uint32]*Stream{}
		l.mu.Unlock()
		for _, s := range open {
			s.fail(errors.New("Verbindung zu Bastion getrennt."))
		}
	}()
	for {
		_, msg, err := l.ws.Read(l.ctx)
		if err != nil {
			return
		}
		if len(msg) < 5 {
			continue
		}
		id, body := binary.LittleEndian.Uint32(msg[1:]), msg[5:]
		if msg[0] == framePong {
			l.mu.Lock()
			reply := l.pings[id]
			delete(l.pings, id)
			l.mu.Unlock()
			if reply != nil {
				reply()
			}
			continue
		}
		if msg[0] == frameNames && len(body) == 1 {
			select { // nur die letzte Wahl zählt
			case <-l.names:
			default:
			}
			l.names <- body[0] != 0
			continue
		}
		l.mu.Lock()
		s := l.streams[id]
		l.mu.Unlock()
		if s == nil {
			continue
		}
		switch msg[0] {
		case frameOpened:
			s.opened()
		case frameAgentData:
			s.receive(body)
		case frameAgentEOF:
			s.eof()
		case frameAgentClose:
			l.drop(id)
			reason := string(body)
			if reason == "" {
				reason = "Die Verbindung wurde getrennt."
			}
			s.fail(errors.New(reason))
		case frameAgentWindow:
			if len(body) == 4 {
				s.grant(int(binary.LittleEndian.Uint32(body)))
			}
		}
	}
}

func (l *Link) drop(id uint32) {
	l.mu.Lock()
	delete(l.streams, id)
	l.mu.Unlock()
}

// Open öffnet eine Verbindung vom Agent aus. Die Adresse 0.0.0.0 steht für das Gerät selbst.
func (l *Link) Open(ctx context.Context, proto byte, addr netip.Addr, port uint16) (*Stream, error) {
	s := &Stream{link: l, udp: proto == protoUDP, credit: windowSize, ready: make(chan struct{})}
	s.cond = sync.NewCond(&s.mu)
	l.mu.Lock()
	l.nextID++
	s.id = l.nextID
	l.streams[s.id] = s
	l.mu.Unlock()

	ip := addr.As4()
	if err := l.send(frameOpen, s.id, append([]byte{proto, ip[0], ip[1], ip[2], ip[3]}, byte(port>>8), byte(port))); err != nil {
		l.drop(s.id)
		return nil, err
	}
	select {
	case <-s.ready:
	case <-ctx.Done():
		s.Close()
		return nil, errors.New("Das Ziel antwortet nicht.")
	case <-l.ctx.Done():
		l.drop(s.id)
		return nil, errors.New("Verbindung zu Bastion getrennt.")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if !s.isOpen {
		return nil, s.err
	}
	return s, nil
}

// Ping ruft reply auf, wenn das Ziel antwortet.
func (l *Link) Ping(addr netip.Addr, reply func()) {
	l.mu.Lock()
	l.nextID++
	id := l.nextID
	l.pings[id] = reply
	l.mu.Unlock()
	time.AfterFunc(5*time.Second, func() {
		l.mu.Lock()
		delete(l.pings, id)
		l.mu.Unlock()
	})
	ip := addr.As4()
	_ = l.send(framePing, id, ip[:])
}

// Stream ist eine TCP-Verbindung oder ein UDP-Gespräch über den Agent.
type Stream struct {
	link *Link
	id   uint32
	udp  bool

	ready     chan struct{}
	readyOnce sync.Once

	mu       sync.Mutex
	cond     *sync.Cond
	isOpen   bool
	closed   bool
	atEOF    bool
	err      error
	queue    [][]byte
	consumed int
	credit   int
}

const maxQueuedDatagrams = 512

func (s *Stream) opened() {
	s.mu.Lock()
	s.isOpen = true
	s.mu.Unlock()
	s.readyOnce.Do(func() { close(s.ready) })
}

func (s *Stream) fail(err error) {
	s.mu.Lock()
	if s.err == nil {
		s.err = err
	}
	s.cond.Broadcast()
	s.mu.Unlock()
	s.readyOnce.Do(func() { close(s.ready) })
}

func (s *Stream) receive(data []byte) {
	s.mu.Lock()
	defer s.mu.Unlock()
	// UDP kennt kein Fenster: Kommt der PC nicht hinterher, gehen Pakete verloren wie im echten Netz.
	if s.udp && len(s.queue) >= maxQueuedDatagrams {
		return
	}
	s.queue = append(s.queue, data)
	s.cond.Broadcast()
}

func (s *Stream) eof() {
	s.mu.Lock()
	s.atEOF = true
	s.cond.Broadcast()
	s.mu.Unlock()
}

func (s *Stream) grant(n int) {
	s.mu.Lock()
	s.credit = min(s.credit+n, windowSize)
	s.cond.Broadcast()
	s.mu.Unlock()
}

// Read liefert bei UDP genau ein Paket.
func (s *Stream) Read(p []byte) (int, error) {
	s.mu.Lock()
	for len(s.queue) == 0 {
		if s.atEOF {
			s.mu.Unlock()
			return 0, io.EOF
		}
		if s.closed || s.err != nil {
			err := s.err
			s.mu.Unlock()
			if err == nil {
				err = io.ErrClosedPipe
			}
			return 0, err
		}
		s.cond.Wait()
	}
	n := copy(p, s.queue[0])
	if s.udp || n == len(s.queue[0]) {
		s.queue[0] = nil
		s.queue = s.queue[1:]
	} else {
		s.queue[0] = s.queue[0][n:]
	}
	report := 0
	if !s.udp {
		if s.consumed += n; s.consumed >= windowSize/4 {
			report, s.consumed = s.consumed, 0
		}
	}
	s.mu.Unlock()
	if report > 0 {
		_ = s.link.send(frameClientWindow, s.id, binary.LittleEndian.AppendUint32(nil, uint32(report)))
	}
	return n, nil
}

func (s *Stream) Write(p []byte) (int, error) {
	if s.udp {
		if err := s.link.send(frameClientData, s.id, p); err != nil {
			return 0, err
		}
		return len(p), nil
	}
	total := 0
	for len(p) > 0 {
		s.mu.Lock()
		for s.credit <= 0 && !s.closed && s.err == nil {
			s.cond.Wait()
		}
		if s.closed || s.err != nil {
			err := s.err
			s.mu.Unlock()
			if err == nil {
				err = io.ErrClosedPipe
			}
			return total, err
		}
		n := min(len(p), chunkSize, s.credit)
		s.credit -= n
		s.mu.Unlock()
		if err := s.link.send(frameClientData, s.id, p[:n]); err != nil {
			return total, err
		}
		total += n
		p = p[n:]
	}
	return total, nil
}

// CloseWrite: Dieser PC sendet nichts mehr, Antworten kommen weiter an.
func (s *Stream) CloseWrite() error { return s.link.send(frameClientEOF, s.id, nil) }

func (s *Stream) Close() error {
	s.mu.Lock()
	if s.closed {
		s.mu.Unlock()
		return nil
	}
	s.closed = true
	done := s.err != nil
	s.cond.Broadcast()
	s.mu.Unlock()
	s.link.drop(s.id)
	if done {
		return nil
	}
	return s.link.send(frameClientClose, s.id, nil)
}

type halfCloser interface {
	io.ReadWriteCloser
	CloseWrite() error
}

// join verbindet beide Seiten und beachtet halb geschlossene Verbindungen (z. B. HTTP/1.0, rsync).
func join(a, b halfCloser) {
	var wg sync.WaitGroup
	copyOne := func(dst, src halfCloser) {
		defer wg.Done()
		if _, err := io.CopyBuffer(struct{ io.Writer }{dst}, struct{ io.Reader }{src}, make([]byte, chunkSize)); err != nil {
			dst.Close()
			src.Close()
			return
		}
		_ = dst.CloseWrite()
	}
	wg.Add(2)
	go copyOne(a, b)
	go copyOne(b, a)
	wg.Wait()
	a.Close()
	b.Close()
}
