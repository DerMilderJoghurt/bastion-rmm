//go:build unix

package checks

import (
	"bufio"
	"cmp"
	"context"
	"crypto/tls"
	"crypto/x509"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"math"
	"math/rand/v2"
	"net"
	"net/http"
	"net/netip"
	"net/textproto"
	"net/url"
	"os"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"

	"golang.org/x/sys/unix"
)

// Gegenstücke zu den Sensoren in Bastion.Sensors.Network: Leitung, Dienst, Zertifikat, DNS und DHCP. Meldungen und Messwerte sind dieselben.

func comma(v float64) string { return strings.Replace(strconv.FormatFloat(v, 'f', 1, 64), ".", ",", 1) }

func milliseconds(d time.Duration) float64 { return round(float64(d.Microseconds())/1000, 2) }

func bad(message string) Reading {
	return Reading{Message: message, Values: map[string]float64{}, Status: Bad}
}

// ---- Leitungsqualität ----

const linePause = 200 * time.Millisecond

func line(ctx context.Context, in input) Reading {
	host, count, timeout := in["address"], int(in.number("count", 20)), time.Duration(in.number("timeout", 1000))*time.Millisecond
	address, err := netip.ParseAddr(host)
	if err != nil {
		if address = resolve(ctx, host); !address.IsValid() {
			return Reading{Message: "Der Name " + host + " ließ sich nicht auflösen", Values: map[string]float64{"loss": 100}, Status: Bad}
		}
	}
	p, err := openPinger(address.Unmap())
	if err != nil {
		return unknown("Ping geht auf diesem Gerät nicht: " + reason(err))
	}
	defer p.conn.Close()
	var times []float64
	sent := 0
	for i := range count {
		if i > 0 && !pause(ctx, linePause) || ctx.Err() != nil {
			break
		}
		took, err := p.send(ctx, uint16(i+1), timeout)
		if errors.Is(err, os.ErrPermission) {
			return unknown("Ping geht auf diesem Gerät nicht: " + reason(err))
		}
		sent++
		if err == nil && took > 0 {
			times = append(times, float64(took.Microseconds())/1000)
		}
	}
	r := lineReading(host, times, sent)
	if in["trace"] == "true" && (r.Values["loss"] >= in.number("traceLoss", 10) || r.Values["avg"] >= in.number("traceMs", 150)) {
		r.Detail = trace(ctx, p, uint16(count+1))
	}
	return r
}

// lineReading rechnet wie der Sensor in .NET: Schwankung ist der mittlere Abstand zweier Antworten nacheinander.
func lineReading(host string, times []float64, sent int) Reading {
	loss := round(100*float64(sent-len(times))/float64(max(sent, 1)), 1)
	if len(times) == 0 {
		return Reading{Message: "Keine Antwort von " + host, Values: map[string]float64{"loss": 100}, Status: Bad}
	}
	jitter := 0.0
	for i := 1; i < len(times); i++ {
		jitter += math.Abs(times[i] - times[i-1])
	}
	jitter /= float64(max(len(times)-1, 1))
	mean := average(times)
	return Reading{Message: fmt.Sprintf("Ø %s ms, Schwankung %s ms, Verlust %s %%", comma(mean), comma(jitter), comma(loss)),
		Values: map[string]float64{"avg": round(mean, 2), "jitter": round(jitter, 2), "loss": loss, "max": round(slices.Max(times), 2)}}
}

// trace verfolgt den Weg zum Ziel. Jeder Router unterwegs, der die Pakete verfallen lässt, nennt sich dabei.
func trace(ctx context.Context, p *pinger, number uint16) string {
	conn, ok := p.conn.(*net.IPConn)
	if !ok {
		return ""
	}
	raw, err := conn.SyscallConn()
	if err != nil {
		return ""
	}
	setHops := func(n int) (err error) {
		if e := raw.Control(func(fd uintptr) {
			if p.back == 0 {
				err = unix.SetsockoptInt(int(fd), unix.IPPROTO_IP, unix.IP_TTL, n)
			} else {
				err = unix.SetsockoptInt(int(fd), unix.IPPROTO_IPV6, unix.IPV6_UNICAST_HOPS, n)
			}
		}); e != nil {
			return e
		}
		return err
	}
	var b strings.Builder
	silent := 0
	for hop := 1; hop <= 30 && silent < 5 && ctx.Err() == nil; hop++ {
		if setHops(hop) != nil {
			return ""
		}
		from, took, last := p.probe(ctx, number, time.Second)
		number++
		if from == "" {
			silent++
			fmt.Fprintf(&b, "%d  *\n", hop)
			continue
		}
		silent = 0
		fmt.Fprintf(&b, "%d  %s  %s ms\n", hop, from, comma(milliseconds(took)))
		if last {
			break
		}
	}
	return strings.TrimSpace(b.String())
}

