package main

import (
	"bytes"
	"compress/gzip"
	"context"
	"encoding/binary"
	"encoding/json"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"os"
	"slices"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"bastion-agent/tool"
)

func prefixes(list ...string) (out []netip.Prefix) {
	for _, s := range list {
		out = append(out, netip.MustParsePrefix(s))
	}
	return
}

var testLan = localNetwork{address: netip.MustParseAddr("10.10.0.5"), networks: prefixes("10.10.0.0/24", "10.11.0.0/24"), dns: []netip.Addr{netip.MustParseAddr("10.99.0.53")}}

func TestScope(t *testing.T) {
	read := func() localNetwork { return testLan }
	// Dieselben Fälle wie in ExtraNetworkTests.cs, leer = abgelehnt.
	for option, want := range map[string]string{
		"network":                             "10.10.0.0/24, 10.11.0.0/24",
		"network:=":                           "10.10.0.0/24, 10.11.0.0/24",
		"network:=10.10.0.0/24,+10.20.0.0/24": "10.10.0.0/24, 10.20.0.0/24",
		"network:=10.99.0.0/24,+10.20.0.0/24": "10.20.0.0/24",
		"network:=,+10.10.0.0/16":             "10.11.0.0/24, 10.10.0.0/16", // 10.10.0.0/24 steckt im eingetragenen Netz
		"network:=10.99.0.0/24":               "",
		"network:+0.0.0.0/0":                  "",
		"network:+203.0.113.0/24":             "",
		"device":                              "nur das Gerät",
		"port:22":                             "Port 22",
		"port:0":                              "",
		"port:70000":                          "",
		"host:10.20.0.9:22":                   "",
		"host:10.20.0.9:22:10.20.0.0/24":      "10.20.0.9, Port 22",
		"host:10.21.0.9:22:10.20.0.0/24":      "",
		"host:203.0.113.8:22:203.0.113.0/24":  "",
		"host:10.10.0.9:22":                   "10.10.0.9, Port 22",
		"host:10.20.0.9:22:10.20.0.0/24:x":    "",
		"host:10.10.0.255:22":                 "",
		"":                                    "",
	} {
		got := ""
		if s, err := parseScope(option, read); err == nil {
			got = s.String()
		}
		if got != want {
			t.Errorf("%s: %q statt %q", option, got, want)
		}
	}
	s, _ := parseScope("network", read)
	for target, want := range map[string]int{"0.0.0.0:80": 2, "10.10.0.5:80": 2, "10.10.0.7:80": 1, "10.10.0.255:80": 0, "10.10.1.7:80": 0, "10.99.0.53:53": 1, "10.99.0.53:80": 0} {
		a := netip.MustParseAddrPort(target)
		if got := s.targets(a.Addr(), a.Port(), netTCP); len(got) != want {
			t.Errorf("%s: %v", target, got)
		}
	}
}

func TestFirewallOffersInsideOnly(t *testing.T) {
	n := chooseInside([]foundAddress{{netip.MustParseAddr("203.0.113.5"), 24, true}, {netip.MustParseAddr("10.10.0.1"), 24, false}, {netip.MustParseAddr("10.66.0.1"), 24, false}})
	if n.address.String() != "10.10.0.1" || len(n.networks) != 0 || len(n.offered) != 2 {
		t.Errorf("%+v", n)
	}
	read := func() localNetwork { return n }
	if _, err := parseScope("network", read); err != errChoose {
		t.Error("ohne Auswahl eingebunden:", err)
	}
	if _, err := parseScope("network:=", read); err == nil {
		t.Error("alle eigenen Netze ohne Auswahl")
	}
	if s, err := parseScope("network:=10.66.0.0/24", read); err != nil || s.String() != "10.66.0.0/24" {
		t.Error(s, err)
	}
	if _, err := parseScope("network:=203.0.113.0/24", read); err == nil {
		t.Error("Internetseite eingebunden")
	}
}

func TestOutsideInterfaces(t *testing.T) {
	c, err := parseXML(strings.NewReader(`<c><interfaces>
		<wan><if>igb0</if><enable>1</enable><ipaddr>192.0.2.5</ipaddr></wan>
		<lan><if>igb1</if><enable>1</enable><ipaddr>10.10.0.1</ipaddr></lan>
		<opt1><if>igb2</if><descr>WAN2</descr><enable>1</enable><ipaddr>dhcp</ipaddr></opt1>
		<opt2><if>igb3</if><enable>1</enable><ipaddr>10.20.0.1</ipaddr><gateway>GW</gateway></opt2></interfaces></c>`))
	if err != nil {
		t.Fatal(err)
	}
	var outside []string
	for _, i := range interfacesOf(c) {
		if i.outside {
			outside = append(outside, i.device)
		}
	}
	if strings.Join(outside, " ") != "igb0 igb2 igb3" {
		t.Error(outside)
	}
}

