package main

import (
	"context"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"net/url"
	"sync"
	"time"

	"golang.zx2c4.com/wireguard/tun"
	"gvisor.dev/gvisor/pkg/buffer"
	"gvisor.dev/gvisor/pkg/tcpip"
	"gvisor.dev/gvisor/pkg/tcpip/adapters/gonet"
	"gvisor.dev/gvisor/pkg/tcpip/checksum"
	"gvisor.dev/gvisor/pkg/tcpip/header"
	"gvisor.dev/gvisor/pkg/tcpip/link/channel"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv4"
	"gvisor.dev/gvisor/pkg/tcpip/stack"
	"gvisor.dev/gvisor/pkg/tcpip/transport/tcp"
	"gvisor.dev/gvisor/pkg/tcpip/transport/udp"
	"gvisor.dev/gvisor/pkg/waiter"
)

const (
	mtu       = 1420
	tunOffset = 16 // Platz, den der Linux-Treiber vor jedem Paket braucht
	nicID     = 1
)

// runVPN legt eine virtuelle Netzwerkkarte an und leitet alles darüber zum Agent, bis die Verbindung endet.
func runVPN(ctx context.Context, link *Link, server Server) error {
	plan, slot, dev, err := setupTun(link, server)
	if err != nil {
		return err
	}
	names := newResolver(link, plan, server, slot)
	v, err := newVPN(link, plan, ownAddress(slot), dev, names)
	if err != nil {
		dev.Close()
		return err
	}
	defer v.close()

	state := State{State: "connected", Routes: plan.Routes(), Skipped: plan.Skipped}
	if plan.device.IsValid() {
		state.Address = plan.device.String()
	} else if own, err := netip.ParseAddr(link.Hello.Address); err == nil {
		if local, ok := plan.Local(own); ok {
			state.Address = local.String()
		}
	}
	// Geht es hier nicht, etwa unter Linux ohne systemd-resolved, läuft das VPN mit Adressen weiter.
	forget := func() {}
	defer func() { forget() }()
	switchNames := func(on bool) {
		forget()
		state.Domains, forget = nil, func() {}
		if on {
			state.Domains, forget = useNames(dev, slot, names.address, names.wanted())
		}
		link.Report(state)
	}
	switchNames(!link.Config.NamesOff)

	stopped := make(chan struct{})
	if listener, err := listenStatus(slot); err == nil { // ohne läuft das VPN auch, nur ohne Symbol neben der Uhr
		statusCtx, cancel := context.WithCancel(ctx)
		defer cancel()
		defer listener.Close()
		go shareStatus(statusCtx, listener, VpnStatus{Device: link.Config.Device, Mode: link.Config.Mode, Address: state.Address,
			Routes: state.Routes, Since: time.Now()}, sync.OnceFunc(func() { close(stopped) }))
	}
	for {
		select {
		case on := <-link.names:
			switchNames(on)
		case <-stopped:
			return nil
		case <-ctx.Done():
			return nil
		case <-link.Done():
			return nil
		case <-v.broken:
			return errors.New("Die virtuelle Netzwerkkarte ist ausgefallen.")
		}
	}
}

// setupTun plant die Adressen und legt die Karte an. Beides geschieht unter einer Sperre für den ganzen PC: Mehrere VPNs,
// auch die von Agent und Setup nebeneinander, sollen sich weder Karte noch Adressen teilen.
func setupTun(link *Link, server Server) (plan Plan, slot int, dev tun.Device, err error) {
	unlock, err := lockPC()
	if err != nil {
		return
	}
	defer unlock()
	if slot = freeSlot(); slot < 0 {
		err = fmt.Errorf("Auf diesem PC sind schon %d VPNs offen. Trenne zuerst eins davon.", maxVPNs)
		return
	}
	if link.Config.Mode == "network" {
		plan = planNetworks(link.Config.DeviceID, link.Hello.Networks, busyNetworks(server))
		if len(plan.mappings) == 0 {
			err = errors.New("Der Agent hat kein Netz gemeldet, das sich einbinden lässt.")
			return
		}
	} else {
		plan = planDevice(link.Config.DeviceID, tunnelRoutes())
	}
	if dev, err = openTun(plan, slot); err != nil {
		err = fmt.Errorf("Virtuelle Netzwerkkarte: %w", err)
	}
	return
}

func freeSlot() int {
	ifaces, _ := net.Interfaces()
	for slot := range maxVPNs {
		if !slotTaken(ifaces, slot) {
			return slot
		}
	}
	return -1
}

