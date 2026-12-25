//go:build unix

package speed

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/coder/websocket"

	"bastion-agent/feature"
	"bastion-agent/unix/sys"
)

// ownServerFake verhält sich wie SpeedTests.cs im Server.
func ownServerFake(t *testing.T) *httptest.Server {
	mux := http.NewServeMux()
	mux.HandleFunc("GET "+speedPath, func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-Bastion-Agent-Id") != "a" {
			w.WriteHeader(401)
			return
		}
		w.WriteHeader(204)
	})
	mux.HandleFunc("GET "+speedPath+"/down", func(w http.ResponseWriter, r *http.Request) {
		data := make([]byte, 64<<10)
		for r.Context().Err() == nil {
			if _, err := w.Write(data); err != nil {
				return
			}
		}
	})
	mux.HandleFunc("POST "+speedPath+"/up", func(w http.ResponseWriter, r *http.Request) {
		start := time.Now()
		n, _ := io.Copy(io.Discard, r.Body)
		_ = json.NewEncoder(w).Encode(map[string]any{"bytes": n, "seconds": time.Since(start).Seconds()})
	})
	s := httptest.NewServer(mux)
	t.Cleanup(s.Close)
	return s
}

var login = http.Header{"X-Bastion-Agent-Id": {"a"}}

func TestMeasuresWithTheOwnServer(t *testing.T) {
	t.Parallel()
	s := ownServerFake(t)
	p := &progress{}
	if err := measure(context.Background(), server{s.Client(), s.URL + speedPath, login}, p, 4, time.Second); err != nil {
		t.Fatal(err)
	}
	r := p.fill(result{})
	if sys.Val(r.Down) < 1_000_000 || sys.Val(r.Up) < 1_000_000 || r.LatencyMs == nil || r.BytesDown == 0 || r.BytesUp == 0 {
		t.Errorf("%+v", r)
	}
}

func TestBusyServerIsNamed(t *testing.T) {
	t.Parallel()
	s := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) { w.WriteHeader(409) }))
	defer s.Close()
	if err := measure(context.Background(), server{s.Client(), s.URL, nil}, &progress{}, 1, time.Second); err == nil || !strings.Contains(err.Error(), "anderen Gerät") {
		t.Error(err)
	}
}

// mlabFake ist ein Messserver. Er beendet jede Richtung nach 1,3 Sekunden.
func mlabFake(t *testing.T, m method, down, up string, asked func(string)) string {
	accept := func(w http.ResponseWriter, r *http.Request) *websocket.Conn {
		asked(r.URL.RawQuery)
		c, err := websocket.Accept(w, r, &websocket.AcceptOptions{Subprotocols: []string{m.protocol}})
		if err != nil || c.Subprotocol() != m.protocol {
			t.Error("Protokoll", err)
			return nil
		}
		c.SetReadLimit(-1)
		return c
	}
	mux := http.NewServeMux()
	mux.HandleFunc("/nearest", func(w http.ResponseWriter, r *http.Request) {
		fmt.Fprintf(w, `{"results":[{"location":{"city":"Musterstadt","country":"DE"},"urls":{"%s":"ws://%s/down?token=x","%s":"ws://%s/up?token=x"}}]}`, m.down, r.Host, m.up, r.Host)
	})
	mux.HandleFunc("/down", func(w http.ResponseWriter, r *http.Request) {
		c := accept(w, r)
		until, data := time.Now().Add(1300*time.Millisecond), make([]byte, 8192)
		_ = c.Write(r.Context(), websocket.MessageText, []byte(down))
		for time.Now().Before(until) && c.Write(r.Context(), websocket.MessageBinary, data) == nil {
		}
		_ = c.Close(websocket.StatusNormalClosure, "")
	})
	mux.HandleFunc("/up", func(w http.ResponseWriter, r *http.Request) {
		c := accept(w, r)
		for until := time.Now().Add(1300 * time.Millisecond); time.Now().Before(until); {
			if _, _, err := c.Read(r.Context()); err != nil {
				break
			}
		}
		_ = c.Write(r.Context(), websocket.MessageText, []byte(up))
		_ = c.Close(websocket.StatusNormalClosure, "")
	})
	s := httptest.NewServer(mux)
	t.Cleanup(s.Close)
	return s.URL + "/nearest"
}