// ---- Verbindungen ----

type pc struct {
	t    *testing.T
	wire *wire
}

func openNet(t *testing.T, scope *netScope) *pc {
	ctx, stop := context.WithCancel(context.Background())
	w := &wire{make(chan []byte), make(chan []byte, 10_000)}
	ended := make(chan error, 1)
	go func() { ended <- (&netSession{c: w, scope: scope, ctx: ctx, flows: map[uint32]*netFlow{}}).run() }()
	t.Cleanup(func() { stop(); <-ended })
	p := &pc{t, w}
	if kind, _, body := p.next(); kind != netHello || !json.Valid(body) {
		t.Fatal(kind, string(body))
	}
	return p
}

func (p *pc) next() (kind byte, id uint32, body []byte) {
	p.t.Helper()
	select {
	case m := <-p.wire.out:
		return m[0], binary.LittleEndian.Uint32(m[1:]), m[5:]
	case <-time.After(10 * time.Second):
		p.t.Fatal("keine Antwort")
		panic("")
	}
}

func (p *pc) send(kind byte, id uint32, body []byte) {
	p.wire.in <- append(binary.LittleEndian.AppendUint32([]byte{kind}, id), body...)
}

func (p *pc) open(id uint32, protocol byte, address string) {
	a := netip.MustParseAddrPort(address)
	ip := a.Addr().As4()
	p.send(netOpen, id, binary.BigEndian.AppendUint16(append([]byte{protocol}, ip[:]...), a.Port()))
}

func TestNetTCP(t *testing.T) {
	l, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer l.Close()
	big := bytes.Repeat([]byte("0123456789"), 300_000) // drei Fenster, geht nur mit Freigabe durch den PC
	go func() {
		c, err := l.Accept()
		if err != nil {
			return
		}
		got, _ := io.ReadAll(c)
		_, _ = c.Write([]byte{byte(len(got) >> 20)})
		_, _ = c.Write(big)
		c.Close()
	}()
	p := openNet(t, &netScope{})
	_, port, _ := net.SplitHostPort(l.Addr().String())
	p.open(7, netTCP, "0.0.0.0:"+port)
	if kind, id, body := p.next(); kind != netOpened || id != 7 {
		t.Fatal(kind, id, string(body))
	}
	granted := 0
	for sent := 0; sent < 2<<20; sent += netChunk {
		p.send(netData, 7, make([]byte, netChunk))
		for sent-granted > netCredit/2 {
			kind, _, body := p.next()
			if kind != netAgentWin {
				t.Fatal(kind, string(body))
			}
			granted += int(binary.LittleEndian.Uint32(body))
		}
	}
	p.send(netEOF, 7, nil)
	var got []byte
	for {
		kind, _, body := p.next()
		if kind == netAgentData {
			got = append(got, body...)
			p.send(netWindow, 7, binary.LittleEndian.AppendUint32(nil, uint32(len(body))))
		} else if kind == netAgentEOF {
			break
		} else if kind != netAgentWin {
			t.Fatal(kind, string(body))
		}
	}
	if len(got) != len(big)+1 || got[0] != 2 || !bytes.Equal(got[1:], big) {
		t.Errorf("%d Bytes, %d", len(got), got[0])
	}
	if kind, _, body := p.next(); kind != netAgentClose || len(body) != 0 {
		t.Error(kind, string(body))
	}
}

func TestNetRefused(t *testing.T) {
	l, _ := net.Listen("tcp4", "127.0.0.1:0")
	_, port, _ := net.SplitHostPort(l.Addr().String())
	l.Close()
	p := openNet(t, &netScope{})
	p.open(1, netTCP, "0.0.0.0:"+port)
	if kind, _, body := p.next(); kind != netAgentClose || string(body) != "Der Port ist geschlossen." {
		t.Error(kind, string(body))
	}
	p.open(2, netTCP, "192.0.2.1:80")
	if kind, _, body := p.next(); kind != netAgentClose || !strings.Contains(string(body), "nicht erlaubt") {
		t.Error(kind, string(body))
	}
}

