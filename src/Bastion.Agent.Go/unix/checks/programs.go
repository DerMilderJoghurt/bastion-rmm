//go:build unix

package checks

import (
	"bufio"
	"compress/gzip"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"slices"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"golang.org/x/sys/unix"

	"bastion-agent/logs"
)

// Ein Sensor, den dieser Agent nicht oder nur in einer älteren Fassung kennt, kommt als kleines Programm nach. Es läuft neben dem Agent, bekommt seine
// Aufträge über die Standardeingabe und antwortet über die Standardausgabe, je Zeile ein JSON. So stehen Kennwörter weder in der Befehlszeile noch in
// einer Datei, und ein Absturz trifft nur den Sensor.

// Program ist das Programm eines Sensors für ein System.
type Program struct {
	File   string // SHA-256 der gepackten Datei
	Bytes  int64
	Sha256 string // SHA-256 des Programms
	Size   int64
}

const (
	programApi  = 1
	maxProgram  = 64 << 20
	spare       = 8 << 20         // so viel Platz bleibt mindestens frei
	leastMemory = 48 << 20        // darunter käme ein kleines Gerät ins Straucheln
	idle        = 2 * time.Minute // so lange wartet das Programm auf die nächste Messung
	grace       = 4 * time.Second
)

var platform = runtime.GOOS + "-" + runtime.GOARCH

type order struct {
	N        int               `json:"n"`
	Seconds  float64           `json:"seconds"`
	Settings map[string]string `json:"settings"`
}

type answer struct {
	N       int                `json:"n"`
	Message string             `json:"message"`
	Values  map[string]float64 `json:"values"`
	Status  Status             `json:"status"`
	Detail  string             `json:"detail,omitempty"`
}

type hello struct {
	Api int    `json:"api"`
	Id  string `json:"id"`
}

// Serve ist die andere Seite: das Programm eines Sensors. Es endet, sobald der Agent seine Eingabe schließt.
func Serve(id string, check bool, in io.Reader, out io.Writer) error {
	run := builtIn[id]
	if run == nil {
		return errors.New("unbekannter Sensor " + id)
	}
	var mu sync.Mutex
	write := json.NewEncoder(out)
	if err := write.Encode(hello{programApi, id}); err != nil || check {
		return err
	}
	read := json.NewDecoder(in)
	for {
		var o order
		if err := read.Decode(&o); err != nil {
			if err == io.EOF {
				return nil
			}
			return err
		}
		go func() {
			ctx, stop := context.WithTimeout(context.Background(), time.Duration(o.Seconds*float64(time.Second)))
			defer stop()
			r := guarded(ctx, run, o.Settings)
			mu.Lock()
			defer mu.Unlock()
			if write.Encode(answer{o.N, r.Message, finite(r.Values), r.Status, r.Detail}) != nil {
				os.Exit(1)
			}
		}()
	}
}

func guarded(ctx context.Context, run measure, in input) (r Reading) {
	defer func() {
		if e := recover(); e != nil {
			r = unknown(fmt.Sprintf("Die Messung ist fehlgeschlagen: %v", e))
		}
	}()
	return run(ctx, in)
}

// process startet das Programm bei Bedarf und lässt es zwischen Messungen kurz weiterlaufen, damit ein Live-Check nicht jede Sekunde ein neues startet.
type process struct {
	id, path string
	mu       sync.Mutex
	n        int
	waiting  map[int]chan Reading
	cmd      *exec.Cmd
	stdin    io.WriteCloser
	rest     *time.Timer
}

func (p *process) measure(ctx context.Context, in input) Reading {
	reply := make(chan Reading, 1)
	n, cmd, err := p.ask(ctx, in, reply)
	if err != nil {
		return unknown("Der Sensor startet nicht: " + because(err))
	}
	defer p.forget(n)
	select {
	case r := <-reply:
		return r
	case <-ctx.Done():
	}
	// Das Programm kennt dieselbe Frist. Antwortet es auch danach nicht, hängt es.
	select {
	case r := <-reply:
		return r
	case <-time.After(grace):
		_ = cmd.Process.Kill()
		return unknown("Der Sensor antwortet nicht")
	}
}

