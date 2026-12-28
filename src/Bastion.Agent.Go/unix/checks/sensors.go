//go:build unix

package checks

import (
	"archive/zip"
	"bytes"
	"cmp"
	"context"
	"crypto/ed25519"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"maps"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/bmc"
)

// Sensoren kommen als unterschriebenes Paket vom eigenen Server. Darin stecken eine Beschreibung mit Messwerten und Grenzwerten, die für jeden
// Agent gilt, und eine Programmdatei für .NET. Die kann dieser Agent nicht laden: Er misst mit seinem eigenen Sensor desselben Namens. Fehlt der oder
// ist er älter, holt er ihn als Programm nach, siehe programs.go.

type input map[string]string

func (i input) number(key string, usual float64) float64 {
	if n, err := strconv.ParseFloat(i[key], 64); err == nil {
		return n
	}
	return usual
}

type measure func(ctx context.Context, in input) Reading

// builtIn sind die Sensoren dieses Agents. Ein neuer im Katalog des Servers braucht hier ein Gegenstück.
var builtIn = map[string]measure{"ping": ping, "line": line, "service": service, "certificate": certificate, "dns": dns, "dhcp": dhcp, "hardware": hardware, "ntp": ntp}

// builtInVersion ist die Fassung aus der sensor.json, der die eingebauten entsprechen. Ein Test vergleicht beide.
var builtInVersion = map[string]string{"ping": "1.0.0", "line": "1.0.0", "service": "1.0.0", "certificate": "1.0.0", "dns": "1.0.0", "dhcp": "1.0.0", "hardware": "1.2.0", "ntp": "1.0.0"}

// hardware fragt die Fernwartungskarte eines Servers, siehe unix/bmc.
func hardware(ctx context.Context, in input) Reading {
	r := bmc.Measure(ctx, in)
	return Reading{Message: r.Message, Values: r.Values, Status: Status(r.Status), Detail: r.Detail}
}

const (
	maxPackage = 4 << 20
	source     = "Sensoren"
)

var sensorId = regexp.MustCompile(`^[a-z][a-z0-9-]{1,31}$`)

type loadedSensor struct {
	manifest
	sha256  string
	run     measure
	program *process
	running string    // die Fassung, die wirklich misst
	note    string    // warum das nicht die vorgegebene ist
	again   time.Time // dann noch einmal versuchen
}

// measure misst und bewertet. Geht etwas schief, ist das Ergebnis „Unbekannt“ mit dem Grund.
func (s *loadedSensor) measure(ctx context.Context, c Check) (Reading, Status) {
	limit := time.Duration(min(max(s.TimeoutSeconds, 1), 600)) * time.Second
	ctx, stop := context.WithTimeout(ctx, limit)
	defer stop()
	done := make(chan Reading, 1)
	go func() {
		done <- guarded(ctx, s.run, c.Settings)
	}()
	late := unknown(fmt.Sprintf("Die Messung war nach %d Sekunden nicht fertig", s.TimeoutSeconds))
	select {
	case r := <-done:
		if ctx.Err() != nil {
			return late, Unknown
		}
		return r, s.rate(c.Limits, r)
	case <-time.After(limit + 5*time.Second): // Ein Sensor, der nicht auf den Abbruch hört, darf die übrigen nicht aufhalten.
		return late, Unknown
	}
}

type failure struct {
	sha256, message string
	again           time.Time
	tries           int
	broken          bool // es liegt am Sensor selbst, nicht am Netz oder am Alter des Agents
	missing         bool // es liegt an diesem Gerät: Der Agent bringt den Sensor nicht mit und kann ihn nicht nachladen
}

// sensorStore holt Sensoren, prüft sie und hält sie bereit, solange ein Check sie braucht.
type sensorStore struct {
	mu     sync.Mutex
	loaded map[string]*loadedSensor
	failed map[string]failure
	wanted []Offer
	// Vom Kern:
	folder   string
	beside   string // Ordner des Agents selbst
	version  string
	key      func() string
	download func(ctx context.Context, path, target, sum string) error
	disk     func(folder string) (free int64, noexec bool)
	memory   func() int64
}

func (s *sensorStore) file(id string) string { return filepath.Join(s.folder, id+".zip") }

// states ist der Stand für den Server. Lädt gerade einer, kommt er gleich danach.
func (s *sensorStore) states() []sensorState {
	if !s.mu.TryLock() {
		return nil
	}
	defer s.mu.Unlock()
	var list []sensorState
	for _, o := range slices.SortedFunc(slices.Values(s.wanted), func(a, b Offer) int { return cmp.Compare(a.Id, b.Id) }) {
		state := sensorState{Id: o.Id}
		if l := s.loaded[o.Id]; l != nil {
			state.Version = &l.running
			if l.note != "" && l.sha256 == o.Sha256 {
				state.Note = &l.note
			}
		}
		if f := s.failed[o.Id]; f.sha256 != o.Sha256 {
		} else if f.missing {
			state.Note = &f.message
		} else if f.broken {
			state.FailedVersion, state.Error = &o.Version, &f.message
		}
		list = append(list, state)
	}
	return list
}