func TestNetUDP(t *testing.T) {
	l, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer l.Close()
	go func() {
		b := make([]byte, 2000)
		for {
			n, from, err := l.ReadFrom(b)
			if err != nil {
				return
			}
			_, _ = l.WriteTo(append([]byte("re:"), b[:n]...), from)
		}
	}()
	p := openNet(t, &netScope{})
	_, port, _ := net.SplitHostPort(l.LocalAddr().String())
	p.open(3, netUDP, "0.0.0.0:"+port)
	p.next()
	p.send(netData, 3, []byte("hallo"))
	if kind, _, body := p.next(); kind != netAgentData || string(body) != "re:hallo" {
		t.Error(kind, string(body))
	}
	p.send(netClose, 3, nil)
	if kind, _, _ := p.next(); kind != netAgentClose {
		t.Error(kind)
	}
}

func TestPing(t *testing.T) {
	if os.Geteuid() != 0 {
		t.Skip("braucht root")
	}
	if r := echo(netip.MustParseAddr("127.0.0.1"), 2*time.Second); r.status != echoAnswered || r.from.String() != "127.0.0.1" {
		t.Errorf("%+v", r)
	}
}

func TestPingAnswers(t *testing.T) {
	ip := make([]byte, 20)
	ip[0], ip[9] = 0x45, 1
	ping := echoRequest(5, 9)
	message := func(code byte, inner []byte) []byte { return append([]byte{3, code, 0, 0, 0, 0, 0, 0}, inner...) }
	reply := slices.Clone(ping)
	reply[0] = 0
	for i, c := range []struct {
		m    []byte
		want echoStatus
	}{{ping, echoSilent}, {reply, echoAnswered}, {message(0, append(ip, ping...)), echoNoRoute}, {message(13, append(ip, ping...)), echoProhibited}, {message(1, append(ip, ping...)), echoNobody}, {message(0, append(ip, echoRequest(5, 8)...)), echoSilent}, {message(0, ip), echoSilent}, {nil, echoSilent}} {
		if got := echoAnswer(c.m, 5, 9); got != c.want {
			t.Errorf("%d: %v", i, got)
		}
	}
}

// ---- Prüfung weiterer Netze ----

func TestNetworkCheck(t *testing.T) {
	r := func(target, gateway, card string) route {
		return route{Target: target, Gateway: tool.Optional(gateway), Interface: &card}
	}
	ways := waysOf([]route{r("0.0.0.0/0", "10.10.0.1", "eth0"), r("10.10.0.0/24", "", "eth0"), r("10.50.0.0/24", "10.10.0.2", "eth0"), r("10.8.0.0/24", "", "wg0"), r("172.17.0.0/16", "", "docker0"), r("10.0.0.0/8", "10.10.0.1", "eth0"), r("fd00::/64", "", "eth0")})
	got := suggestedRoutes(ways, testLan.networks)
	if len(got) != 2 || got[0].Net != "10.8.0.0/24" || got[1].Net != "10.50.0.0/24" {
		t.Errorf("%+v", got)
	}
	for text, last := range map[string]string{"10.50.0.0/24": "10.50.0.254", "10.50.0.0/16": "10.50.255.254", "10.50.0.8/30": "10.50.0.10", "10.50.0.9/32": "10.50.0.9"} {
		p := netip.MustParsePrefix(text)
		hosts := usualHosts(p)
		if !slices.Contains(hosts, netip.MustParseAddr(last)) || len(hosts) > 16 || slices.ContainsFunc(hosts, func(a netip.Addr) bool { return !containsHost(p, a) }) {
			t.Error(text, hosts)
		}
	}
	p, ip, router := netip.MustParsePrefix("10.50.0.0/24"), netip.MustParseAddr("10.50.0.1"), netip.MustParseAddr("10.10.0.1")
	none := netip.Addr{}
	for i, c := range []struct {
		answers []echoResult
		open    netip.Addr
		want    string
	}{{nil, none, "unknown"}, {[]echoResult{{ip, router, echoNoRoute}, {ip, ip, echoAnswered}}, none, "ok"}, {nil, ip, "ok"}, {[]echoResult{{ip, router, echoNoRoute}}, none, "unreachable"}, {[]echoResult{{ip, router, echoProhibited}}, none, "unreachable"}, {[]echoResult{{ip, router, echoNobody}}, none, "unknown"}} {
		if got := judgeNetwork(p, &ways[2], c.answers, c.open); got.State != c.want {
			t.Errorf("%d: %+v", i, got)
		}
	}
}

