//go:build unix

package discovery

import (
	"context"
	"encoding/binary"
	"net"
	"net/netip"
	"os"
	"sync"
	"time"

	"bastion-agent/logs"
)

// pinger verschickt Pings über einen gemeinsamen Zugang (ICMP). Den gibt das System nur an root. Ohne ihn, zum Beispiel in einem Container
// ohne das Recht dazu, antwortet niemand. Der Versuch stößt dann wenigstens noch die Suche nach der MAC-Adresse an.
type pinger struct {
	conn    *net.IPConn
	id      uint16
	mu      sync.Mutex
	next    uint16
	waiting map[uint16]wait
}

type wait struct {
	ip   netip.Addr
	done chan struct{}
}

func newPinger() *pinger {
	p := &pinger{id: uint16(os.Getpid()) ^ uint16(time.Now().UnixNano()>>10), waiting: map[uint16]wait{}}
	conn, err := net.ListenIP("ip4:icmp", nil)
	if err != nil {
		logs.Info(source, "Ping ist hier nicht möglich: %v", err)
		return p
	}
	p.conn = conn
	go p.read()
	return p
}

func (p *pinger) close() {
	if p.conn != nil {
		p.conn.Close()
	}
}

func (p *pinger) read() {
	buffer := make([]byte, 1500)
	for {
		n, from, err := p.conn.ReadFromIP(buffer)
		if err != nil {
			return
		}
		ip, _ := netip.AddrFromSlice(from.IP)
		const reply = 0
		if n < 8 || buffer[0] != reply || binary.BigEndian.Uint16(buffer[4:]) != p.id {
			continue
		}
		number := binary.BigEndian.Uint16(buffer[6:])
		p.mu.Lock()
		if w, ok := p.waiting[number]; ok && w.ip == ip.Unmap() {
			close(w.done)
			delete(p.waiting, number)
		}
		p.mu.Unlock()
	}
}

// echo baut die Anfrage samt Prüfsumme.
func echo(id, number uint16) []byte {
	const request = 8
	m := make([]byte, 8+32)
	m[0] = request
	binary.BigEndian.PutUint16(m[4:], id)
	binary.BigEndian.PutUint16(m[6:], number)
	copy(m[8:], "abcdefghijklmnopqrstuvwabcdefghi")
	var sum uint32
	for i := 0; i < len(m); i += 2 {
		sum += uint32(binary.BigEndian.Uint16(m[i:]))
	}
	sum = sum>>16 + sum&0xFFFF
	sum += sum >> 16
	binary.BigEndian.PutUint16(m[2:], ^uint16(sum))
	return m
}

func (p *pinger) ping(ctx context.Context, ip netip.Addr, timeout time.Duration) (time.Duration, bool) {
	if p.conn == nil {
		if c, err := net.Dial("udp4", netip.AddrPortFrom(ip, 9).String()); err == nil {
			_, _ = c.Write([]byte{0})
			c.Close()
		}
		return 0, false
	}
	w := wait{ip, make(chan struct{})}
	p.mu.Lock()
	p.next++
	number := p.next
	p.waiting[number] = w
	p.mu.Unlock()
	defer func() {
		p.mu.Lock()
		delete(p.waiting, number)
		p.mu.Unlock()
	}()
	start := time.Now()
	if _, err := p.conn.WriteToIP(echo(p.id, number), &net.IPAddr{IP: ip.AsSlice()}); err != nil {
		return 0, false
	}
	limit := time.NewTimer(timeout)
	defer limit.Stop()
	select {
	case <-w.done:
		return time.Since(start), true
	case <-limit.C:
	case <-ctx.Done():
	}
	return 0, false
}
