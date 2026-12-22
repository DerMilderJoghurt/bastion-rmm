package main

import (
	"net"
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

func runService() { _ = svc.Run(serviceName, newService()) }

func (s *service) Execute(_ []string, requests <-chan svc.ChangeRequest, status chan<- svc.Status) (bool, uint32) {
	listener, err := winio.ListenPipe(pipePath, &winio.PipeConfig{SecurityDescriptor: pipeSecurity})
	if err != nil {
		return true, 1
	}
	go s.accept(listener)
	status <- svc.Status{State: svc.Running, Accepts: svc.AcceptStop | svc.AcceptShutdown}
	for r := range requests {
		switch r.Cmd {
		case svc.Interrogate:
			status <- r.CurrentStatus
		case svc.Stop, svc.Shutdown:
			status <- svc.Status{State: svc.StopPending}
			listener.Close()
			s.end()
			return false, 0
		}
	}
	return false, 0
}

func dialService() (net.Conn, error) {
	timeout := 5 * time.Second
	return winio.DialPipe(pipePath, &timeout)
}
