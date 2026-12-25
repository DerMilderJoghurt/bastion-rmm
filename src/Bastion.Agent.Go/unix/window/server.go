//go:build unix

package window

import (
	"bufio"
	"context"
	"encoding/json"
	"errors"
	"io"
	"net"
	"os"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/desk"
	"bastion-agent/unix/sys"
)

const (
	maxClients = 512
	maxRequest = 16 << 10 // eine Nachricht im Chat hat bis zu 2000 Zeichen
)

// socketFolder gehört root, so kann kein anderes Programm einen Socket unterschieben.
var socketFolder = map[bool]string{true: "/var/run", false: "/run"}[sys.Mac] + "/bastion-agent"

// caller ist, wer am anderen Ende sitzt. Das sagt das Betriebssystem, nicht das Programm.
type caller struct {
	key     uint32
	account string
}

// Listen öffnet einen Socket im Ordner des Agents.
func Listen(name string, mode os.FileMode) (*net.UnixListener, error) {
	path := socketFolder + "/" + name
	if err := os.MkdirAll(socketFolder, 0o755); err != nil {
		return nil, err
	}
	if err := os.Remove(path); err != nil && !os.IsNotExist(err) {
		return nil, err
	}
	l, err := net.ListenUnix("unix", &net.UnixAddr{Name: path, Net: "unix"})
	if err != nil {
		return nil, err
	}
	if err := os.Chmod(path, mode); err != nil {
		l.Close()
		return nil, err
	}
	return l, nil
}

// PeerOf ist die Nummer des Benutzers am anderen Ende.
func PeerOf(conn *net.UnixConn) (uid uint32, pid int, err error) {
	raw, err := conn.SyscallConn()
	if err != nil {
		return 0, 0, err
	}
	var inner error
	if err := raw.Control(func(fd uintptr) { uid, pid, inner = peer(int(fd)) }); err != nil {
		return 0, 0, err
	}
	return uid, pid, inner
}

// person ist der Mensch am anderen Ende. Dienstkonten haben hier nichts zu suchen.
func humanAt(ctx context.Context, conn *net.UnixConn) (caller, bool) {
	uid, _, err := PeerOf(conn)
	least := uint32(1000)
	if sys.Mac {
		least = 500
	}
	if err != nil || uid != 0 && uid < least {
		return caller{}, false
	}
	account := desk.AccountOf(ctx, uid)
	return caller{uid, account}, account != ""
}

// listen nimmt Verbindungen an, solange der Agent läuft.
func listen(ctx context.Context, name string, serve func(context.Context, *net.UnixConn, caller)) {
	var clients atomic.Int32
	for ctx.Err() == nil {
		l, err := Listen(name, 0o666)
		if err == nil {
			stop := context.AfterFunc(ctx, func() { l.Close() })
			for {
				var conn *net.UnixConn
				if conn, err = l.AcceptUnix(); err != nil {
					break
				}
				if clients.Add(1) > maxClients {
					clients.Add(-1)
					conn.Close()
					continue
				}
				go func() {
					defer clients.Add(-1)
					defer conn.Close()
					defer func() {
						if p := recover(); p != nil {
							logs.Error(source, "%s: %v", name, p)
						}
					}()
					ctx, stop := context.WithCancel(ctx)
					defer stop()
					context.AfterFunc(ctx, func() { conn.Close() })
					if c, ok := humanAt(ctx, conn); ok {
						serve(ctx, conn, c)
					}
				}()
			}
			stop()
			l.Close()
		}
		if ctx.Err() != nil {
			return
		}
		logs.Warn(source, "%s ist nicht erreichbar: %v", name, err)
		pause(ctx, 30*time.Second)
	}
}

type (
	request struct {
		Op   string `json:"op"`
		Id   string `json:"id"`
		Text string `json:"text"`
		Size int64  `json:"size"`
	}
	// result ist die Antwort auf eine Aktion. Error: denied, offline, busy, wait, none oder ein Text.
	result struct {
		Ok    bool    `json:"ok"`
		Error *string `json:"error"`
	}
)

var yes = result{Ok: true}

func no(reason string) result { return result{Error: &reason} }

// panels zählt je Benutzer, wie viele Agent-Fenster gerade verbunden sind.
var panels = struct {
	sync.Mutex
	count map[uint32]int
}{count: map[uint32]int{}}

