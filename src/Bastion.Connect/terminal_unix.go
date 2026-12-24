//go:build !windows

package main

import (
	"context"
	"errors"
	"io"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"syscall"
	"time"
)

// runInTerminal öffnet ein Terminalfenster und wartet, bis der Befehl darin endet. Manche Terminals kehren sofort zurück,
// deshalb meldet sich dieses Programm aus dem Fenster selbst (inTerminal) und hält die Verbindung bis zum Ende.
func runInTerminal(ctx context.Context, args []string) error {
	dir, err := os.MkdirTemp("", "bastion-connect-")
	if err != nil {
		return err
	}
	defer os.RemoveAll(dir)
	path := filepath.Join(dir, "s")
	listener, err := net.Listen("unix", path)
	if err != nil {
		return err
	}
	defer listener.Close()
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	if err := openTerminal(dir, append([]string{exe, "in-terminal", path}, args...)); err != nil {
		return err
	}
	_ = listener.(*net.UnixListener).SetDeadline(time.Now().Add(30 * time.Second))
	conn, err := listener.Accept()
	if err != nil {
		return errors.New("Das Terminal hat sich nicht geöffnet.")
	}
	defer conn.Close()
	defer context.AfterFunc(ctx, func() { conn.Close() })()
	_, _ = io.Copy(io.Discard, conn)
	return nil
}

func hintFor(program string) string {
	if filepath.Base(program) == "ssh" {
		return tr(sshHint) + "\n"
	}
	return ""
}

func inTerminal(path string, args []string) int {
	conn, err := net.Dial("unix", path)
	if err != nil {
		return 1
	}
	defer conn.Close()
	cmd := exec.Command(args[0], args[1:]...)
	cmd.Stdin, cmd.Stdout, cmd.Stderr = os.Stdin, os.Stdout, os.Stderr
	if err := cmd.Start(); err != nil {
		return 1
	}
	go func() { // In Bastion getrennt: auch hier beenden
		_, _ = io.Copy(io.Discard, conn)
		_ = cmd.Process.Signal(syscall.SIGTERM)
	}()
	if err := cmd.Wait(); err != nil {
		var exit *exec.ExitError
		if errors.As(err, &exit) && exit.ExitCode() == 255 { // Fehler von ssh lesen können, bevor das Fenster zugeht
			_, _ = io.WriteString(os.Stdout, "\n"+hintFor(args[0])+tr("Eingabetaste zum Schließen "))
			_, _ = os.Stdin.Read(make([]byte, 1))
		}
	}
	return 0
}