// want nennt alle Sensoren, die dieses Gerät ab jetzt braucht. Andere werden gelöscht.
func (s *sensorStore) want(offers []Offer) {
	s.mu.Lock()
	defer s.mu.Unlock()
	before := s.wanted
	s.wanted = nil
	keep := map[string]bool{}
	for _, o := range offers {
		if sensorId.MatchString(o.Id) && !keep[o.Id] {
			keep[o.Id] = true
			// Seit dem letzten Mal gibt es andere Programme: gleich noch einmal versuchen.
			if i := slices.IndexFunc(before, func(b Offer) bool { return b.Id == o.Id }); i >= 0 && before[i].ProgramsSignature != o.ProgramsSignature {
				delete(s.failed, o.Id)
				if l := s.loaded[o.Id]; l != nil {
					l.again = time.Time{}
				}
			}
			s.wanted = append(s.wanted, o)
		}
	}
	for id, l := range s.loaded {
		if !keep[id] {
			l.end()
			delete(s.loaded, id)
		}
	}
	for id := range s.failed {
		if !keep[id] {
			delete(s.failed, id)
		}
	}
	entries, _ := os.ReadDir(s.folder)
	for _, e := range entries {
		if id, isZip := strings.CutSuffix(e.Name(), ".zip"); !e.IsDir() && (!isZip || !keep[id]) && os.Remove(filepath.Join(s.folder, e.Name())) == nil && isZip {
			logs.Info(source, "Sensor %s entfernt, kein Check braucht ihn mehr", id)
		}
	}
	s.tidyPrograms()
}

func (s *loadedSensor) end() {
	if s.program != nil {
		s.program.stop()
	}
}

func (s *sensorStore) tidy() {
	s.mu.Lock()
	offers := s.wanted
	s.mu.Unlock()
	s.want(offers)
}

