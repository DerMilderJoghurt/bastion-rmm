//go:build !windows

package main

import (
	"bufio"
	"encoding/json"
	"errors"
	"io"
	"os"
	"os/exec"
	"syscall"
)

// Auf Geräten mit Bastion-Agent und ohne eigene Installation öffnet der Browser dieses Programm mit „agent-link“. Es gibt
// den Link an den Agent und führt in der Sitzung des Benutzers aus, was der Agent von hier braucht: die Rückfrage, das
// Symbol, SSH und RDP. Der Agent selbst läuft als root und hat keinen Bildschirm.

type agentTask struct {
	Run  []string `json:"run"`
	Wait bool     `json:"wait"`
}

type agentAnswer struct {
	Code int `json:"code"`
}

func openWithAgent(link string) error {
	if _, err := parseLink(link); err != nil {
		return err
	}
	conn, err := dialSocket(agentSocket)
	if err != nil {
		return errors.New("Der Bastion-Agent auf diesem PC antwortet nicht.")
	}
	defer conn.Close()
	if _, err := io.WriteString(conn, link+"\n"); err != nil {
		return err
	}
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	lines := bufio.NewScanner(conn)
	for lines.Scan() {
		var task agentTask
		if json.Unmarshal(lines.Bytes(), &task) != nil || len(task.Run) == 0 {
			break
		}
		if json.NewEncoder(conn).Encode(agentAnswer{runTask(exe, task)}) != nil {
			break
		}
	}
	return nil // Was schiefging, steht in Bastion.
}

func runTask(exe string, task agentTask) int {
	switch task.Run[0] {
	case "ask", "tray", "direct":
	default:
		return 1
	}
	cmd := exec.Command(exe, task.Run...)
	cmd.SysProcAttr = &syscall.SysProcAttr{Setsid: true}
	if cmd.Start() != nil {
		return 1
	}
	if !task.Wait {
		_ = cmd.Process.Release()
		return 0
	}
	_ = cmd.Wait()
	return cmd.ProcessState.ExitCode()
}
