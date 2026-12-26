//go:build unix

package checks

import (
	"archive/zip"
	"bytes"
	"context"
	"crypto/ed25519"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"bastion-agent/feature"
)

func utc(t *testing.T, text string) time.Time {
	at, err := time.Parse("2006-01-02 15:04", text)
	if err != nil {
		t.Fatal(err)
	}
	return at
}

func berlin(t *testing.T) []Offset {
	return []Offset{{time.Time{}, 60}, {utc(t, "2026-03-29 01:00"), 120}, {utc(t, "2026-10-25 01:00"), 60}, {utc(t, "2027-03-28 01:00"), 120}, {utc(t, "2027-10-31 01:00"), 60}}
}

func TestNaechsterTermin(t *testing.T) {
	for _, c := range []struct {
		now    string
		minute int
		want   string
	}{
		{"2026-12-25 01:59", 180, "2026-12-25 02:00"},
		{"2026-12-25 02:00", 180, "2026-12-26 02:00"},
		{"2026-07-01 12:00", 180, "2026-07-02 01:00"},
		{"2026-12-25 23:30", 45, "2026-12-25 23:45"},  // in Berlin schon der nächste Tag
		{"2026-03-28 12:00", 150, "2026-03-29 01:30"}, // 02:30 gibt es an dem Tag nicht
		{"2026-03-29 01:30", 150, "2026-03-30 00:30"},
		{"2026-10-24 12:00", 150, "2026-10-25 00:30"}, // 02:30 gibt es zweimal
		{"2026-10-25 00:30", 150, "2026-10-26 01:30"},
	} {
		now, want, at := utc(t, c.now), utc(t, c.want), []int{c.minute}
		if got := next(now, at, berlin(t)); !got.Equal(want) {
			t.Errorf("%s: %s statt %s", c.now, got, want)
		}
		if got := last(want, at, berlin(t)); !got.Equal(want) {
			t.Errorf("letzter %s: %s", c.want, got)
		}
		if last(now, at, berlin(t)).After(now) {
			t.Errorf("%s: letzter Termin liegt in der Zukunft", c.now)
		}
	}
	times, at := []int{180, 720, 1080}, utc(t, "2026-12-25 01:00")
	for _, want := range []string{"2026-12-25 02:00", "2026-12-25 11:00", "2026-12-25 17:00", "2026-12-26 02:00"} {
		if at = next(at, times, berlin(t)); !at.Equal(utc(t, want)) {
			t.Errorf("%s statt %s", at, want)
		}
	}
	if got := next(utc(t, "2026-12-25 01:00"), []int{180}, nil); !got.Equal(utc(t, "2026-12-25 03:00")) {
		t.Errorf("ohne Zeitzone: %s", got)
	}
}

func TestKeinNachholen(t *testing.T) {
	due, every := utc(t, "2026-12-24 12:00"), 5*time.Minute
	for shift, want := range map[time.Duration]time.Duration{3 * time.Second: every, 3 * time.Hour: 3*time.Hour + every, -2 * time.Hour: -2*time.Hour + every} {
		if got := following(due, due.Add(shift), every); !got.Equal(due.Add(want)) {
			t.Errorf("%s: %s", shift, got)
		}
	}
}

// ---- Live ----

func pingManifest(t *testing.T) *manifest {
	data, err := os.ReadFile("testdata/sensor.json")
	m := &manifest{}
	if err != nil || json.Unmarshal(data, m) != nil {
		t.Fatal(err)
	}
	return m
}

var usual = map[string]float64{"avgWarning": 200, "avgError": 500, "lossError": 50}
var start = time.Date(2026, 12, 25, 12, 0, 0, 0, time.UTC)

// watch misst alle fünf Sekunden: Antwortzeit oder -1 für einen verlorenen Ping.
func watch(t *testing.T, confirm int, times ...float64) (all []Result) {
	m, c, w := pingManifest(t), Check{Id: "a", Limits: usual, Confirm: confirm}, &liveWindow{}
	for i, ms := range times {
		r := Reading{fmt.Sprint(ms, " ms"), map[string]float64{"avg": ms, "max": ms, "min": ms, "loss": 0}, Ok, ""}
		if ms < 0 {
			r = Reading{"Keine Antwort", map[string]float64{"loss": 100}, Bad, ""}
		}
		all = append(all, w.add(m, c, measured{start.Add(time.Duration(5*i) * time.Second), r, m.rate(usual, r), 1})...)
	}
	return all
}

