//go:build unix

package discovery

import (
	"context"
	"io"
	"regexp"
	"slices"
	"strings"
	"sync"
	"time"
	"unicode/utf8"

	"golang.org/x/crypto/ssh"

	"bastion-agent/unix/sys"
)

// sshTerminal bedient die Eingabezeile eines Geräts wie ein Mensch: Befehl schreiben, warten, bis die Eingabezeile wiederkommt, bei
// „-- More --“ weiterblättern. Der .NET-Agent macht es in Discovery/SshTerminal.cs genauso.
type sshTerminal struct {
	sync.Mutex
	session  *ssh.Session
	in       io.Writer
	text     []byte
	last     time.Time
	received bool
	max      int
	cut      bool
	closed   bool
	// prompt ist die Eingabezeile ohne ihr letztes Zeichen, denn das wechselt mit der Betriebsart (Switch>, Switch#).
	prompt string
}

const (
	terminalColumns = 511
	terminalRows    = 1000
	terminalOpen    = 20 * time.Second
	terminalSettle  = 700 * time.Millisecond
	terminalShort   = 120 * time.Millisecond
	terminalTick    = 40 * time.Millisecond
)

var (
	terminalEscapes  = regexp.MustCompile(`\x1b(\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1b]*(\x07|\x1b\\)|[()][A-Za-z0-9]|[=>78A-Zc])`)
	terminalPrompt   = regexp.MustCompile(`^\s*\S.{0,120}?[>#$%\]]\s?$`)
	terminalPager    = regexp.MustCompile(`(?i)(-+\s*\(?more\)?\s*-+|<-+\s*more\s*-+>|--\s*more\s*--.*|press any key to continue.*|press .{1,20} to continue.*|\(q\)uit.*|more: <space>.*|---- more ----)\s*$`)
	terminalUser     = regexp.MustCompile(`(?i)(user ?name|user|login|account)\s*:\s*$`)
	terminalPassword = regexp.MustCompile(`(?i)password\s*:\s*$`)
)

func newSshTerminal(client *ssh.Client) (*sshTerminal, error) {
	session, err := client.NewSession()
	if err != nil {
		return nil, err
	}
	t := &sshTerminal{session: session, max: 256 << 10, last: time.Now()}
	if t.in, err = session.StdinPipe(); err == nil {
		session.Stdout, session.Stderr = t, t
		if err = session.RequestPty("vt100", terminalRows, terminalColumns, ssh.TerminalModes{}); err == nil {
			err = session.Shell()
		}
	}
	if err != nil {
		session.Close()
		return nil, err
	}
	go func() {
		session.Wait()
		t.Lock()
		t.closed = true
		t.Unlock()
	}()
	return t, nil
}

func (t *sshTerminal) close() { t.session.Close() }

func (t *sshTerminal) isClosed() bool {
	t.Lock()
	defer t.Unlock()
	return t.closed
}

func (t *sshTerminal) Write(p []byte) (int, error) {
	t.Lock()
	defer t.Unlock()
	t.text = append(t.text, p...)
	// Was zu viel ist, fällt hinter dem Höchstwert weg. Das Ende bleibt, dort steht die Eingabezeile.
	if len(t.text) > t.max+8192 {
		t.text = slices.Delete(t.text, t.max, len(t.text)-4096)
		t.cut = true
	}
	t.received, t.last = true, time.Now()
	return len(p), nil
}

func (t *sshTerminal) now() (text string, quiet time.Duration) {
	t.Lock()
	defer t.Unlock()
	return cleanTerminal(string(t.text)), time.Since(t.last)
}

func (t *sshTerminal) send(text string) {
	io.WriteString(t.in, text)
	t.Lock()
	t.last = time.Now()
	t.Unlock()
}

func lastLine(text string) string { return text[strings.LastIndexByte(text, '\n')+1:] }

// cleanTerminal nimmt Steuerzeichen heraus. Ein Wagenrücklauf ohne neue Zeile überschreibt, was in der Zeile
// steht, so löschen Geräte ihr „-- More --“. Die Leerzeichen dahinter fallen weg.
func cleanTerminal(raw string) string {
	if !utf8.ValidString(raw) {
		raw = strings.ToValidUTF8(raw, "\uFFFD")
	}
	text := strings.NewReplacer("\x00", "", "\r\r\n", "\n", "\r\n", "\n").Replace(terminalEscapes.ReplaceAllString(raw, ""))
	if !strings.ContainsAny(text, "\r\b") {
		return text
	}
	lines := strings.Split(text, "\n")
	for i, line := range lines {
		if !strings.ContainsAny(line, "\r\b") {
			continue
		}
		var shown []rune
		at := 0
		for _, c := range line {
			switch {
			case c == '\r':
				at = 0
			case c == '\b':
				at = max(0, at-1)
			case at < len(shown):
				shown[at] = c
				at++
			default:
				shown = append(shown, c)
				at++
			}
		}
		lines[i] = strings.TrimRight(string(shown), " ")
	}
	return strings.Join(lines, "\n")
}