// busyNetworks sind die Netze, in denen dieser PC schon hängt, die der anderen offenen VPNs und die Adressen des
// Bastion-Servers: Sein Verkehr darf nicht in den Tunnel geraten, den er selbst trägt.
func busyNetworks(server Server) []netip.Prefix {
	out := tunnelRoutes()
	ifaces, _ := net.Interfaces()
	for _, i := range ifaces {
		if i.Flags&net.FlagUp == 0 {
			continue
		}
		addrs, _ := i.Addrs()
		for _, a := range addrs {
			if p, err := netip.ParsePrefix(a.String()); err == nil && p.Addr().Is4() {
				out = append(out, p.Masked())
			}
		}
	}
	if u, err := url.Parse(server.URL); err == nil {
		ips, _ := net.LookupIP(u.Hostname())
		for _, ip := range ips {
			if a, ok := netip.AddrFromSlice(ip.To4()); ok {
				out = append(out, netip.PrefixFrom(a, 32))
			}
		}
	}
	return out
}

// vpn beendet TCP und UDP auf diesem PC (gVisor-Netzwerkstapel) und reicht nur die Datenströme weiter.
type vpn struct {
	link   *Link
	plan   Plan
	own    netip.Addr
	names  *resolver
	dev    tun.Device
	stack  *stack.Stack
	ep     *channel.Endpoint
	ctx    context.Context
	cancel context.CancelFunc
	broken chan struct{}
}

func newVPN(link *Link, plan Plan, own netip.Addr, dev tun.Device, names *resolver) (*vpn, error) {
	v := &vpn{link: link, plan: plan, own: own, dev: dev, names: names, broken: make(chan struct{})}
	v.ctx, v.cancel = context.WithCancel(context.Background())
	v.stack = stack.New(stack.Options{
		NetworkProtocols:   []stack.NetworkProtocolFactory{ipv4.NewProtocol},
		TransportProtocols: []stack.TransportProtocolFactory{tcp.NewProtocol, udp.NewProtocol},
	})
	v.ep = channel.New(2048, mtu, "")
	sack := tcpip.TCPSACKEnabled(true)
	v.stack.SetTransportProtocolOption(tcp.ProtocolNumber, &sack)
	buf := tcpip.TCPReceiveBufferSizeRangeOption{Min: 4096, Default: 1 << 20, Max: 4 << 20}
	v.stack.SetTransportProtocolOption(tcp.ProtocolNumber, &buf)
	snd := tcpip.TCPSendBufferSizeRangeOption{Min: 4096, Default: 1 << 20, Max: 4 << 20}
	v.stack.SetTransportProtocolOption(tcp.ProtocolNumber, &snd)
	if err := v.stack.CreateNIC(nicID, v.ep); err != nil {
		return nil, errors.New(err.String())
	}
	// Der Stapel nimmt Pakete an jede Adresse an und antwortet mit ihr als Absender.
	v.stack.SetPromiscuousMode(nicID, true)
	v.stack.SetSpoofing(nicID, true)
	v.stack.SetRouteTable([]tcpip.Route{{Destination: header.IPv4EmptySubnet, NIC: nicID}})
	v.stack.SetTransportProtocolHandler(tcp.ProtocolNumber, tcp.NewForwarder(v.stack, 0, 1024, v.onTCP).HandlePacket)
	v.stack.SetTransportProtocolHandler(udp.ProtocolNumber, udp.NewForwarder(v.stack, v.onUDP).HandlePacket)
	go v.fromTun()
	go v.toTun()
	return v, nil
}

func (v *vpn) close() {
	v.cancel()
	v.dev.Close()
	v.ep.Close()
	v.stack.Close()
}

// fromTun: Pakete dieses PCs.
func (v *vpn) fromTun() {
	defer close(v.broken)
	n := v.dev.BatchSize()
	bufs, sizes := make([][]byte, n), make([]int, n)
	for i := range bufs {
		bufs[i] = make([]byte, tunOffset+65535)
	}
	for {
		count, err := v.dev.Read(bufs, sizes, tunOffset)
		for i := range count {
			v.handle(bufs[i][tunOffset : tunOffset+sizes[i]])
		}
		if err != nil && !errors.Is(err, tun.ErrTooManySegments) {
			return
		}
	}
}

func (v *vpn) handle(packet []byte) {
	ip := header.IPv4(packet)
	if len(packet) < header.IPv4MinimumSize || packet[0]>>4 != 4 || !ip.IsValid(len(packet)) {
		return // IPv6 läuft nicht durch den Tunnel
	}
	// Nur dieser PC selbst. Was er für andere weiterleiten würde, etwa aus dem Netz eines anderen Kunden, bleibt draußen.
	if netip.AddrFrom4(ip.SourceAddress().As4()) != v.own {
		return
	}
	dst := netip.AddrFrom4(ip.DestinationAddress().As4())
	remote, ok := v.plan.Remote(dst)
	if dns := dst == v.names.address; !ok && !dns || dns && ip.TransportProtocol() == header.ICMPv4ProtocolNumber {
		return
	}
	if ip.TransportProtocol() == header.ICMPv4ProtocolNumber {
		v.ping(ip, remote)
		return
	}
	pkb := stack.NewPacketBuffer(stack.PacketBufferOptions{Payload: buffer.MakeWithData(packet)})
	v.ep.InjectInbound(ipv4.ProtocolNumber, pkb)
	pkb.DecRef()
}