func good(n int) []float64 { return slices.Repeat([]float64{10}, n) }
func lost(n int) []float64 { return slices.Repeat([]float64{-1}, n) }
func isBad(r Result) bool  { return r.Status == Bad }

func TestLive(t *testing.T) {
	if all := watch(t, 1, good(61)...); len(all) < 5 || len(all) > 6 || slices.ContainsFunc(all, func(r Result) bool { return r.Status != Ok }) {
		t.Errorf("je Minute eines: %v", all)
	}
	if all := watch(t, 1, slices.Concat(good(10), lost(1), good(20), lost(2), good(20))...); slices.ContainsFunc(all, func(r Result) bool { return r.Status != Ok }) {
		t.Errorf("einzelne verlorene: %v", all)
	}
	all := watch(t, 1, slices.Concat(good(4), lost(6), good(6))...)
	i := slices.IndexFunc(all, isBad)
	if i < 1 || !all[i].AtUtc.Equal(start.Add(30*time.Second)) || all[i].Values["loss"] != 100 || all[i].Message != "Keine Antwort" || all[i-1].Status != Ok {
		t.Fatalf("drei in Folge: %v", all)
	}
	if end := all[len(all)-1]; end.Status != Ok || !end.AtUtc.Equal(start.Add(time.Minute)) {
		t.Errorf("Rückkehr: %v", end)
	}
	all = watch(t, 5, slices.Concat(good(4), lost(8))...)
	if i := slices.IndexFunc(all, isBad); i < 0 || !all[i].AtUtc.Equal(start.Add(40*time.Second)) {
		t.Errorf("erst nach fünf: %v", all)
	}
	half := good(1)
	for i := range 40 {
		half = append(half, []float64{-1, 10}[i%2])
	}
	if all := watch(t, 1, half...); !slices.ContainsFunc(all, func(r Result) bool { return isBad(r) && r.Values["loss"] >= 50 }) {
		t.Errorf("jeder zweite: %v", all)
	}
	if all := watch(t, 1, lost(3)...); len(all) != 1 || !isBad(all[0]) || !all[0].AtUtc.Equal(start.Add(10*time.Second)) {
		t.Errorf("nie eine Antwort: %v", all)
	}
	// Schlecht nur im Mittel: Der Text nennt den Messwert.
	slow := []float64{10}
	for i := range 24 {
		slow = append(slow, []float64{900, 450, 450, 450}[i%4])
	}
	if all := watch(t, 1, slow...); !slices.ContainsFunc(all, func(r Result) bool { return isBad(r) && strings.Contains(r.Message, " ms") }) {
		t.Errorf("im Mittel schlecht: %v", all)
	}
}

func TestGrenzwerte(t *testing.T) {
	m := pingManifest(t)
	rate := func(avg, loss float64, own Status) Status {
		return m.rate(usual, Reading{Values: map[string]float64{"avg": avg, "loss": loss}, Status: own})
	}
	got := []Status{rate(20, 0, Ok), rate(200, 0, Ok), rate(500, 0, Ok), rate(20, 50, Ok), rate(20, 0, Bad), rate(900, 100, Unknown)}
	if !slices.Equal(got, []Status{Ok, Warning, Bad, Bad, Bad, Unknown}) {
		t.Error(got)
	}
	all := m.combine([]map[string]float64{{"avg": 10, "max": 20, "loss": 0}, {"avg": 11, "max": 90, "loss": 100}})
	if all["avg"] != 10.5 || all["max"] != 90 || all["loss"] != 50 {
		t.Error(all)
	}
}

// ---- Ergebnisse ----

func TestErgebnisseUeberstehenNeustart(t *testing.T) {
	file := filepath.Join(t.TempDir(), "r.jsonl")
	first := &store{file: file}
	for n := range 3 {
		first.add(Result{CheckId: "c", AtUtc: start, Message: "OK", Values: map[string]float64{"avg": float64(n)}, DurationMs: 5})
	}
	f, _ := os.OpenFile(file, os.O_APPEND|os.O_WRONLY, 0)
	_, _ = f.WriteString(`{"CheckId":"abgebroch`)
	f.Close()
	second := &store{file: file}
	second.load()
	if list := second.next(); len(list) != 3 || list[2].Values["avg"] != 2 {
		t.Fatal(list)
	}
	second.done(second.next())
	if third := (&store{file: file}); third.count() != 0 {
		t.Error("nicht geleert")
	}
	if _, err := os.Stat(file); err == nil {
		t.Error("Datei bleibt liegen")
	}
	// Zeilen des .NET-Agents.
	_ = os.WriteFile(file, []byte(`{"CheckId":"0190a0b0-0000-7000-8000-000000000001","AtUtc":"2026-12-25T12:00:00.1234567+00:00","Status":2,"Message":"\u00D8","Values":{"loss":100},"DurationMs":7,"Manual":false}`+"\n"), 0o600)
	net := &store{file: file}
	net.load()
	if list := net.next(); len(list) != 1 || list[0].Status != Bad || list[0].Message != "Ø" || list[0].AtUtc.IsZero() {
		t.Error(list)
	}
}