// probe schickt einen Ping und sagt, wer geantwortet hat, auch wenn es nur ein Router unterwegs war.
func (p *pinger) probe(ctx context.Context, number uint16, timeout time.Duration) (from string, took time.Duration, last bool) {
	message := p.message(number)
	begun := time.Now()
	end := begun.Add(timeout)
	if limit, ok := ctx.Deadline(); ok && limit.Before(end) {
		end = limit
	}
	_ = p.conn.SetDeadline(end)
	if _, err := p.conn.WriteTo(message, p.to); err != nil {
		return "", 0, false
	}
	buffer := make([]byte, 1500)
	for {
		n, sender, err := p.conn.ReadFrom(buffer)
		if err != nil {
			return "", 0, false
		}
		if n >= 8 && buffer[0] == p.back && binary.BigEndian.Uint16(buffer[4:]) == p.id && binary.BigEndian.Uint16(buffer[6:]) == number {
			return sender.String(), time.Since(begun), true
		}
		if inner := expired(buffer[:n], p.back != 0); len(inner) >= 8 && inner[0] == p.request && binary.BigEndian.Uint16(inner[4:]) == p.id && binary.BigEndian.Uint16(inner[6:]) == number {
			return sender.String(), time.Since(begun), false
		}
	}
}

// expired holt aus „Zeit überschritten“ und „nicht erreichbar“ den Ping, um den es ging.
func expired(m []byte, six bool) []byte {
	if len(m) < 8 {
		return nil
	}
	if six {
		if m[0] != 3 && m[0] != 1 || len(m) < 48 {
			return nil
		}
		return m[48:]
	}
	if m[0] != 11 && m[0] != 3 || len(m) < 28 {
		return nil
	}
	head := int(m[8]&0x0f) * 4
	if head < 20 || len(m) < 8+head {
		return nil
	}
	return m[8+head:]
}

// ---- Dienst und Port ----

func service(ctx context.Context, in input) Reading {
	host, kind, port := in["address"], cmp.Or(in["kind"], "tcp"), int(in.number("port", 0))
	if port == 0 {
		port = map[string]int{"http": 80, "https": 443, "ssh": 22}[kind]
	}
	if port == 0 {
		return unknown("Bitte einen Port angeben.")
	}
	place := net.JoinHostPort(host, strconv.Itoa(port))
	ctx, stop := context.WithTimeout(ctx, time.Duration(in.number("timeout", 5000))*time.Millisecond)
	defer stop()
	begun := time.Now()
	if kind == "http" || kind == "https" {
		return web(ctx, in, kind, place, begun)
	}
	conn, err := (&net.Dialer{}).DialContext(ctx, "tcp", place)
	if err != nil {
		return bad(place + " antwortet nicht: " + problem(err))
	}
	defer conn.Close()
	expect := in["expect"]
	if kind == "ssh" {
		expect = "SSH-"
	}
	if expect != "" {
		end, _ := ctx.Deadline()
		_ = conn.SetDeadline(end)
		buffer := make([]byte, 0, 4096)
		for !strings.Contains(string(buffer), expect) {
			n, err := conn.Read(buffer[len(buffer):cap(buffer)])
			buffer = buffer[:len(buffer)+n]
			if err != nil || len(buffer) == cap(buffer) {
				if kind == "ssh" {
					return bad(place + " ist offen, dort antwortet aber kein SSH")
				}
				return bad(place + " antwortet ohne den erwarteten Text")
			}
		}
	}
	took := milliseconds(time.Since(begun))
	return Reading{Message: fmt.Sprintf("%s erreichbar, %s ms", place, comma(took)), Values: map[string]float64{"time": took}}
}

