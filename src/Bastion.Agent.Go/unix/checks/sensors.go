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
// Agent gilt, und eine Programmdatei für .NET. Die kann dieser Agent nicht laden: Er misst mit seinem eigenen Sensor desselben Namens.

type input map[string]string

func (i input) number(key string, usual float64) float64 {
	if n, err := strconv.ParseFloat(i[key], 64); err == nil {
		return n
	}
	return usual
}

type measure func(ctx context.Context, in input) Reading

// builtIn sind die Sensoren dieses Agents. Ein neuer im Katalog des Servers braucht hier ein Gegenstück.
var builtIn = map[string]measure{"ping": ping, "line": line, "service": service, "certificate": certificate, "dns": dns, "dhcp": dhcp, "hardware": hardware}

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
	sha256 string
	run    measure
}

// measure misst und bewertet. Geht etwas schief, ist das Ergebnis „Unbekannt“ mit dem Grund.
func (s *loadedSensor) measure(ctx context.Context, c Check) (Reading, Status) {
	limit := time.Duration(min(max(s.TimeoutSeconds, 1), 600)) * time.Second
	ctx, stop := context.WithTimeout(ctx, limit)
	defer stop()
	done := make(chan Reading, 1)
	go func() {
		defer func() {
			if r := recover(); r != nil {
				done <- unknown(fmt.Sprintf("Die Messung ist fehlgeschlagen: %v", r))
			}
		}()
		done <- s.run(ctx, c.Settings)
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
}

// sensorStore holt Sensoren, prüft sie und hält sie bereit, solange ein Check sie braucht.
type sensorStore struct {
	mu     sync.Mutex
	loaded map[string]*loadedSensor
	failed map[string]failure
	wanted []Offer
	// Vom Kern:
	folder   string
	version  string
	key      func() string
	download func(ctx context.Context, path, target, sum string) error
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
			state.Version = &l.Version
		}
		if f := s.failed[o.Id]; f.broken && f.sha256 == o.Sha256 {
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
	s.wanted = nil
	keep := map[string]bool{}
	for _, o := range offers {
		if sensorId.MatchString(o.Id) && !keep[o.Id] {
			keep[o.Id] = true
			s.wanted = append(s.wanted, o)
		}
	}
	for id := range s.loaded {
		if !keep[id] {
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
}

func (s *sensorStore) tidy() {
	s.mu.Lock()
	offers := s.wanted
	s.mu.Unlock()
	s.want(offers)
}

// find ist der Sensor in der Version, die der Server vorgibt, sonst der Grund, warum er fehlt.
func (s *sensorStore) find(ctx context.Context, id string) (*loadedSensor, string) {
	s.mu.Lock()
	i := slices.IndexFunc(s.wanted, func(o Offer) bool { return o.Id == id })
	if i < 0 {
		s.mu.Unlock()
		return nil, "Der Server hat den Sensor „" + id + "“ nicht mitgeschickt"
	}
	offer := s.wanted[i]
	s.mu.Unlock()
	return s.get(ctx, offer)
}

func (s *sensorStore) get(ctx context.Context, o Offer) (*loadedSensor, string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	now, before := s.loaded[o.Id], s.failed[o.Id]
	if now != nil && now.sha256 == o.Sha256 {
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
		if before.sha256 == o.Sha256 {
			f.tries = before.tries + 1
		}
		f.again = time.Now().Add(time.Duration(min(60, 1<<min(f.tries-1, 6))) * time.Minute)
		s.failed[o.Id] = f
		logs.Warn(source, "%s", f.message)
		return instead(f.message)
	}
	s.loaded[o.Id] = fresh
	delete(s.failed, o.Id)
	logs.Info(source, "Sensor %s %s geladen", o.Id, o.Version)
	return fresh, ""
}

func verify(o Offer, key string) bool {
	public, err := base64.StdEncoding.DecodeString(key)
	signature, bad := base64.StdEncoding.DecodeString(o.Signature)
	payload := "bastion-agent-sensor:v1\n" + o.Id + "\n" + o.Version + "\n" + strings.ToLower(o.Sha256)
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
	run := builtIn[o.Id]
	if run == nil {
		return nil, true, errors.New("Diesen Sensor gibt es für den Agent unter Linux und macOS noch nicht.")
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
	return &loadedSensor{*m, o.Sha256, run}, false, nil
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
