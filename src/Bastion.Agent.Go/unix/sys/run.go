//go:build unix

// Package sys enthält, was alle Linux- und Mac-Teile des Go-Agents brauchen: Programme starten, Texte säubern,
// Lücken beim Auslesen merken und Aufträge anmelden. Es hängt an nichts anderem.
package sys

import (
	"bytes"
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"io"
	"os"
	"os/exec"
	"os/user"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"
	"unicode/utf8"
)

// Timeout ist die Ausgabe eines Programms, das nicht rechtzeitig fertig wurde.
const Timeout = "Zeitüberschreitung"

// Command beschreibt einen Programmaufruf. Nichts davon läuft über eine Shell.
type Command struct {
	File    string
	Args    []string
	Timeout time.Duration
	// Env ergänzt oder überschreibt Umgebungsvariablen. LC_ALL und LANG stehen ohne Angabe auf C.
	Env map[string]string
	// Stdin geht an die Standardeingabe, für Kennwörter statt über die Befehlszeile.
	Stdin string
	// StdoutOnly lässt die Fehlerausgabe weg.
	StdoutOnly bool
	// Output bekommt die Ausgabe unverändert statt des Ergebnisses, für alles, was zu groß für den Speicher ist.
	Output io.Writer
	// Quiet lässt den Aufruf aus dem ausführlichen Log weg, für alles, was alle paar Sekunden läuft.
	Quiet bool
	// Dir ist ohne Angabe /tmp.
	Dir string
	// As startet das Programm mit den Rechten dieses Kontos statt als root.
	As string
}

// Trace bekommt bei eingeschaltetem ausführlichem Log jedes gestartete Programm. Genannt werden nur der Name und ein
// erster Schalter: In den übrigen Angaben kann ein Kennwort stehen.
var Trace func(text string)

func trace(c Command) {
	if Trace == nil || c.Quiet {
		return
	}
	text := "starte " + c.File[strings.LastIndexByte(c.File, '/')+1:]
	if len(c.Args) > 0 {
		first := c.Args[0]
		if len(first) > 1 && len(first) < 24 && !strings.Contains(first, "=") && (first[0] == '-' || strings.Trim(first, "abcdefghijklmnopqrstuvwxyz") == "") {
			text += " " + first
		}
	}
	Trace(text)
}

// Rights sind Konto, Gruppen und Ordner eines Benutzers, für Programme, die nicht über Command laufen.
func Rights(name string) (*syscall.Credential, string, error) { return credential(name) }

// credential sind Konto und Gruppen für As.
func credential(name string) (*syscall.Credential, string, error) {
	u, err := user.Lookup(name)
	if err != nil {
		return nil, "", err
	}
	uid, errUid := strconv.ParseUint(u.Uid, 10, 32)
	gid, errGid := strconv.ParseUint(u.Gid, 10, 32)
	if err := errors.Join(errUid, errGid); err != nil {
		return nil, "", err
	}
	c := &syscall.Credential{Uid: uint32(uid), Gid: uint32(gid)}
	groups, _ := u.GroupIds()
	for _, g := range groups {
		if id, err := strconv.ParseUint(g, 10, 32); err == nil {
			c.Groups = append(c.Groups, uint32(id))
		}
	}
	return c, u.HomeDir, nil
}

