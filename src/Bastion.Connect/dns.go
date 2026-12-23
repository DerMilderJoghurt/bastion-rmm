package main

import (
	"context"
	"encoding/binary"
	"errors"
	"io"
	"net"
	"net/netip"
	"net/url"
	"regexp"
	"slices"
	"strings"
	"sync/atomic"
	"time"

	"golang.org/x/net/dns/dnsmessage"
	"golang.org/x/net/publicsuffix"
)

// Namen im VPN: Dieser PC schickt Anfragen nach den Domänen des Kundennetzes an eine eigene Adresse im Tunnel. Das Programm
// beantwortet Bastion-Namen (server01.kunde.bastion.internal) selbst, alles andere fragt der Agent beim DNS-Server ab, der am
// Gerät eingetragen ist. Hat das Kundennetz hier Ersatzadressen, stehen sie auch in den Antworten.

// bastionZone endet auf internal: Der Bereich ist für private Netze reserviert, eine echte Domäne kann es darin nie geben.
const bastionZone = "bastion.internal"

const (
	dnsPort    = 53
	dnsTTL     = 60
	dnsTimeout = 3 * time.Second
	maxDomains = 16
	// Größere Antworten holt der PC über TCP, durch den Tunnel passt nicht mehr in ein Paket.
	maxDNSPacket = mtu - 28
)

// dnsAddress ist die Adresse für Namensanfragen auf der Karte Nummer slot.
func dnsAddress(slot int) netip.Addr { return netip.AddrFrom4([4]byte{198, 18, 0, byte(101 + slot)}) }

type resolver struct {
	address netip.Addr
	link    *Link
	plan    Plan
	zone    string
	hosts   map[string]netip.Addr // voller Name
	domains []string
	servers []netip.Addr
	good    atomic.Int32 // Server, der zuletzt geantwortet hat
	send    func(ctx context.Context, server netip.Addr, proto byte, query []byte) ([]byte, error)

	// Der Bastion-Server selbst kann in der Domäne des Kunden liegen. Sein Name bleibt bei der Adresse, die er ohne VPN hat.
	self    string
	selfIPs []netip.Addr
}

var domainPattern = regexp.MustCompile(`^([a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9])?\.)*[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$`)

// privateLabels sind Endungen ohne Punkt, die Router vergeben. Andere bleiben draußen, sonst ginge zum Beispiel ganz „com“ zum Kunden.
var privateLabels = []string{"corp", "domain", "home", "internal", "intranet", "lan", "localdomain", "private", "workgroup"}

// usableDomain: Der Name landet in den Einstellungen dieses PCs und lenkt Anfragen um, darum nur geprüft.
func usableDomain(d string) (string, bool) {
	d = strings.ToLower(strings.Trim(strings.TrimSpace(d), "."))
	if len(d) == 0 || len(d) > 200 || !domainPattern.MatchString(d) || d == bastionZone || strings.HasSuffix(d, "."+bastionZone) {
		return "", false
	}
	if _, err := netip.ParseAddr(d); err == nil {
		return "", false
	}
	if !strings.Contains(d, ".") {
		return d, slices.Contains(privateLabels, d)
	}
	suffix, icann := publicsuffix.PublicSuffix(d)
	return d, !(icann && suffix == d) || d == "home.arpa"
}

func newResolver(link *Link, plan Plan, server Server, slot int) *resolver {
	r := &resolver{address: dnsAddress(slot), link: link, plan: plan, hosts: map[string]netip.Addr{}}
	r.send = r.exchange
	if zone, ok := strings.CutSuffix(link.Config.Zone, "."+bastionZone); ok && domainPattern.MatchString(zone) && !strings.Contains(zone, ".") {
		r.zone = zone + "." + bastionZone
		for name, addresses := range link.Config.Names {
			name = strings.ToLower(name)
			if !domainPattern.MatchString(name) || strings.Contains(name, ".") {
				continue
			}
			for _, text := range addresses {
				a, err := netip.ParseAddr(text)
				if err != nil || !a.Is4() {
					continue
				}
				if local, ok := plan.Local(a); ok {
					r.hosts[name+"."+r.zone] = local
					break
				}
			}
		}
	}
	if link.Config.Mode != "network" { // Das VPN zum Gerät erreicht den DNS-Server des Netzes nicht.
		return r
	}
	for _, text := range link.Hello.DNS {
		if a, err := netip.ParseAddr(text); err == nil && a.Is4() && len(r.servers) < 4 {
			r.servers = append(r.servers, a)
		}
	}
	if len(r.servers) > 0 {
		for _, text := range link.Hello.Domains {
			if d, ok := usableDomain(text); ok && !slices.Contains(r.domains, d) && len(r.domains) < maxDomains {
				r.domains = append(r.domains, d)
			}
		}
	}
	if u, err := url.Parse(server.URL); err == nil {
		r.self = strings.ToLower(u.Hostname())
		ips, _ := net.LookupIP(r.self)
		for _, ip := range ips {
			if a, ok := netip.AddrFromSlice(ip.To4()); ok {
				r.selfIPs = append(r.selfIPs, a)
			}
		}
	}
	return r
}

