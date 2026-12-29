//go:build unix

package basics

import (
	"context"
	"encoding/json"
	"errors"
	"strings"
	"sync"
	"testing"
	"time"

	"bastion-agent/feature"
	"bastion-agent/unix/sys"
)

func TestSkriptEinesKiBefehls(t *testing.T) {
	const id = "0b6c1f0e-2f7e-4f0a-9d0b-6c5a4f1f2a11"
	run := func(text string, limit time.Duration) commandResult { return command(id, "bash", text, limit, nil) }
	if r := run("echo eins\r\necho zwei\necho drei >&2; exit 3", 10*time.Second); r.Output != "eins\nzwei" || r.Errors != "drei" || r.ExitCode == nil || *r.ExitCode != 3 || r.Problem != nil || r.Truncated {
		t.Errorf("%+v", r)
	}
	if r := run(`printf "[$BASTION_SCRIPT]"`, 10*time.Second); r.Output != "[]" {
		t.Error("das Skript sieht seinen eigenen Text:", r.Output)
	}
	start := time.Now()
	if r := run("echo erst; sleep 30 & sleep 30", time.Second); !r.TimedOut || r.ExitCode != nil || r.Output != "erst" || !strings.Contains(*r.Problem, "länger als 1 Sekunden") || time.Since(start) > 8*time.Second {
		t.Errorf("%+v", r)
	}
	if r := run("head -c 700000 /dev/zero | tr '\\0' x", 10*time.Second); len(r.Output) != commandOutput || !r.Truncated {
		t.Error(len(r.Output), r.Truncated)
	}
	if r := run(`printf 'a\000b'`, 10*time.Second); r.Output != "ab" {
		t.Errorf("%q", r.Output)
	}
	for _, args := range []sys.Args{{}, {"id": id}, {"id": "x; y", "script": "ls", "shell": "bash"}, {"id": id, "script": "ls", "shell": "cmd"}, {"id": id, "script": strings.Repeat("x", commandScript+1), "shell": "bash"}} {
		if runCommand(t.Context(), sys.Request{Args: args}).Ok {
			t.Error(args["id"], args["shell"])
		}
	}
}

// line ist eine Verbindung, die beim ersten Mal abreißt.
type line struct {
	feature.Host
	mu   sync.Mutex
	up   bool
	sent []string
}

func (l *line) Connected() bool { l.mu.Lock(); defer l.mu.Unlock(); return l.up }
func (l *line) Invoke(_ any, method string, args ...any) error {
	l.mu.Lock()
	defer l.mu.Unlock()
	if !l.up {
		return errors.New("getrennt")
	}
	data, _ := json.Marshal(args[0])
	l.sent = append(l.sent, method+" "+string(data))
	return nil
}

func TestAusgabeKommtNachDemVerbinden(t *testing.T) {
	box := &outbox{ready: make(chan struct{}, 1)}
	ctx, stop := context.WithTimeout(t.Context(), 5*time.Second)
	defer stop()
	box.add(commandResult{Id: "a"})
	l := &line{}
	box.send(ctx, l) // kehrt zurück, die Verbindung ist weg
	l.up = true
	go box.send(ctx, l)
	box.add(commandResult{Id: "b"})
	for ctx.Err() == nil {
		l.mu.Lock()
		n := len(l.sent)
		l.mu.Unlock()
		if n == 2 {
			break
		}
		time.Sleep(10 * time.Millisecond)
	}
	l.mu.Lock()
	defer l.mu.Unlock()
	if len(l.sent) != 2 || l.sent[0] != `ReportScript {"id":"a","exitCode":null,"output":"","errors":"","problem":null,"milliseconds":0,"timedOut":false,"truncated":false}` {
		t.Error(l.sent)
	}
}