func web(ctx context.Context, in input, kind, place string, begun time.Time) Reading {
	path := cmp.Or(in["path"], "/")
	if !strings.HasPrefix(path, "/") {
		path = "/" + path
	}
	target, err := url.Parse(kind + "://" + place + path)
	if err != nil {
		return unknown("Der Pfad ist ungültig.")
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, target.String(), nil)
	if err != nil {
		return unknown("Der Pfad ist ungültig.")
	}
	request.Header.Set("User-Agent", "Bastion")
	// Geräte im eigenen Netz haben fast nie ein gültiges Zertifikat. Dafür gibt es einen eigenen Sensor.
	transport := &http.Transport{TLSClientConfig: &tls.Config{InsecureSkipVerify: true, MinVersion: tls.VersionTLS10}, DisableKeepAlives: true}
	client := &http.Client{Transport: transport, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
	answer, err := client.Do(request)
	if err != nil {
		return bad(place + " antwortet nicht: " + problem(err))
	}
	defer answer.Body.Close()
	body, _ := io.ReadAll(io.LimitReader(answer.Body, 1<<20))
	took := milliseconds(time.Since(begun))
	values := map[string]float64{"time": took, "status": float64(answer.StatusCode)}
	wanted := int(in.number("status", 0))
	// Eine Seite, die eine Anmeldung verlangt, ist da.
	fine := answer.StatusCode < 400 || answer.StatusCode == 401 || answer.StatusCode == 403
	if wanted > 0 && answer.StatusCode != wanted || wanted == 0 && !fine {
		return Reading{Message: fmt.Sprintf("%s antwortet mit Status %d", place, answer.StatusCode), Values: values, Status: Bad}
	}
	if expect := in["expect"]; expect != "" && !strings.Contains(string(body), expect) {
		return Reading{Message: place + " antwortet ohne den erwarteten Text", Values: values, Status: Bad}
	}
	return Reading{Message: fmt.Sprintf("%s antwortet mit Status %d, %s ms", place, answer.StatusCode, comma(took)), Values: values}
}

// problem nennt häufige Fehler auf Deutsch, sonst wäre der Text je System ein anderer.
func problem(err error) string {
	var dns *net.DNSError
	switch {
	case errors.As(err, &dns):
		return "der Name ließ sich nicht auflösen"
	case errors.Is(err, syscall.ECONNREFUSED):
		return "Verbindung abgelehnt"
	case errors.Is(err, context.DeadlineExceeded) || errors.Is(err, os.ErrDeadlineExceeded) || isTimeout(err):
		return "Zeit abgelaufen"
	case errors.Is(err, syscall.EHOSTUNREACH) || errors.Is(err, syscall.ENETUNREACH):
		return "nicht erreichbar"
	case errors.Is(err, io.EOF) || errors.Is(err, syscall.ECONNRESET):
		return "Verbindung abgebrochen"
	}
	return reason(err)
}

func isTimeout(err error) bool {
	t, ok := errors.AsType[net.Error](err)
	return ok && t.Timeout()
}

// ---- Zertifikat ----

func certificate(ctx context.Context, in input) Reading {
	host, port, kind := in["address"], int(in.number("port", 443)), cmp.Or(in["kind"], "tls")
	name := cmp.Or(in["name"], host)
	place := net.JoinHostPort(host, strconv.Itoa(port))
	ctx, stop := context.WithTimeout(ctx, 15*time.Second)
	defer stop()
	plain, err := (&net.Dialer{}).DialContext(ctx, "tcp", place)
	if err != nil {
		return bad(place + " antwortet nicht: " + problem(err))
	}
	defer plain.Close()
	end, _ := ctx.Deadline()
	_ = plain.SetDeadline(end)
	if kind != "tls" {
		if err := upgrade(plain, kind); err != nil {
			return bad(place + " bietet keine Verschlüsselung an")
		}
	}
	config := &tls.Config{InsecureSkipVerify: true, MinVersion: tls.VersionTLS10}
	if _, err := netip.ParseAddr(name); err != nil {
		config.ServerName = name
	}
	conn := tls.Client(plain, config)
	if err := conn.HandshakeContext(ctx); err != nil {
		return bad(place + " bietet keine Verschlüsselung an")
	}
	chain := conn.ConnectionState().PeerCertificates
	if len(chain) == 0 {
		return bad(place + " zeigt kein Zertifikat")
	}
	return certificateReading(chain, name, in["trusted"] == "true", time.Now())
}

func certificateReading(chain []*x509.Certificate, name string, trusted bool, now time.Time) Reading {
	first := chain[0]
	days := math.Floor(first.NotAfter.Sub(now).Hours() / 24)
	values := map[string]float64{"days": days}
	until := first.NotAfter.Format("02.01.2006")
	switch {
	case now.After(first.NotAfter):
		return Reading{Message: "Das Zertifikat ist am " + until + " abgelaufen", Values: values, Status: Bad}
	case now.Before(first.NotBefore):
		return Reading{Message: "Das Zertifikat gilt erst ab " + first.NotBefore.Format("02.01.2006"), Values: values, Status: Bad}
	}
	if trusted {
		if first.VerifyHostname(name) != nil {
			return Reading{Message: "Das Zertifikat gilt nicht für " + name, Values: values, Status: Bad}
		}
		between := x509.NewCertPool()
		for _, c := range chain[1:] {
			between.AddCert(c)
		}
		if _, err := first.Verify(x509.VerifyOptions{Intermediates: between, CurrentTime: now}); err != nil {
			return Reading{Message: "Dem Aussteller des Zertifikats vertraut dieses Gerät nicht", Values: values, Status: Bad}
		}
	}
	return Reading{Message: fmt.Sprintf("Gültig bis %s, noch %d Tage", until, int(days)), Values: values}
}

// upgrade schaltet eine offene Mailverbindung auf Verschlüsselung um.
func upgrade(conn net.Conn, kind string) error {
	t := textproto.NewReader(bufio.NewReader(conn))
	switch kind {
	case "smtp":
		if _, _, err := t.ReadResponse(220); err != nil {
			return err
		}
		fmt.Fprint(conn, "EHLO bastion\r\n")
		if _, _, err := t.ReadResponse(250); err != nil {
			return err
		}
		fmt.Fprint(conn, "STARTTLS\r\n")
		_, _, err := t.ReadResponse(220)
		return err
	case "imap":
		if _, err := t.ReadLine(); err != nil {
			return err
		}
		fmt.Fprint(conn, "a1 STARTTLS\r\n")
		answer, err := t.ReadLine()
		if err == nil && !strings.HasPrefix(answer, "a1 OK") {
			err = errors.New(answer)
		}
		return err
	}
	return errors.New("unbekannt")
}

// ---- DNS ----

func dns(ctx context.Context, in input) Reading {
	server, name, wanted := in["address"], strings.TrimSuffix(in["name"], "."), in["expect"]
	number := uint16(rand.Uint32())
	question, err := dnsQuestion(number, name)
	if err != nil {
		return unknown("Der gesuchte Name ist ungültig.")
	}
	ctx, stop := context.WithTimeout(ctx, 6*time.Second)
	defer stop()
	begun := time.Now()
	var data []byte
	for range 2 { // UDP darf einmal verloren gehen
		begun = time.Now()
		if data, err = askDns(ctx, server, question, number); err == nil {
			break
		}
	}
	if err != nil {
		return bad("Der DNS-Server " + server + " antwortet nicht")
	}
	took := milliseconds(time.Since(begun))
	return dnsReading(server, name, wanted, data, took)
}

func dnsReading(server, name, wanted string, data []byte, took float64) Reading {
	values := map[string]float64{"time": took}
	code := data[3] & 0x0f
	found := dnsAddresses(data)
	switch {
	case code == 3:
		return Reading{Message: "Der DNS-Server " + server + " kennt " + name + " nicht", Values: values, Status: Bad}
	case code != 0:
		return Reading{Message: fmt.Sprintf("Der DNS-Server %s meldet Fehler %d", server, code), Values: values, Status: Bad}
	case len(found) == 0:
		return Reading{Message: "Zu " + name + " gibt es keine Adresse", Values: values, Status: Bad}
	case wanted != "" && !slices.Contains(found, wanted):
		return Reading{Message: name + " führt zu " + strings.Join(found, ", ") + " statt " + wanted, Values: values, Status: Bad}
	}
	return Reading{Message: fmt.Sprintf("%s ist %s, %s ms", name, found[0], comma(took)), Values: values}
}

func askDns(ctx context.Context, server string, question []byte, number uint16) ([]byte, error) {
	conn, err := (&net.Dialer{}).DialContext(ctx, "udp", net.JoinHostPort(server, "53"))
	if err != nil {
		return nil, err
	}
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(2500 * time.Millisecond))
	if _, err := conn.Write(question); err != nil {
		return nil, err
	}
	buffer := make([]byte, 4096)
	for {
		n, err := conn.Read(buffer)
		if err != nil {
			return nil, err
		}
		if n >= 12 && binary.BigEndian.Uint16(buffer) == number && buffer[2]&0x80 != 0 {
			return buffer[:n], nil
		}
	}
}

