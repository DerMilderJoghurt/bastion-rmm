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
// dem nächsten Verbinden. Der Text eines Skripts steht nie im Log. Skripte aus der Bibliothek (ab 0.106.0) bringen dazu ihre Angaben mit, siehe library.go.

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
	Program      string  `json:"program,omitempty"`
	// Variables fehlt, wenn niemand danach gefragt hat oder das Skript nicht dazu kam (ab 0.108.0).
	Variables []scriptVariable `json:"variables,omitzero"`
}

var (
	commandId = regexp.MustCompile(`^[0-9a-fA-F-]{32,36}$`)
	parallel  = make(chan struct{}, 4)
	commands  = &outbox{ready: make(chan struct{}, 1)}
)

func runCommand(_ context.Context, r sys.Request) sys.Result {
	id, text, shell, longest := r.Args["id"], r.Args["script"], r.Args["shell"], commandScript
	setup, err := parseSetup(r.Args["setup"])
	if setup != nil {
		longest = libraryScript
	}
	switch {
	case err != nil:
		return sys.Fail(err.Error())
	case !commandId.MatchString(id) || text == "":
		return sys.Fail("Der Auftrag ist unvollständig.")
	case len([]rune(text)) > longest:
		return sys.Fail("Das Skript ist zu lang.")
	case shell != "bash" && (shell != "powershell" || setup == nil || setup.Edition != "7"):
		return sys.Fail("Dieses Skript passt nicht zum Betriebssystem des Geräts.")
	}
	seconds, err := strconv.Atoi(r.Args["limit"])
	if err != nil {
		seconds = commandSeconds
	}
	limit := time.Duration(min(max(seconds, 1), commandMost)) * time.Second
	go func() {
		parallel <- struct{}{}
		result := command(id, shell, text, limit, setup)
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

// command führt ein Skript als root aus, mit setup.User als angemeldeter Benutzer. Sein Text kommt über Umgebungsvariablen, die das Skript selbst nicht mehr sieht.
func command(id, shell, text string, limit time.Duration, setup *scriptSetup) (result commandResult) {
	start := time.Now()
	result.Id = id
	output, errs := &catcher{head: &head{max: commandOutput}}, &head{max: commandErrors}
	mark := ""
	defer func() {
		if mark != "" {
			result.Variables = output.take(setup, mark)
		}
		result.Milliseconds = time.Since(start).Milliseconds()
		result.Output, result.Errors = setup.mask(output.String()), setup.mask(errs.String())
		result.Truncated = output.cut() || errs.cut()
	}()
	ctx, stop := context.WithTimeout(context.Background(), limit)
	defer stop()
	parts, names := split(strings.ReplaceAll(strings.ReplaceAll(sys.Clean(text), "\r\n", "\n"), "\r", "\n")), []string{}
	added := []string{}
	for n, part := range parts {
		name := commandVariable
		if n > 0 {
			name += "_" + strconv.Itoa(n)
		}
		names = append(names, name)
		added = append(added, name+"="+part)
	}
	var args []string
	if shell == "powershell" {
		if setup.Bits == 32 {
			result.Problem = sys.Ptr("Diese PowerShell gibt es nur unter Windows. Stell das Skript auf PowerShell 7 in 64 Bit um.")
			return result
		}
		if result.Program = findPwsh(); result.Program == "" {
			result.Problem = sys.Ptr("PowerShell 7 ist auf diesem Gerät nicht installiert. Installiere sie dort (Paket „powershell“) und starte das Skript noch einmal.")
			return result
		}
		args = []string{"-NoLogo", "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand", startPowerShell(setup.wants())}
		added = append(added, "BASTION_VALUES="+setup.encoded())
		if setup.wants() {
			mark = newMark()
			added = append(added, "BASTION_RETURN="+sys.JSON(map[string]any{"mark": mark, "all": setup.All, "names": setup.Return}))
		}
	} else {
		if result.Program = "/bin/sh"; sys.IsFile("/bin/bash") {
			result.Program = "/bin/bash"
		}
		args = []string{"-c", "s=${" + strings.Join(names, "}${") + "}; unset " + strings.Join(names, " ") + `; eval "$s"`}
		added = append(added, setup.variables()...)
		if setup.wants() && result.Program == "/bin/bash" {
			mark = newMark()
			args[1] = "__bastion_s=${" + strings.Join(names, "}${") + "}; __bastion_h=$BASTION_HEAD; unset BASTION_HEAD " + strings.Join(names, " ") + `; eval "$__bastion_h"; eval "$__bastion_s"; __bastion_e=$?; __bastion_return; exit $__bastion_e`
			added = append(added, "BASTION_HEAD="+strings.ReplaceAll(returnShell, "\r\n", "\n"), "BASTION_MARK="+mark, "BASTION_NAMES="+strings.Join(setup.names(), " "), "BASTION_ALL="+map[bool]string{true: "1"}[setup.All])
		}
	}
	cmd := exec.CommandContext(ctx, result.Program, args...)
	cmd.Dir = "/"
	// Der Dienst startet mit einem kurzen Suchpfad, auf dem Mac ohne Homebrew.
	cmd.Env = append(cmd.Environ(), "PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/opt/homebrew/bin")
	var rights *syscall.Credential
	if setup != nil && setup.User {
		var env []string
		var err error
		if rights, env, err = userRights(ctx); err != nil {
			result.Problem = sys.Ptr(err.Error())
			return result
		}
		// Die Umgebung des Dienstes geht den Benutzer nichts an.
		cmd.Env = env
	}
	cmd.Env = append(cmd.Env, added...)
	cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true, Credential: rights}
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
