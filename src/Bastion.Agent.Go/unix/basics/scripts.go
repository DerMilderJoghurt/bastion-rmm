//go:build unix

package basics

import (
	"context"
	"fmt"
	"io"
	"os/exec"
	"strings"
	"sync"
	"syscall"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

type (
	// script füllt ein eigenes Feld (FieldScriptDto).
	script struct {
		Field  string `json:"field"`
		Script string `json:"script"`
	}
	scriptResult struct {
		Field        string  `json:"field"`
		Output       string  `json:"output"`
		Error        *string `json:"error"`
		Milliseconds int     `json:"milliseconds"`
	}
)

const (
	variable     = "BASTION_FIELD_SCRIPT"
	scriptLimit  = 30 * time.Second
	scriptOutput = 10_000
	scriptErrors = 4000
)

var oneScript sync.Mutex

// runScripts führt die Skripte nacheinander aus. Ihr Text steht nie im Log.
func runScripts(ctx context.Context, scripts []script) []scriptResult {
	oneScript.Lock()
	defer oneScript.Unlock()
	results, failed := []scriptResult{}, 0
	for _, s := range scripts {
		result := runScript(ctx, s, scriptLimit)
		if result.Error != nil {
			failed++
		}
		results = append(results, result)
	}
	logs.Debug("Skripte", "%d Skripte für eigene Felder gelaufen, %d mit Fehler", len(results), failed)
	return results
}

// runScript führt ein Skript als root aus. Sein Text kommt über eine Umgebungsvariable, die das Skript selbst nicht mehr sieht.
func runScript(ctx context.Context, s script, limit time.Duration) (result scriptResult) {
	start := time.Now()
	result.Field = s.Field
	defer func() { result.Milliseconds = int(time.Since(start).Milliseconds()) }()
	ctx, stop := context.WithTimeout(ctx, limit)
	defer stop()
	cmd := exec.CommandContext(ctx, "/bin/sh", "-c", `s=$`+variable+`; unset `+variable+`; eval "$s"`)
	cmd.Dir = "/"
	cmd.Env = append(cmd.Environ(),
		// Der Dienst startet mit einem kurzen Suchpfad, auf dem Mac ohne Homebrew.
		"PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/opt/homebrew/bin",
		variable+"="+strings.ReplaceAll(strings.ReplaceAll(s.Script, "\r\n", "\n"), "\r", "\n"))
	cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true}
	cmd.Cancel = func() error { return syscall.Kill(-cmd.Process.Pid, syscall.SIGKILL) }
	// Anders als beim .NET-Agent wartet das Ende nicht auf Unterprozesse, die ein Skript zurücklässt.
	cmd.WaitDelay = 2 * time.Second
	output, errs := &head{max: scriptOutput}, &head{max: scriptErrors}
	cmd.Stdout, cmd.Stderr = output, errs
	err := cmd.Run()
	if ctx.Err() == context.DeadlineExceeded {
		result.Error = sys.Ptr(fmt.Sprintf("Das Skript lief länger als %.0f Sekunden und wurde beendet.", limit.Seconds()))
		return result
	}
	result.Output = output.String()
	if cmd.ProcessState == nil {
		result.Error = sys.Ptr(err.Error())
		return result
	}
	if code := cmd.ProcessState.ExitCode(); code != 0 {
		if status, ok := cmd.ProcessState.Sys().(syscall.WaitStatus); ok && status.Signaled() {
			code = 128 + int(status.Signal())
		}
		result.Error = sys.Ptr(fmt.Sprintf("Das Skript endete mit Code %d.", code))
		if lines := sys.Lines(errs.String()); len(lines) > 0 {
			result.Error = sys.Ptr(sys.Short(strings.TrimSpace(lines[0]), 500))
		}
	}
	return result
}

// head merkt sich nur den Anfang. Sonst füllte ein Skript in einer Schleife den Speicher.
type head struct {
	text []byte
	max  int
	lost bool
}

var _ io.Writer = (*head)(nil)

func (h *head) Write(b []byte) (int, error) {
	// Ein Zeichen kann bis zu vier Bytes haben, gekürzt wird erst am Ende.
	if room := h.max*4 - len(h.text); room > 0 {
		h.text = append(h.text, b[:min(room, len(b))]...)
		h.lost = h.lost || len(b) > room
	} else if len(b) > 0 {
		h.lost = true
	}
	return len(b), nil
}

func (h *head) String() string {
	text := []rune(sys.Clean(string(h.text)))
	return strings.TrimSpace(string(text[:min(len(text), h.max)]))
}

// cut sagt, ob es mehr gab, als String zurückgibt.
func (h *head) cut() bool { return h.lost || len([]rune(string(h.text))) > h.max }