func dnsQuestion(number uint16, name string) ([]byte, error) {
	m := binary.BigEndian.AppendUint16(nil, number)
	m = append(m, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0) // eine Frage, der Server soll selbst weiterfragen
	for label := range strings.SplitSeq(name, ".") {
		if len(label) == 0 || len(label) > 63 {
			return nil, errors.New("ungültiger Name")
		}
		m = append(append(m, byte(len(label))), label...)
	}
	return append(m, 0, 0, 1, 0, 1), nil // Art A, Internet
}

func dnsAddresses(m []byte) (list []string) {
	skip := func(at int) int {
		for at < len(m) {
			switch n := int(m[at]); {
			case n == 0:
				return at + 1
			case n >= 0xc0:
				return at + 2
			default:
				at += n + 1
			}
		}
		return len(m) + 1
	}
	at := 12
	for range binary.BigEndian.Uint16(m[4:]) {
		at = skip(at) + 4
	}
	for range binary.BigEndian.Uint16(m[6:]) {
		at = skip(at)
		if at+10 > len(m) {
			break
		}
		kind, size := binary.BigEndian.Uint16(m[at:]), int(binary.BigEndian.Uint16(m[at+8:]))
		at += 10
		if at+size > len(m) {
			break
		}
		if kind == 1 && size == 4 {
			list = append(list, netip.AddrFrom4([4]byte(m[at:at+4])).String())
		}
		at += size
	}
	return list
}