// ---- Sensorpakete ----

func pack(t *testing.T, change func(string) string) []byte {
	text, err := os.ReadFile("testdata/sensor.json")
	if err != nil {
		t.Fatal(err)
	}
	var out bytes.Buffer
	z := zip.NewWriter(&out)
	for name, content := range map[string]string{"sensor.json": change(string(text)), "sensor.dll": "x"} {
		w, _ := z.Create(name)
		_, _ = w.Write([]byte(content))
	}
	_ = z.Close()
	return out.Bytes()
}

type host struct {
	feature.Host
	dir     string
	mu      sync.Mutex
	online  bool
	pack    []byte
	loads   int
	calls   map[string]int
	results []wireResult
}

func (h *host) DataDir() string { return h.dir }
func (h *host) Version() string { return "0.90.0" }
func (h *host) Connected() bool { h.mu.Lock(); defer h.mu.Unlock(); return h.online }
func (h *host) Send(method string, _ ...any) error {
	h.mu.Lock()
	defer h.mu.Unlock()
	h.calls[method]++
	return nil
}
func (h *host) Invoke(_ any, method string, args ...any) error {
	h.mu.Lock()
	defer h.mu.Unlock()
	h.calls[method]++
	h.results = append(h.results, args[0].([]wireResult)...)
	return nil
}
func (h *host) Download(_ context.Context, _, target, sum string) error {
	h.loads++
	if hashOf(h.pack) != sum {
		return errors.New("Prüfsumme")
	}
	_ = os.MkdirAll(filepath.Dir(target), 0o700)
	return os.WriteFile(target, h.pack, 0o600)
}

func setup(t *testing.T) (*runner, *host, func(id, version string, data []byte) Offer) {
	public, private, _ := ed25519.GenerateKey(nil)
	h := &host{dir: t.TempDir(), calls: map[string]int{}, pack: pack(t, func(s string) string { return s })}
	state, _ := json.Marshal(map[string]string{"UpdatePublicKey": base64.StdEncoding.EncodeToString(public)})
	_ = os.WriteFile(filepath.Join(h.dir, "state.json"), state, 0o600)
	r := newRunner()
	r.ready.Do(func() { r.prepare(h) })
	return r, h, func(id, version string, data []byte) Offer {
		o := Offer{Id: id, Version: version, Sha256: hashOf(data), MinAgent: "0.81.0"}
		o.Signature = base64.StdEncoding.EncodeToString(ed25519.Sign(private, []byte("bastion-agent-sensor:v1\n"+id+"\n"+version+"\n"+o.Sha256)))
		return o
	}
}

func TestSensorNurVomEigenenServer(t *testing.T) {
	r, h, offer := setup(t)
	ctx := context.Background()
	o := offer("ping", "1.0.0", h.pack)
	foreign := o
	foreign.Version = "1.0.1"
	old := o
	old.MinAgent = "0.91.0"
	unknownId := offer("disk", "1.0.0", h.pack)
	for want, o := range map[string]Offer{"Signatur": foreign, "mindestens Agent 0.91.0": old, "noch nicht": unknownId} {
		if s, problem := r.sensors.get(ctx, o); s != nil || !strings.Contains(problem, want) {
			t.Errorf("%s: %v %s", want, s, problem)
		}
		clear(r.sensors.failed)
	}
	if h.loads != 0 {
		t.Error("vor der Prüfung geladen")
	}
	r.sensors.want([]Offer{o})
	if s, problem := r.sensors.find(ctx, "ping"); s == nil || s.TimeoutSeconds != 240 {
		t.Fatal(problem)
	}
	// Eine neue Version, die sich nicht laden lässt: Die alte misst weiter, der Server erfährt den Grund.
	h.pack = pack(t, func(s string) string { return strings.Replace(s, `"api": 1`, `"api": 9`, 1) })
	r.sensors.want([]Offer{offer("ping", "1.1.0", h.pack)})
	if s, _ := r.sensors.find(ctx, "ping"); s == nil || s.Version != "1.0.0" {
		t.Error("alte Version misst nicht weiter")
	}
	if states := r.sensors.states(); len(states) != 1 || *states[0].Version != "1.0.0" || *states[0].FailedVersion != "1.1.0" || !strings.Contains(*states[0].Error, "neueren Agent") {
		t.Errorf("%+v", states)
	}
	r.sensors.want(nil)
	if files, _ := os.ReadDir(r.sensors.folder); len(files) != 0 {
		t.Error("nicht entfernt")
	}
}

