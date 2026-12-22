package main

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"net"
	"sync"
	"time"
)

// Der Dienst legt die Netzwerkkarten an, dafür braucht er Administratorrechte. Aufträge bekommt er vom Programm in der
// Sitzung des Benutzers, unter Windows über eine Named Pipe, sonst über einen Unix-Socket.

type service struct {
	ctx  context.Context
	stop context.CancelFunc
	open sync.WaitGroup
}

func newService() *service {
	s := &service{}
	s.ctx, s.stop = context.WithCancel(context.Background())
	return s
}

func (s *service) accept(listener net.Listener) {
	for {
		conn, err := listener.Accept()
		if err != nil {
			return
		}
		go s.serve(conn)
	}
}

func (s *service) end() {
	s.stop()
	s.open.Wait()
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
	conn, err := dialService()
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
