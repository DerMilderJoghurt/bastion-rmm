package main

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"testing"
	"time"

	"bastion-agent/feature"
)

func reasons(c *config) (list []string) {
	for _, file := range c.guardEventFiles() {
		list = append(list, readJSON[guardEvent](file).Reason)
	}
	return
}

func TestWatch(t *testing.T) {
	now := time.Now()
	boot := now.Add(-24 * time.Hour)
	starts, g := 0, guardFor(&place{kind: "synology"})
	works := func() bool { starts++; return true }
	fails := func() bool { starts++; return false }
	crash := func(c *config) { _ = os.WriteFile(c.pidFile(), []byte("999999999"), 0o600) }

	t.Run("beendet", func(t *testing.T) {
		c := &config{dir: t.TempDir()}
		starts = 0
		c.guardEnded("qpkg_service → sh")
		watch(c, g, now.Add(5*time.Second), boot, works) // startet vielleicht gerade neu
		if starts != 0 {
			t.Fatal("zu früh gestartet")
		}
		watch(c, g, now.Add(time.Minute), boot, works)
		files := c.guardEventFiles()
		if starts != 1 || len(files) != 1 {
			t.Fatal(starts, files)
		}
		if e := readJSON[guardEvent](files[0]); e.Reason != guardStopped || *e.Detail != "qpkg_service → sh" || e.Since == nil {
			t.Errorf("%+v", e)
		}
	})
	t.Run("abgestürzt", func(t *testing.T) {
		c := &config{dir: t.TempDir()}
		starts = 0
		_ = writeJSON(c.guardFile("ended.json"), guardEnd{Utc: boot.Add(-time.Hour)})
		crash(c)
		_ = os.WriteFile(c.guardFile("crash.txt"), []byte("panic: kaputt\n\ngoroutine 1"), 0o600)
		watch(c, g, now.Add(time.Hour), boot, fails)
		if starts != 1 || len(reasons(c)) != 0 {
			t.Fatal("ein gescheiterter Start zählt nicht als Eingriff", starts, reasons(c))
		}
		watch(c, g, now.Add(time.Hour+time.Minute), boot, works)
		if starts != 1 {
			t.Fatal("ohne Pause erneut versucht")
		}
		watch(c, g, now.Add(time.Hour+3*time.Minute), boot, works)
		if starts != 2 || !slices.Equal(reasons(c), []string{guardCrashed}) {
			t.Fatal(starts, reasons(c))
		}
		if e := readJSON[guardEvent](c.guardEventFiles()[0]); e.Detail == nil || *e.Detail != "panic: kaputt" {
			t.Errorf("%+v", e)
		}
	})
	t.Run("nach dem Einschalten nicht gestartet", func(t *testing.T) {
		c := &config{dir: t.TempDir()}
		starts = 0
		crash(c) // von vor dem Einschalten
		fresh := now.Add(time.Hour)
		watch(c, g, fresh.Add(2*time.Minute), fresh, works)
		if starts != 0 {
			t.Fatal("zu früh gestartet")
		}
		watch(c, g, fresh.Add(5*time.Minute), fresh, works)
		if starts != 1 || !slices.Equal(reasons(c), []string{guardBoot}) {
			t.Fatal(starts, reasons(c))
		}
	})
	t.Run("QNAP: der Zeitplan ist der gewöhnliche Start", func(t *testing.T) {
		c := &config{dir: t.TempDir()}
		starts = 0
		watch(c, guardFor(&place{kind: "qnap"}), now, now.Add(-time.Minute), works)
		if starts != 1 || len(reasons(c)) != 0 {
			t.Fatal(starts, reasons(c))
		}
	})
	t.Run("pausiert, Deinstallation, Home Assistant", func(t *testing.T) {
		starts = 0
		c := &config{dir: t.TempDir()}
		c.guardEnded("")
		_ = writeJSON(c.guardFile("pause.json"), guardPause{By: "test"})
		watch(c, g, now.Add(time.Hour), boot, works)
		os.Remove(c.guardFile("pause.json"))
		_ = os.WriteFile(c.path(uninstallMark), nil, 0o600)
		watch(c, g, now.Add(time.Hour), boot, works)
		os.Remove(c.path(uninstallMark))
		watch(c, guardFor(&place{kind: "homeassistant"}), now.Add(time.Hour), boot, works)
		if starts != 0 {
			t.Fatal(starts)
		}
	})
}

