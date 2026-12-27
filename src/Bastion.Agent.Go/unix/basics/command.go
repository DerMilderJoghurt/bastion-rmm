//go:build unix

package basics

import (
	"context"
	"fmt"
	"os/exec"
	"regexp"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// Skripte der KI-Befehle (script.run, ab 0.93.0). Der Auftrag ist sofort beantwortet, die Ausgabe folgt über ReportScript, notfalls erst nach
// dem nächsten Verbinden. Der Text eines Skripts steht nie im Log.

const (
	commandVariable = "BASTION_SCRIPT"
	commandScript   = 30_000
	commandOutput   = 100_000
	commandErrors   = 20_000
	commandWaiting  = 200
	commandSeconds  = 60
	commandMost     = 3600
)

// commandResult ist der Ausgang eines Skripts (ScriptResultDto).
type commandResult struct {
	Id           string  `json:"id"`
	ExitCode     *int    `json:"exitCode"`
	Output       string  `json:"output"`
	Errors       string  `json:"errors"`
	Problem      *string `json:"problem"`
	Milliseconds int64   `json:"milliseconds"`
	TimedOut     bool    `json:"timedOut"`
	Truncated    bool    `json:"truncated"`
}

var (
	commandId = regexp.MustCompile(`^[0-9a-fA-F-]{32,36}$`)
	parallel  = make(chan struct{}, 4)
	commands  = &outbox{ready: make(chan struct{}, 1)}
)

func runCommand(_ context.Context, r sys.Request) sys.Result {
	id, text := r.Args["id"], r.Args["script"]
	switch {
	case !commandId.MatchString(id) || text == "":
		return sys.Fail("Der Auftrag ist unvollständig.")
	case len([]rune(text)) > commandScript:
		return sys.Fail("Das Skript ist zu lang.")
	case r.Args["shell"] != "bash":
		return sys.Fail("Dieses Skript passt nicht zum Betriebssystem des Geräts.")
	}
	seconds, err := strconv.Atoi(r.Args["limit"])
	if err != nil {
		seconds = commandSeconds
	}
	limit := time.Duration(min(max(seconds, 1), commandMost)) * time.Second
	go func() {
		parallel <- struct{}{}
		result := command(id, text, limit)
		<-parallel
		how := ""
		if result.Problem != nil {
			how = *result.Problem
		} else {
			how = fmt.Sprintf("Code %d", *result.ExitCode)
		}
		logs.Info("Skripte", "Skript %s: %s nach %.1f s", id, how, float64(result.Milliseconds)/1000)
		commands.add(result)
	}()
	return sys.Result{Ok: true, Message: "Das Skript läuft.", Output: sys.Ptr("job:" + id)}
}

// command führt ein Skript als root aus. Sein Text kommt über eine Umgebungsvariable, die das Skript selbst nicht mehr sieht.
func command(id, text string, limit time.Duration) (result commandResult) {
	start := time.Now()
	result.Id = id
	output, errs := &head{max: commandOutput}, &head{max: commandErrors}
	defer func() {
		result.Milliseconds = time.Since(start).Milliseconds()
		result.Output, result.Errors = output.String(), errs.String()
		result.Truncated = output.cut() || errs.cut()
	}()
	ctx, stop := context.WithTimeout(context.Background(), limit)
	defer stop()
	shell := "/bin/sh"
	if sys.IsFile("/bin/bash") {
		shell = "/bin/bash"
	}
	cmd := exec.CommandContext(ctx, shell, "-c", `s=$`+commandVariable+`; unset `+commandVariable+`; eval "$s"`)
	cmd.Dir = "/"
	cmd.Env = append(cmd.Environ(),
		// Der Dienst startet mit einem kurzen Suchpfad, auf dem Mac ohne Homebrew.
		"PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/opt/homebrew/bin",
		commandVariable+"="+strings.ReplaceAll(strings.ReplaceAll(sys.Clean(text), "\r\n", "\n"), "\r", "\n"))
	cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true}
	cmd.Cancel = func() error { return syscall.Kill(-cmd.Process.Pid, syscall.SIGKILL) }
	// Lässt ein Skript etwas im Hintergrund laufen, hält das die Ausgabe offen.
	cmd.WaitDelay = 2 * time.Second
	cmd.Stdout, cmd.Stderr = output, errs
	err := cmd.Run()
	if ctx.Err() == context.DeadlineExceeded {
		result.TimedOut = true
		result.Problem = sys.Ptr(fmt.Sprintf("Das Skript lief länger als %.0f Sekunden und wurde beendet.", limit.Seconds()))
		return result
	}
	if cmd.ProcessState == nil {
		result.Problem = sys.Ptr(err.Error())
		return result
	}
	code := cmd.ProcessState.ExitCode()
	if status, ok := cmd.ProcessState.Sys().(syscall.WaitStatus); ok && status.Signaled() {
		code = 128 + int(status.Signal())
	}
	result.ExitCode = &code
	return result
}

// outbox hält fertige Ergebnisse, bis der Server sie angenommen hat.
type outbox struct {
	mu    sync.Mutex
	list  []commandResult
	ready chan struct{}
}

func (o *outbox) add(r commandResult) {
	o.mu.Lock()
	o.list = append(o.list, r)
	if len(o.list) > commandWaiting {
		o.list = o.list[1:]
	}
	o.mu.Unlock()
	o.wake()
}

func (o *outbox) wake() {
	select {
	case o.ready <- struct{}{}:
	default:
	}
}

func (o *outbox) first() (commandResult, bool) {
	o.mu.Lock()
	defer o.mu.Unlock()
	if len(o.list) == 0 {
		return commandResult{}, false
	}
	return o.list[0], true
}

func (o *outbox) drop(id string) {
	o.mu.Lock()
	defer o.mu.Unlock()
	if len(o.list) > 0 && o.list[0].Id == id {
		o.list = o.list[1:]
	}
}

// send meldet alles, was fertig ist, solange diese Verbindung steht.
func (o *outbox) send(ctx context.Context, h feature.Host) {
	for {
		for r, ok := o.first(); ok; r, ok = o.first() {
			if err := h.Invoke(nil, "ReportScript", r); err != nil {
				if !h.Connected() || ctx.Err() != nil {
					return
				}
				logs.Warn("Skripte", "Ausgabe des Skripts %s nicht angenommen: %v", r.Id, err)
			}
			o.drop(r.Id)
		}
		select {
		case <-ctx.Done():
			return
		case <-o.ready:
		}
	}
}
