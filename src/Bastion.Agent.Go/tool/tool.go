// Package tool ruft Programme auf und liest Dateien und Texte so, dass nichts davon den Server oder die Datenbank stört.
package tool

import (
	"bufio"
	"bytes"
	"context"
	"errors"
	"math"
	"os"
	"os/exec"
	"regexp"
	"strconv"
	"strings"
	"syscall"
	"time"
	"unicode/utf8"
)

// cleanText entfernt Zeichen, die PostgreSQL ablehnt (Nullzeichen) oder die Anzeige stören, und ersetzt ungültiges UTF-8.
func Clean(s string) string {
	if !utf8.ValidString(s) {
		s = strings.ToValidUTF8(s, "\uFFFD")
	}
	return strings.Map(func(r rune) rune {
		if r < ' ' && r != '\n' && r != '\t' && r != '\r' || r == 0x7f {
			return -1
		}
		return r
	}, s)
}

// clip kürzt auf höchstens n UTF-16-Zeichen, so wie der Server zählt, ohne ein Zeichen zu zerteilen.
func Clip(s string, n int) string {
	count := 0
	for i, r := range s {
		size := 1
		if r > 0xFFFF {
			size = 2
		}
		if count+size > n {
			return s[:i]
		}
		count += size
	}
	return s
}

func ReadText(path string) string {
	data, err := os.ReadFile(path)
	if err != nil {
		return ""
	}
	return strings.TrimSpace(Clean(string(data)))
}

func ReadLines(path string) []string {
	text := ReadText(path)
	if text == "" {
		return nil
	}
	return strings.Split(text, "\n")
}

func Exists(path string) bool { _, err := os.Stat(path); return err == nil }

func IsDir(path string) bool { info, err := os.Stat(path); return err == nil && info.IsDir() }

func IsExecutable(path string) bool {
	info, err := os.Stat(path)
	return err == nil && info.Mode().IsRegular() && info.Mode()&0o111 != 0
}

// number liest eine Zahl am Anfang, sonst 0.
func Number(s string) int64 {
	s = strings.TrimSpace(s)
	end := 0
	for end < len(s) && (s[end] >= '0' && s[end] <= '9' || end == 0 && s[0] == '-') {
		end++
	}
	n, _ := strconv.ParseInt(s[:end], 10, 64)
	return n
}

// Int ist Number für Angaben, die in 32 Bit passen müssen: Prozessnummern, Ports, Anzahlen. Größere wären abgeschnitten eine ganz andere Zahl,
// auf Geräten mit 32 Bit schon in Go und überall sonst im Kern. Darum gelten sie als 0.
func Int(s string) int {
	n := Number(s)
	if n < math.MinInt32 || n > math.MaxInt32 {
		return 0
	}
	return int(n)
}

func Ptr[T any](v T) *T { return &v }

// optional macht aus einem leeren Text „keine Angabe“.
func Optional(s string) *string {
	s = strings.TrimSpace(Clean(s))
	if s == "" {
		return nil
	}
	return &s
}

func Value(s *string) string {
	if s == nil {
		return ""
	}
	return *s
}

func FirstOf(values ...string) string {
	for _, v := range values {
		if v = strings.TrimSpace(v); v != "" {
			return v
		}
	}
	return ""
}

// ---- Programme aufrufen ----

// Trace bekommt jeden Aufruf mit, das Log hängt sich hier ein.
var Trace = func(format string, args ...any) {}

// toolPath ergänzt die üblichen Ordner: Dienste starten auf vielen Systemen mit einem sehr kurzen PATH.
const toolPath = "/sbin:/bin:/usr/sbin:/usr/bin:/usr/local/sbin:/usr/local/bin:/opt/sbin:/opt/bin:/usr/syno/sbin:/usr/syno/bin"

func init() {
	have := map[string]bool{}
	var list []string
	for _, dir := range strings.Split(os.Getenv("PATH")+":"+toolPath, ":") {
		if dir != "" && !have[dir] {
			have[dir] = true
			list = append(list, dir)
		}
	}
	os.Setenv("PATH", strings.Join(list, ":"))
}

func Has(name string) bool { _, err := exec.LookPath(name); return err == nil }

const maxToolOutput = 8 << 20

type limited struct {
	bytes.Buffer
	cut bool
}

func (l *limited) Write(p []byte) (int, error) {
	if room := maxToolOutput - l.Len(); room < len(p) {
		l.cut = true
		l.Buffer.Write(p[:max(room, 0)])
		return len(p), nil
	}
	return l.Buffer.Write(p)
}

// output ruft ein Programm ohne Shell auf und liefert dessen Ausgabe. Ein Fehlercode ist ein Fehler, die Ausgabe kommt trotzdem.
func Output(limit time.Duration, name string, args ...string) (string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), limit)
	defer cancel()
	return OutputContext(ctx, name, args...)
}

func OutputContext(ctx context.Context, name string, args ...string) (string, error) {
	cmd := exec.CommandContext(ctx, name, args...)
	cmd.Env = append(os.Environ(), "LC_ALL=C", "LANG=C")
	cmd.Dir = "/"
	cmd.WaitDelay = 2 * time.Second
	// Eigene Prozessgruppe, damit beim Abbruch auch Kindprozesse enden.
	cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true}
	cmd.Cancel = func() error { return syscall.Kill(-cmd.Process.Pid, syscall.SIGKILL) }
	var out, failed limited
	cmd.Stdout, cmd.Stderr = &out, &failed
	begun := time.Now()
	err := cmd.Run()
	Trace("%s %s, %d ms, %d Bytes, %v", name, strings.Join(args, " "), time.Since(begun).Milliseconds(), out.Len(), err)
	if ctx.Err() == context.DeadlineExceeded {
		return Clean(out.String()), errors.New(name + " antwortet nicht rechtzeitig")
	}
	if err != nil {
		if text := LastLine(Clean(failed.String())); text != "" {
			err = errors.New(Clip(text, 300))
		}
	}
	return Clean(out.String()), err
}

func OutputLines(limit time.Duration, name string, args ...string) []string {
	text, _ := Output(limit, name, args...)
	return SplitLines(text)
}

func SplitLines(text string) []string {
	var list []string
	s := bufio.NewScanner(strings.NewReader(text))
	s.Buffer(nil, 1<<20)
	for s.Scan() {
		if strings.TrimSpace(s.Text()) != "" {
			list = append(list, s.Text())
		}
	}
	return list
}

func LastLine(text string) string {
	lines := SplitLines(text)
	if len(lines) == 0 {
		return ""
	}
	return strings.TrimSpace(lines[len(lines)-1])
}

// ---- Versionen ----

var versionShape = regexp.MustCompile(`^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.\-+]+)?$`)

func ValidVersion(v string) bool { return versionShape.MatchString(v) }

// compareVersions rechnet wie UpdateSignature.CompareVersions im .NET-Agent: eine Vorabversion liegt vor der fertigen.
func CompareVersions(a, b string) int {
	split := func(v string) (core [3]int64, pre string) {
		v, _, _ = strings.Cut(v, "+")
		v, pre, _ = strings.Cut(v, "-")
		for i, part := range strings.SplitN(v, ".", 3) {
			core[i] = Number(part)
		}
		return
	}
	ca, pa := split(a)
	cb, pb := split(b)
	for i := range ca {
		if ca[i] != cb[i] {
			if ca[i] < cb[i] {
				return -1
			}
			return 1
		}
	}
	switch {
	case pa == pb:
		return 0
	case pa == "":
		return 1
	case pb == "":
		return -1
	}
	return strings.Compare(pa, pb)
}