// wanted sind die Domänen, deren Anfragen hierher sollen.
func (r *resolver) wanted() (out []string) {
	if len(r.hosts) > 0 {
		out = append(out, r.zone)
	}
	return append(out, r.domains...)
}

func under(name, domain string) bool { return name == domain || strings.HasSuffix(name, "."+domain) }

// answer liefert die fertige Antwort oder nil, wenn die Anfrage keine ist.
func (r *resolver) answer(ctx context.Context, query []byte) []byte {
	var p dnsmessage.Parser
	h, err := p.Start(query)
	if err != nil || h.Response {
		return nil
	}
	q, err := p.Question()
	if err != nil {
		return nil
	}
	reply := dnsmessage.Message{Header: dnsmessage.Header{ID: h.ID, Response: true, OpCode: h.OpCode, RecursionDesired: h.RecursionDesired, RecursionAvailable: true},
		Questions: []dnsmessage.Question{q}}
	name := strings.ToLower(strings.TrimSuffix(q.Name.String(), "."))
	addresses := func(list ...netip.Addr) {
		for _, a := range list {
			if q.Type == dnsmessage.TypeA || q.Type == dnsmessage.TypeALL {
				reply.Answers = append(reply.Answers, dnsmessage.Resource{
					Header: dnsmessage.ResourceHeader{Name: q.Name, Class: dnsmessage.ClassINET, TTL: dnsTTL}, Body: &dnsmessage.AResource{A: a.As4()}})
			}
		}
	}
	switch {
	case h.OpCode != 0:
		reply.RCode = dnsmessage.RCodeNotImplemented
	case r.zone != "" && under(name, r.zone):
		reply.Authoritative = true
		if a, ok := r.hosts[name]; ok {
			addresses(a)
		} else if name != r.zone {
			reply.RCode = dnsmessage.RCodeNameError
		}
	case name == r.self && len(r.selfIPs) > 0:
		addresses(r.selfIPs...)
	case !slices.ContainsFunc(r.domains, func(d string) bool { return under(name, d) }):
		reply.RCode = dnsmessage.RCodeRefused
	case q.Type == dnsmessage.TypeAAAA || q.Type == typeSVCB || q.Type == typeHTTPS:
		// Durch den Tunnel geht nur IPv4. Ohne diese Einträge probiert der PC es nicht erst anders.
	default:
		if from, err := r.forward(ctx, query); err == nil {
			if out, err := r.translate(from, h.ID); err == nil {
				return out
			}
		}
		reply.RCode = dnsmessage.RCodeServerFailure
	}
	out, err := reply.Pack()
	if err != nil {
		return nil
	}
	return out
}

const typeSVCB, typeHTTPS = dnsmessage.Type(64), dnsmessage.Type(65)

// translate setzt die Adressen ein, unter denen dieser PC die Geräte erreicht.
func (r *resolver) translate(from []byte, id uint16) ([]byte, error) {
	var m dnsmessage.Message
	if err := m.Unpack(from); err != nil {
		return nil, err
	}
	if !m.Response || m.ID != id {
		return nil, errors.New("Antwort passt nicht")
	}
	for _, section := range []*[]dnsmessage.Resource{&m.Answers, &m.Additionals} {
		*section = slices.DeleteFunc(*section, func(x dnsmessage.Resource) bool { return x.Header.Type == dnsmessage.TypeAAAA })
		for i, x := range *section {
			if a, ok := x.Body.(*dnsmessage.AResource); ok {
				if local, ok := r.plan.Local(netip.AddrFrom4(a.A)); ok {
					(*section)[i].Body = &dnsmessage.AResource{A: local.As4()}
				}
			}
			// Der PC merkt sich die Antwort höchstens so lange, nach dem Trennen soll sie bald weg sein.
			if x.Header.Type != dnsmessage.TypeOPT {
				(*section)[i].Header.TTL = min(x.Header.TTL, dnsTTL)
			}
		}
	}
	return m.Pack()
}