// open wartet die erste Eingabezeile ab und liefert, was das Gerät von selbst geschrieben hat. Manche Geräte fragen dabei noch einmal nach
// Benutzer und Kennwort.
func (t *sshTerminal) open(ctx context.Context, access *sshAccess) string {
	ctx, stop := context.WithTimeout(ctx, terminalOpen)
	defer stop()
	asked, woken := 0, false
	for ctx.Err() == nil && !t.isClosed() {
		time.Sleep(terminalTick)
		text, quiet := t.now()
		if quiet < terminalSettle {
			continue
		}
		line := lastLine(text)
		switch {
		case terminalPager.MatchString(line):
			t.send(" ")
		case asked < 4 && terminalPassword.MatchString(line):
			asked++
			t.send(access.Password + "\r")
		case asked < 4 && terminalUser.MatchString(line):
			asked++
			t.send(access.User + "\r")
		case terminalPrompt.MatchString(line):
			line = strings.TrimRight(line, " \t")
			t.prompt = strings.TrimSpace(line[:len(line)-1])
			return text
		case !woken && quiet > 3*time.Second:
			woken = true
			t.send("\r")
		}
	}
	text, _ := t.now()
	return text
}

func (t *sshTerminal) atPrompt(line string) bool {
	return terminalPrompt.MatchString(line) && (t.prompt == "" || strings.HasPrefix(strings.TrimSpace(line), t.prompt))
}

func (t *sshTerminal) run(ctx context.Context, command string, most int) sshResult {
	t.Lock()
	t.text, t.received, t.max, t.cut = nil, false, most, false
	t.Unlock()
	if t.isClosed() {
		return sshResult{Error: sys.Ptr(sshDropped)}
	}
	t.send(command + "\r")
	var failure *string
wait:
	for {
		select {
		case <-ctx.Done():
			// Strg+C, damit der nächste Befehl nicht in der Ausgabe dieses landet.
			t.send("\x03")
			time.Sleep(terminalSettle)
			failure = sys.Ptr(sshTooSlow)
			break wait
		case <-time.After(terminalTick):
		}
		if t.isClosed() {
			failure = sys.Ptr(sshDropped)
			break
		}
		line, quiet, received := t.tail()
		if quiet < terminalShort || !received {
			continue
		}
		if terminalPager.MatchString(line) {
			t.dropLine()
			t.send(" ")
			continue
		}
		if t.atPrompt(line) && (t.prompt != "" || quiet >= terminalSettle) {
			break
		}
	}
	text, _ := t.now()
	lines := strings.Split(text, "\n")
	// Oben steht noch einmal der Befehl, unten die Eingabezeile.
	if strings.Contains(lines[0], strings.TrimSpace(command)) {
		lines = lines[1:]
	}
	if n := len(lines); n > 0 && t.atPrompt(lines[n-1]) {
		lines = lines[:n-1]
	}
	lines = slices.DeleteFunc(lines, func(l string) bool { return len(strings.TrimSpace(l)) < 80 && terminalPager.MatchString(l) })
	t.Lock()
	defer t.Unlock()
	return sshResult{Output: strings.Join(lines, "\n"), Error: failure, Truncated: t.cut}
}

// tail ist die letzte Zeile, ohne bei jedem Blick die ganze Ausgabe aufzubereiten.
func (t *sshTerminal) tail() (line string, quiet time.Duration, received bool) {
	t.Lock()
	defer t.Unlock()
	return lastLine(cleanTerminal(string(t.text[max(0, len(t.text)-2048):]))), time.Since(t.last), t.received
}

// dropLine nimmt „-- More --“ aus der Ausgabe. Manche Geräte löschen es selbst, andere schreiben dahinter weiter.
func (t *sshTerminal) dropLine() {
	t.Lock()
	defer t.Unlock()
	t.text = t.text[:strings.LastIndexByte(string(t.text), '\n')+1]
}
