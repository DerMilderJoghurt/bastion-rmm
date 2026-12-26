package main

import (
	"fmt"
	"os"
	"os/exec"
	"os/signal"
	"strconv"
	"strings"
	"syscall"
	"time"

	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Viele kleine Systeme starten Dienste nur, sehen aber nicht nach ihnen. Dort übernimmt das der Agent selbst: „start“ legt einen
// Aufseher in den Hintergrund, der den Agent nach einem Absturz neu startet.

const superviseFile = "supervisor.pid"

func supervisor(c *config) int {
	data, err := os.ReadFile(c.path(superviseFile))
	if err != nil {
		return 0
	}
	pid, _ := strconv.Atoi(strings.TrimSpace(string(data)))
	if pid > 1 && pid != os.Getpid() && isAgentProcess(pid) {
		return pid
	}
	return 0
}

func startCommand(c *config) int {
	if supervisor(c) != 0 {
		fmt.Println("Der Bastion Agent läuft schon.")
		return 0
	}
	if err := detached(c, c.program(), "supervise"); err != nil {
		fmt.Fprintln(os.Stderr, "Der Bastion Agent startet nicht:", err)
		return 1
	}
	for range 50 {
		time.Sleep(200 * time.Millisecond)
		if otherInstance(c) != 0 {
			fmt.Println("Der Bastion Agent läuft.")
			return 0
		}
	}
	fmt.Fprintln(os.Stderr, "Der Bastion Agent startet nicht. Näheres steht im Log.")
	return 1
}

func stopCommand(c *config) int {
	if otherInstance(c) != 0 {
		// Wer den Agent beendet, wüsste sonst niemand: Auf einem NAS tut es auch das System selbst.
		by := callers()
		c.openLog(true)
		logs.Info("Agent", "Der Agent wird beendet, der Aufruf kam über %s", tool.FirstOf(by, "das System"))
		c.guardEnded(by)
	}
	stopProcess(supervisor(c), 20*time.Second)
	stopProcess(otherInstance(c), 10*time.Second)
	fmt.Println("Der Bastion Agent ist beendet.")
	if placeKind() != "homeassistant" && c.guardPaused() == nil && !tool.Exists(c.path(uninstallMark)) {
		fmt.Println("In spätestens fünf Minuten startet ihn der Wächter wieder. Soll er aus bleiben, pausiere den Wächter vorher in Bastion.")
	}
	return 0
}

func statusCommand(c *config) int {
	if pid := otherInstance(c); pid != 0 {
		fmt.Printf("Der Bastion Agent %s läuft (Prozess %d).\n", version, pid)
		return 0
	}
	fmt.Println("Der Bastion Agent läuft nicht.")
	return 3
}

func superviseCommand(c *config) int {
	leaveGroup()
	if supervisor(c) != 0 {
		return 0
	}
	if err := writeFile(c.path(superviseFile), []byte(strconv.Itoa(os.Getpid())), 0o644); err != nil {
		return 1
	}
	defer os.Remove(c.path(superviseFile))
	signals := make(chan os.Signal, 4)
	signal.Notify(signals, syscall.SIGTERM, syscall.SIGINT)
	signal.Notify(make(chan os.Signal, 1), syscall.SIGHUP)
	pause := 5 * time.Second
	for {
		begun := time.Now()
		cmd := exec.Command(c.program(), "run")
		cmd.Dir = "/"
		if logs.Visible() {
			cmd.Stderr = os.Stderr
		}
		// Eigene Gruppe, damit ein Strg+C oder das Ende der Sitzung nur den Aufseher erreicht.
		cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true}
		ended := make(chan struct{})
		if err := cmd.Start(); err != nil {
			close(ended)
		} else {
			go func() { _ = cmd.Wait(); close(ended) }()
		}
		select {
		case <-ended:
		case <-signals:
			if cmd.Process != nil {
				_ = cmd.Process.Signal(syscall.SIGTERM)
				select {
				case <-ended:
				case <-time.After(15 * time.Second):
					_ = cmd.Process.Kill()
				}
			}
			return 0
		}
		if time.Since(begun) > 10*time.Minute {
			pause = 5 * time.Second
		}
		select {
		case <-time.After(pause):
		case <-signals:
			return 0
		}
		pause = min(pause*2, time.Minute)
	}
}