func TestGuardPause(t *testing.T) {
	c := &config{dir: t.TempDir()}
	a := newAgent(c)
	run := func(minutes string) feature.Result {
		return pauseAction(context.Background(), a, feature.Request{RequestedBy: "Test", Args: map[string]string{"minutes": minutes}})
	}
	if run("60"); c.guardPaused() == nil || time.Until(*c.guardPaused().Until) > time.Hour {
		t.Error("eine Stunde", c.guardPaused())
	}
	if run(""); c.guardPaused() == nil || c.guardPaused().Until != nil {
		t.Error("bis auf Weiteres", c.guardPaused())
	}
	if run("0"); c.guardPaused() != nil {
		t.Error("fortgesetzt")
	}
	past := time.Now().Add(-time.Minute)
	if _ = writeJSON(c.guardFile("pause.json"), guardPause{Until: &past}); c.guardPaused() != nil {
		t.Error("abgelaufen")
	}
	if r := run("-5"); r.Ok {
		t.Error("ungültige Dauer angenommen")
	}
}

func TestGuardBegin(t *testing.T) {
	c := &config{dir: t.TempDir()}
	c.guardBegin()
	if len(reasons(c)) != 0 {
		t.Error("erster Start", reasons(c))
	}
	_ = os.WriteFile(c.pidFile(), []byte("999999999"), 0o600)
	c.guardBegin()
	if !slices.Equal(reasons(c), []string{guardCrashed}) {
		t.Error(reasons(c))
	}
	// Nach einem Neustart in demselben Prozess ist es die eigene Nummer.
	writePid(c)
	c.guardBegin()
	if len(reasons(c)) != 1 {
		t.Error(reasons(c))
	}
	for range guardEvents + 5 {
		c.guardNote(guardHung, nil, "")
	}
	if len(c.guardEventFiles()) != guardEvents {
		t.Error(len(c.guardEventFiles()))
	}
}

func TestHangLimit(t *testing.T) {
	now := time.Now()
	for count, want := range map[int]time.Duration{0: 10 * time.Minute, 1: 20 * time.Minute, 3: 80 * time.Minute, 30: 4 * time.Hour} {
		if got := hangLimit(make([]time.Time, count)); got != want {
			t.Error(count, got, want)
		}
	}
	c := &config{dir: t.TempDir()}
	_ = writeJSON(c.guardFile("hangs.json"), []time.Time{now.Add(-25 * time.Hour), now.Add(-time.Hour), now.Add(time.Hour)})
	if len(readHangs(c)) != 1 {
		t.Error(readHangs(c))
	}
}

// Das Skript startet das Programm nur, wenn kein Agent läuft.
func TestGuardScript(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "it's hier")
	_ = os.MkdirAll(dir, 0o755)
	p := &place{program: filepath.Join(dir, programName), data: dir}
	mark := filepath.Join(dir, "gerufen")
	_ = os.WriteFile(p.program, []byte("#!/bin/sh\necho \"$1\" >> \"$BASTION_DATA_DIR/gerufen\"\n"), 0o755)
	run := func() string {
		cmd := exec.Command("sh", "-s")
		cmd.Stdin = strings.NewReader(guardText(p))
		if text, err := cmd.CombinedOutput(); err != nil {
			t.Fatal(err, string(text))
		}
		data, _ := os.ReadFile(mark)
		os.Remove(mark)
		return string(data)
	}
	if got := run(); got != "watch\n" {
		t.Errorf("ohne Agent: %q", got)
	}
	_ = os.WriteFile(filepath.Join(dir, "agent.pid"), []byte(strconv.Itoa(os.Getppid())), 0o600)
	if got := run(); got != "watch\n" {
		t.Errorf("fremder Prozess mit derselben Nummer: %q", got)
	}
	// Als Agent dient eine Kopie dieses Testprogramms. Eine Kopie von sleep endet sofort, wo sich ein Programm alle Befehle teilt (BusyBox, Ubuntu 26.04).
	self, err := os.Executable()
	if err != nil {
		t.Skip()
	}
	data, _ := os.ReadFile(self)
	fake := filepath.Join(t.TempDir(), programName)
	_ = os.WriteFile(fake, data, 0o755)
	cmd := exec.Command(fake, "-test.run=^TestGuardSleeper$")
	cmd.Env = append(os.Environ(), "BASTION_TEST_SLEEPER=1")
	if cmd.Start() != nil {
		t.Skip()
	}
	defer func() { _ = cmd.Process.Kill(); _ = cmd.Wait() }()
	time.Sleep(200 * time.Millisecond)
	_ = os.WriteFile(filepath.Join(dir, "agent.pid"), []byte(strconv.Itoa(cmd.Process.Pid)), 0o600)
	if got := run(); got != "" {
		t.Errorf("Agent läuft: %q", got)
	}
}

// TestGuardSleeper ist kein Test, sondern der Prozess, den TestGuardScript für den Agent hält.
func TestGuardSleeper(t *testing.T) {
	if os.Getenv("BASTION_TEST_SLEEPER") == "" {
		t.Skip()
	}
	time.Sleep(30 * time.Second)
}

func TestCallers(t *testing.T) {
	if text := callers(); text == "" || strings.Contains(text, "/") {
		t.Errorf("%q", text)
	}
}
