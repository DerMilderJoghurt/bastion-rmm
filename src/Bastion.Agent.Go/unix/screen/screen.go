//go:build unix

// Package screen ist die Dienstseite der Bildschirm-Fernwartung. Bild, Maus und Tastatur macht weiter der .NET-Teil des Agents: Er liegt als
// Zusatzprogramm auf dem Gerät und läuft nur, solange jemand zusieht. Dieser Teil baut die Verbindung zum Browser auf, fragt den Benutzer und
// reicht die Nachrichten durch.
package screen

import (
	"context"
	"crypto/rand"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"slices"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/tools"
	"bastion-agent/unix/window"
)

const (
	source      = "Fernwartung"
	maxSessions = 4
	// maxViewer: Zwischenablage und getippter Text dürfen etwas größer sein.
	maxViewer = 1<<20 + 16
	maxHelper = 64 << 20
	// restartCode: Der Helfer endete, weil der Bildschirm gewechselt hat, und soll neu starten.
	restartCode = 75

	// Nachrichten, siehe RemoteDesktopProtocol.cs.
	msgStatus        = 0x03
	msgCtrlAltDel    = 0x15
	msgSelectSession = 0x1D
	msgLockScreen    = 0x1F
	msgRecordState   = 0x0A
	msgRecord        = 0x22
	// msgRestart sagt dasselbe wie restartCode. Auf dem Mac kommt der Rückgabewert hier nicht an.
	msgRestart = 0xFF
)

type (
	// order ist RemoteDesktopRequest.
	order struct {
		SessionId   string             `json:"sessionId"`
		RequestedBy string             `json:"requestedBy"`
		ViewOnly    bool               `json:"viewOnly"`
		User        *window.VisitRules `json:"user"`
		Background  bool               `json:"background"`
		// Sealed: Der Browser beginnt mit dem Schlüsselaustausch.
		Sealed bool `json:"sealed"`
		// Deny sind Nachrichten, die der Browser nicht schicken darf. Der Server kann verschlüsselte nicht mehr selbst filtern.
		Deny []int `json:"deny"`
	}
	relay interface {
		Relay(ctx context.Context, session string, limit int64) (feature.Channel, func(), error)
	}
	// helper ist der laufende Bildschirmteil.
	helper interface {
		io.ReadWriteCloser
		// restart: Er endete, weil der Bildschirm gewechselt hat.
		restart() bool
		// wait wartet, bis er von selbst endet; false, wenn die Zeit abläuft.
		wait(limit time.Duration) bool
		kill()
	}
	session struct {
		order
		viewer feature.Channel
		visit  *window.Visit
		pipe   atomic.Pointer[frames]
		// block sperrt die Eingabe am Gerät, nil = geht hier nicht oder der Helfer macht es selbst.
		block *blocker
		// gone schließt sich, wenn der Browser weg ist.
		gone chan struct{}
		// again verlangt einen neuen Helfer.
		again chan struct{}
	}
)

// watching sind die Nachrichten, die auch schicken darf, wer nur zusieht (IsViewOnlyAllowed).
var watching = []byte{0x10, 0x16, 0x17, 0x1A, msgSelectSession, msgRecord}

func (r *order) allows(kind byte) bool {
	return (!r.ViewOnly || slices.Contains(watching, kind)) && !slices.Contains(r.Deny, int(kind))
}

var (
	active atomic.Int32
	// Program ist die Programmdatei des Bildschirmteils, leer = nicht da.
	Program = func() string {
		if !Fits(tools.Version(tools.Screen)) {
			return ""
		}
		return tools.Find(tools.Screen, tools.ScreenFile)
	}
	// launch startet den Helfer und wartet, bis er sich meldet. Für Tests austauschbar.
	launch = launchHelper

	errMissing = errors.New("Der Bildschirmteil für dieses Gerät wird noch geladen. Bitte in ein paar Minuten noch einmal versuchen.")
	errSilent  = errors.New("Der Sitzungs-Helfer hat sich nicht gemeldet.")
	// errNobody: Am Anmeldefenster kann der Agent nichts zeigen, macOS lässt dort nur eigene Programme an den Bildschirm.
	errNobody = errors.New("Am Mac ist gerade niemand angemeldet. Sobald sich jemand anmeldet, geht es hier von allein weiter.")
)

// Fits sagt, ob der Bildschirmteil dieser Version zum Agent passt. Ändert sich zwischen beiden etwas, steigt die Zahl hier mit.
func Fits(version string) bool { return tools.AtLeast(version, 0, 84, 0) }

// Busy sagt, ob gerade eine Fernwartung läuft.
func Busy() bool { return active.Load() > 0 }

