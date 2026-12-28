//go:build unix

package checks

import (
	"bytes"
	"cmp"
	"context"
	"crypto/rand"
	"encoding/binary"
	"math"
	"net"
	"net/netip"
	"slices"
	"strconv"
	"time"
)

// Gegenstück zum Sensor in Bastion.Sensors.Ntp. Meldungen und Messwerte sind dieselben, tests/ntp/cases.json prüft beide.

const (
	ntpTries = 3 // UDP darf verloren gehen
	ntpPause = time.Second
	ntpSize  = 48
)

var ntpPort uint16 = 123 // die Tests nehmen einen anderen

// ntp fragt einen Zeitserver und vergleicht die Uhr des Geräts mit ihm. Er liest nur, die Uhr stellt er nie. Ohne brauchbare Antwort ist es keine
// Messung („Unbekannt“), denn über die Uhr sagt das nichts.
func ntp(ctx context.Context, in input) Reading {
	server, timeout := in["address"], time.Duration(in.number("timeout", 3000))*time.Millisecond
	addresses := ntpAddresses(ctx, server)
	if len(addresses) == 0 {
		return unknown("Der Name " + server + " ließ sich nicht auflösen")
	}
	for i := range ntpTries {
		if i > 0 && !pause(ctx, ntpPause) {
			break
		}
		// Hinter einem Namen stehen oft mehrere Server, dann ist beim nächsten Versuch der nächste dran.
		if r := askNtp(ctx, server, netip.AddrPortFrom(addresses[i%len(addresses)], ntpPort), timeout); r != nil {
			return *r
		}
	}
	return unknown("Der Zeitserver " + server + " antwortet nicht")
}

// ntpAddresses nimmt IPv4 zuerst, wie die anderen Sensoren.
func ntpAddresses(ctx context.Context, host string) []netip.Addr {
	if a, err := netip.ParseAddr(host); err == nil {
		return []netip.Addr{a.Unmap()}
	}
	found, _ := net.DefaultResolver.LookupNetIP(ctx, "ip", host)
	for i := range found {
		found[i] = found[i].Unmap()
	}
	slices.SortStableFunc(found, func(a, b netip.Addr) int { return cmp.Compare(a.BitLen(), b.BitLen()) })
	return found
}

func askNtp(ctx context.Context, server string, to netip.AddrPort, timeout time.Duration) *Reading {
	ctx, stop := context.WithTimeout(ctx, timeout)
	defer stop()
	conn, err := (&net.Dialer{}).DialContext(ctx, "udp", to.String())
	if err != nil {
		return nil
	}
	defer conn.Close()
	defer context.AfterFunc(ctx, func() { _ = conn.SetDeadline(time.Unix(1, 0)) })()
	question := make([]byte, ntpSize)
	question[0] = 0x23 // Version 4, Anfrage eines Clients
	// Statt der eigenen Uhrzeit eine Zufallszahl: Der Server schickt sie zurück, und nur daran ist seine Antwort zu erkennen.
	number := question[40:]
	_, _ = rand.Read(number)
	// time.Since rechnet mit der Stoppuhr, damit ein Stellen der Uhr mitten in der Messung nicht stört.
	sent := time.Now()
	if _, err := conn.Write(question); err != nil {
		return nil
	}
	buffer := make([]byte, 1500)
	for {
		n, err := conn.Read(buffer)
		if err != nil {
			return nil
		}
		if r := ntpReading(server, buffer[:n], number, sent.Round(0), time.Since(sent)); r != nil {
			return r
		}
	}
}

// ntpReading ergibt nil, wenn das keine Antwort auf diese Frage ist. sent ist die Uhr des Geräts beim Abschicken, took die Dauer bis zur Antwort.
func ntpReading(server string, data, number []byte, sent time.Time, took time.Duration) *Reading {
	if len(data) < ntpSize || data[0]&7 != 4 || !bytes.Equal(data[24:32], number) {
		return nil
	}
	stratum := data[1]
	if code := string(data[12:16]); stratum == 0 && (code == "DENY" || code == "RSTR" || code == "RATE") {
		r := unknown("Der Zeitserver " + server + " lehnt die Anfrage ab")
		return &r
	}
	if data[0]>>6 == 3 || stratum == 0 || stratum > 15 || binary.BigEndian.Uint64(data[40:]) == 0 {
		r := unknown("Der Zeitserver " + server + " hat selbst keine verlässliche Zeit")
		return &r
	}
	received, answered := ntpTime(data[32:]), ntpTime(data[40:])
	ahead := -(received.Sub(sent)/2 + answered.Sub(sent.Add(took))/2) // der Weg hin und zurück gilt als gleich lang
	delay := max(0, took-answered.Sub(received))
	message := "Uhr geht genau, verglichen mit " + server
	if amount := ntpAmount(ahead.Abs()); amount != "0 ms" {
		way := "nach"
		if ahead > 0 {
			way = "vor"
		}
		message = "Uhr geht " + amount + " " + way + ", verglichen mit " + server
	}
	return &Reading{Message: message, Values: map[string]float64{"offset": round(ahead.Abs().Seconds(), 3), "delay": milliseconds(delay), "stratum": float64(stratum)}}
}

// ntpTime liest Sekunden seit 1900 mit 32 Bit und danach ebenso viel für den Bruchteil. 2036 fängt die Zählung von vorn an: Kleine Zahlen gehören schon
// zur nächsten Runde.
func ntpTime(data []byte) time.Time {
	const since1900 = 2208988800
	seconds := int64(binary.BigEndian.Uint32(data))
	if seconds < 1<<31 {
		seconds += 1 << 32
	}
	return time.Unix(seconds-since1900, int64(uint64(binary.BigEndian.Uint32(data[4:]))*1e9>>32))
}

func ntpAmount(d time.Duration) string {
	one := func(v float64) string { return comma(round(v, 1)) }
	switch {
	case d < time.Second:
		return strconv.Itoa(int(math.RoundToEven(float64(d)/1e6))) + " ms"
	case d < 120*time.Second:
		return one(d.Seconds()) + " s"
	case d < 120*time.Minute:
		return one(d.Minutes()) + " min"
	case d < 48*time.Hour:
		return one(d.Hours()) + " h"
	}
	return one(d.Hours()/24) + " d"
}
