package main

import (
	"context"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"slices"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
)

// SSH, RDP und VPN: öffnet im Auftrag des Technikers TCP- und UDP-Verbindungen zum Gerät selbst oder in seine Netze und reicht die Daten
// durch. Die Pakete des VPN zerlegt schon der PC des Technikers, das Gerät braucht also weder Treiber noch Route. Siehe RemoteNetProtocol.cs.
const (
	netOpen       = 0xA0
	netData       = 0xA1
	netEOF        = 0xA2
	netClose      = 0xA3
	netWindow     = 0xA4
	netPing       = 0xA5
	netHello      = 0xB0
	netOpened     = 0xB1
	netAgentData  = 0xB2
	netAgentEOF   = 0xB3
	netAgentClose = 0xB4
	netAgentWin   = 0xB5
	netPong       = 0xB6

	netTCP       = 6
	netUDP       = 17
	netChunk     = 32 * 1024
	netCredit    = 1 << 20 // Fenster je Verbindung und Richtung
	netMaxFlows  = 1024
	netMaxPings  = 64
	netDialLimit = 10 * time.Second
	udpIdle      = 2 * time.Minute
	dnsPort      = 53
)

// ---- Was erlaubt ist ----

// netScope sagt, was eine Verbindung erreichen darf: einen Port des Geräts, das ganze Gerät, auch seine Netze oder einen Port eines anderen Geräts.
// Welcher Umfang es ist, legt allein der Server fest.
type netScope struct {
	address  netip.Addr
	networks []netip.Prefix
	port     uint16 // nur dieser TCP-Port, 0 = alle
	host     netip.Addr
	dns      []netip.Addr
	domains  []string
}

var errChoose = errors.New("auf einer Firewall oder einem Router muss jedes Netz ausdrücklich gewählt werden")

func parseScope(option string, read func() localNetwork) (*netScope, error) {
	switch {
	case option == "device":
		return &netScope{address: read().address}, nil
	case option == "network":
		n := read()
		if len(n.networks) == 0 && len(n.offered) > 0 {
			return nil, errChoose
		}
		return &netScope{address: n.address, networks: n.networks, dns: n.dns, domains: n.domains}, nil
	case strings.HasPrefix(option, "network:"):
		n := read()
		if networks := n.chosen(option[8:]); len(networks) > 0 {
			return &netScope{address: n.address, networks: networks, dns: n.dns, domains: n.domains}, nil
		}
		if len(n.networks) == 0 && len(n.offered) > 0 && strings.Trim(option[8:], "=,") == "" {
			return nil, errChoose
		}
		return nil, errors.New("keines der gewählten Netze ist möglich")
	case strings.HasPrefix(option, "port:"):
		if p, err := strconv.ParseUint(option[5:], 10, 16); err == nil && p != 0 {
			return &netScope{address: read().address, port: uint16(p)}, nil
		}
	case strings.HasPrefix(option, "host:"):
		parts := strings.SplitN(option[5:], ":", 3)
		target, err := netip.ParseAddrPort(strings.Join(parts[:min(len(parts), 2)], ":"))
		if err != nil || !target.Addr().Is4() || target.Port() == 0 {
			break
		}
		var networks []netip.Prefix
		if len(parts) == 3 {
			extra, ok := extraNetwork(parts[2])
			if !ok {
				break
			}
			networks = []netip.Prefix{extra}
		}
		n := read()
		networks = slices.Concat(networks, n.networks, n.offered)
		if !slices.ContainsFunc(networks, func(p netip.Prefix) bool { return containsHost(p, target.Addr()) }) {
			return nil, fmt.Errorf("%s liegt in keinem Netz dieses Geräts", target.Addr())
		}
		return &netScope{address: target.Addr(), host: target.Addr(), port: target.Port()}, nil
	}
	return nil, errors.New("ungültige Netzverbindung")
}