func init() {
	if sys.Appliance() {
		return
	}
	feature.RegisterMessage("StartRemoteDesktop", func(ctx context.Context, h feature.Host, args []json.RawMessage) {
		var r order
		if len(args) == 0 || sys.Unmarshal(args[0], &r) != nil {
			return
		}
		if r.Background { // gibt es nur unter Windows, sonst zeigte sich der echte Bildschirm
			logs.Warn(source, "%s abgelehnt: Den Hintergrundmodus gibt es nur unter Windows", r.SessionId)
			return
		}
		if active.Add(1) > maxSessions {
			active.Add(-1)
			logs.Warn(source, "%s abgelehnt: zu viele gleichzeitige Sitzungen", r.SessionId)
			return
		}
		defer active.Add(-1)
		server, ok := h.(relay)
		if !ok {
			return
		}
		logs.Info(source, "%s angefordert von %s", r.SessionId, r.RequestedBy)
		viewer, end, err := server.Relay(ctx, r.SessionId, maxViewer)
		if err != nil {
			logs.Warn(source, "%s fehlgeschlagen: %v", r.SessionId, err)
			return
		}
		defer end()
		code := ""
		if r.Sealed {
			key, err := identity(sys.DataDir())
			if err == nil {
				// Zeigt der Browser dem Techniker erst eine Warnung, braucht der Zeit zum Lesen.
				wait, stop := context.WithTimeout(ctx, 5*time.Minute)
				viewer, code, err = handshake(wait, r.SessionId, key, viewer)
				stop()
			}
			if err != nil {
				logs.Warn(source, "%s: Verschlüsselung nicht aufgebaut: %v", r.SessionId, err)
				return
			}
			if code == "" {
				logs.Info(source, "%s: ohne Ende-zu-Ende-Verschlüsselung, der Browser kann es nicht", r.SessionId)
			} else {
				logs.Info(source, "%s: Ende-zu-Ende verschlüsselt", r.SessionId)
			}
		}
		serve(ctx, r, viewer, code)
		logs.Info(source, "%s beendet", r.SessionId)
	})
}

func serve(ctx context.Context, r order, viewer feature.Channel, code string) {
	ctx, stop := context.WithCancel(ctx)
	defer stop()
	s := &session{order: r, viewer: viewer, gone: make(chan struct{}), again: make(chan struct{}, 1)}
	// Der Benutzer am Gerät kann die Fernwartung im Agent-Fenster beenden.
	s.visit = &window.Visit{Id: r.SessionId, User: r.RequestedBy, Since: time.Now().UTC(), ViewOnly: r.ViewOnly, Rules: r.User, Code: code, End: func() {
		go func() {
			defer stop()
			said := make(chan struct{})
			go func() { s.tell("Der Benutzer am Gerät hat die Fernwartung beendet."); close(said) }()
			select {
			case <-said:
			case <-time.After(2 * time.Second):
			}
		}()
	}}
	window.Visitors.Add(s.visit)
	defer window.Visitors.Remove(s.visit)
	defer window.Visitors.Recording(s.visit, false)
	if r.allows(msgInputLock) && inputsThere() {
		s.block = &blocker{
			tell:    func(state byte, reason string) { _ = s.viewer.Send(msgInputState, append([]byte{state}, reason...)) },
			changed: func(on bool, reason string) { window.Visitors.Locked(s.visit, on, reason) },
		}
		defer s.block.end()
	}
	go func() { defer close(s.gone); s.read(ctx) }()
	for ctx.Err() == nil && !s.left() {
		// Vor jedem Start, auch nach einem Benutzerwechsel.
		if !s.allowed(ctx) {
			return
		}
		window.Visitors.Shown(s.visit)
		if !s.show(ctx) {
			return
		}
	}
}

func (s *session) left() bool {
	select {
	case <-s.gone:
		return true
	default:
		return false
	}
}

func (s *session) tell(text string) { _ = s.viewer.Send(msgStatus, []byte(text)) }

// allowed fragt den Benutzer am Gerät, falls es der Server verlangt. Schließt der Techniker vorher die Seite, verschwindet die Frage.
func (s *session) allowed(ctx context.Context) bool {
	ctx, stop := context.WithCancel(ctx)
	defer stop()
	go func() {
		select {
		case <-s.gone:
			stop()
		case <-ctx.Done():
		}
	}()
	why, err := window.Visitors.Allow(ctx, s.visit, s.tell)
	if why != "" {
		s.tell(why)
	}
	return why == "" && err == nil
}

// read reicht Eingaben des Browsers an den jeweils laufenden Helfer weiter.
func (s *session) read(ctx context.Context) {
	for {
		data, err := s.viewer.Receive(ctx)
		if err != nil {
			return
		}
		switch {
		case len(data) == 0 || data[0] == msgCtrlAltDel || !s.allows(data[0]): // Strg+Alt+Entf gibt es so nur unter Windows
		case data[0] == msgRecord && len(data) >= 2:
			window.Visitors.Recording(s.visit, data[1] != 0)
			_ = s.viewer.Send(msgRecordState, []byte{min(data[1], 1)})
		case data[0] == msgSelectSession && len(data) >= 5:
			s.renew()
		case data[0] == msgInputLock && s.block != nil:
			s.block.message(data)
		default:
			if pipe := s.pipe.Load(); pipe != nil {
				_ = pipe.write(data) // der Helfer startet vielleicht gerade neu
			}
		}
	}
}

