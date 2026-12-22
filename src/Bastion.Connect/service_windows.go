package main

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"net"
	"sync"
	"time"

	"github.com/Microsoft/go-winio"
	"golang.org/x/sys/windows/svc"
)

const (
	serviceName = "BastionConnect"
	pipePath    = `\\.\pipe\BastionConnect`
	// SYSTEM und Administratoren, dazu angemeldete Benutzer an diesem PC; niemand über das Netz.
	pipeSecurity = "D:P(D;;GA;;;NU)(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;IU)"
)

type service struct {
	ctx  context.Context
	stop context.CancelFunc
	open sync.WaitGroup
}

func runService() { _ = svc.Run(serviceName, newService()) }

func newService() *service {
	s := &service{}
	s.ctx, s.stop = context.WithCancel(context.Background())
	return s
}

func (s *service) Execute(_ []string, requests <-chan svc.ChangeRequest, status chan<- svc.Status) (bool, uint32) {
	listener, err := winio.ListenPipe(pipePath, &winio.PipeConfig{SecurityDescriptor: pipeSecurity})
	if err != nil {
		return true, 1
	}
	go func() {
		for {
			conn, err := listener.Accept()
			if err != nil {
				return
			}
			go s.serve(conn)
		}
	}()
	status <- svc.Status{State: svc.Running, Accepts: svc.AcceptStop | svc.AcceptShutdown}
	for r := range requests {
		switch r.Cmd {
		case svc.Interrogate:
			status <- r.CurrentStatus
		case svc.Stop, svc.Shutdown:
			status <- svc.Status{State: svc.StopPending}
			listener.Close()
			s.stop()
			s.open.Wait()
			return false, 0
		}
	}
	return false, 0
}

// serve nimmt einen Auftrag an. Die Antwort ist leer oder ein Fehlertext.
func (s *service) serve(conn net.Conn) {
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(90 * time.Second))
	var r Request
	err := json.NewDecoder(io.LimitReader(conn, 4096)).Decode(&r)
	if err == nil {
		err = r.validate()
	}
	if err == nil && !r.isVPN() {
		err = errors.New("Hier ist nur ein VPN möglich.")
	}
	if err == nil {
		// Steht das VPN, gibt es nichts mehr zu melden. Schlägt der Anfang fehl, sieht der Benutzer den Grund.
		result := make(chan error, 1)
		s.open.Go(func() { result <- r.run(s.ctx) }) // mehrere nebeneinander, jedes endet für sich
		select {
		case err = <-result:
		case <-time.After(75 * time.Second):
		}
	}
	if err != nil {
		_, _ = conn.Write([]byte(err.Error()))
	}
}

func askService(r Request) error {
	timeout := 5 * time.Second
	conn, err := winio.DialPipe(pipePath, &timeout)
	if err != nil {
		return errors.New("Der Dienst von " + appName + " läuft nicht. Bitte das Setup noch einmal ausführen.")
	}
	defer conn.Close()
	if err := json.NewEncoder(conn).Encode(r); err != nil {
		return err
	}
	answer, _ := io.ReadAll(io.LimitReader(conn, 4096))
	if len(answer) > 0 {
		return errors.New(string(answer))
	}
	return nil
}
