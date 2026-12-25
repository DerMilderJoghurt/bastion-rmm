package main

import (
	"context"
	"encoding/binary"
	"errors"
	"maps"
	"slices"
	"strings"
	"sync/atomic"
	"time"

	"github.com/coder/websocket"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Kanäle zum Browser (Shell, Dateien und angemeldete andere). Jeder ist ein eigener WebSocket über das Relay des Servers.
// Das erste Byte jeder Nachricht nennt ihre Art, siehe RemoteChannelProtocol.cs.

const (
	maxChannels = 12
	maxReceive  = 512 * 1024
)

var ownChannels = map[string]feature.Session{"shell": shellChannel, "files": filesChannel, "net": netChannel, "tunnel": tunnelChannel}

type channelHost struct {
	agent  *agent
	active atomic.Int32
}

func (c *channelHost) start(r channelRequest) {
	if c.active.Add(1) > maxChannels {
		c.active.Add(-1)
		logs.Warn("Kanal", "%s abgelehnt: zu viele gleichzeitige Kanäle", r.Kind)
		return
	}
	go func() {
		defer c.active.Add(-1)
		defer func() {
			if p := recover(); p != nil {
				logs.Error("Kanal", "%s: %v", r.Kind, p)
			}
		}()
		if err := c.run(r); err != nil {
			logs.Warn("Kanal", "%s fehlgeschlagen: %v", r.Kind, err)
		}
	}()
}

func (c *channelHost) run(r channelRequest) error {
	session, known := feature.FindChannel(r.Kind)
	if !known {
		if session = ownChannels[r.Kind]; session == nil {
			return errors.New("diese Art von Verbindung kennt der Agent nicht")
		}
	}
	cfg := c.agent.cfg
	state := cfg.loadState()
	if state == nil {
		return errors.New("das Gerät ist nicht angemeldet")
	}
	if !guid.MatchString(r.SessionID) {
		return errors.New("ungültige Sitzung")
	}
	base, err := cfg.server(state.ServerURL)
	if err != nil {
		return err
	}
	logs.Info("Kanal", "%s angefordert von %s", r.Kind, r.RequestedBy)
	ctx, stop := context.WithCancel(c.agent.stopped)
	defer stop()
	limit, enough := context.WithTimeout(ctx, 30*time.Second)
	path := "/relay/" + strings.ToLower(strings.ReplaceAll(r.SessionID, "-", "")) + "/agent"
	ws, _, err := websocket.Dial(limit, socketURL(base, path), &websocket.DialOptions{HTTPClient: cfg.client(), HTTPHeader: state.headers(), CompressionMode: websocket.CompressionDisabled})
	enough()
	if err != nil {
		return err
	}
	defer ws.CloseNow()
	ws.SetReadLimit(maxReceive)
	go keepAlive(ctx, ws)
	link := &channel{ws: ws, ctx: ctx}
	err = session(ctx, c.agent, link, tool.Value(r.Option))
	_ = ws.Close(websocket.StatusNormalClosure, "Sitzung beendet")
	logs.Info("Kanal", "%s beendet", r.Kind)
	if link.lost.Load() {
		return nil // Der Browser ist weg, das ist das übliche Ende.
	}
	return err
}

func keepAlive(ctx context.Context, ws *websocket.Conn) {
	for sleep(ctx, 15*time.Second) {
		limit, stop := context.WithTimeout(ctx, 45*time.Second)
		err := ws.Ping(limit)
		stop()
		if err != nil {
			ws.CloseNow()
			return
		}
	}
}

type channel struct {
	ws   *websocket.Conn
	ctx  context.Context
	lost atomic.Bool
}

func (c *channel) Receive(ctx context.Context) ([]byte, error) {
	for {
		_, data, err := c.ws.Read(ctx)
		if err != nil {
			c.lost.Store(true)
		}
		if err != nil || len(data) > 0 {
			return data, err
		}
	}
}

func (c *channel) write(kind websocket.MessageType, data []byte) error {
	ctx, stop := context.WithTimeout(c.ctx, 2*time.Minute)
	defer stop()
	err := c.ws.Write(ctx, kind, data)
	if err != nil {
		c.lost.Store(true)
	}
	return err
}

func (c *channel) Send(kind byte, data []byte) error {
	return c.write(websocket.MessageBinary, append([]byte{kind}, data...))
}

func (c *channel) SendID(kind byte, id uint32, data []byte) error {
	message := make([]byte, 5, 5+len(data))
	message[0] = kind
	binary.LittleEndian.PutUint32(message[1:], id)
	return c.write(websocket.MessageBinary, append(message, data...))
}

func (c *channel) SendText(text string) error { return c.write(websocket.MessageText, []byte(text)) }
func (c *channel) SendRaw(data []byte) error  { return c.write(websocket.MessageBinary, data) }

func channelKinds() []string {
	kinds := append(slices.Collect(maps.Keys(ownChannels)), feature.Channels()...)
	slices.Sort(kinds)
	return slices.Compact(kinds)
}