func (s *session) renew() {
	select {
	case s.again <- struct{}{}:
	default:
	}
}

// show startet einen Helfer und reicht dessen Bilder zum Browser. false = die Fernwartung ist zu Ende.
func (s *session) show(ctx context.Context) (again bool) {
	h, err := launch(ctx)
	if err != nil {
		if ctx.Err() != nil {
			return false
		}
		logs.Warn(source, "Bildschirmteil nicht gestartet: %v", err)
		switch {
		case errors.Is(err, errSilent):
			s.tell(err.Error())
			return false
		case errors.Is(err, errNobody):
			s.tell(err.Error())
			return s.sleep(ctx, func() bool { return somebody(ctx) }, 0)
		case errors.Is(err, errMissing):
			s.tell(err.Error())
			return s.sleep(ctx, func() bool { return Program() != "" }, 0)
		}
		s.tell("Fernwartung konnte nicht gestartet werden: " + err.Error())
		select { // Offen bleiben, damit die Meldung zu lesen ist.
		case <-ctx.Done():
		case <-s.gone:
		case <-s.again:
			return true
		}
		return false
	}
	pipe := &frames{stream: h}
	s.pipe.Store(pipe)
	if s.block != nil {
		s.block.announce()
	}
	ended := make(chan bool, 1)
	go func() { ended <- s.pump(pipe) }()
	select {
	case <-ctx.Done():
	case <-s.gone:
	case <-s.again:
		again = true
	case wants := <-ended:
		if wants || h.wait(2*time.Second) && h.restart() {
			s.tell("Der Bildschirm wechselt, einen Moment …")
			again = s.sleep(ctx, nil, 2*time.Second)
		}
	}
	if !again {
		s.lock(pipe)
	}
	s.pipe.Store(nil)
	// Erst die Verbindung schließen: Der Helfer merkt das, stellt alles zurück und beendet sich. Nur wenn er hängt, wird er beendet.
	h.Close()
	if !h.wait(5 * time.Second) {
		h.kill()
	}
	return again
}

// sleep wartet, solange der Browser da ist: eine feste Zeit oder bis ready. false = der Browser ist weg.
func (s *session) sleep(ctx context.Context, ready func() bool, limit time.Duration) bool {
	pause := limit
	if ready != nil {
		pause = 3 * time.Second
	}
	for {
		select {
		case <-ctx.Done():
			return false
		case <-s.gone:
			return false
		case <-time.After(pause):
			if ready == nil || ready() {
				return true
			}
		}
	}
}

// pump reicht Nachrichten des Helfers an den Browser weiter. true = er will neu starten.
func (s *session) pump(pipe *frames) bool {
	for {
		data, err := pipe.read()
		if err != nil {
			return false
		}
		if sys.Mac && len(data) == 1 && data[0] == msgRestart {
			return true
		}
		if s.viewer.SendRaw(data) != nil {
			return false
		}
	}
}

// lock sperrt nach der letzten Fernwartung den Bildschirm, falls der Server das verlangt. Das kann nur der Helfer, er läuft in der Sitzung.
// Wer nur zugesehen hat, konnte auch nichts entsperren.
func (s *session) lock(pipe *frames) {
	if s.User == nil || !s.User.LockAfter || s.ViewOnly || window.Visitors.Others(s.visit) {
		return
	}
	done := make(chan error, 1)
	go func() { done <- pipe.write([]byte{msgLockScreen}) }()
	select {
	case err := <-done:
		if err != nil {
			logs.Warn(source, "%s: Bildschirm ließ sich nicht sperren: %v", s.SessionId, err)
			return
		}
		time.Sleep(400 * time.Millisecond) // erst lesen lassen, dann schließen
		logs.Info(source, "%s: Bildschirm gesperrt", s.SessionId)
	case <-time.After(2 * time.Second):
		logs.Warn(source, "%s: Bildschirm ließ sich nicht sperren: keine Antwort", s.SessionId)
	}
}

// ---- Nachrichten über einen Datenstrom ----

// frames trägt Nachrichten über einen Datenstrom: je Nachricht die Länge (u32, Little Endian) und der Inhalt.
type frames struct {
	stream io.ReadWriter
	gate   sync.Mutex
}

func (f *frames) write(data []byte) error {
	message := make([]byte, 4, 4+len(data))
	binary.LittleEndian.PutUint32(message, uint32(len(data)))
	f.gate.Lock()
	defer f.gate.Unlock()
	_, err := f.stream.Write(append(message, data...))
	return err
}

func (f *frames) read() ([]byte, error) {
	var head [4]byte
	if _, err := io.ReadFull(f.stream, head[:]); err != nil {
		return nil, err
	}
	n := binary.LittleEndian.Uint32(head[:])
	if n > maxHelper {
		return nil, fmt.Errorf("Nachricht zu groß (%d Bytes)", n)
	}
	data := make([]byte, n)
	_, err := io.ReadFull(f.stream, data)
	return data, err
}

func pipeName() string {
	var b [16]byte
	_, _ = rand.Read(b[:])
	return "bastion-rd-" + hex.EncodeToString(b[:])
}