func TestAblauf(t *testing.T) {
	r, h, offer := setup(t)
	measuredHosts := make(chan string, 100)
	real := builtIn["ping"]
	defer func() { builtIn["ping"] = real }()
	builtIn["ping"] = func(_ context.Context, in input) Reading {
		measuredHosts <- in["address"]
		return Reading{"1/1\x00 Antworten", map[string]float64{"avg": 600, "loss": 0}, Ok, ""}
	}
	ctx, stop := context.WithCancel(context.Background())
	defer stop()
	go r.loop(ctx, h)
	one := 1
	setup := Setup{Sensors: []Offer{offer("ping", "1.0.0", h.pack)}, Checks: []Check{
		{Id: "AAAA", Sensor: "ping", IntervalSeconds: 60, Settings: map[string]string{"address": "a"}, Limits: usual},
		{Id: "bbbb", Sensor: "ping", LiveSeconds: &one, Settings: map[string]string{"address": "b"}, Limits: map[string]float64{}},
		{Id: "cccc", Sensor: "fehlt", IntervalSeconds: 60},
	}}
	r.configure(setup)
	for r.results.count() < 3 {
		time.Sleep(10 * time.Millisecond)
	}
	h.mu.Lock()
	h.online = true
	h.mu.Unlock()
	r.wake()
	end := time.Now().Add(5 * time.Second)
	for r.results.count() > 0 && time.Now().Before(end) {
		time.Sleep(10 * time.Millisecond)
	}
	h.mu.Lock()
	byId := map[string]wireResult{}
	for _, one := range h.results {
		byId[one.CheckId] = one
	}
	if a, c := byId["aaaa"], byId["cccc"]; a.Status != Bad || a.Message != "1/1 Antworten" || c.Status != Unknown || !strings.Contains(c.Message, "nicht mitgeschickt") {
		t.Errorf("%+v", byId)
	}
	h.mu.Unlock()
	answer := r.runNow(ctx, " AAAA ,")
	if !answer.Ok || !strings.Contains(*answer.Output, `"Manual":true`) || !strings.Contains(*answer.Output, `"CheckId":"aaaa"`) {
		t.Errorf("%+v", answer)
	}
	if r.runNow(ctx, "zzzz").Ok {
		t.Error("unbekannter Check")
	}
	check, _ := json.Marshal(setup.Checks[0])
	sensor, _ := json.Marshal(setup.Sensors[0])
	if a := r.test(ctx, map[string]string{"check": string(check), "sensor": string(sensor)}); !a.Ok {
		t.Error(a.Message)
	}
	time.Sleep(1200 * time.Millisecond)
	h.mu.Lock()
	if h.calls["ReportLive"] == 0 || h.calls["ReportSensors"] != 1 {
		t.Error(h.calls)
	}
	h.mu.Unlock()
	// Nach einem Neustart steht alles wieder da.
	stop()
	again := newRunner()
	again.prepare(h)
	if len(again.entries) != 3 || again.entries["aaaa"].due.Before(time.Now()) {
		t.Errorf("%+v", again.entries)
	}
	saved, _ := os.ReadFile(r.setupFile())
	if strings.Contains(string(saved), `"CatchUp":null`) {
		t.Error("das liest der .NET-Agent nicht")
	}
	r.configure(Setup{})
	if _, err := os.Stat(r.setupFile()); err == nil {
		t.Error("checks.json bleibt liegen")
	}
}

func TestPingEcht(t *testing.T) {
	r := ping(context.Background(), input{"address": "127.0.0.1", "count": "2", "timeout": "500"})
	if r.Status == Unknown {
		t.Skip(r.Message)
	}
	if r.Status != Ok || r.Values["loss"] != 0 || !strings.HasPrefix(r.Message, "2/2 Antworten, Ø 0,") {
		t.Errorf("%+v", r)
	}
	if r := ping(context.Background(), input{"address": "gibt-es-nicht.invalid"}); r.Status != Bad || !strings.Contains(r.Message, "auflösen") {
		t.Errorf("%+v", r)
	}
}
