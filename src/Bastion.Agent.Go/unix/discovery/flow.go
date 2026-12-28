//go:build unix

package discovery

import (
	"context"
	"encoding/base64"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"slices"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

type flowAnswer struct {
	Packets []flowPacket
	Dropped int64
	Error   *string
}

type flowPacket struct {
	From   string
	AtUnix int64
	Data   string
}

const (
	flowIdle  = 5 * time.Minute
	flowBytes = 3 << 20
)

// collector hebt UDP-Pakete auf, bis der Server sie abholt. Gelauscht wird nur, solange der Server fragt, und nur Pakete von den Absendern
// zählen, die er nennt.
type collector struct {
	what    string
	allowed func(port int) bool

	asking sync.Mutex // Nur ein Auftrag zur Zeit, denn Namen aufzulösen kann dauern.
	names  map[string][]netip.Addr

	sync.Mutex
	socket  *net.UDPConn
	port    int
	sources map[netip.Addr][]string // Adresse und die Absender, die der Server dafür genannt hat
	packets []flowPacket
	bytes   int
	dropped int64
	asked   time.Time
}

// flows empfängt NetFlow und IPFIX von Routern, traps Meldungen, die Geräte von sich aus schicken (SNMP-Traps, ab 0.105.0).
var (
	flows = &collector{what: "NetFlow", allowed: func(port int) bool { return port >= 1024 }}
	traps = &collector{what: "SNMP-Meldungen", allowed: func(port int) bool { return port == 162 || port >= 1024 }}
)

func (c *collector) action(ctx context.Context, _ feature.Host, r feature.Request) feature.Result {
	port, err := strconv.Atoi(r.Args["port"])
	if err != nil || port > 65535 || !c.allowed(port) {
		return feature.Failed(badOrder)
	}
	c.asking.Lock()
	defer c.asking.Unlock()
	sources, given := map[netip.Addr][]string{}, 0
	for text := range strings.SplitSeq(r.Args["sources"], ",") {
		if text = strings.TrimSpace(text); text == "" {
			continue
		}
		given++
		for _, ip := range c.find(ctx, text) {
			if !slices.Contains(sources[ip], text) {
				sources[ip] = append(sources[ip], text)
			}
		}
	}
	c.Lock()
	defer c.Unlock()
	c.asked, c.sources = time.Now(), sources
	if c.socket != nil && (c.port != port || given == 0) {
		c.stop()
	}
	result := flowAnswer{Packets: c.packets, Dropped: c.dropped}
	if result.Packets == nil {
		result.Packets = []flowPacket{}
	}
	c.packets, c.bytes, c.dropped = nil, 0, 0
	if c.socket == nil && given > 0 {
		if result.Error = c.start(port); result.Error != nil {
			text := packJSON(result)
			return feature.Result{Message: *result.Error, Output: &text}
		}
	}
	text := packJSON(result)
	return feature.Result{Ok: true, Output: &text}
}

// find löst einen Namen auf. Geht das gerade nicht, gilt die Adresse vom letzten Mal.
func (c *collector) find(ctx context.Context, name string) []netip.Addr {
	if ip, err := netip.ParseAddr(name); err == nil {
		return []netip.Addr{ip.Unmap()}
	}
	ctx, cancel := context.WithTimeout(ctx, 5*time.Second)
	defer cancel()
	ips, err := net.DefaultResolver.LookupNetIP(ctx, "ip4", name)
	if err != nil {
		if len(c.names[name]) == 0 {
			logs.Warn(source, "%s: %s lässt sich nicht auflösen", c.what, name)
		}
		return c.names[name]
	}
	for i := range ips {
		ips[i] = ips[i].Unmap()
	}
	if c.names == nil {
		c.names = map[string][]netip.Addr{}
	}
	c.names[name] = ips
	return ips
}

func (c *collector) start(port int) *string {
	socket, err := net.ListenUDP("udp4", &net.UDPAddr{Port: port})
	if errors.Is(err, syscall.EADDRINUSE) {
		return sys.Ptr(fmt.Sprintf("UDP-Port %d ist an diesem Gerät schon belegt.", port))
	} else if err != nil {
		return sys.Ptr(fmt.Sprintf("UDP-Port %d lässt sich nicht öffnen.", port))
	}
	socket.SetReadBuffer(1 << 20)
	c.socket, c.port = socket, port
	logs.Info(source, "%s: empfange an UDP-Port %d", c.what, port)
	go c.receive(socket)
	return nil
}

func (c *collector) stop() {
	c.socket.Close()
	c.socket = nil
	logs.Info(source, "%s: Empfang beendet", c.what)
}

func (c *collector) receive(socket *net.UDPConn) {
	buffer := make([]byte, 65536)
	for {
		socket.SetReadDeadline(time.Now().Add(20 * time.Second))
		n, from, err := socket.ReadFromUDPAddrPort(buffer)
		c.Lock()
		if c.socket != socket {
			c.Unlock()
			return
		}
		switch names := c.sources[from.Addr().Unmap()]; {
		case time.Since(c.asked) > flowIdle:
			c.stop()
		case err != nil || len(names) == 0:
		case c.bytes+n > flowBytes:
			c.dropped++
		default:
			c.bytes += n * len(names)
			for _, name := range names {
				c.packets = append(c.packets, flowPacket{name, time.Now().Unix(), base64.StdEncoding.EncodeToString(buffer[:n])})
			}
		}
		c.Unlock()
		if err != nil && !errors.Is(err, context.DeadlineExceeded) {
			var timeout net.Error
			if !errors.As(err, &timeout) || !timeout.Timeout() {
				time.Sleep(100 * time.Millisecond)
			}
		}
	}
}
