package main

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"slices"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/creack/pty"

	"bastion-agent/feature"
	"bastion-agent/tool"
)

// Remote-Shell in einem echten Terminal, Aufbau der Nachrichten siehe RemoteShellProtocol in RemoteChannelProtocol.cs.
const (
	shellInput   = 0x60
	shellRestart = 0x61
	shellResize  = 0x62
	shellStdout  = 0x70
	shellExited  = 0x72
	shellInfo    = 0x73
)

// shellMark steht in der Umgebung jeder Shell, damit die Installation weiß, dass sie darin läuft.
const shellMark = "BASTION_SHELL"

type terminal struct {
	cmd  *exec.Cmd
	file *os.File
	once sync.Once
}

func (t *terminal) close() {
	t.once.Do(func() {
		_ = syscall.Kill(-t.cmd.Process.Pid, syscall.SIGHUP)
		t.file.Close()
		go func() {
			time.Sleep(2 * time.Second)
			_ = syscall.Kill(-t.cmd.Process.Pid, syscall.SIGKILL)
		}()
	})
}

func shellFor(option string) (path, name string) {
	if option != "sh" {
		if path, err := exec.LookPath("bash"); err == nil {
			return path, "bash"
		}
	}
	return "/bin/sh", "sh"
}

func shellChannel(ctx context.Context, _ feature.Host, c feature.Channel, option string) error {
	ctx, stop := context.WithCancel(ctx)
	defer stop()
	size := &pty.Winsize{Cols: 120, Rows: 30}
	resize := func(m []byte) bool {
		if m[0] != shellResize || len(m) < 5 {
			return false
		}
		size.Cols = min(max(binary.LittleEndian.Uint16(m[1:]), 10), 500)
		size.Rows = min(max(binary.LittleEndian.Uint16(m[3:]), 5), 300)
		return true
	}
	// Der Browser nennt zuerst die Größe, damit die Shell gleich passend startet.
	first, err := c.Receive(ctx)
	if err != nil {
		return err
	}
	resize(first)
	path, name := shellFor(option)
	host, _ := os.Hostname()
	var current *terminal
	var mu sync.Mutex
	start := func() error {
		t, err := startShell(path, name, size)
		if err != nil {
			_ = c.Send(shellInfo, []byte("Fehler: "+err.Error()))
			return err
		}
		mu.Lock()
		current = t
		mu.Unlock()
		_ = c.Send(shellInfo, []byte(fmt.Sprintf("%s als %s auf %s.", name, userName(), host)))
		go func() {
			buffer := make([]byte, 16*1024)
			for {
				n, err := t.file.Read(buffer)
				if n > 0 && c.Send(shellStdout, buffer[:n]) != nil {
					break
				}
				if err != nil {
					break
				}
			}
			code := exitCode(t.cmd.Wait())
			mu.Lock()
			ours := current == t
			mu.Unlock()
			if ours { // sonst absichtlich neu gestartet
				_ = c.Send(shellExited, binary.LittleEndian.AppendUint32(nil, uint32(code)))
			}
		}()
		return nil
	}
	if err := start(); err != nil {
		return err
	}
	defer func() { current.close() }()
	if first[0] == shellInput {
		_, _ = current.file.Write(first[1:])
	}
	for {
		m, err := c.Receive(ctx)
		if err != nil {
			return err
		}
		switch m[0] {
		case shellInput:
			_, _ = current.file.Write(m[1:]) // scheitert nur, wenn die Shell gerade endet
		case shellResize:
			if resize(m) {
				_ = pty.Setsize(current.file, size)
			}
		case shellRestart:
			old := current
			_ = c.Send(shellStdout, []byte("\r\n\x1b[36m— Shell neu gestartet —\x1b[0m\r\n"))
			if err := start(); err != nil {
				return err
			}
			old.close()
		}
	}
}

func startShell(path, name string, size *pty.Winsize) (*terminal, error) {
	cmd := exec.Command(path)
	// Mit dem Strich davor liest die Shell ihre Einstellungen wie bei einer Anmeldung.
	cmd.Args = []string{"-" + name}
	home := "/root"
	if !tool.IsDir(home) {
		home = "/"
	}
	cmd.Dir = home
	cmd.Env = shellEnvironment(os.Environ(), home, path)
	file, err := pty.StartWithSize(cmd, size)
	if err != nil {
		return nil, fmt.Errorf("die Shell startet nicht: %w", err)
	}
	return &terminal{cmd: cmd, file: file}, nil
}

// shellEnvironment gibt weder das Token noch andere Einstellungen des Agents weiter.
func shellEnvironment(environment []string, home, shell string) []string {
	var list []string
	language := false
	for _, e := range environment {
		name, value, _ := strings.Cut(e, "=")
		language = language || value != "" && (name == "LANG" || name == "LC_ALL" || name == "LC_CTYPE")
		if strings.HasPrefix(name, "BASTION_") || name == "HOME" || name == "TERM" || name == "SHELL" || name == "USER" || name == "LOGNAME" {
			continue
		}
		list = append(list, e)
	}
	// Dienste ohne systemd erben keine Sprache; die Bash zerlegt dann Umlaute.
	if !language && slices.ContainsFunc([]string{"/usr/lib/locale/C.utf8", "/usr/lib/locale/C.UTF-8", "/usr/share/locale/C.UTF-8"}, tool.Exists) {
		list = append(list, "LANG=C.UTF-8")
	}
	return append(list, "HOME="+home, "TERM=xterm-256color", "SHELL="+shell, "USER="+userName(), "LOGNAME="+userName(), shellMark+"=1")
}

func userName() string { id := strconv.Itoa(os.Getuid()); return tool.FirstOf(userNames()[id], id) }

func exitCode(err error) int {
	var exit *exec.ExitError
	switch {
	case err == nil:
		return 0
	case errors.As(err, &exit):
		return exit.ExitCode()
	}
	return -1
}