// forward fragt die DNS-Server des Geräts nacheinander, zuerst den, der zuletzt geantwortet hat.
func (r *resolver) forward(ctx context.Context, query []byte) (reply []byte, err error) {
	first := int(r.good.Load())
	err = errors.New("kein DNS-Server")
	for i := range r.servers {
		n := (first + i) % len(r.servers)
		if reply, err = r.ask(ctx, r.servers[n], query); err == nil {
			r.good.Store(int32(n))
			return
		}
	}
	return
}

func (r *resolver) ask(ctx context.Context, server netip.Addr, query []byte) ([]byte, error) {
	reply, err := r.send(ctx, server, protoUDP, query)
	if err == nil && len(reply) > 2 && reply[2]&0x02 != 0 { // abgeschnitten
		if full, err := r.send(ctx, server, protoTCP, query); err == nil {
			return full, nil
		}
	}
	return reply, err
}

func (r *resolver) exchange(ctx context.Context, server netip.Addr, proto byte, query []byte) ([]byte, error) {
	ctx, cancel := context.WithTimeout(ctx, dnsTimeout)
	defer cancel()
	s, err := r.link.Open(ctx, proto, server, dnsPort)
	if err != nil {
		return nil, err
	}
	defer s.Close()
	defer context.AfterFunc(ctx, func() { s.fail(ctx.Err()) })()
	if proto == protoTCP {
		if err := writeDNS(s, query); err != nil {
			return nil, err
		}
		return readDNS(s)
	}
	if _, err := s.Write(query); err != nil {
		return nil, err
	}
	buf := make([]byte, 65535)
	for {
		n, err := s.Read(buf)
		if err != nil {
			return nil, err
		}
		if n >= 12 && buf[0] == query[0] && buf[1] == query[1] {
			return buf[:n], nil
		}
	}
}

// Über TCP steht vor jeder Nachricht ihre Länge.
func readDNS(from io.Reader) ([]byte, error) {
	var size [2]byte
	if _, err := io.ReadFull(from, size[:]); err != nil {
		return nil, err
	}
	msg := make([]byte, binary.BigEndian.Uint16(size[:]))
	_, err := io.ReadFull(from, msg)
	return msg, err
}

func writeDNS(to io.Writer, msg []byte) error {
	if len(msg) > 65535 {
		return errors.New("Nachricht zu groß")
	}
	_, err := to.Write(append(binary.BigEndian.AppendUint16(nil, uint16(len(msg))), msg...))
	return err
}

// truncated: zu groß für ein Paket, der PC fragt dann noch einmal über TCP.
func truncated(reply []byte) []byte {
	var p dnsmessage.Parser
	h, err := p.Start(reply)
	if err != nil {
		return nil
	}
	q, err := p.AllQuestions()
	if err != nil {
		return nil
	}
	h.Truncated = true
	short := dnsmessage.Message{Header: h, Questions: q}
	out, _ := short.Pack()
	return out
}

func (r *resolver) serveUDP(ctx context.Context, conn net.Conn) {
	defer conn.Close()
	buf := make([]byte, 4096)
	for {
		_ = conn.SetReadDeadline(time.Now().Add(10 * time.Second))
		n, err := conn.Read(buf)
		if err != nil {
			return
		}
		query := slices.Clone(buf[:n])
		go func() {
			reply := r.answer(ctx, query)
			if len(reply) > maxDNSPacket {
				reply = truncated(reply)
			}
			if reply != nil {
				_, _ = conn.Write(reply)
			}
		}()
	}
}

func (r *resolver) serveTCP(ctx context.Context, conn net.Conn) {
	defer conn.Close()
	for {
		_ = conn.SetDeadline(time.Now().Add(20 * time.Second))
		query, err := readDNS(conn)
		if err != nil {
			return
		}
		reply := r.answer(ctx, query)
		if reply == nil || writeDNS(conn, reply) != nil {
			return
		}
	}
}
