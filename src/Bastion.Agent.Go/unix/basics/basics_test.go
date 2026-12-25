//go:build unix

package basics

import (
	"context"
	"io"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/sys"
)

func TestHostsDatei(t *testing.T) {
	const text = "127.0.0.1 localhost\n127.0.1.1\talt.example.com alt # alt bleibt im Kommentar\n192.0.2.5 alt\n::1 alt\n127.0.1.1 altbau"
	if got := hostsFor(text, "alt", "neu"); got != "127.0.0.1 localhost\n127.0.1.1\tneu.example.com neu # alt bleibt im Kommentar\n192.0.2.5 alt\n::1 neu\n127.0.1.1 altbau" {
		t.Error(got)
	}
	if hostsFor(text, "", "neu") != text {
		t.Error("ohne alten Namen")
	}
	etc := t.TempDir()
	_ = os.Mkdir(etc+"/cloud", 0o755)
	_ = os.WriteFile(etc+"/hosts", []byte("127.0.1.1 alt\n"), 0o644)
	if notes := renameFiles(etc, "alt.example.com", "neu"); notes != "" || sys.File(etc+"/hosts") != "127.0.1.1 neu\n" || !strings.Contains(sys.File(etc+"/cloud/cloud.cfg.d/99-bastion-hostname.cfg"), "preserve_hostname: true") {
		t.Error(notes)
	}
}

func TestNamen(t *testing.T) {
	for name, good := range map[string]bool{"PC-01": true, "": false, "-a": false, "a-": false, "123": false, "büro": false, "a b": false, strings.Repeat("a", 63): true, strings.Repeat("a", 64): false} {
		if nameProblem(name) == "" != good {
			t.Error(name)
		}
	}
	for _, zone := range []string{"", "Europe/Berlin; id", strings.Repeat("a", 65), "Büro"} {
		if r := timeZone(t.Context(), sys.Request{Args: sys.Args{"timezone": zone}}); r.Message != "Ungültige Zeitzone." {
			t.Error(r)
		}
	}
}

func TestSkripte(t *testing.T) {
	run := func(text string, limit time.Duration) scriptResult {
		return runScript(context.Background(), script{Field: "f", Script: text}, limit)
	}
	if r := run("echo eins\r\necho zwei", 10*time.Second); r.Output != "eins\nzwei" || r.Error != nil || r.Field != "f" {
		t.Error(r)
	}
	if r := run(`printf "$BASTION_FIELD_SCRIPT"; env`, 10*time.Second); strings.Contains(r.Output, variable) {
		t.Error("Das Skript sieht sich selbst")
	}
	if r := run("echo da; echo kaputt >&2; exit 3", 10*time.Second); r.Output != "da" || sys.Val(r.Error) != "kaputt" {
		t.Error(r)
	}
	if r := run("exit 4", 10*time.Second); sys.Val(r.Error) != "Das Skript endete mit Code 4." {
		t.Error(r)
	}
	if r := run("sleep 30", time.Second); sys.Val(r.Error) != "Das Skript lief länger als 1 Sekunden und wurde beendet." {
		t.Error(sys.Val(r.Error))
	}
	if r := run(`head -c 300000 /dev/zero | tr '\0' x`, 10*time.Second); len(r.Output) != scriptOutput {
		t.Error(len(r.Output))
	}
}

// browser spielt den Kanal zum Browser nach.
type browser struct{ in, out chan string }

func (b browser) Receive(ctx context.Context) ([]byte, error) {
	select {
	case text, ok := <-b.in:
		if !ok {
			return nil, io.EOF
		}
		return []byte(text), nil
	case <-ctx.Done():
		return nil, ctx.Err()
	}
}
func (b browser) Send(byte, []byte) error           { return nil }
func (b browser) SendID(byte, uint32, []byte) error { return nil }
func (b browser) SendText(text string) error        { b.out <- "T" + text; return nil }
func (b browser) SendRaw(data []byte) error         { b.out <- "B" + string(data); return nil }

func TestKonsole(t *testing.T) {
	b := browser{make(chan string), make(chan string, 9)}
	old := pvesh
	defer func() { pvesh = old }()
	pvesh = filepath.Join(t.TempDir(), "pvesh")
	_ = console(t.Context(), nil, b, "pve:100")
	if got := <-b.out; got != `T{"error":"Ungültige VM oder kein Proxmox-Host."}` {
		t.Error(got)
	}
	server, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	port := server.Addr().(*net.TCPAddr).Port
	_ = os.WriteFile(pvesh, []byte("#!/bin/sh\n[ \"$2\" = /nodes/pve/qemu/100/vncproxy ] || { echo weg >&2; exit 2; }\necho '{\"port\":\""+strconv.Itoa(port)+"\",\"password\":\"geheim\",\"ticket\":\"t\"}'\n"), 0o755)
	_ = console(t.Context(), nil, b, "pve:101")
	if got := <-b.out; got != `T{"error":"weg"}` {
		t.Error(got)
	}
	_ = console(t.Context(), nil, b, "pve:100;id")
	if got := <-b.out; !strings.Contains(got, "Ungültige VM") {
		t.Error(got)
	}
	go func() {
		conn, err := server.Accept()
		if err != nil {
			return
		}
		defer conn.Close()
		_, _ = conn.Write([]byte("RFB 003.008\n"))
		_, _ = io.Copy(conn, conn)
	}()
	done := make(chan error, 1)
	go func() { done <- console(t.Context(), nil, b, "pve:100") }()
	if got := <-b.out; got != `T{"password":"geheim","vmid":"100"}` {
		t.Error(got)
	}
	if got := <-b.out; got != "BRFB 003.008\n" {
		t.Error(got)
	}
	b.in <- "hallo"
	if got := <-b.out; got != "Bhallo" {
		t.Error(got)
	}
	close(b.in)
	select {
	case <-done:
	case <-time.After(5 * time.Second):
		t.Error("endet nicht mit dem Browser")
	}
}