func panelHere(who uint32) bool {
	panels.Lock()
	defer panels.Unlock()
	return panels.count[who] > 0
}

func reply(w io.Writer, answer any) error {
	data, err := json.Marshal(answer)
	if err != nil {
		return err
	}
	_, err = w.Write(append(data, '\n'))
	return err
}

// answer beantwortet ein Fenster Zeile für Zeile. Eine zu lange Zeile beendet die Verbindung.
func answer(ctx context.Context, conn *net.UnixConn, c caller) {
	talkTo(ctx, conn, c)
}

func talkTo(ctx context.Context, conn io.ReadWriter, c caller) {
	reader := bufio.NewReaderSize(conn, maxRequest)
	panel, window := false, false // Frage und Meldung zur Fernwartung kommen aus einem eigenen Prozess
	defer func() {
		if window {
			Visitors.windowClosed(c.key)
		}
		if panel {
			panels.Lock()
			panels.count[c.key]--
			panels.Unlock()
		}
	}()
	for {
		line, err := reader.ReadSlice('\n')
		if err != nil {
			return
		}
		var r request
		if sys.Unmarshal(line, &r) != nil {
			return
		}
		if r.Op == "remote" {
			window = true
		}
		if !panel && r.Op == "state" && r.Id != "chat" {
			panel = true
			panels.Lock()
			panels.count[c.key]++
			panels.Unlock()
		}
		var out any
		switch r.Op {
		case "chatget":
			if !sendFile(ctx, conn, r, c) {
				return
			}
			continue
		case "chatsend":
			out = chat.send(ctx, c, r.Id, r.Text, enabled())
		case "chatwait":
			wake, err := chat.wait(ctx, c, r.Id, r.Text == "panel" && enabled(), longestWait)
			if err != nil {
				return
			}
			out = wake
		case "chatfile":
			got, ok := receiveFile(ctx, conn, reader, r, c)
			if !ok {
				return
			}
			out = got
		default:
			out = handle(ctx, r, c)
		}
		if reply(conn, out) != nil {
			return
		}
	}
}

// receiveFile: Erst das Ja, dann schickt das Fenster die Datei. Sie geht ohne Umweg über die Festplatte an den Server. false = die Datei kam nicht
// vollständig, die Verbindung ist nicht mehr zu gebrauchen.
func receiveFile(ctx context.Context, conn io.Writer, reader io.Reader, r request, c caller) (result, bool) {
	if problem := chat.fileProblem(c, r.Id, r.Size, enabled()); problem != "" {
		return no(problem), true
	}
	if reply(conn, yes) != nil {
		return result{}, false
	}
	content := &io.LimitedReader{R: reader, N: r.Size}
	got := chat.upload(ctx, c, r.Id, r.Text, content, r.Size)
	// Hat der Server vorher abgebrochen, ist der Rest noch unterwegs. Ohne ihn wegzulesen käme die Antwort nie an.
	_, err := io.Copy(io.Discard, content)
	return got, err == nil && content.N == 0
}

func sendFile(ctx context.Context, conn io.Writer, r request, c caller) bool {
	content, size, err := chat.download(ctx, c, r.Id)
	if err != nil {
		return reply(conn, map[string]any{"ok": false, "size": 0, "error": "offline"}) == nil
	}
	defer content.Close()
	if reply(conn, map[string]any{"ok": true, "size": size, "error": nil}) != nil {
		return false
	}
	n, err := io.Copy(conn, io.LimitReader(content, size))
	return err == nil && n == size
}

// readLine liest eine einzelne kurze Zeile, für den Link und die Antworten von Bastion Connect.
func readLine(conn net.Conn, max int, limit time.Duration) (string, error) {
	_ = conn.SetReadDeadline(time.Now().Add(limit))
	defer func() { _ = conn.SetReadDeadline(time.Time{}) }()
	var b strings.Builder
	one := make([]byte, 1)
	for b.Len() <= max {
		if _, err := io.ReadFull(conn, one); err != nil {
			return "", err
		}
		if one[0] == '\n' {
			return b.String(), nil
		}
		b.WriteByte(one[0])
	}
	return "", errors.New("Die Zeile ist zu lang.")
}
