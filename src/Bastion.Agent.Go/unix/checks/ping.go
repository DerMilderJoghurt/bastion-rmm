//go:build unix

package checks

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"math/rand/v2"
	"net"
	"net/netip"
	"os"
	"slices"
	"strings"
	"syscall"
	"time"
)

const pingPause = 250 * time.Millisecond

// ping schickt ein paar Pings an eine Adresse und misst Antwortzeit und Paketverlust.
func ping(ctx context.Context, in input) Reading {
	host, count, timeout := in["address"], int(in.number("count", 4)), time.Duration(in.number("timeout", 1000))*time.Millisecond
	lost := func(message string) Reading {
		return Reading{Message: message, Values: map[string]float64{"loss": 100}, Status: Bad}
	}
	address, err := netip.ParseAddr(host)
	if err != nil {
		// Ein nicht auflösbarer Name ist für den, der die Adresse braucht, dasselbe wie keine Antwort.
		if address = resolve(ctx, host); !address.IsValid() {
			return lost("Der Name " + host + " ließ sich nicht auflösen")
		}
	}
	p, err := openPinger(address.Unmap())
	if err != nil {
		return unknown("Ping geht auf diesem Gerät nicht: " + reason(err))
	}
	defer p.conn.Close()
	var times []float64
	for i := range count {
		if i > 0 && !pause(ctx, pingPause) || ctx.Err() != nil {
			break
		}
		took, err := p.send(ctx, uint16(i+1), timeout)
		if errors.Is(err, os.ErrPermission) {
			return unknown("Ping geht auf diesem Gerät nicht: " + reason(err))
		}
		// „Netz nicht erreichbar“ und Ähnliches heißt auch nur: keine Antwort.
		if err == nil && took > 0 {
			times = append(times, float64(took.Microseconds())/1000)
		}
	}
	if len(times) == 0 {
		return lost("Keine Antwort von " + host)
	}
	mean := average(times)
	return Reading{Message: fmt.Sprintf("%d/%d Antworten, Ø %s ms", len(times), count, strings.Replace(fmt.Sprintf("%.1f", mean), ".", ",", 1)),
		Values: map[string]float64{"avg": round(mean, 2), "max": round(slices.Max(times), 2), "min": round(slices.Min(times), 2), "loss": round(100*float64(count-len(times))/float64(count), 1)}}
}

func reason(err error) string {
	var errno syscall.Errno
	if errors.As(err, &errno) {
		return errno.Error()
	}
	return err.Error()
}

// resolve nimmt IPv4 zuerst, wie es auch das Programm ping meist hält.
func resolve(ctx context.Context, host string) netip.Addr {
	found, _ := net.DefaultResolver.LookupNetIP(ctx, "ip", host)
	for i := range found {
		found[i] = found[i].Unmap()
	}
	if i := slices.IndexFunc(found, netip.Addr.Is4); i >= 0 {
		return found[i]
	}
	if len(found) > 0 {
		return found[0]
	}
	return netip.Addr{}
}

type pinger struct {
	conn          net.PacketConn
	to            *net.IPAddr
	id            uint16
	request, back byte
}

func openPinger(to netip.Addr) (*pinger, error) {
	p := &pinger{to: &net.IPAddr{IP: to.AsSlice(), Zone: to.Zone()}, id: uint16(rand.Uint32()), request: 8}
	network, local := "ip4:icmp", "0.0.0.0"
	if to.Is6() {
		// Die Prüfsumme rechnet bei ICMPv6 der Kernel.
		network, local, p.request, p.back = "ip6:ipv6-icmp", "::", 128, 129
	}
	var err error
	p.conn, err = net.ListenPacket(network, local)
	return p, err
}

func (p *pinger) message(number uint16) []byte {
	message := make([]byte, 40)
	message[0] = p.request
	binary.BigEndian.PutUint16(message[4:], p.id)
	binary.BigEndian.PutUint16(message[6:], number)
	copy(message[8:], "bastion")
	if p.back == 0 {
		binary.BigEndian.PutUint16(message[2:], checksum(message))
	}
	return message
}

// send wartet auf die Antwort auf genau diesen Ping. 0 = keine.
func (p *pinger) send(ctx context.Context, number uint16, timeout time.Duration) (time.Duration, error) {
	message := p.message(number)
	begun := time.Now()
	end := begun.Add(timeout)
	if limit, ok := ctx.Deadline(); ok && limit.Before(end) {
		end = limit
	}
	_ = p.conn.SetDeadline(end)
	if _, err := p.conn.WriteTo(message, p.to); err != nil {
		return 0, err
	}
	buffer := make([]byte, 1500)
	for {
		n, _, err := p.conn.ReadFrom(buffer)
		if err != nil {
			return 0, nil
		}
		if n >= 8 && buffer[0] == p.back && binary.BigEndian.Uint16(buffer[4:]) == p.id && binary.BigEndian.Uint16(buffer[6:]) == number {
			return max(time.Since(begun), 1), nil
		}
	}
}

func checksum(m []byte) uint16 {
	sum := uint32(0)
	for i := 0; i < len(m); i += 2 {
		sum += uint32(binary.BigEndian.Uint16(m[i:]))
	}
	for sum > 0xffff {
		sum = sum>>16 + sum&0xffff
	}
	return ^uint16(sum)
}

func pause(ctx context.Context, d time.Duration) bool {
	select {
	case <-ctx.Done():
		return false
	case <-time.After(d):
		return true
	}
}
