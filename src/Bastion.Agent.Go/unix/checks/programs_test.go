//go:build unix

package checks

import (
	"bytes"
	"compress/gzip"
	"context"
	"crypto/ed25519"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"
)

// Das Testprogramm ist zugleich das Programm eines Sensors: So läuft alles wie auf einem Gerät, nur ohne Netz.
func TestMain(m *testing.M) {
	if len(os.Args) > 1 && os.Args[1] == "disk" {
		builtIn["disk"] = func(ctx context.Context, in input) Reading {
			switch in["do"] {
			case "crash":
				os.Exit(3)
			case "panic":
				panic("kaputt")
			case "wait":
				<-ctx.Done()
				return unknown("zu spät")
			}
			return Reading{Message: "Hallo " + in["name"], Values: map[string]float64{"pid": float64(os.Getpid())}, Status: Warning, Detail: os.Getenv("BASTION_ENROLLMENT_TOKEN")}
		}
		if err := Serve("disk", len(os.Args) > 2, os.Stdin, os.Stdout); err != nil {
			os.Exit(1)
		}
		os.Exit(0)
	}
	os.Exit(m.Run())
}

func (h *host) serve(files map[string][]byte) func(context.Context, string, string, string) error {
	return func(_ context.Context, path, target, sum string) error {
		h.loads++
		data, there := files[path]
		if !there {
			return errors.New("der Server antwortet mit 503")
		}
		if hashOf(data) != sum {
			return errors.New("Prüfsumme")
		}
		_ = os.MkdirAll(filepath.Dir(target), 0o700)
		return os.WriteFile(target, data, 0o600)
	}
}

func sensorNamed(t *testing.T, id, version string) []byte {
	return pack(t, func(s string) string {
		var m map[string]any
		_ = json.Unmarshal([]byte(s), &m)
		m["id"], m["version"] = id, version
		out, _ := json.Marshal(m)
		return string(out)
	})
}

type scene struct {
	r     *runner
	h     *host
	files map[string][]byte
	offer func(id, version string) Offer
}

func programs(t *testing.T) scene {
	t.Setenv("BASTION_ENROLLMENT_TOKEN", "geheim")
	public, private, _ := ed25519.GenerateKey(nil)
	h := &host{dir: t.TempDir(), calls: map[string]int{}}
	state, _ := json.Marshal(map[string]string{"UpdatePublicKey": base64.StdEncoding.EncodeToString(public)})
	_ = os.WriteFile(filepath.Join(h.dir, "state.json"), state, 0o600)
	r := newRunner()
	r.ready.Do(func() { r.prepare(h) })
	files := map[string][]byte{}
	r.sensors.download, r.sensors.beside = h.serve(files), ""
	r.sensors.memory = func() int64 { return 1 << 30 }
	exe, _ := os.Executable()
	program, _ := os.ReadFile(exe)
	var packed bytes.Buffer
	z, _ := gzip.NewWriterLevel(&packed, gzip.BestSpeed)
	_, _ = z.Write(program)
	_ = z.Close()
	t.Cleanup(func() { r.sensors.want(nil) })
	return scene{r, h, files, func(id, version string) Offer {
		data := sensorNamed(t, id, version)
		files["/api/agent/sensors/"+id+"/"+version] = data
		files["/api/agent/sensors/"+id+"/"+version+"/"+platform] = packed.Bytes()
		o := Offer{Id: id, Version: version, Sha256: hashOf(data), MinAgent: "0.81.0", Programs: map[string]Program{platform: {hashOf(packed.Bytes()), int64(packed.Len()), hashOf(program), int64(len(program))}, "plan9-arm": {"a", 1, "b", 2}}}
		sign := func(text string) string {
			return base64.StdEncoding.EncodeToString(ed25519.Sign(private, []byte(text)))
		}
		o.Signature = sign("bastion-agent-sensor:v1\n" + id + "\n" + version + "\n" + o.Sha256)
		p := o.Programs[platform]
		o.ProgramsSignature = sign(fmt.Sprintf("bastion-agent-sensor-programs:v1\n%s\n%s\n%s %s %d %s %d\nplan9-arm a 1 b 2", id, version, platform, p.File, p.Bytes, p.Sha256, p.Size))
		return o
	}}
}