func (c Command) build(ctx context.Context) *exec.Cmd {
	trace(c)
	cmd := exec.CommandContext(ctx, c.File, c.Args...)
	cmd.Dir = c.Dir
	if cmd.Dir == "" {
		cmd.Dir = "/tmp"
	}
	env := map[string]string{"LC_ALL": "C", "LANG": "C"}
	var rights *syscall.Credential
	if c.As != "" {
		found, home, err := credential(c.As)
		if err != nil {
			cmd.Err = err // sonst liefe es als root
		}
		rights, env["HOME"], env["USER"], env["LOGNAME"] = found, home, c.As, c.As
	}
	for k, v := range c.Env {
		env[k] = v
	}
	for _, line := range os.Environ() {
		if k, _, ok := strings.Cut(line, "="); ok {
			if _, own := env[k]; !own {
				cmd.Env = append(cmd.Env, line)
			}
		}
	}
	for k, v := range env {
		cmd.Env = append(cmd.Env, k+"="+v)
	}
	if c.Stdin != "" {
		cmd.Stdin = strings.NewReader(c.Stdin)
	}
	// Eigene Gruppe, damit bei einer Zeitüberschreitung auch die Unterprozesse enden.
	cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true, Credential: rights}
	cmd.Cancel = func() error { return syscall.Kill(-cmd.Process.Pid, syscall.SIGKILL) }
	// Ein Dienst, den ein Paket neu startet, kann die Ausgabe offen halten.
	cmd.WaitDelay = 5 * time.Second
	return cmd
}

// Run startet ein Programm und gibt Exit-Code und Ausgabe zurück. -1 heißt: nicht gestartet oder zu lange gebraucht.
func (c Command) Run(ctx context.Context) (int, string) {
	code, out, errs := c.Split(ctx)
	if code == -1 || !c.StdoutOnly {
		out += errs
	}
	return code, out
}

// Split ist wie Run, trennt aber Ausgabe und Fehlerausgabe. Bei -1 steht der Grund in der Fehlerausgabe.
func (c Command) Split(ctx context.Context) (code int, output, errorText string) {
	if c.Timeout > 0 {
		var cancel context.CancelFunc
		ctx, cancel = context.WithTimeout(ctx, c.Timeout)
		defer cancel()
	}
	var out, errs bytes.Buffer
	cmd := c.build(ctx)
	cmd.Stdout, cmd.Stderr = &out, &errs
	if c.Output != nil {
		cmd.Stdout = c.Output
	}
	err := cmd.Run()
	if ctx.Err() != nil {
		return -1, "", Timeout
	}
	code, failed := exitCode(cmd, err)
	if failed != nil {
		return -1, "", failed.Error()
	}
	return code, Clean(out.String()), Clean(errs.String())
}

// Stream startet ein Programm und reicht seine Ausgabe sofort an write weiter.
func (c Command) Stream(ctx context.Context, write func(string)) (int, string) {
	if c.Timeout > 0 {
		var cancel context.CancelFunc
		ctx, cancel = context.WithTimeout(ctx, c.Timeout)
		defer cancel()
	}
	all := NewOutput(24_000)
	pump := &pump{write: func(s string) { all.Add(s); write(s) }}
	cmd := c.build(ctx)
	cmd.Stdout, cmd.Stderr = pump, pump
	err := cmd.Run()
	pump.flush()
	if ctx.Err() != nil {
		return -1, Timeout
	}
	code, failed := exitCode(cmd, err)
	if failed != nil {
		return -1, failed.Error()
	}
	return code, all.String()
}

func exitCode(cmd *exec.Cmd, err error) (int, error) {
	var exit *exec.ExitError
	switch {
	case err == nil, errors.Is(err, exec.ErrWaitDelay):
		if cmd.ProcessState != nil {
			return signalCode(cmd.ProcessState), nil
		}
		return 0, nil
	case errors.As(err, &exit):
		return signalCode(exit.ProcessState), nil
	}
	return -1, err
}

// Durch ein Signal beendet zählt wie in der Shell als 128 plus Nummer.
func signalCode(state *os.ProcessState) int {
	if status, ok := state.Sys().(syscall.WaitStatus); ok && status.Signaled() {
		return 128 + int(status.Signal())
	}
	return state.ExitCode()
}

// Killed: beendet durch ein Signal, etwa beim Herunterfahren. Die Ausgabe ist womöglich nur halb da.
func Killed(code int) bool { return code > 128 || code < 0 }

// pump setzt Zeichen wieder zusammen, die zwischen zwei Stücken geteilt wurden.
type pump struct {
	write func(string)
	rest  []byte
}

