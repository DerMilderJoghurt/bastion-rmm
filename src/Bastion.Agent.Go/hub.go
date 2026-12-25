package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/url"
	"strconv"
	"sync"
	"time"

	"github.com/coder/websocket"

	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Verbindung zum Hub des Servers: SignalR mit JSON über einen WebSocket, ohne vorherige Aushandlung.
// Jede Nachricht endet mit dem Zeichen 0x1E.
const (
	recordEnd      = 0x1e
	hubPing        = 15 * time.Second
	hubSilence     = 45 * time.Second
	hubMaxMessage  = 32 << 20
	invokeDeadline = 2 * time.Minute
)

type hubMessage struct {
	Type         int               `json:"type"`
	InvocationID string            `json:"invocationId,omitempty"`
	Target       string            `json:"target,omitempty"`
	Arguments    []json.RawMessage `json:"arguments,omitempty"`
	Result       json.RawMessage   `json:"result,omitempty"`
	Error        string            `json:"error,omitempty"`
}

// errRejected heißt: Der Server kennt die Zugangsdaten nicht (mehr).
var errRejected = errors.New("der Server hat die Zugangsdaten abgelehnt")

type hub struct {
	socket  *websocket.Conn
	handle  func(target string, args []json.RawMessage) (any, error)
	mu      sync.Mutex
	next    int
	waiting map[string]chan hubMessage
	ctx     context.Context
	cancel  context.CancelCauseFunc
	done    chan struct{}
}

func socketURL(base *url.URL, path string) string {
	u := *base
	u.Scheme = map[string]string{"http": "ws", "https": "wss"}[u.Scheme]
	u.Path += path
	return u.String()
}

func dialHub(ctx context.Context, c *config, s *agentState, path string, handle func(string, []json.RawMessage) (any, error)) (*hub, error) {
	base, err := c.server(s.ServerURL)
	if err != nil {
		return nil, err
	}
	limit, stop := context.WithTimeout(ctx, 40*time.Second)
	defer stop()
	socket, response, err := websocket.Dial(limit, socketURL(base, path), &websocket.DialOptions{HTTPClient: c.client(), HTTPHeader: s.headers(), CompressionMode: websocket.CompressionDisabled})
	if err != nil {
		if response != nil && response.StatusCode == http.StatusUnauthorized {
			return nil, errRejected
		}
		if response != nil {
			return nil, fmt.Errorf("der Server antwortet mit %s", response.Status)
		}
		return nil, err
	}
	socket.SetReadLimit(hubMaxMessage)
	h := &hub{socket: socket, handle: handle, waiting: map[string]chan hubMessage{}, done: make(chan struct{})}
	h.ctx, h.cancel = context.WithCancelCause(ctx)
	if err := h.handshake(limit); err != nil {
		socket.CloseNow()
		return nil, err
	}
	return h, nil
}

func (h *hub) handshake(ctx context.Context) error {
	if err := h.socket.Write(ctx, websocket.MessageText, []byte("{\"protocol\":\"json\",\"version\":1}\x1e")); err != nil {
		return err
	}
	_, data, err := h.socket.Read(ctx)
	if err != nil {
		return err
	}
	first, rest, ok := bytes.Cut(data, []byte{recordEnd})
	var answer struct{ Error string }
	if !ok || json.Unmarshal(first, &answer) != nil {
		return errors.New("unverständliche Antwort des Servers")
	}
	if answer.Error != "" {
		return errors.New(answer.Error)
	}
	go h.read(rest)
	go h.ping()
	return nil
}

func (h *hub) read(rest []byte) {
	defer close(h.done)
	for {
		for len(rest) > 0 {
			record, tail, ok := bytes.Cut(rest, []byte{recordEnd})
			if !ok {
				h.fail(errors.New("unvollständige Nachricht des Servers"))
				return
			}
			rest = tail
			if !h.received(record) {
				return
			}
		}
		// Der Server meldet sich alle 15 Sekunden. Bleibt er länger still, ist die Leitung tot.
		limit, stop := context.WithTimeout(h.ctx, hubSilence)
		_, data, err := h.socket.Read(limit)
		stop()
		if err != nil {
			h.fail(err)
			return
		}
		rest = data
	}
}

