//go:build !darwin

package screen

import (
	"context"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"time"

	"bastion-agent/unix/window"
)

func somebody(context.Context) bool { return true }

// child ist der Helfer als Kindprozess. Er sucht sich den sichtbaren Bildschirm selbst.
type child struct {
	net.Conn
	cmd  *exec.Cmd
	done chan struct{}
}

func (c *child) restart() bool { return c.cmd.ProcessState.ExitCode() == restartCode }
func (c *child) kill()         { _ = c.cmd.Process.Kill() }
func (c *child) wait(limit time.Duration) bool {
	select {
	case <-c.done:
		return true
	case <-time.After(limit):
		return false
	}
}

// launchHelper: Unter Linux ist eine Named Pipe von .NET ein Socket im Ordner für temporäre Dateien. Verbinden kann sich nur, wer darin
// schreiben darf, also root, und am anderen Ende muss der eben gestartete Prozess sitzen.
func launchHelper(ctx context.Context) (helper, error) {
	program := Program()
	if program == "" {
		return nil, errMissing
	}
	name := pipeName()
	path := filepath.Join(os.TempDir(), "CoreFxPipe_"+name)
	door, err := net.ListenUnix("unix", &net.UnixAddr{Name: path, Net: "unix"})
	if err != nil {
		return nil, err
	}
	defer door.Close()
	if err := os.Chmod(path, 0o600); err != nil {
		return nil, err
	}
	cmd := exec.Command(program, "remote-helper", "--pipe", name)
	cmd.Dir, cmd.Stdout, cmd.Stderr = "/", os.Stderr, os.Stderr
	if err := cmd.Start(); err != nil {
		return nil, err
	}
	c := &child{cmd: cmd, done: make(chan struct{})}
	go func() { _ = cmd.Wait(); close(c.done); door.Close() }()
	defer context.AfterFunc(ctx, func() { door.Close() })()
	_ = door.SetDeadline(time.Now().Add(20 * time.Second))
	for {
		conn, err := door.AcceptUnix()
		if err != nil {
			c.kill()
			return nil, errSilent
		}
		if uid, pid, err := window.PeerOf(conn); err == nil && uid == uint32(os.Geteuid()) && pid == cmd.Process.Pid {
			c.Conn = conn
			return c, nil
		}
		conn.Close()
	}
}