func TestMeasuresWithMLab(t *testing.T) {
	t.Parallel()
	for _, c := range []struct {
		m        method
		streams  int
		down, up string
		latency  float64
		rate     int64
	}{
		{single, 1, `{"TCPInfo":{"MinRTT":12340}}`, `{"TCPInfo":{"BytesReceived":25000000,"ElapsedTime":2000000}}`, 12.3, 100_000_000},
		// Drei Verbindungen mit je 100 Mbit/s.
		{multi, 3, `{"TCPInfo":{"MinRTT":8000}}`, `{"Application":{"BytesReceived":25000000},"ElapsedTime":2000000}`, 8, 300_000_000},
	} {
		t.Run(c.m.path, func(t *testing.T) {
			t.Parallel()
			var mu sync.Mutex
			var asked []string
			at := mlabFake(t, c.m, c.down, c.up, func(q string) { mu.Lock(); asked = append(asked, q); mu.Unlock() })
			p := &progress{}
			if err := (&client{agent: "test/1", version: "1", locate: at, anyHost: true}).run(context.Background(), p, c.streams); err != nil {
				t.Fatal(err)
			}
			r := p.fill(result{})
			if sys.Val(r.Place) != "Musterstadt, DE" || sys.Val(r.LatencyMs) != c.latency || sys.Val(r.Up) != c.rate || sys.Val(r.Down) < 1_000_000 {
				t.Errorf("%s", sys.JSON(r))
			}
			want := "token=x"
			if c.streams > 1 {
				want = "token=x&streams=3&cc=bbr&bytes=0&duration=10000&client_name=bastion-rmm&client_version=1"
			}
			if len(asked) != 2*c.streams || slices.ContainsFunc(asked, func(q string) bool { return q != want }) {
				t.Error(asked)
			}
		})
	}
}

func TestOnlyConnectsToMLab(t *testing.T) {
	for at, ok := range map[string]bool{
		"wss://ndt-mlab1-fra01.measurement-lab.org/ndt/v7/download?access_token=x": true,
		"wss://measurement-lab.org.example.com/ndt/v7/download":                    false,
		"ws://ndt-mlab1-fra01.measurement-lab.org/ndt/v7/download":                 false,
		"https://ndt-mlab1-fra01.measurement-lab.org/ndt/v7/download":              false,
	} {
		data := fmt.Sprintf(`{"results":[{"urls":{"%s":"%s","%s":"%s"}}]}`, single.down, at, single.up, at)
		if (parseStation([]byte(data), single, false) != nil) != ok {
			t.Error(at)
		}
	}
	if parseStation([]byte("kein json"), single, false) != nil {
		t.Error("kein JSON")
	}
}

type host struct {
	feature.Host
	url      string
	reported chan result
}

func (h host) Server() (*http.Client, string, http.Header, error) {
	return http.DefaultClient, h.url, login, nil
}
func (h host) Version() string { return "1" }
func (h host) Invoke(_ any, _ string, args ...any) error {
	h.reported <- args[0].(result)
	return nil
}

func TestStop(t *testing.T) {
	t.Parallel()
	h := host{url: ownServerFake(t).URL, reported: make(chan result, 1)}
	do := func(args ...string) feature.Result {
		m := map[string]string{}
		for i := 0; i < len(args); i += 2 {
			m[args[i]] = args[i+1]
		}
		return action(context.Background(), h, feature.Request{Args: m})
	}
	if do("op", "start", "target", "fremd").Ok || do("op", "stop").Ok || do("op", "state").Output != nil {
		t.Error("ohne Messung")
	}
	if r := do("op", "start", "target", "server"); !r.Ok || !strings.Contains(*r.Output, `"FinishedUtc":null`) {
		t.Fatal(r)
	}
	if do("op", "start", "target", "server").Ok {
		t.Error("nur einer zugleich")
	}
	time.Sleep(600 * time.Millisecond)
	start := time.Now()
	r := do("op", "stop")
	var end result
	if err := json.Unmarshal([]byte(*r.Output), &end); err != nil || !r.Ok || !end.Cancelled || end.FinishedUtc == nil || end.Down != nil || sys.Val(end.Error) != "Abgebrochen" || time.Since(start) > 2*time.Second {
		t.Errorf("%+v %s", r, *r.Output)
	}
	if got := <-h.reported; got.Id != end.Id || !got.Cancelled {
		t.Error("nicht gemeldet")
	}
}
