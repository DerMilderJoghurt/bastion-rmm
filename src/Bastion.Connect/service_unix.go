//go:build !windows

package main

import (
	"context"
	"errors"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"syscall"
	"time"
)

func controlSocket() string        { return filepath.Join(runDir, "control.sock") }
func statusSocket(slot int) string { return filepath.Join(runDir, strconv.Itoa(slot)+".sock") }

// listenSocket: Den Ordner legt root an, niemand sonst kann einen Socket unterschieben. Verbinden dürfen sich Benutzer
// dieses Geräts, Dienstkonten nicht.
func listenSocket(path string) (net.Listener, error) {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return nil, err
	}
	_ = os.Remove(path) // Rest eines abgebrochenen Programms
	l, err := net.Listen("unix", path)
	if err != nil {
		return nil, err
	}
	if err := os.Chmod(path, 0o666); err != nil {
		l.Close()
		return nil, err
	}
	return peopleOnly{l}, nil
}

type peopleOnly struct{ net.Listener }

func (l peopleOnly) Accept() (net.Conn, error) {
	for {
		conn, err := l.Listener.Accept()
		if err != nil {
			return nil, err
		}
		if uid, err := peerUID(conn.(*net.UnixConn)); err == nil && (uid == 0 || uid >= firstUser) {
			return conn, nil
		}
		conn.Close()
	}
}

func dialSocket(path string) (net.Conn, error)    { return net.DialTimeout("unix", path, 5*time.Second) }
func dialService() (net.Conn, error)              { return dialSocket(controlSocket()) }
func listenStatus(slot int) (net.Listener, error) { return listenSocket(statusSocket(slot)) }
func dialStatus(slot int) (net.Conn, error)       { return dialSocket(statusSocket(slot)) }

func runService(ctx context.Context) error {
	if os.Geteuid() != 0 {
		return errors.New("Der Dienst braucht root.")
	}
	listener, err := listenSocket(controlSocket())
	if err != nil {
		return err
	}
	s := newService()
	go s.accept(listener)
	<-ctx.Done()
	listener.Close()
	s.end()
	return nil
}

// lockPC gilt für Dienst und Agent zugleich.
func lockPC() (func(), error) {
	if err := os.MkdirAll(runDir, 0o755); err != nil {
		return nil, err
	}
	f, err := os.OpenFile(filepath.Join(runDir, "lock"), os.O_CREATE|os.O_RDWR, 0o600)
	if err != nil {
		return nil, err
	}
	if err := syscall.Flock(int(f.Fd()), syscall.LOCK_EX); err != nil {
		f.Close()
		return nil, err
	}
	return func() { f.Close() }, nil
}
