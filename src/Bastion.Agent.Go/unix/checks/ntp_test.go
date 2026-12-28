//go:build unix

package checks

import (
	"context"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"maps"
	"net"
	"os"
	"strings"
	"testing"
	"time"
)

// TestNtpReading prüft dieselben Antworten wie NtpSensorTests.cs.
func TestNtpReading(t *testing.T) {
	var cases []struct {
		Name, Data, Sent string
		TookMs           float64
		Message          *string
		Status           Status
		Values           map[string]float64
	}
	data, err := os.ReadFile("../../../../tests/ntp/cases.json")
	if err != nil || json.Unmarshal(data, &cases) != nil || len(cases) == 0 {
		t.Fatal("cases.json", err)
	}
	number, _ := hex.DecodeString("0123456789abcdef")
	for _, c := range cases {
		packet, _ := hex.DecodeString(c.Data)
		sent, err := time.Parse(time.RFC3339Nano, c.Sent)
		if err != nil {
			t.Fatal(err)
		}
		r := ntpReading("time.example.com", packet, number, sent, time.Duration(c.TookMs*1e6))
		if r == nil || c.Message == nil {
			if r != nil || c.Message != nil {
				t.Errorf("%s: %+v", c.Name, r)
			}
			continue
		}
		if r.Message != *c.Message || r.Status != c.Status || !maps.Equal(r.Values, c.Values) {
			t.Errorf("%s: %+v", c.Name, *r)
		}
	}
}

func TestNtp(t *testing.T) {
	server, err := net.ListenUDP("udp", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	defer func(p uint16) { ntpPort = p }(ntpPort)
	ntpPort = uint16(server.LocalAddr().(*net.UDPAddr).Port)
	go func() {
		q := make([]byte, 100)
		for i := 0; ; i++ {
			_, from, err := server.ReadFromUDP(q)
			if err != nil {
				return
			}
			if i == 0 { // die erste Anfrage geht verloren
				continue
			}
			a := make([]byte, 48)
			a[0], a[1] = 0x24, 2
			_, _ = server.WriteToUDP(a, from) // eine fremde Antwort
			copy(a[24:], q[40:48])
			for _, at := range []int{32, 40} {
				binary.BigEndian.PutUint32(a[at:], uint32(time.Now().Add(5*time.Minute).Unix()+2208988800))
			}
			_, _ = server.WriteToUDP(a, from)
		}
	}()
	in := input{"address": "127.0.0.1", "timeout": "500"}
	r := ntp(context.Background(), in)
	if r.Status != Ok || r.Values["offset"] < 298 || r.Values["offset"] > 301 || !strings.HasSuffix(r.Message, " min nach, verglichen mit 127.0.0.1") {
		t.Errorf("%+v", r)
	}
	silent, err := net.ListenUDP("udp", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer silent.Close()
	ntpPort = uint16(silent.LocalAddr().(*net.UDPAddr).Port)
	if r := ntp(context.Background(), in); r.Status != Unknown || r.Message != "Der Zeitserver 127.0.0.1 antwortet nicht" {
		t.Errorf("%+v", r)
	}
	ctx, stop := context.WithTimeout(context.Background(), 200*time.Millisecond)
	defer stop()
	begun := time.Now()
	if ntp(ctx, in); time.Since(begun) > 450*time.Millisecond {
		t.Error("Der Abbruch wirkt nicht")
	}
}