// targets nennt die Adressen, die für ein Ziel zu versuchen sind. Leer heißt: nicht erlaubt.
func (s *netScope) targets(ip netip.Addr, port uint16, protocol byte) []netip.Addr {
	if s.port != 0 && (port != s.port || protocol != netTCP) {
		return nil
	}
	if s.host.IsValid() {
		if ip.IsUnspecified() || ip == s.host {
			return []netip.Addr{s.host}
		}
		return nil
	}
	if ip.IsUnspecified() || ip == s.address {
		// Manche Dienste lauschen nur auf der Adresse im Netz, andere nur auf 127.0.0.1.
		loopback := netip.AddrFrom4([4]byte{127, 0, 0, 1})
		if !s.address.IsValid() {
			return []netip.Addr{loopback}
		}
		return []netip.Addr{s.address, loopback}
	}
	if port == dnsPort && (protocol == netTCP || protocol == netUDP) && slices.Contains(s.dns, ip) ||
		slices.ContainsFunc(s.networks, func(p netip.Prefix) bool { return containsHost(p, ip) }) {
		return []netip.Addr{ip}
	}
	return nil
}

func (s *netScope) String() string {
	switch {
	case s.host.IsValid():
		return fmt.Sprintf("%s, Port %d", s.host, s.port)
	case s.port != 0:
		return fmt.Sprintf("Port %d", s.port)
	case len(s.networks) > 0:
		return strings.Join(texts(s.networks), ", ")
	}
	return "nur das Gerät"
}

func texts[T fmt.Stringer](list []T) []string {
	out := []string{}
	for _, v := range list {
		out = append(out, v.String())
	}
	return out
}

// ---- Verbindungen ----

type netSession struct {
	c     feature.Channel
	scope *netScope
	ctx   context.Context
	mu    sync.Mutex
	flows map[uint32]*netFlow
	pings atomic.Int32
}

// netFlow ist eine Verbindung. Der PC sendet höchstens ein Fenster voraus, die Warteschlange bleibt dadurch klein.
type netFlow struct {
	ctx    context.Context
	cancel context.CancelFunc
	mu     sync.Mutex
	inbox  [][]byte // nil heißt: der PC sendet nichts mehr
	queued int
	credit int
	wake   chan struct{} // Daten da
	room   chan struct{} // der PC nimmt wieder Daten an
}

func signalTo(c chan struct{}) {
	select {
	case c <- struct{}{}:
	default:
	}
}

func (f *netFlow) push(data []byte) bool {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.queued += len(data); f.queued > netCredit+256*1024 {
		return false
	}
	f.inbox = append(f.inbox, data)
	signalTo(f.wake)
	return true
}

func (f *netFlow) pop() ([]byte, error) {
	for {
		f.mu.Lock()
		if len(f.inbox) > 0 {
			data := f.inbox[0]
			f.inbox = f.inbox[1:]
			f.queued -= len(data)
			f.mu.Unlock()
			return data, nil
		}
		f.mu.Unlock()
		select {
		case <-f.wake:
		case <-f.ctx.Done():
			return nil, f.ctx.Err()
		}
	}
}

func (f *netFlow) grant(n int) {
	f.mu.Lock()
	f.credit = min(f.credit+n, netCredit)
	f.mu.Unlock()
	signalTo(f.room)
}

func (f *netFlow) spend(n int) {
	f.mu.Lock()
	f.credit -= n
	f.mu.Unlock()
}

// allowance wartet, bis der PC wieder Daten annimmt.
func (f *netFlow) allowance() (int, error) {
	for {
		f.mu.Lock()
		n := f.credit
		f.mu.Unlock()
		if n > 0 {
			return min(n, netChunk), nil
		}
		select {
		case <-f.room:
		case <-f.ctx.Done():
			return 0, f.ctx.Err()
		}
	}
}

