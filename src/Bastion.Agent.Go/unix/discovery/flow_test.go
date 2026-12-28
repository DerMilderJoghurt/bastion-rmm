//go:build unix

package discovery

import (
	"bytes"
	"compress/gzip"
	"context"
	"encoding/base64"
	"encoding/json"
	"net"
	"strconv"
	"testing"
	"time"

	"bastion-agent/feature"
)

// Nimmt nur an, was von einem genannten Absender kommt, und hört auf, wenn der Server niemanden mehr nennt.
func TestTraps(t *testing.T) {
	free, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	port := free.LocalAddr().(*net.UDPAddr).Port
	free.Close()
	ask := func(sources string) (feature.Result, flowAnswer) {
		t.Helper()
		result := traps.action(context.Background(), nil, feature.Request{Args: map[string]string{"port": strconv.Itoa(port), "sources": sources}})
		var answer flowAnswer
		if result.Output != nil {
			packed, _ := base64.StdEncoding.DecodeString(*result.Output)
			zip, err := gzip.NewReader(bytes.NewReader(packed))
			if err != nil {
				t.Fatal(err)
			}
			if err := json.NewDecoder(zip).Decode(&answer); err != nil {
				t.Fatal(err)
			}
		}
		return result, answer
	}
	defer ask("")
	if result, answer := ask("127.0.0.1"); !result.Ok || len(answer.Packets) != 0 {
		t.Fatal(result.Message, answer)
	}
	send := func(from string) {
		socket, err := net.DialUDP("udp4", &net.UDPAddr{IP: net.ParseIP(from)}, &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: port})
		if err != nil {
			t.Skip(err)
		}
		defer socket.Close()
		socket.Write([]byte("trap von " + from))
	}
	send("127.0.0.2")
	send("127.0.0.1")
	var packets []flowPacket
	for range 50 {
		_, answer := ask("127.0.0.1")
		if packets = append(packets, answer.Packets...); len(packets) > 0 {
			break
		}
		time.Sleep(20 * time.Millisecond)
	}
	if len(packets) != 1 || packets[0].From != "127.0.0.1" || packets[0].Data != base64.StdEncoding.EncodeToString([]byte("trap von 127.0.0.1")) {
		t.Fatal(packets)
	}

	if result, _ := ask(""); !result.Ok {
		t.Fatal(result.Message)
	}
	again, err := net.ListenUDP("udp4", &net.UDPAddr{Port: port})
	if err != nil {
		t.Fatal("der Port ist noch belegt:", err)
	}
	defer again.Close()
	if result, _ := ask("127.0.0.1"); result.Ok || result.Message == "" {
		t.Error("ein belegter Port muss gemeldet werden")
	}
	// Unter 1024 nur der Port für SNMP-Traps.
	for port, allowed := range map[int]bool{162: true, 53: false, 2055: true} {
		equal(t, allowed, traps.allowed(port))
	}
}
