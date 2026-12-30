package main

import (
	"context"
	"io"
	"net"
	"os/exec"
	"strings"
)

// Gespeicherter Zugang für Remotedesktop (ab 1.24.0). Das Kennwort steht nur im Speicher dieses Programms und nie in einer Befehlszeile.

// account: „DOMÄNE\Benutzer“, bei einem Konto des Geräts selbst nur der Benutzer.
func (c Config) account() string {
	if c.Domain == "" || strings.ContainsAny(c.User, `\@`) {
		return c.User
	}
	return c.Domain + `\` + c.User
}

// hasLogin: Der Server hat einen Zugang mitgeschickt.
func (c Config) hasLogin() bool { return c.Mode == "rdp" && c.User != "" && c.Password != "" }

// freeRDPArgs startet FreeRDP mit Benutzer und Ziel, das Kennwort liest es von der Standardeingabe.
func freeRDPArgs(c Config, addr *net.TCPAddr) []string {
	return []string{"/v:" + addr.String(), "/u:" + c.account(), "/from-stdin", "/cert:tofu", "/dynamic-resolution", "+clipboard"}
}

func runFreeRDP(ctx context.Context, path string, c Config, addr *net.TCPAddr) error {
	cmd := exec.CommandContext(ctx, path, freeRDPArgs(c, addr)...)
	in, err := cmd.StdinPipe()
	if err != nil {
		return err
	}
	if err := cmd.Start(); err != nil {
		return err
	}
	_, _ = io.WriteString(in, c.Password+"\n")
	_ = in.Close()
	_ = cmd.Wait()
	return nil
}
