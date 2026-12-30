package main

import (
	"context"
	"errors"
	"fmt"
	"hash/fnv"
	"net"
	"net/netip"
	"regexp"
	"sync"
	"time"
)

var userPattern = regexp.MustCompile(`^[A-Za-z0-9_][A-Za-z0-9._@\\-]{0,63}$`)

// runForward öffnet einen Port auf diesem PC, startet SSH bzw. Remotedesktop darauf und endet mit dem Programm.
func runForward(ctx context.Context, link *Link) error {
	c := link.Config
	if c.Mode == "ssh" && !userPattern.MatchString(c.User) {
		return errors.New("Ungültiger Benutzername.")
	}
	// Vorher prüfen, ob dort überhaupt etwas antwortet: Das ergibt eine klarere Meldung als die von mstsc oder ssh.
	probeCtx, cancel := context.WithTimeout(ctx, 15*time.Second)
	probe, err := link.Open(probeCtx, protoTCP, netip.IPv4Unspecified(), uint16(c.Port))
	cancel()
	if err != nil {
		return fmt.Errorf("%s ist auf dem Gerät nicht erreichbar (Port %d): %w", map[string]string{"ssh": "SSH", "rdp": "RDP"}[c.Mode], c.Port, err)
	}
	probe.Close()

	listener, err := listenLoopback(c)
	if err != nil {
		return err
	}
	defer listener.Close()
	uses := newUsage()
	go func() {
		for {
			conn, err := listener.Accept()
			if err != nil {
				return
			}
			go func() {
				defer uses.start()()
				openCtx, cancel := context.WithTimeout(link.ctx, 15*time.Second)
				defer cancel()
				stream, err := link.Open(openCtx, protoTCP, netip.IPv4Unspecified(), uint16(c.Port))
				if err != nil {
					conn.Close()
					return
				}
				join(conn.(*net.TCPConn), stream)
			}()
		}
	}()

	addr := listener.Addr().(*net.TCPAddr)
	link.Report(State{State: "connected", Address: addr.String(), Message: loginHint(c)})
	runCtx, stop := context.WithCancel(ctx)
	defer stop()
	go func() {
		select {
		case <-link.Done():
			stop()
		case <-runCtx.Done():
		}
	}()
	err = launch(runCtx, c, addr)
	if errors.Is(err, errDetached) {
		uses.wait(runCtx)
		return nil
	}
	return err
}

// errDetached: Das gestartete Programm sagt nicht, wann sein Fenster geschlossen wird.
var errDetached = errors.New("läuft selbstständig weiter")

// usage merkt sich, ob die Verbindung noch gebraucht wird.
type usage struct {
	mu   sync.Mutex
	open int
	last time.Time // letztes Ende, vorher der Anfang
	used bool
}

const firstUse, afterUse = 5 * time.Minute, 30 * time.Second

func newUsage() *usage { return &usage{last: time.Now()} }

func (u *usage) start() (end func()) {
	u.mu.Lock()
	defer u.mu.Unlock()
	u.open++
	u.used = true
	return func() {
		u.mu.Lock()
		defer u.mu.Unlock()
		u.open--
		u.last = time.Now()
	}
}

func (u *usage) over(now time.Time) bool {
	u.mu.Lock()
	defer u.mu.Unlock()
	limit := firstUse // so lange darf die Anmeldung dauern
	if u.used {
		limit = afterUse // RDP verbindet sich zwischendurch neu
	}
	return u.open == 0 && now.Sub(u.last) > limit
}

func (u *usage) wait(ctx context.Context) {
	tick := time.NewTicker(2 * time.Second)
	defer tick.Stop()
	for !u.over(time.Now()) {
		select {
		case <-tick.C:
		case <-ctx.Done():
			return
		}
	}
}

// listenLoopback gibt jedem Gerät eine eigene, feste Adresse in 127.0.0.0/8. So merken sich mstsc und Windows
// Anmeldedaten und Zertifikat je Gerät und nicht für „localhost“.
func listenLoopback(c Config) (net.Listener, error) {
	h := fnv.New32a()
	h.Write([]byte(c.DeviceID))
	n := h.Sum32()
	ip := loopbackFor(n)
	port := map[string]int{"ssh": 2222, "rdp": 33890}[c.Mode]
	for _, address := range []string{fmt.Sprintf("%s:%d", ip, port), ip + ":0", "127.0.0.1:0"} { // macOS kennt nur 127.0.0.1
		if l, err := net.Listen("tcp4", address); err == nil {
			return l, nil
		}
	}
	return nil, errors.New("Auf diesem PC ließ sich kein Port öffnen.")
}

func loopbackFor(n uint32) string {
	return fmt.Sprintf("127.%d.%d.%d", 1+n%254, 1+n/254%254, 1+n/254/254%254)
}

// sshHint steht nach einem Fehler im SSH-Fenster. Ohne Umlaute, weil cmd sie je nach Codepage verstümmelt.
const sshHint = "Kennwort abgelehnt? Viele Linux-Server lassen root nicht mit Kennwort zu, dann einen anderen Benutzer nehmen."

// sshArgs: Der Schlüssel des Geräts wird unter seiner Bastion-Nummer gemerkt, nicht unter der lokalen Adresse.
func sshArgs(c Config, addr *net.TCPAddr) []string {
	return []string{"-p", fmt.Sprint(addr.Port), "-o", "HostKeyAlias=bastion-" + c.DeviceID, "-o", "ServerAliveInterval=30", "-l", c.User, addr.IP.String()}
}