func (p *pump) Write(b []byte) (int, error) {
	data := append(p.rest, b...)
	cut := len(data)
	for i := 1; i <= 3 && i <= len(data); i++ {
		if c := data[len(data)-i]; utf8.RuneStart(c) {
			if c >= 0x80 && !utf8.FullRune(data[len(data)-i:]) {
				cut = len(data) - i
			}
			break
		}
	}
	if cut > 0 {
		p.write(Clean(string(data[:cut])))
	}
	p.rest = append([]byte(nil), data[cut:]...)
	return len(b), nil
}

func (p *pump) flush() {
	if len(p.rest) > 0 {
		p.write(Clean(string(p.rest)))
		p.rest = nil
	}
}

// Run ist die Kurzform für die meisten Aufrufe: Ausgabe und Fehlerausgabe zusammen.
func Run(ctx context.Context, timeout time.Duration, file string, args ...string) (int, string) {
	return Command{File: file, Args: args, Timeout: timeout}.Run(ctx)
}

// Stdout ist wie Run, aber ohne Fehlerausgabe.
func Stdout(ctx context.Context, timeout time.Duration, file string, args ...string) (int, string) {
	return Command{File: file, Args: args, Timeout: timeout, StdoutOnly: true}.Run(ctx)
}

// Read liest mit einem Programm Angaben aus und merkt eine Lücke, wenn es sie geben müsste. Gibt es das Programm nicht,
// fehlt auch nichts.
func Read(ctx context.Context, timeout time.Duration, file string, args ...string) string {
	if !Which(file) {
		return ""
	}
	code, out := Stdout(ctx, timeout, file, args...)
	if code != 0 {
		Note(ctx)
		if code < 0 {
			return ""
		}
	}
	return out
}

// Which sagt, ob es das Programm gibt, mit ganzem Pfad oder im PATH.
func Which(file string) bool {
	_, err := exec.LookPath(file)
	return err == nil
}

// First ist der erste vorhandene Pfad, sonst leer.
func First(paths ...string) string {
	for _, p := range paths {
		if Exists(p) {
			return p
		}
	}
	return ""
}

func Exists(path string) bool { _, err := os.Stat(path); return err == nil }

func IsDir(path string) bool { info, err := os.Stat(path); return err == nil && info.IsDir() }

func IsFile(path string) bool { info, err := os.Stat(path); return err == nil && !info.IsDir() }

// File liest eine Textdatei, höchstens 16 MB. Fehlt sie oder ist sie nicht lesbar, ist das Ergebnis leer.
func File(path string) string {
	f, err := os.Open(path)
	if err != nil {
		return ""
	}
	defer f.Close()
	data, err := io.ReadAll(io.LimitReader(f, 16<<20))
	if err != nil && len(data) == 0 {
		return ""
	}
	return Clean(string(data))
}

// DataDir ist der Ordner des Agents für Daten, die einen Neustart überdauern, gewählt wie im Kern.
var DataDir = sync.OnceValue(func() string {
	if dir := os.Getenv("BASTION_DATA_DIR"); dir != "" {
		return dir
	}
	exe, err := os.Executable()
	if err != nil {
		return "/var/lib/bastion-agent"
	}
	if real, err := filepath.EvalSymlinks(exe); err == nil {
		exe = real
	}
	return filepath.Join(filepath.Dir(exe), "data")
})

// Save schreibt v als JSON neben die Datei und tauscht sie dann aus, damit nach einem Absturz keine halbe daliegt.
func Save(path string, v any) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o700); err != nil {
		return err
	}
	if err := os.WriteFile(path+".neu", []byte(JSON(v)), 0o600); err != nil {
		return err
	}
	return os.Rename(path+".neu", path)
}

// Load liest JSON aus einer Datei; false, wenn sie fehlt oder unlesbar ist.
func Load(path string, v any) bool {
	data, err := os.ReadFile(path)
	return err == nil && Unmarshal(data, v) == nil
}

// NewId ist die kurze Nummer eines Auftrags.
func NewId() string {
	var b [6]byte
	_, _ = rand.Read(b[:])
	return hex.EncodeToString(b[:])
}
