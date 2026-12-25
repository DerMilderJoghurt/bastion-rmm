//go:build linux || darwin

package rustdesk

import (
	"context"
	"errors"
	"fmt"
	"regexp"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

// native ist RustDesk über seine Befehlszeile. Sie spricht mit dem laufenden Dienst und endet immer mit Code 0, deshalb zählt nur die Ausgabe.
type native struct{}

func (native) installed() bool { return sys.IsFile(executable) }

// ask startet RustDesk. Der Aufruf kommt nie ins Log, darunter kann das Passwort sein. Anders als über die Befehlszeile nimmt RustDesk es nicht an.
func ask(ctx context.Context, args ...string) string {
	_, out := sys.Command{File: executable, Args: args, Timeout: 30 * time.Second, StdoutOnly: true, Quiet: true, Env: map[string]string{"LC_ALL": "C"}, Dir: "/tmp"}.Run(ctx)
	return out
}

var (
	versionText = regexp.MustCompile(`^[0-9.]+$`)
	idText      = regexp.MustCompile(`^[A-Za-z0-9_-]{1,32}$`)
	// connectionWindow: Zu jeder Verbindung startet RustDesk am Gerät sein Verbindungsfenster (--cm, ohne Oberfläche --cm-no-ui) und beendet es mit
	// der letzten. Eine Abfrage dafür hat die Befehlszeile nicht.
	connectionWindow = regexp.MustCompile(`(?i)^(\S*/|)rustdesk\s+--cm(-no-ui)?(\s|$)`)
)

func (native) version(ctx context.Context) string {
	if v := sys.LastLine(ask(ctx, "--version")); versionText.MatchString(v) {
		return v
	}
	return ""
}

func (native) id(ctx context.Context) string {
	if id := sys.LastLine(ask(ctx, "--get-id")); idText.MatchString(id) {
		return id
	}
	return ""
}

func (native) option(ctx context.Context, key string) string {
	return strings.TrimSpace(ask(ctx, "--option", key))
}
func (native) setOption(ctx context.Context, key, value string) { ask(ctx, "--option", key, value) }
func (native) setPassword(ctx context.Context, password string) bool {
	return sys.LastLine(ask(ctx, "--password", password)) == "Done!"
}

func (native) inUse(ctx context.Context) (bool, error) {
	code, out := sys.Command{File: "/bin/ps", Args: []string{"-Aww", "-o", "args="}, Timeout: 30 * time.Second, StdoutOnly: true, Quiet: true}.Run(ctx)
	if code != 0 {
		return false, errors.New("Laufende Programme nicht lesbar.")
	}
	for _, line := range sys.Lines(out) {
		if connectionWindow.MatchString(strings.TrimSpace(line)) {
			return true, nil
		}
	}
	return false, nil
}

func checked(ctx context.Context, limit time.Duration, file string, args ...string) error {
	code, out := sys.Command{File: file, Args: args, Timeout: limit, Env: map[string]string{"LC_ALL": "C", "DEBIAN_FRONTEND": "noninteractive"}}.Run(ctx)
	if code == 0 {
		return nil
	}
	line := sys.LastLine(out)
	if line == "" {
		line = "keine Ausgabe"
	}
	return fmt.Errorf("%s meldet %d: %s", file[strings.LastIndexByte(file, '/')+1:], code, sys.Short(line, 300))
}

func sleep(ctx context.Context, d time.Duration) {
	select {
	case <-ctx.Done():
	case <-time.After(d):
	}
}
