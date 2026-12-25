//go:build linux || darwin

package main

import (
	"net"
	"os"
	"path/filepath"
	"testing"
	"time"

	"bastion-agent/tool"
	"bastion-agent/unix/screen"
)

func TestKeepsOnlyTheDotnetAgent(t *testing.T) {
	saved := ownProgram
	defer func() { ownProgram = saved }()
	dir := t.TempDir()
	ownProgram = filepath.Join(dir, "bastion-agent")

	self, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	keepOld(self) // ein Go-Programm, also ein gewöhnliches Update
	if tool.Exists(oldAgent()) {
		t.Fatal("ein Go-Agent wurde als alter Agent aufgehoben")
	}
	if oldVersion() != "" {
		t.Fatal("ohne alten Agent darf es keine Version geben")
	}

	previous := filepath.Join(dir, "bastion-agent-previous")
	if err := os.WriteFile(previous, []byte("#!/bin/sh\necho 0.84.0\n"), 0o755); err != nil {
		t.Fatal(err)
	}
	keepOld(previous)
	if err := os.Remove(previous); err != nil {
		t.Fatal(err)
	}
	if got := oldVersion(); got != "0.84.0" {
		t.Fatalf("Version des alten Agents: %q", got)
	}
	if got := screen.Program(); got != oldAgent() {
		t.Fatalf("Bildschirmteil: %q", got)
	}
	if screen.Fits("0.83.9") || screen.Fits("") || !screen.Fits("0.90.0") {
		t.Fatal("falsche Grenze für den Bildschirmteil")
	}
}

func TestReportsReadyOnce(t *testing.T) {
	path := filepath.Join(t.TempDir(), "n")
	socket, err := net.ListenUnixgram("unixgram", &net.UnixAddr{Name: path, Net: "unixgram"})
	if err != nil {
		t.Skip(err)
	}
	defer socket.Close()
	t.Setenv("NOTIFY_SOCKET", path)
	reportReady()
	_ = socket.SetReadDeadline(time.Now().Add(5 * time.Second))
	buffer := make([]byte, 64)
	n, err := socket.Read(buffer)
	if err != nil || string(buffer[:n]) != "READY=1" {
		t.Fatalf("%q, %v", buffer[:n], err)
	}
	if _, set := os.LookupEnv("NOTIFY_SOCKET"); set {
		t.Fatal("die Adresse darf nicht an gestartete Programme gehen")
	}
}
