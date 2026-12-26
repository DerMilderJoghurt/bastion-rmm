//go:build unix

package discovery

import (
	"context"
	"encoding/base64"
	"errors"
	"fmt"
	"net"
	"net/netip"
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

// flows empfängt NetFlow und IPFIX von Routern und hebt die Pakete auf, bis der Server sie abholt. Gelauscht wird nur, solange der Server
// fragt, und nur Pakete von den Routern zählen, die er nennt.
var flows struct {
	sync.Mutex
	socket  *net.UDPConn
	port    int
	sources map[netip.Addr]bool
	packets []flowPacket
	bytes   int
	dropped int64
	asked   time.Time
}

func flowAction(_ context.Context, _ feature.Host, r feature.Request) feature.Result {
	port, err := strconv.Atoi(r.Args["port"])
	if err != nil || port < 1024 || port > 65535 {
		return feature.Failed(badOrder)
	}
	sources := map[netip.Addr]bool{}
	for text := range strings.SplitSeq(r.Args["sources"], ",") {
		if ip, err := netip.ParseAddr(strings.TrimSpace(text)); err == nil {
			sources[ip.Unmap()] = true
		}
	}
	flows.Lock()
	defer flows.Unlock()
	flows.asked, flows.sources = time.Now(), sources
	if flows.socket != nil && (flows.port != port || len(sources) == 0) {
		stopFlows()
	}
	result := flowAnswer{Packets: flows.packets, Dropped: flows.dropped}
	if result.Packets == nil {
		result.Packets = []flowPacket{}
	}
	flows.packets, flows.bytes, flows.dropped = nil, 0, 0
	if flows.socket == nil && len(sources) > 0 {
		if result.Error = startFlows(port); result.Error != nil {
			text := packJSON(result)
			return feature.Result{Message: *result.Error, Output: &text}
		}
	}
	text := packJSON(result)
	return feature.Result{Ok: true, Output: &text}
}

func startFlows(port int) *string {
	socket, err := net.ListenUDP("udp4", &net.UDPAddr{Port: port})
	if errors.Is(err, syscall.EADDRINUSE) {
		return sys.Ptr(fmt.Sprintf("UDP-Port %d ist an diesem Gerät schon belegt.", port))
	} else if err != nil {
		return sys.Ptr(fmt.Sprintf("UDP-Port %d lässt sich nicht öffnen.", port))
	}
	socket.SetReadBuffer(1 << 20)
	flows.socket, flows.port = socket, port
	logs.Info(source, "NetFlow: empfange an UDP-Port %d", port)
	go receiveFlows(socket)
	return nil
}

func stopFlows() {
	flows.socket.Close()
	flows.socket = nil
	logs.Info(source, "NetFlow: Empfang beendet")
}

func receiveFlows(socket *net.UDPConn) {
	buffer := make([]byte, 65536)
	for {
		socket.SetReadDeadline(time.Now().Add(20 * time.Second))
		n, from, err := socket.ReadFromUDPAddrPort(buffer)
		flows.Lock()
		if flows.socket != socket {
			flows.Unlock()
			return
		}
		switch address := from.Addr().Unmap(); {
		case time.Since(flows.asked) > flowIdle:
			stopFlows()
		case err != nil || !flows.sources[address]:
		case flows.bytes+n > flowBytes:
			flows.dropped++
		default:
			flows.bytes += n
			flows.packets = append(flows.packets, flowPacket{address.String(), time.Now().Unix(), base64.StdEncoding.EncodeToString(buffer[:n])})
		}
		flows.Unlock()
		if err != nil && !errors.Is(err, context.DeadlineExceeded) {
			var timeout net.Error
			if !errors.As(err, &timeout) || !timeout.Timeout() {
				time.Sleep(100 * time.Millisecond)
			}
		}
	}
}