func (p *process) ask(ctx context.Context, in input, reply chan Reading) (int, *exec.Cmd, error) {
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.cmd == nil {
		if err := p.start(); err != nil {
			return 0, nil, err
		}
	}
	if p.rest != nil {
		p.rest.Stop()
	}
	seconds := 60.0
	if end, ok := ctx.Deadline(); ok {
		seconds = max(0.1, time.Until(end).Seconds())
	}
	p.n++
	line, _ := json.Marshal(order{p.n, seconds, in})
	p.waiting[p.n] = reply
	if _, err := p.stdin.Write(append(line, '\n')); err != nil {
		delete(p.waiting, p.n)
		return 0, nil, err
	}
	return p.n, p.cmd, nil
}

func (p *process) forget(n int) {
	p.mu.Lock()
	defer p.mu.Unlock()
	delete(p.waiting, n)
	if len(p.waiting) == 0 && p.cmd != nil {
		cmd := p.cmd
		p.rest = time.AfterFunc(idle, func() {
			p.mu.Lock()
			defer p.mu.Unlock()
			if p.cmd == cmd && len(p.waiting) == 0 {
				p.close()
			}
		})
	}
}

// close beendet das Programm, der nächste Auftrag startet ein neues.
func (p *process) close() {
	if p.cmd == nil {
		return
	}
	cmd := p.cmd
	_ = p.stdin.Close()
	p.cmd, p.stdin = nil, nil
	time.AfterFunc(grace, func() { _ = cmd.Process.Kill() })
}

func (p *process) stop() {
	p.mu.Lock()
	defer p.mu.Unlock()
	p.close()
}

func (p *process) start() error {
	cmd := command(p.path, p.id)
	stdin, err := cmd.StdinPipe()
	if err != nil {
		return err
	}
	stdout, err := cmd.StdoutPipe()
	if err != nil {
		return err
	}
	last := &tail{}
	cmd.Stderr = last
	if err := launch(cmd); err != nil {
		return err
	}
	waiting := map[int]chan Reading{}
	p.cmd, p.stdin, p.waiting = cmd, stdin, waiting
	go func() {
		lines := bufio.NewScanner(stdout)
		lines.Buffer(make([]byte, 64<<10), 1<<20)
		for lines.Scan() {
			var a answer
			if json.Unmarshal(lines.Bytes(), &a) != nil || a.N == 0 {
				continue
			}
			p.mu.Lock()
			reply := waiting[a.N]
			delete(waiting, a.N)
			p.mu.Unlock()
			if reply != nil {
				if a.Status < Ok || a.Status > NotAvailable {
					a.Status = Unknown
				}
				reply <- Reading{Message: a.Message, Values: a.Values, Status: a.Status, Detail: a.Detail}
			}
		}
		_ = cmd.Process.Kill()
		err := cmd.Wait()
		p.mu.Lock()
		defer p.mu.Unlock()
		if p.cmd == cmd {
			_ = p.stdin.Close()
			p.cmd, p.stdin = nil, nil
			logs.Warn(source, "Das Programm des Sensors %s ist von selbst beendet: %v %s", p.id, err, last)
		}
		for n, reply := range waiting {
			delete(waiting, n)
			reply <- unknown("Der Sensor ist abgestürzt")
		}
	}()
	return nil
}

// command gibt dem Programm nur die Umgebung mit, die es braucht. In der des Agents kann ein Token stehen.
func command(path string, args ...string) *exec.Cmd {
	cmd := exec.Command(path, args...)
	cmd.Dir = "/"
	for _, name := range []string{"PATH", "HOME", "TZ", "ZONEINFO", "SSL_CERT_FILE", "SSL_CERT_DIR"} {
		if value, set := os.LookupEnv(name); set {
			cmd.Env = append(cmd.Env, name+"="+value)
		}
	}
	return cmd
}

// launch versucht es noch einmal, wenn ein gleichzeitig gestartetes Programm die eben geschriebene Datei noch offen hält.
func launch(cmd *exec.Cmd) (err error) {
	for range 20 {
		if err = cmd.Start(); !errors.Is(err, syscall.ETXTBSY) {
			return err
		}
		time.Sleep(50 * time.Millisecond)
	}
	return err
}