func (h *hub) received(record []byte) bool {
	var m hubMessage
	if err := json.Unmarshal(record, &m); err != nil {
		h.fail(fmt.Errorf("unverständliche Nachricht des Servers: %w", err))
		return false
	}
	switch m.Type {
	case 1:
		// Die Reihenfolge bleibt erhalten; was länger dauert, läuft in handle nebenher.
		if m.InvocationID == "" {
			if _, err := h.handle(m.Target, m.Arguments); err != nil {
				logs.Warn("Verbindung", "%s: %v", m.Target, err)
			}
			break
		}
		go func() {
			result, err := h.handle(m.Target, m.Arguments)
			answer := map[string]any{"type": 3, "invocationId": m.InvocationID}
			if err != nil {
				answer["error"] = err.Error()
			} else {
				answer["result"] = result
			}
			_ = h.write(answer)
		}()
	case 3:
		h.mu.Lock()
		c := h.waiting[m.InvocationID]
		delete(h.waiting, m.InvocationID)
		h.mu.Unlock()
		if c != nil {
			c <- m
		}
	case 7:
		h.fail(errors.New(tool.FirstOf(m.Error, "der Server hat die Verbindung beendet")))
		return false
	}
	return true
}

func (h *hub) ping() {
	t := time.NewTicker(hubPing)
	defer t.Stop()
	for {
		select {
		case <-h.ctx.Done():
			return
		case <-t.C:
			if h.write(map[string]int{"type": 6}) != nil {
				return
			}
		}
	}
}

func (h *hub) write(message any) error {
	data, err := json.Marshal(message)
	if err != nil {
		return err
	}
	ctx, stop := context.WithTimeout(h.ctx, time.Minute)
	defer stop()
	if err := h.socket.Write(ctx, websocket.MessageText, append(data, recordEnd)); err != nil {
		h.fail(err)
		return err
	}
	return nil
}

func (h *hub) fail(err error) {
	h.cancel(err)
	h.socket.CloseNow()
}

func (h *hub) close() {
	h.cancel(context.Canceled)
	_ = h.socket.Close(websocket.StatusNormalClosure, "")
}

func call(target, id string, args []any) map[string]any {
	if args == nil {
		args = []any{}
	}
	m := map[string]any{"type": 1, "target": target, "arguments": args}
	if id != "" {
		m["invocationId"] = id
	}
	return m
}

// send ruft eine Methode auf, ohne auf sie zu warten.
func (h *hub) send(target string, args ...any) error { return h.write(call(target, "", args)) }

// invoke wartet auf die Antwort und liest sie nach result, wenn das nicht nil ist.
func (h *hub) invoke(result any, target string, args ...any) error {
	answer := make(chan hubMessage, 1)
	h.mu.Lock()
	h.next++
	id := strconv.Itoa(h.next)
	h.waiting[id] = answer
	h.mu.Unlock()
	defer func() {
		h.mu.Lock()
		delete(h.waiting, id)
		h.mu.Unlock()
	}()
	if err := h.write(call(target, id, args)); err != nil {
		return err
	}
	limit := time.NewTimer(invokeDeadline)
	defer limit.Stop()
	select {
	case m := <-answer:
		if m.Error != "" {
			return &hubError{m.Error}
		}
		if result == nil || len(m.Result) == 0 {
			return nil
		}
		return json.Unmarshal(m.Result, result)
	case <-h.ctx.Done():
		return context.Cause(h.ctx)
	case <-limit.C:
		return errors.New(target + ": keine Antwort vom Server")
	}
}

// hubError ist eine Ablehnung durch den Server, die Verbindung selbst steht.
type hubError struct{ text string }

func (e *hubError) Error() string { return e.text }