// ping: Echo-Anfragen führt der Agent aus. Erst wenn das Ziel dort antwortet, antwortet auch dieser PC.
func (v *vpn) ping(ip header.IPv4, remote netip.Addr) {
	icmp := header.ICMPv4(ip.Payload())
	if len(icmp) < header.ICMPv4MinimumSize || icmp.Type() != header.ICMPv4Echo || ip.FragmentOffset() != 0 || ip.More() {
		return
	}
	reply := append([]byte(nil), ip...)
	v.link.Ping(remote, func() {
		r := header.IPv4(reply)
		src, dst := r.SourceAddress(), r.DestinationAddress()
		r.SetSourceAddress(dst)
		r.SetDestinationAddress(src)
		r.SetTTL(64)
		r.SetChecksum(0)
		r.SetChecksum(^r.CalculateChecksum())
		m := header.ICMPv4(r.Payload())
		m.SetType(header.ICMPv4EchoReply)
		m.SetChecksum(0)
		m.SetChecksum(^checksum.Checksum(m, 0))
		v.write(reply)
	})
}

func (v *vpn) write(packet []byte) {
	buf := make([]byte, tunOffset+len(packet))
	copy(buf[tunOffset:], packet)
	_, _ = v.dev.Write([][]byte{buf}, tunOffset)
}

// toTun: Antworten an diesen PC.
func (v *vpn) toTun() {
	for {
		pkt := v.ep.ReadContext(v.ctx)
		if pkt == nil {
			return
		}
		view := pkt.ToView()
		v.write(view.AsSlice())
		view.Release()
		pkt.DecRef()
	}
}

func (v *vpn) onTCP(r *tcp.ForwarderRequest) {
	id := r.ID()
	if id.Local.Port() == dnsPort && id.Local.Addr().Unmap() == v.names.address {
		var wq waiter.Queue
		if ep, err := r.CreateEndpoint(&wq); err == nil {
			go v.names.serveTCP(v.ctx, gonet.NewTCPConn(&wq, ep))
		}
		r.Complete(false)
		return
	}
	remote, ok := v.plan.Remote(id.Local.Addr().Unmap())
	if !ok {
		r.Complete(true)
		return
	}
	// Erst verbinden, dann annehmen: Ein geschlossener Port sieht hier genauso geschlossen aus.
	ctx, cancel := context.WithTimeout(v.ctx, 12*time.Second)
	defer cancel()
	stream, err := v.link.Open(ctx, protoTCP, remote, id.Local.Port())
	if err != nil {
		r.Complete(true)
		return
	}
	var wq waiter.Queue
	ep, terr := r.CreateEndpoint(&wq)
	if terr != nil {
		r.Complete(true)
		stream.Close()
		return
	}
	r.Complete(false)
	ep.SocketOptions().SetKeepAlive(true)
	go join(gonet.NewTCPConn(&wq, ep), stream)
}

const udpIdle = 2 * time.Minute

func (v *vpn) onUDP(r *udp.ForwarderRequest) bool {
	id := r.ID()
	if id.Local.Port() == dnsPort && id.Local.Addr().Unmap() == v.names.address {
		var wq waiter.Queue
		if ep, err := r.CreateEndpoint(&wq); err == nil {
			go v.names.serveUDP(v.ctx, gonet.NewUDPConn(&wq, ep))
		}
		return true
	}
	remote, ok := v.plan.Remote(id.Local.Addr().Unmap())
	if !ok {
		return true
	}
	var wq waiter.Queue
	ep, terr := r.CreateEndpoint(&wq)
	if terr != nil {
		return true
	}
	conn := gonet.NewUDPConn(&wq, ep)
	go func() {
		defer conn.Close()
		ctx, cancel := context.WithTimeout(v.ctx, 12*time.Second)
		defer cancel()
		stream, err := v.link.Open(ctx, protoUDP, remote, id.Local.Port())
		if err != nil {
			return
		}
		defer stream.Close()
		go func() {
			defer conn.Close()
			buf := make([]byte, 65535)
			for {
				n, err := stream.Read(buf)
				if err != nil {
					return
				}
				_ = conn.SetReadDeadline(time.Now().Add(udpIdle))
				if _, err := conn.Write(buf[:n]); err != nil {
					return
				}
			}
		}()
		buf := make([]byte, 65535)
		for {
			_ = conn.SetReadDeadline(time.Now().Add(udpIdle))
			n, err := conn.Read(buf)
			if err != nil {
				return
			}
			if _, err := stream.Write(buf[:n]); err != nil {
				return
			}
		}
	}()
	return true
}