func TestSensorAlsProgramm(t *testing.T) {
	s := programs(t)
	ctx := context.Background()
	o := s.offer("disk", "1.0.0")
	s.r.sensors.want([]Offer{o})
	sensor, problem := s.r.sensors.find(ctx, "disk")
	if sensor == nil {
		t.Fatal(problem.Message)
	}
	ask := func(settings map[string]string) Reading {
		r, _ := sensor.measure(ctx, Check{Settings: settings})
		return r
	}
	first := ask(map[string]string{"name": "Ä\n\"x\""})
	if first.Message != "Hallo Ä\n\"x\"" || first.Status != Warning || first.Detail != "" {
		t.Errorf("%+v", first)
	}
	// Mehrere zugleich, alle in demselben Programm.
	var all sync.WaitGroup
	for i := range 20 {
		all.Go(func() {
			if r := ask(map[string]string{"name": fmt.Sprint(i)}); r.Message != fmt.Sprintf("Hallo %d", i) || r.Values["pid"] != first.Values["pid"] {
				t.Errorf("%d: %+v", i, r)
			}
		})
	}
	all.Wait()
	if r := ask(map[string]string{"do": "panic"}); !strings.Contains(r.Message, "kaputt") {
		t.Errorf("%+v", r)
	}
	if r := ask(map[string]string{"do": "crash"}); r.Status != Unknown || r.Message != "Der Sensor ist abgestürzt" {
		t.Errorf("%+v", r)
	}
	if r := ask(map[string]string{"name": "wieder"}); r.Message != "Hallo wieder" || r.Values["pid"] == first.Values["pid"] {
		t.Errorf("%+v", r)
	}
	short, stop := context.WithTimeout(ctx, 200*time.Millisecond)
	defer stop()
	if r := sensor.run(short, input{"do": "wait"}); r.Message != "zu spät" {
		t.Errorf("%+v", r)
	}
	if states := s.r.sensors.states(); *states[0].Version != "1.0.0" || states[0].Note != nil || states[0].Error != nil {
		t.Errorf("%+v", states[0])
	}
	// Nach einem Neustart des Agents liegt es noch da.
	loads := s.h.loads
	again := newRunner()
	again.ready.Do(func() { again.prepare(s.h) })
	again.sensors.download, again.sensors.beside = s.r.sensors.download, ""
	again.sensors.want([]Offer{o})
	if sensor, problem := again.sensors.find(ctx, "disk"); sensor == nil || s.h.loads != loads {
		t.Error("noch einmal geladen", problem.Message)
	}
	// Eine verfälschte Datei startet nie.
	path := filepath.Join(s.r.sensors.folder, "programs", "disk-1.0.0")
	_ = os.WriteFile(path+"x", []byte("#!/bin/sh\n"), 0o700)
	_ = os.Rename(path+"x", path)
	third := newRunner()
	third.ready.Do(func() { third.prepare(s.h) })
	third.sensors.download, third.sensors.beside = s.r.sensors.download, ""
	third.sensors.want([]Offer{o})
	if sensor, problem := third.sensors.find(ctx, "disk"); sensor == nil || s.h.loads != loads+1 {
		t.Error(problem.Message)
	}
	// Eine neue Fassung ersetzt die alte, und ohne Check verschwindet alles.
	s.r.sensors.want([]Offer{s.offer("disk", "1.1.0")})
	if sensor, problem := s.r.sensors.find(ctx, "disk"); sensor == nil || sensor.running != "1.1.0" {
		t.Error(problem.Message)
	}
	if left, _ := os.ReadDir(filepath.Dir(path)); len(left) != 1 || left[0].Name() != "disk-1.1.0" {
		t.Error(left)
	}
	s.r.sensors.want(nil)
	if _, err := os.Stat(filepath.Dir(path)); err == nil {
		t.Error("nicht entfernt")
	}
}

func TestGeraetOhneNachladen(t *testing.T) {
	ctx := context.Background()
	for name, c := range map[string]struct {
		change func(s *sensorStore)
		offer  func(o *Offer)
		want   string
		loads  int // außer dem Sensor selbst
	}{
		"Platz":          {func(s *sensorStore) { s.disk = func(string) (int64, bool) { return 3 << 20, false } }, nil, "nur 3 MB Speicherplatz frei", 0},
		"gesperrt":       {func(s *sensorStore) { s.disk = func(string) (int64, bool) { return -1, true } }, nil, "kein Programm starten", 0},
		"RAM":            {func(s *sensorStore) { s.memory = func() int64 { return 20 << 20 } }, nil, "nur 20 MB Arbeitsspeicher", 0},
		"alter Server":   {nil, func(o *Offer) { o.Programs = nil }, "nicht einzeln", 0},
		"anderes System": {nil, func(o *Offer) { delete(o.Programs, platform) }, "nicht einzeln", 0},
	} {
		t.Run(name, func(t *testing.T) {
			s := programs(t)
			if c.change != nil {
				c.change(s.r.sensors)
			}
			fresh, newer := s.offer("disk", "1.0.0"), s.offer("ping", "1.1.0")
			if c.offer != nil {
				c.offer(&fresh)
				c.offer(&newer)
			}
			s.r.sensors.want([]Offer{fresh, newer})
			// Kennt der Agent den Sensor gar nicht, ist der Check „Nicht verfügbar“ und nennt den Grund.
			sensor, problem := s.r.sensors.find(ctx, "disk")
			if sensor != nil || problem.Status != NotAvailable || !strings.Contains(problem.Message, c.want) || !strings.Contains(problem.Message, "Agent-Update") {
				t.Errorf("%+v", problem)
			}
			// Kennt er ihn in einer älteren Fassung, misst er damit weiter.
			sensor, problem = s.r.sensors.find(ctx, "ping")
			if sensor == nil || sensor.running != "1.0.0" || sensor.Version != "1.1.0" {
				t.Fatalf("%+v", problem)
			}
			if s.h.loads != 2+c.loads {
				t.Errorf("%d Downloads", s.h.loads)
			}
			states := s.r.sensors.states()
			if states[0].Version != nil || states[0].FailedVersion != nil || !strings.Contains(*states[0].Note, c.want) || *states[1].Version != "1.0.0" || states[1].FailedVersion != nil || !strings.Contains(*states[1].Note, c.want) {
				t.Errorf("%+v %+v", states[0], states[1])
			}
		})
	}
}