// ---- Tunnel ----

func TestTunnel(t *testing.T) {
	var now, most atomic.Int32
	s := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/langsam":
			n := now.Add(1)
			for old := most.Load(); n > old && !most.CompareAndSwap(old, n); old = most.Load() {
			}
			time.Sleep(20 * time.Millisecond)
			now.Add(-1)
		case "/weiter":
			http.Redirect(w, r, "/ziel", http.StatusFound)
		case "/gepackt":
			w.Header().Set("Content-Encoding", "gzip")
			g := gzip.NewWriter(w)
			_, _ = g.Write([]byte("ausgepackt"))
			g.Close()
		case "/post":
			body, _ := io.ReadAll(r.Body)
			w.Header().Add("Set-Cookie", "a=1")
			w.Header().Add("Set-Cookie", "b=2")
			_, _ = w.Write([]byte(r.Method + " " + string(body) + " " + r.Header.Get("X-Test") + " " + r.URL.RawQuery + " " + http.StatusText(200) + " " + r.Header.Get("Connection")))
			if r.ContentLength != 5 {
				t.Error("Länge", r.ContentLength)
			}
		}
	}))
	defer s.Close()
	ctx, stop := context.WithCancel(context.Background())
	w := &wire{make(chan []byte), make(chan []byte, 100)}
	ended := make(chan error, 1)
	go func() { ended <- tunnelChannel(ctx, nil, w, s.URL) }()
	defer func() { stop(); <-ended }()
	p := &pc{t, w}
	id := uint32(0)
	ask := func(head tunnelRequest, body string) (status int, headers [][]string, content string) {
		id++
		data, _ := json.Marshal(head)
		p.send(tunnelHead, id, data)
		if head.HasBody {
			p.send(tunnelBody, id, []byte(body))
			p.send(tunnelEnd, id, nil)
		}
		for {
			kind, _, m := p.next()
			switch kind {
			case tunnelResponse:
				var r struct {
					Status  int
					Headers [][]string
				}
				_ = json.Unmarshal(m, &r)
				status, headers = r.Status, r.Headers
			case tunnelContent:
				content += string(m)
			case tunnelDone:
				return
			case tunnelError:
				return 0, nil, string(m)
			}
		}
	}
	if status, headers, _ := ask(tunnelRequest{Method: "GET", Path: "/weiter"}, ""); status != 302 || !slices.ContainsFunc(headers, func(h []string) bool { return h[0] == "Location" && h[1] == "/ziel" }) {
		t.Error(status, headers)
	}
	if status, headers, body := ask(tunnelRequest{Method: "GET", Path: "/gepackt"}, ""); status != 200 || body != "ausgepackt" || slices.ContainsFunc(headers, func(h []string) bool { return h[0] == "Content-Encoding" }) {
		t.Error(status, headers, body)
	}
	status, headers, body := ask(tunnelRequest{Method: "POST", Path: "/post?x=1&y=%2F", HasBody: true, Headers: [][]string{{"X-Test", "ja"}, {"Connection", "keep-alive"}, {"Content-Length", "5"}}}, "hallo")
	cookies := 0
	for _, h := range headers {
		if h[0] == "Set-Cookie" {
			cookies++
		}
	}
	if status != 200 || body != "POST hallo ja x=1&y=%2F OK " || cookies != 2 {
		t.Errorf("%d %q %d", status, body, cookies)
	}
	if _, _, body := ask(tunnelRequest{Method: "GET", Path: "/", Origin: "http://127.0.0.1:1"}, ""); !strings.HasPrefix(body, "127.0.0.1:1 nicht erreichbar") {
		t.Error(body)
	}
	// Kleine Geräte nehmen nur wenige Verbindungen an: Der Rest wartet, statt zu scheitern.
	for i := range uint32(20) {
		data, _ := json.Marshal(tunnelRequest{Method: "GET", Path: "/langsam"})
		p.send(tunnelHead, 1000+i, data)
	}
	for done := 0; done < 20; {
		switch kind, _, m := p.next(); kind {
		case tunnelDone:
			done++
		case tunnelError:
			t.Fatal(string(m))
		}
	}
	if n := most.Load(); n < 2 || n > tunnelConns {
		t.Error("gleichzeitig", n)
	}
	for _, bad := range []string{"ftp://x", "http://", "http://a:b@x", "file:///etc/passwd", ""} {
		if _, err := tunnelTarget(bad); err == nil {
			t.Error(bad)
		}
	}
}