func netChannel(ctx context.Context, _ feature.Host, c feature.Channel, option string) error {
	scope, err := parseScope(option, readLocalNetwork)
	if err != nil {
		return err
	}
	ctx, stop := context.WithCancel(ctx)
	defer stop()
	logs.Info("Netz", "Verbindung geöffnet (%s)", scope)
	defer logs.Info("Netz", "Verbindung geschlossen (%s)", scope)
	return (&netSession{c: c, scope: scope, ctx: ctx, flows: map[uint32]*netFlow{}}).run()
}

func (s *netSession) run() error {
	hello := map[string]any{"address": nil, "networks": texts(s.scope.networks), "dns": texts(s.scope.dns), "domains": s.scope.domains}
	if s.scope.address.IsValid() {
		hello["address"] = s.scope.address.String()
	}
	data, _ := json.Marshal(hello)
	if err := s.c.SendID(netHello, 0, data); err != nil {
		return err
	}
	for {
		m, err := s.c.Receive(s.ctx)
		if err != nil {
			return err
		}
		if len(m) >= 5 {
			s.handle(m[0], binary.LittleEndian.Uint32(m[1:]), m[5:])
		}
	}
}

func (s *netSession) handle(kind byte, id uint32, body []byte) {
	s.mu.Lock()
	f := s.flows[id]
	count := len(s.flows)
	s.mu.Unlock()
	switch {
	case kind == netOpen && len(body) == 7 && f == nil:
		if count >= netMaxFlows {
			_ = s.c.SendID(netAgentClose, id, []byte("Zu viele gleichzeitige Verbindungen."))
			return
		}
		f = &netFlow{credit: netCredit, wake: make(chan struct{}, 1), room: make(chan struct{}, 1)}
		f.ctx, f.cancel = context.WithCancel(s.ctx)
		s.mu.Lock()
		s.flows[id] = f
		s.mu.Unlock()
		go s.serve(id, f, body[0], netip.AddrFrom4([4]byte(body[1:5])), binary.BigEndian.Uint16(body[5:]))
	case kind == netData && f != nil:
		if !f.push(slices.Clone(body)) {
			f.cancel()
		}
	case kind == netEOF && f != nil:
		f.push(nil)
	case kind == netClose && f != nil:
		f.cancel()
	case kind == netWindow && f != nil && len(body) == 4:
		f.grant(int(min(binary.LittleEndian.Uint32(body), netCredit)))
	case kind == netPing && len(body) == 4:
		go s.ping(id, netip.AddrFrom4([4]byte(body)))
	}
}

func (s *netSession) serve(id uint32, f *netFlow, protocol byte, ip netip.Addr, port uint16) {
	reason := ""
	defer func() {
		if p := recover(); p != nil {
			logs.Error("Netz", "%v", p)
		}
		f.cancel()
		s.mu.Lock()
		delete(s.flows, id)
		s.mu.Unlock()
		_ = s.c.SendID(netAgentClose, id, []byte(reason))
	}()
	targets := s.scope.targets(ip, port, protocol)
	if len(targets) == 0 {
		reason = "Dieses Ziel ist über diese Verbindung nicht erlaubt."
		return
	}
	target, err := dialFirst(f.ctx, protocol, targets, port)
	if err == nil {
		defer target.Close()
		// Bricht eine Seite ab, endet damit auch ein wartendes Lesen oder Schreiben.
		defer context.AfterFunc(f.ctx, func() { target.Close() })()
		if err = s.c.SendID(netOpened, id, nil); err == nil {
			if protocol == netUDP {
				err = s.pumpUDP(id, f, target)
			} else {
				err = s.pumpTCP(id, f, target.(*net.TCPConn))
			}
		}
	}
	if err != nil && f.ctx.Err() == nil {
		reason = netReason(err)
	}
}