// Der Server erfährt manchmal erst später von den Programmen. Dann wartet das Gerät nicht noch Stunden.
func TestProgrammeKommenSpaeter(t *testing.T) {
	s, ctx := programs(t), context.Background()
	full := s.offer("disk", "1.0.0")
	bare := full
	bare.Programs, bare.ProgramsSignature = nil, ""
	s.r.sensors.want([]Offer{bare})
	if sensor, _ := s.r.sensors.find(ctx, "disk"); sensor != nil {
		t.Fatal("ohne Programm geladen")
	}
	s.r.sensors.want([]Offer{full})
	if sensor, problem := s.r.sensors.find(ctx, "disk"); sensor == nil {
		t.Error(problem.Message)
	}
}

func TestProgrammNurVomEigenenServer(t *testing.T) {
	ctx := context.Background()
	for name, change := range map[string]func(s scene, o *Offer){
		"Signatur":      func(_ scene, o *Offer) { p := o.Programs[platform]; p.Size++; o.Programs[platform] = p },
		"Prüfsumme":     func(s scene, o *Offer) { s.files["/api/agent/sensors/disk/1.0.0/"+platform] = []byte("x") },
		"antwortet mit": func(s scene, o *Offer) { delete(s.files, "/api/agent/sensors/disk/1.0.0/"+platform) },
	} {
		s := programs(t)
		o := s.offer("disk", "1.0.0")
		change(s, &o)
		s.r.sensors.want([]Offer{o})
		// Das liegt nicht am Gerät, also bleibt es „Unbekannt“ und der Agent versucht es bald noch einmal.
		if sensor, problem := s.r.sensors.find(ctx, "disk"); sensor != nil || problem.Status != Unknown || !strings.Contains(problem.Message, name) {
			t.Errorf("%s: %+v", name, problem)
		}
	}
}

// Ein Laufwerk, von dem nichts starten darf, gibt es auf manchen NAS und Routern wirklich.
func TestGesperrtesLaufwerk(t *testing.T) {
	folder := t.TempDir()
	if exec.Command("mount", "-t", "tmpfs", "-o", "noexec", "tmpfs", folder).Run() != nil {
		t.Skip("hier nicht erlaubt")
	}
	defer exec.Command("umount", folder).Run()
	if _, noexec := diskOf(folder); !noexec {
		t.Error("nicht erkannt")
	}
	if _, noexec := diskOf(t.TempDir()); noexec {
		t.Error("falsch erkannt")
	}
	s := programs(t)
	s.r.sensors.folder, s.r.sensors.beside = folder, t.TempDir()
	s.r.sensors.want([]Offer{s.offer("disk", "1.0.0")})
	// Dann liegt das Programm neben dem Agent.
	sensor, problem := s.r.sensors.find(context.Background(), "disk")
	if sensor == nil || !strings.HasPrefix(sensor.program.path, s.r.sensors.beside) {
		t.Error(problem.Message)
	}
}

func TestEingebauteFassungen(t *testing.T) {
	if len(builtIn) != len(builtInVersion) {
		t.Error("builtInVersion ist nicht vollständig")
	}
	files, _ := filepath.Glob("../../../Bastion.Sensors.*/sensor.json")
	more, _ := filepath.Glob("../../../Bastion.Sensors.*/sensors/*.json")
	if len(files) == 0 {
		t.Skip("ohne die übrigen Quellen")
	}
	for _, file := range append(files, more...) {
		data, _ := os.ReadFile(file)
		var m struct {
			manifest
			Server bool `json:"server"`
		}
		err := json.Unmarshal(data, &m)
		if m.Server {
			continue // Den führt der Server selbst aus, der Agent kennt ihn nicht.
		}
		if err != nil || builtInVersion[m.Id] != m.Version {
			t.Errorf("%s nennt %s, builtInVersion %s. Ändert sich ein Sensor, gehört beides zusammen.", file, m.Version, builtInVersion[m.Id])
		}
	}
}
