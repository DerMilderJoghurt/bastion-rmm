package main

import (
	"context"
	"errors"
	"fmt"
	"hash/fnv"
	"net"
	"net/netip"
	"regexp"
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
	go func() {
		for {
			conn, err := listener.Accept()
			if err != nil {
				return
			}
			go func() {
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
	link.Report(State{State: "connected", Address: addr.String()})
	runCtx, stop := context.WithCancel(ctx)
	defer stop()
	go func() {
		select {
		case <-link.Done():
			stop()
		case <-runCtx.Done():
		}
	}()
	return launch(runCtx, c, addr)
}

// listenLoopback gibt jedem Gerät eine eigene, feste Adresse in 127.0.0.0/8. So merken sich mstsc und Windows
// Anmeldedaten und Zertifikat je Gerät und nicht für „localhost“.
func listenLoopback(c Config) (net.Listener, error) {
	h := fnv.New32a()
	h.Write([]byte(c.DeviceID))
	n := h.Sum32()
	ip := loopbackFor(n)
	port := map[string]int{"ssh": 2222, "rdp": 33890}[c.Mode]
	for _, p := range []int{port, 0} {
		if l, err := net.Listen("tcp4", fmt.Sprintf("%s:%d", ip, p)); err == nil {
			return l, nil
		}
	}
	return nil, errors.New("Auf diesem PC ließ sich kein Port öffnen.")
}

func loopbackFor(n uint32) string {
	return fmt.Sprintf("127.%d.%d.%d", 1+n%254, 1+n/254%254, 1+n/254/254%254)
}

// sshArgs: Der Schlüssel des Geräts wird unter seiner Bastion-Nummer gemerkt, nicht unter der lokalen Adresse.
func sshArgs(c Config, addr *net.TCPAddr) []string {
	return []string{"-p", fmt.Sprint(addr.Port), "-o", "HostKeyAlias=bastion-" + c.DeviceID, "-o", "ServerAliveInterval=30", "-l", c.User, addr.IP.String()}
}