func netReason(err error) string {
	switch {
	case errors.Is(err, syscall.ECONNREFUSED):
		return "Der Port ist geschlossen."
	case errors.Is(err, os.ErrDeadlineExceeded), errors.Is(err, context.DeadlineExceeded), errors.Is(err, syscall.ETIMEDOUT):
		return "Das Ziel antwortet nicht."
	case errors.Is(err, syscall.EHOSTUNREACH), errors.Is(err, syscall.ENETUNREACH), errors.Is(err, syscall.EHOSTDOWN):
		return "Das Ziel ist nicht erreichbar."
	case errors.Is(err, syscall.ECONNRESET), errors.Is(err, syscall.EPIPE):
		return "Das Ziel hat die Verbindung beendet."
	}
	return tool.Clip(tool.Clean(err.Error()), 200)
}

func dialFirst(ctx context.Context, protocol byte, targets []netip.Addr, port uint16) (conn net.Conn, err error) {
	network := map[byte]string{netTCP: "tcp4", netUDP: "udp4"}[protocol]
	if network == "" {
		return nil, errors.New("Dieses Protokoll kennt der Agent nicht.")
	}
	d := net.Dialer{Timeout: netDialLimit}
	for _, ip := range targets {
		if conn, err = d.DialContext(ctx, network, netip.AddrPortFrom(ip, port).String()); err == nil || ctx.Err() != nil {
			return conn, err
		}
	}
	return nil, err
}

// pumpTCP endet, wenn beide Richtungen fertig sind oder eine scheitert.
func (s *netSession) pumpTCP(id uint32, f *netFlow, target *net.TCPConn) error {
	ends := make(chan error, 2)
	go func() { ends <- s.toTarget(id, f, target) }()
	go func() { ends <- s.toClient(id, f, target) }()
	if err := <-ends; err != nil {
		return err
	}
	return <-ends
}

func (s *netSession) toTarget(id uint32, f *netFlow, target *net.TCPConn) error {
	unreported := 0
	for {
		data, err := f.pop()
		if err != nil {
			return err
		}
		if data == nil {
			return target.CloseWrite()
		}
		if _, err := target.Write(data); err != nil {
			return err
		}
		if unreported += len(data); unreported >= netCredit/4 {
			if err := s.c.SendID(netAgentWin, id, binary.LittleEndian.AppendUint32(nil, uint32(unreported))); err != nil {
				return err
			}
			unreported = 0
		}
	}
}

func (s *netSession) toClient(id uint32, f *netFlow, target *net.TCPConn) error {
	buffer := make([]byte, netChunk)
	for {
		room, err := f.allowance()
		if err != nil {
			return err
		}
		n, err := target.Read(buffer[:room])
		if n > 0 {
			f.spend(n)
			if err := s.c.SendID(netAgentData, id, buffer[:n]); err != nil {
				return err
			}
		}
		if errors.Is(err, io.EOF) {
			return s.c.SendID(netAgentEOF, id, nil)
		}
		if err != nil {
			return err
		}
	}
}

func (s *netSession) pumpUDP(id uint32, f *netFlow, target net.Conn) error {
	idle := time.AfterFunc(udpIdle, f.cancel)
	defer idle.Stop()
	go func() {
		for {
			data, err := f.pop()
			if err != nil {
				return
			}
			if data != nil {
				idle.Reset(udpIdle)
				_, _ = target.Write(data) // Port zu: wie bei UDP üblich still
			}
		}
	}()
	buffer := make([]byte, 64*1024)
	for f.ctx.Err() == nil {
		n, err := target.Read(buffer)
		if err != nil {
			sleep(f.ctx, 50*time.Millisecond)
			continue
		}
		idle.Reset(udpIdle)
		if err := s.c.SendID(netAgentData, id, buffer[:n]); err != nil {
			return err
		}
	}
	return nil
}

func (s *netSession) ping(id uint32, ip netip.Addr) {
	defer s.pings.Add(-1)
	if s.pings.Add(1) > netMaxPings {
		return
	}
	if targets := s.scope.targets(ip, 0, 0); len(targets) > 0 && echo(targets[0], 4*time.Second).status == echoAnswered {
		_ = s.c.SendID(netPong, id, nil)
	}
}