// tail merkt sich das Ende der Fehlerausgabe fürs Log.
type tail struct {
	mu   sync.Mutex
	text []byte
}

func (t *tail) Write(data []byte) (int, error) {
	t.mu.Lock()
	defer t.mu.Unlock()
	t.text = append(t.text, data...)
	t.text = t.text[max(0, len(t.text)-400):]
	return len(data), nil
}

func (t *tail) String() string {
	t.mu.Lock()
	defer t.mu.Unlock()
	return strings.TrimSpace(strings.ToValidUTF8(string(t.text), ""))
}

// ---- Holen und ausprobieren ----

// unfit heißt: An diesem Gerät liegt es, nicht am Sensor und nicht am Netz. Gleich noch einmal zu versuchen, bringt nichts.
type unfit struct{ text string }

func (u unfit) Error() string { return u.text }

func because(err error) string {
	switch {
	case errors.Is(err, fs.ErrPermission):
		return "Dieses Gerät erlaubt keine nachgeladenen Programme."
	case errors.Is(err, syscall.ENOEXEC):
		return "Das Programm passt nicht zum Prozessor dieses Geräts."
	case errors.Is(err, syscall.ENOSPC):
		return "Der Speicherplatz reicht nicht."
	case errors.Is(err, syscall.ENOMEM):
		return "Der Arbeitsspeicher reicht nicht."
	}
	return err.Error()
}

// folders sind mögliche Orte: bei den Daten des Agents oder neben ihm selbst, falls von dort nichts starten darf.
func (s *sensorStore) folders() []string {
	list := []string{filepath.Join(s.folder, "programs")}
	if s.beside != "" {
		list = append(list, filepath.Join(s.beside, "bastion-sensors"))
	}
	return list
}

// program holt das Programm für dieses System und probiert, ob es hier startet.
func (s *sensorStore) program(ctx context.Context, o Offer) (*process, error) {
	p, there := o.Programs[platform]
	if !there {
		return nil, unfit{"Für dieses System gibt es den Sensor nicht einzeln."}
	}
	if !verifyPrograms(o, s.key()) {
		return nil, errors.New("Die Signatur des Programms ist ungültig.")
	}
	if p.Size <= 0 || p.Size > maxProgram || p.Bytes <= 0 || p.Bytes > maxProgram {
		return nil, errors.New("Die Größe des Programms ist ungültig.")
	}
	if free := s.memory(); free >= 0 && free < leastMemory {
		return nil, unfit{fmt.Sprintf("Es sind nur %d MB Arbeitsspeicher frei.", free>>20)}
	}
	var problem error
	for _, folder := range s.folders() {
		path := filepath.Join(folder, o.Id+"-"+o.Version)
		if err := s.place(ctx, o, p, folder, path); err != nil {
			// Am Netz liegt es überall gleich, am Ort vielleicht nicht.
			if problem = err; errors.As(err, new(unfit)) {
				continue
			}
			return nil, err
		}
		if err := try(path, o.Id); err != nil {
			_ = os.Remove(path)
			problem = err
			continue
		}
		return &process{id: o.Id, path: path}, nil
	}
	return nil, problem
}

func (s *sensorStore) place(ctx context.Context, o Offer, p Program, folder, path string) error {
	if err := os.MkdirAll(folder, 0o700); err != nil {
		return unfit{"In " + folder + " lässt sich nichts ablegen: " + because(err)}
	}
	if fileHash(path) == strings.ToLower(p.Sha256) {
		return os.Chmod(path, 0o700)
	}
	free, noexec := s.disk(folder)
	if noexec {
		return unfit{"Aus " + folder + " darf auf diesem Gerät kein Programm starten."}
	}
	if need := p.Size + p.Bytes + spare; free >= 0 && free < need {
		return unfit{fmt.Sprintf("Es sind nur %d MB Speicherplatz frei, nötig sind %d MB.", free>>20, need>>20+1)}
	}
	packed := path + ".gz"
	defer os.Remove(packed)
	if err := s.download(ctx, "/api/agent/sensors/"+o.Id+"/"+o.Version+"/"+platform, packed, strings.ToLower(p.File)); err != nil {
		return err
	}
	if err := unpack(packed, path, p); err != nil {
		if errors.Is(err, syscall.ENOSPC) {
			return unfit{because(err)}
		}
		return err
	}
	return nil
}