// find ist der Sensor in der Version, die der Server vorgibt, sonst der Grund, warum er fehlt.
func (s *sensorStore) find(ctx context.Context, id string) (*loadedSensor, Reading) {
	s.mu.Lock()
	i := slices.IndexFunc(s.wanted, func(o Offer) bool { return o.Id == id })
	if i < 0 {
		s.mu.Unlock()
		return nil, unknown("Der Server hat den Sensor „" + id + "“ nicht mitgeschickt")
	}
	offer := s.wanted[i]
	s.mu.Unlock()
	sensor, problem := s.get(ctx, offer)
	if sensor != nil {
		return sensor, Reading{}
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if f := s.failed[id]; f.missing && f.sha256 == offer.Sha256 {
		return nil, missing(problem)
	}
	return nil, unknown(problem)
}

func (s *sensorStore) get(ctx context.Context, o Offer) (*loadedSensor, string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	now, before := s.loaded[o.Id], s.failed[o.Id]
	if now != nil && now.sha256 == o.Sha256 && (now.note == "" || time.Now().Before(now.again)) {
		return now, ""
	}
	// Bis die neue Version da ist, misst die alte weiter.
	instead := func(message string) (*loadedSensor, string) {
		if now != nil {
			return now, ""
		}
		return nil, message
	}
	if before.sha256 == o.Sha256 && time.Now().Before(before.again) {
		return instead(before.message)
	}
	fresh, broken, err := s.load(ctx, o)
	if err != nil {
		if ctx.Err() != nil {
			return instead(err.Error())
		}
		f := failure{sha256: o.Sha256, message: fmt.Sprintf("Sensor %s %s ließ sich nicht laden: %v", o.Id, o.Version, err), tries: 1, broken: broken}
		var device unfit
		if errors.As(err, &device) {
			f.missing, f.message = true, device.text
		}
		if before.sha256 == o.Sha256 {
			f.tries = before.tries + 1
		}
		f.again = time.Now().Add(time.Duration(min(60, 1<<min(f.tries-1, 6))) * time.Minute)
		if f.missing {
			f.again = time.Now().Add(6 * time.Hour)
		}
		s.failed[o.Id] = f
		logs.Warn(source, "%s", f.message)
		return instead(f.message)
	}
	same := now != nil && now.sha256 == fresh.sha256 && now.running == fresh.running && now.note == fresh.note
	if now != nil {
		now.end()
	}
	s.loaded[o.Id] = fresh
	delete(s.failed, o.Id)
	switch {
	case same:
	case fresh.note != "":
		logs.Warn(source, "Sensor %s: %s", o.Id, fresh.note)
	default:
		logs.Info(source, "Sensor %s %s geladen", o.Id, o.Version)
	}
	s.tidyPrograms()
	return fresh, ""
}

func verify(o Offer, key string) bool {
	public, err := base64.StdEncoding.DecodeString(key)
	signature, bad := base64.StdEncoding.DecodeString(o.Signature)
	payload := "bastion-agent-sensor:v1\n" + o.Id + "\n" + o.Version + "\n" + strings.ToLower(o.Sha256)
	return err == nil && bad == nil && len(public) == ed25519.PublicKeySize && ed25519.Verify(public, []byte(payload), signature)
}

// verifyPrograms prüft die Liste der Programme. Unterschrieben ist sie wie der Sensor vom eigenen Server.
func verifyPrograms(o Offer, key string) bool {
	public, err := base64.StdEncoding.DecodeString(key)
	signature, bad := base64.StdEncoding.DecodeString(o.ProgramsSignature)
	payload := "bastion-agent-sensor-programs:v1\n" + o.Id + "\n" + o.Version
	for _, name := range slices.Sorted(maps.Keys(o.Programs)) {
		p := o.Programs[name]
		payload += fmt.Sprintf("\n%s %s %d %s %d", name, strings.ToLower(p.File), p.Bytes, strings.ToLower(p.Sha256), p.Size)
	}
	return err == nil && bad == nil && len(public) == ed25519.PublicKeySize && ed25519.Verify(public, []byte(payload), signature)
}

// load meldet mit broken, ob es am Sensor selbst liegt.
func (s *sensorStore) load(ctx context.Context, o Offer) (sensor *loadedSensor, broken bool, err error) {
	if older(s.version, o.MinAgent) {
		return nil, false, fmt.Errorf("Braucht mindestens Agent %s.", o.MinAgent)
	}
	if !verify(o, s.key()) {
		return nil, true, errors.New("Die Signatur ist ungültig oder der Schlüssel des Servers unbekannt.")
	}
	file := s.file(o.Id)
	if data, err := os.ReadFile(file); err != nil || hashOf(data) != strings.ToLower(o.Sha256) {
		if err := s.download(ctx, "/api/agent/sensors/"+o.Id+"/"+o.Version, file, strings.ToLower(o.Sha256)); err != nil {
			return nil, false, err
		}
	}
	data, err := os.ReadFile(file)
	if err != nil {
		return nil, false, err
	}
	m, err := openPackage(data)
	switch {
	case err != nil:
		return nil, true, err
	case hashOf(data) != strings.ToLower(o.Sha256):
		return nil, true, errors.New("Die Prüfsumme stimmt nicht.")
	case m.Id != o.Id || m.Version != o.Version:
		return nil, true, errors.New("Der Server hat einen anderen Sensor geschickt.")
	}
	own, version := builtIn[o.Id], builtInVersion[o.Id]
	if own != nil && !older(version, o.Version) {
		return &loadedSensor{manifest: *m, sha256: o.Sha256, run: own, running: o.Version}, false, nil
	}
	program, err := s.program(ctx, o)
	if err == nil {
		return &loadedSensor{manifest: *m, sha256: o.Sha256, run: program.measure, program: program, running: o.Version}, false, nil
	}
	var device unfit
	if own == nil {
		if errors.As(err, &device) {
			err = unfit{fmt.Sprintf("Diesen Sensor bringt Agent %s nicht mit, und nachladen lässt er sich hier nicht: %s Er kommt mit einem Agent-Update.", s.version, device.text)}
		}
		return nil, false, err
	}
	if ctx.Err() != nil {
		return nil, false, err
	}
	wait, next := 24*time.Hour, "Sie kommt mit einem Agent-Update."
	if !errors.As(err, &device) {
		wait, next = time.Hour, "Der Agent versucht es jede Stunde noch einmal."
	}
	return &loadedSensor{manifest: *m, sha256: o.Sha256, run: own, running: version, again: time.Now().Add(wait),
		note: fmt.Sprintf("Misst mit der eingebauten Version %s. Die neue ließ sich nicht nachladen: %s %s", version, strings.TrimSuffix(err.Error(), ".")+".", next)}, false, nil
}

func hashOf(data []byte) string { sum := sha256.Sum256(data); return hex.EncodeToString(sum[:]) }

func openPackage(data []byte) (*manifest, error) {
	unreadable := errors.New("Der Inhalt des Sensors ist nicht lesbar.")
	if len(data) > maxPackage {
		return nil, unreadable
	}
	archive, err := zip.NewReader(bytes.NewReader(data), int64(len(data)))
	if err != nil {
		return nil, unreadable
	}
	entry, err := archive.Open("sensor.json")
	if err != nil {
		return nil, errors.New("Im Sensor fehlt sensor.json.")
	}
	defer entry.Close()
	text, err := io.ReadAll(io.LimitReader(entry, maxPackage))
	m := manifest{TimeoutSeconds: 60}
	if err != nil || json.Unmarshal(text, &m) != nil || !sensorId.MatchString(m.Id) {
		return nil, unreadable
	}
	if m.Format != 1 || m.Api > 1 {
		return nil, errors.New("Dieser Sensor braucht einen neueren Agent.")
	}
	return &m, nil
}
