package main

import (
	"encoding/binary"
	"net"
	"net/netip"
	"os"
	"sync/atomic"
	"time"
)

type echoStatus int

const (
	echoSilent     echoStatus = iota // niemand hat geantwortet
	echoAnswered                     // das Ziel selbst
	echoNoRoute                      // ein Router kennt keinen Weg
	echoProhibited                   // eine Firewall lässt es nicht zu
	echoNobody                       // der Router kennt das Netz, aber dieses Gerät gibt es dort nicht
)

type echoResult struct {
	to, from netip.Addr
	status   echoStatus
}

var echoes atomic.Uint32

// echo schickt einen Ping und wartet auf genau dessen Antwort, sei es vom Ziel oder von einem Router unterwegs.
func echo(ip netip.Addr, limit time.Duration) echoResult {
	result := echoResult{to: ip}
	c, err := net.ListenIP("ip4:icmp", &net.IPAddr{IP: net.IPv4zero})
	if err != nil {
		return result
	}
	defer c.Close()
	_ = c.SetDeadline(time.Now().Add(limit))
	id, number := uint16(os.Getpid()), uint16(echoes.Add(1))
	if _, err := c.WriteToIP(echoRequest(id, number), &net.IPAddr{IP: ip.AsSlice()}); err != nil {
		return result
	}
	buffer := make([]byte, 1500)
	for {
		n, from, err := c.ReadFromIP(buffer)
		if err != nil {
			return result
		}
		if status := echoAnswer(buffer[:n], id, number); status != echoSilent {
			result.status = status
			result.from, _ = netip.AddrFromSlice(from.IP.To4())
			return result
		}
	}
}

// echoAnswer liest eine ICMP-Nachricht. Ein Router schickt mit seiner Meldung den Anfang des Pings zurück, auf den sie sich bezieht.
func echoAnswer(m []byte, id, number uint16) echoStatus {
	ours := func(m []byte) bool {
		return len(m) >= 8 && binary.BigEndian.Uint16(m[4:]) == id && binary.BigEndian.Uint16(m[6:]) == number
	}
	if len(m) < 8 {
		return echoSilent
	}
	switch m[0] {
	case 0:
		if ours(m) {
			return echoAnswered
		}
	case 3:
		inner := m[8:]
		if len(inner) < 20 || inner[9] != 1 {
			return echoSilent
		}
		header := int(inner[0]&15) * 4
		if header < 20 || len(inner) < header || !ours(inner[header:]) {
			return echoSilent
		}
		switch m[1] {
		case 0, 6, 11:
			return echoNoRoute
		case 9, 10, 13:
			return echoProhibited
		}
		return echoNobody
	}
	return echoSilent
}

func echoRequest(id, number uint16) []byte {
	m := make([]byte, 40)
	m[0] = 8
	binary.BigEndian.PutUint16(m[4:], id)
	binary.BigEndian.PutUint16(m[6:], number)
	copy(m[8:], "bastion")
	sum := uint32(0)
	for i := 0; i < len(m); i += 2 {
		sum += uint32(binary.BigEndian.Uint16(m[i:]))
	}
	for sum > 0xffff {
		sum = sum>>16 + sum&0xffff
	}
	binary.BigEndian.PutUint16(m[2:], ^uint16(sum))
	return m
}