// ---- DHCP ----

func dhcp(ctx context.Context, in input) Reading {
	card, spread := dhcpCard(in["interface"])
	if card == nil {
		if in["interface"] != "" {
			return unknown("Die Schnittstelle " + in["interface"] + " gibt es nicht oder sie hat keine Adresse.")
		}
		return missing("Auf diesem Gerät gibt es kein Netz, in dem es nach DHCP suchen könnte.")
	}
	config := net.ListenConfig{Control: func(_, _ string, raw syscall.RawConn) (err error) {
		if e := raw.Control(func(fd uintptr) {
			_ = unix.SetsockoptInt(int(fd), unix.SOL_SOCKET, unix.SO_REUSEADDR, 1)
			_ = unix.SetsockoptInt(int(fd), unix.SOL_SOCKET, unix.SO_REUSEPORT, 1)
			err = unix.SetsockoptInt(int(fd), unix.SOL_SOCKET, unix.SO_BROADCAST, 1)
		}); e != nil {
			return e
		}
		return err
	}}
	conn, err := config.ListenPacket(ctx, "udp4", ":68")
	if err != nil {
		return missing("Den Port für DHCP benutzt auf diesem Gerät schon ein anderes Programm.")
	}
	defer conn.Close()
	number := rand.Uint32()
	message := dhcpDiscover(number, card.HardwareAddr)
	servers := []string{}
	for range 2 {
		for _, to := range []net.IP{net.IPv4bcast, spread} {
			_, _ = conn.WriteTo(message, &net.UDPAddr{IP: to, Port: 67})
		}
		_ = conn.SetReadDeadline(time.Now().Add(4 * time.Second))
		buffer := make([]byte, 1500)
		for ctx.Err() == nil {
			n, from, err := conn.ReadFrom(buffer)
			if err != nil {
				break
			}
			if server := dhcpOffer(buffer[:n], number); server != "" {
				if server == "0.0.0.0" {
					server = from.(*net.UDPAddr).IP.String()
				}
				if !slices.Contains(servers, server) {
					servers = append(servers, server)
				}
			}
		}
		if len(servers) > 0 {
			break
		}
	}
	return dhcpReading(servers, in["servers"], in["expect"] != "false")
}