func unpack(packed, path string, p Program) (err error) {
	from, err := os.Open(packed)
	if err != nil {
		return err
	}
	defer from.Close()
	z, err := gzip.NewReader(from)
	if err != nil {
		return errors.New("Das Programm ist beschädigt.")
	}
	part := path + ".part"
	to, err := os.OpenFile(part, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o700)
	if err != nil {
		return err
	}
	defer os.Remove(part)
	n, err := io.Copy(to, io.LimitReader(z, p.Size+1))
	if closing := to.Close(); err == nil {
		err = closing
	}
	if err != nil {
		return err
	}
	if n != p.Size || fileHash(part) != strings.ToLower(p.Sha256) {
		return errors.New("Die Prüfsumme des Programms stimmt nicht.")
	}
	return os.Rename(part, path)
}

// try startet das Programm einmal. Erst danach steht fest, dass es auf diesem Gerät läuft.
func try(path, id string) error {
	cmd := command(path, id, "--check")
	var out strings.Builder
	cmd.Stdout = &out
	if err := launch(cmd); err != nil {
		return unfit{because(err)}
	}
	late := time.AfterFunc(20*time.Second, func() { _ = cmd.Process.Kill() })
	defer late.Stop()
	if err := cmd.Wait(); err != nil {
		return unfit{"Das Programm läuft auf diesem Gerät nicht (" + err.Error() + ")."}
	}
	var h hello
	if json.Unmarshal([]byte(out.String()), &h) != nil || h.Id != id {
		return errors.New("Das Programm gehört nicht zu diesem Sensor.")
	}
	if h.Api != programApi {
		return errors.New("Dieser Sensor braucht einen neueren Agent.")
	}
	return nil
}

func fileHash(path string) string {
	data, err := os.ReadFile(path)
	if err != nil {
		return ""
	}
	return hashOf(data)
}

// tidyPrograms entfernt Programme, die kein Check mehr braucht, und Reste abgebrochener Downloads.
func (s *sensorStore) tidyPrograms() {
	var keep []string
	for _, l := range s.loaded {
		if l.program != nil {
			keep = append(keep, l.program.path)
		}
	}
	for _, folder := range s.folders() {
		entries, err := os.ReadDir(folder)
		if err != nil {
			continue
		}
		left := 0
		for _, e := range entries {
			path := filepath.Join(folder, e.Name())
			// Nach einem Neustart ist noch keiner geladen, die gewünschte Fassung bleibt also liegen.
			wanted := slices.ContainsFunc(s.wanted, func(o Offer) bool { return e.Name() == o.Id+"-"+o.Version })
			if e.IsDir() || wanted || slices.Contains(keep, path) || os.Remove(path) != nil {
				left++
			}
		}
		if left == 0 {
			_ = os.Remove(folder)
		}
	}
}

// ---- Auskunft über das Gerät ----

// diskOf liefert den freien Platz (-1 = unbekannt) und ob Programme von dort gesperrt sind.
func diskOf(folder string) (free int64, noexec bool) {
	var s unix.Statfs_t
	if unix.Statfs(folder, &s) != nil {
		return -1, false
	}
	return int64(s.Bavail) * int64(s.Bsize), int64(s.Flags)&noexecFlag != 0
}

// memoryOf ist der verfügbare Arbeitsspeicher, -1 = unbekannt.
func memoryOf() int64 {
	data, err := os.ReadFile("/proc/meminfo")
	if err != nil {
		return -1
	}
	for line := range strings.Lines(string(data)) {
		if rest, ok := strings.CutPrefix(line, "MemAvailable:"); ok {
			if kb, err := strconv.ParseInt(strings.TrimSpace(strings.TrimSuffix(strings.TrimSpace(rest), "kB")), 10, 64); err == nil {
				return kb << 10
			}
		}
	}
	return -1
}