func dhcpReading(servers []string, allowed string, expect bool) Reading {
	slices.Sort(servers)
	values := map[string]float64{"servers": float64(len(servers))}
	known := strings.FieldsFunc(allowed, func(r rune) bool { return r == ',' || r == ' ' || r == ';' })
	if len(servers) == 0 {
		if expect {
			return Reading{Message: "Kein DHCP-Server antwortet", Values: values, Status: Bad}
		}
		return Reading{Message: "Kein DHCP-Server im Netz", Values: values}
	}
	strange := slices.DeleteFunc(slices.Clone(servers), func(s string) bool { return slices.Contains(known, s) })
	switch {
	case len(known) > 0 && len(strange) > 0:
		return Reading{Message: "Fremder DHCP-Server: " + strings.Join(strange, ", "), Values: values, Status: Bad}
	case len(known) == 0 && len(servers) > 1:
		return Reading{Message: "Mehrere DHCP-Server im Netz: " + strings.Join(servers, ", "), Values: values, Status: Warning}
	}
	return Reading{Message: "DHCP-Server " + strings.Join(servers, ", ") + " antwortet", Values: values}
}

// dhcpCard wählt die genannte Schnittstelle, sonst die, über die das Gerät ins Internet geht.
func dhcpCard(name string) (*net.Interface, net.IP) {
	var preferred net.IP
	if c, err := net.Dial("udp4", "192.0.2.1:9"); err == nil { // schickt nichts, fragt nur die Routen
		preferred = c.LocalAddr().(*net.UDPAddr).IP
		c.Close()
	}
	cards, _ := net.Interfaces()
	for i := range cards {
		c := &cards[i]
		if len(c.HardwareAddr) != 6 || c.Flags&net.FlagUp == 0 || c.Flags&net.FlagBroadcast == 0 || name != "" && c.Name != name {
			continue
		}
		addresses, _ := c.Addrs()
		for _, a := range addresses {
			n, ok := a.(*net.IPNet)
			if !ok || n.IP.To4() == nil || name == "" && !n.IP.Equal(preferred) {
				continue
			}
			own, mask := n.IP.To4(), n.Mask[len(n.Mask)-4:]
			spread := make(net.IP, 4)
			for k := range spread {
				spread[k] = own[k] | ^mask[k]
			}
			return c, spread
		}
	}
	return nil, nil
}

func dhcpDiscover(number uint32, mac net.HardwareAddr) []byte {
	m := make([]byte, 240, 300)
	m[0], m[1], m[2] = 1, 1, 6
	binary.BigEndian.PutUint32(m[4:], number)
	m[10] = 0x80 // Antwort bitte an alle, der Agent nimmt die Adresse ja nicht an
	copy(m[28:], mac)
	copy(m[236:], []byte{99, 130, 83, 99})
	m = append(m, 53, 1, 1, 55, 3, 1, 3, 6, 255)
	return append(m, make([]byte, 300-len(m))...)
}

// dhcpOffer nennt den Server hinter einem Angebot, leer = etwas anderes.
func dhcpOffer(m []byte, number uint32) string {
	if len(m) < 244 || m[0] != 2 || binary.BigEndian.Uint32(m[4:]) != number {
		return ""
	}
	server, offer := "0.0.0.0", false
	for i := 240; i+1 < len(m) && m[i] != 255; {
		if m[i] == 0 {
			i++
			continue
		}
		size := int(m[i+1])
		if i+2+size > len(m) {
			break
		}
		value := m[i+2 : i+2+size]
		if m[i] == 53 && size == 1 {
			offer = value[0] == 2
		}
		if m[i] == 54 && size == 4 {
			server = net.IP(value).String()
		}
		i += 2 + size
	}
	if !offer {
		return ""
	}
	return server
}
