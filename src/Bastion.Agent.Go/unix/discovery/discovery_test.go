//go:build unix

package discovery

import (
	"bytes"
	"compress/gzip"
	"context"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"reflect"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gosnmp/gosnmp"

	"bastion-agent/feature"
	"bastion-agent/unix/sys"
)

func equal(t *testing.T, want, got any) {
	t.Helper()
	if !reflect.DeepEqual(want, got) {
		t.Errorf("erwartet %+v, ist %+v", want, got)
	}
}

func addr(s string) netip.Addr { return netip.MustParseAddr(s) }

func TestRanges(t *testing.T) {
	for _, c := range []struct {
		text  string
		count int
		shown string
	}{
		{"192.0.2.0/24", 254, "192.0.2.0/24"},
		{"192.0.2.77/24", 254, "192.0.2.0/24"},
		{"192.0.2.10-50", 41, "192.0.2.10-50"},
		{"192.0.2.10 - 192.0.2.50", 41, "192.0.2.10-50"},
		{"192.0.2.10–50", 41, "192.0.2.10-50"},
		{"192.0.2.250-198.51.100.3", 0, ""},
		{"10.0.0.250-10.0.1.4", 11, "10.0.0.250-10.0.1.4"},
		{"192.0.2.7;192.0.2.7\n198.51.100.0/31", 3, "192.0.2.7, 198.51.100.0/31"},
		{"192.0.2.7/32", 1, "192.0.2.7/32"},
		{"10.0.0.0/21", 2046, "10.0.0.0/21"},
		{"10.0.0.0/20", 0, ""}, {"0.0.0.0/1", 0, ""}, {"192.0.2", 0, ""}, {"192.0.2.50-10", 0, ""}, {"192.0.2.1-300", 0, ""}, {"192.0.2.1-", 0, ""},
		{"192.0.2.1--5", 0, ""}, {"127.0.0.1", 0, ""}, {"126.0.0.1-128.0.0.1", 0, ""}, {"224.0.0.1", 0, ""}, {"2001:db8::/64", 0, ""}, {"nas.example", 0, ""},
	} {
		ranges, problem := parseRanges(c.text)
		count, shown := 0, []string{}
		for _, r := range ranges {
			count += len(r.hosts())
			shown = append(shown, r.text)
		}
		if count != c.count || strings.Join(shown, ", ") != c.shown || (problem == "") != (c.count > 0) {
			t.Errorf("%q: %d %v %q", c.text, count, shown, problem)
		}
	}
	if r, problem := parseRanges(" , "); len(r) > 0 || problem != "" {
		t.Error("leer ist erlaubt")
	}
	if _, problem := parseRanges(strings.Repeat("192.0.2.1,", 17)); problem == "" {
		t.Error("zu viele Bereiche")
	}
}

func TestPlan(t *testing.T) {
	nets, limited := plan([]found{{addr("192.0.2.5"), 24, false}, {addr("10.20.30.40"), 16, true}, {addr("198.51.100.1"), 32, false}})
	equal(t, "[10.20.28.0/22 192.0.2.0/24]", fmt.Sprint(nets))
	equal(t, true, limited)
	if _, limited = plan([]found{{addr("192.0.2.5"), 24, true}}); limited {
		t.Error("ein /24 passt ganz")
	}
	equal(t, []int{443, 80}, parsePorts("443, 80;x,80,0,70000,443, 80"))
}

func TestVirtualCards(t *testing.T) {
	for name, virtual := range map[string]bool{"docker0": true, "br-0123456789ab": true, "br-lan": false, "eth0": false, "vethab12": true, "utun3": true, "ovpns1": true, "wg0": true, "wlan0": false, "bond0": false, "igb1": false} {
		if virtualCard.MatchString(name) != virtual {
			t.Error(name)
		}
	}
}

func TestNeighbours(t *testing.T) {
	linux := parseLinuxArp([]string{"IP address       HW type     Flags       HW address            Mask     Device",
		"192.0.2.1        0x1         0x2         00:00:5e:00:53:01     *        eth0", "192.0.2.2        0x1         0x0         00:00:00:00:00:00     *        eth0"})
	want := map[netip.Addr]string{addr("192.0.2.1"): "00:00:5E:00:53:01"}
	equal(t, want, linux)
	equal(t, want, parseBsdArp([]string{"? (192.0.2.1) at 0:0:5e:0:53:1 on en0 ifscope [ethernet]", "? (192.0.2.2) at (incomplete) on en0 ifscope [ethernet]",
		"? (224.0.0.251) at 1:0:5e:0:0:fb on en0 ifscope permanent [ethernet]"}))
	equal(t, want, parseBsdArp([]string{"router (192.0.2.1) at 00:00:5e:00:53:01 on igb1 expires in 1193 seconds [ethernet]"}))
	equal(t, map[string][]netip.Addr{"eth0": {addr("192.0.2.1")}}, parseLinuxRoutes([]string{"Iface	Destination	Gateway 	Flags	RefCnt	Use	Metric	Mask		MTU	Window	IRTT",
		"eth0	00000000	010200C0	0003	0	0	100	00000000	0	0	0", "eth0	000200C0	00000000	0001	0	0	100	00FFFFFF	0	0	0"}))
	equal(t, map[string][]netip.Addr{"en0": {addr("192.0.2.1")}, "igb0": {addr("198.51.100.1")}}, parseBsdRoutes([]string{"Routing tables", "Internet:",
		"Destination        Gateway            Flags               Netif Expire", "default            192.0.2.1          UGScg                 en0", "default            198.51.100.1       UGS        igb0",
		"default            link#12            UCSIg                 utun3", "127.0.0.1          link#4             UH          lo0"}))
}

func TestNetbios(t *testing.T) {
	entry := func(name string, suffix, flags byte) []byte {
		return append([]byte(fmt.Sprintf("%-15s", name)), suffix, flags, 0)
	}
	reply := append([]byte{0x42, 0x52}, make([]byte, 54)...)
	reply = append(reply, 3)
	reply = slices.Concat(reply, entry("GRUPPE", 0, 0x84), entry("PC-01", 0x20, 4), entry("PC-01", 0, 4))
	equal(t, "PC-01", parseNetbios(reply))
	equal(t, "", parseNetbios(reply[:60]))
	equal(t, "", parseNetbios([]byte{1, 2, 3}))
	equal(t, 50, len(netbiosQuery))
}

func TestEchoChecksum(t *testing.T) {
	var sum uint32
	m := echo(0x1234, 7)
	for i := 0; i < len(m); i += 2 {
		sum += uint32(m[i])<<8 | uint32(m[i+1])
	}
	sum = sum>>16 + sum&0xFFFF
	equal(t, uint32(0xFFFF), sum)
}

func TestEachStops(t *testing.T) {
	ctx, stop := context.WithCancel(context.Background())
	var mu sync.Mutex
	n := 0
	each(ctx, make([]int, 100), 4, func(int) {
		mu.Lock()
		defer mu.Unlock()
		if n++; n == 10 {
			stop()
		}
	})
	if n < 10 || n > 20 {
		t.Error(n)
	}
}

// ---- SNMP ----

func text(s string) gosnmp.SnmpPDU {
	return gosnmp.SnmpPDU{Type: gosnmp.OctetString, Value: []byte(s)}
}

func TestSnmpValues(t *testing.T) {
	equal(t, "Büro", sys.Val(snmpText(text("B\xfcro"))))
	equal(t, "a b", sys.Val(snmpText(text("a\nb"))))
	equal(t, (*string)(nil), snmpText(text("")))
	equal(t, 500, len(*snmpText(text(strings.Repeat("x", 900)))))
	equal(t, "02:00:00:00:00:0A", sys.Val(snmpMac(text("\x02\x00\x00\x00\x00\x0a"))))
	equal(t, (*string)(nil), snmpMac(text("\x00\x00\x00\x00\x00\x00")))
	equal(t, "lowerLayerDown", snmpStatus(sys.Ptr(uint64(7))))
	equal(t, "unknown", snmpStatus(nil))
	for _, c := range []struct {
		v          gosnmp.SnmpPDU
		kind, text string
	}{
		{gosnmp.SnmpPDU{Type: gosnmp.Integer, Value: -5}, "int", "-5"},
		{gosnmp.SnmpPDU{Type: gosnmp.Counter64, Value: uint64(1<<64 - 1)}, "counter64", "18446744073709551615"},
		{gosnmp.SnmpPDU{Type: gosnmp.TimeTicks, Value: uint32(7)}, "ticks", "7"},
		{gosnmp.SnmpPDU{Type: gosnmp.ObjectIdentifier, Value: ".1.3.6"}, "oid", "1.3.6"},
		{gosnmp.SnmpPDU{Type: gosnmp.OpaqueFloat, Value: float32(1.5)}, "hex", "9F78043FC00000"},
		{text("abc\x00"), "text", "abc"},
		{text("\x02\x00\x00\x00\x00\x0a"), "hex", "02000000000A"},
		{text("\x00"), "hex", "00"},
		{text(""), "text", ""},
		{text(strings.Repeat("x", 1001)), "text", strings.Repeat("x", 999) + "…"},
	} {
		kind, value, ok := snmpValueOf(c.v)
		if !ok || kind != c.kind || value != c.text {
			t.Errorf("%v: %s %s", c.v, kind, value)
		}
	}
}

// Die erwarteten Schlüssel hat SharpSnmpLib 12.5.11 berechnet, das der .NET-Agent benutzt.
func TestSnmpKeysMatchTheDotNetAgent(t *testing.T) {
	for _, c := range []struct{ auth, privacy, key string }{
		{"MD5", "AES-256", "7A97B74C213437D21EF7CFFC23F5DDEE9434916DEC63BA19236BCEAA724D1C0C"},
		{"SHA-1", "AES-192", "560E8D4BE0D79AF72FA2D7A6CF30153A592762C9C6C95D7F"},
		{"SHA-1", "AES-256", "560E8D4BE0D79AF72FA2D7A6CF30153A592762C9C6C95D7F3A13E7E82CA1EE7F"},
		{"SHA-256", "AES-256", "0F765EBEAB6A190A8F2E5514ECBB5FBFEA49DF1D59A373B7F4E3979EEC265066"},
		{"SHA-512", "AES-128", "C45B2E0B7F64911B35FDB3B5EED9B773"},
	} {
		_, p := security(snmpAccess{Level: "authPriv", Auth: c.auth, AuthPassword: "anmeldung-1", Privacy: c.privacy, PrivacyPassword: "geheimnis-2"})
		p.AuthoritativeEngineID = "\x80\x00\x1f\x88\x01\x02\x03\x04\x05"
		if err := p.InitSecurityKeys(); err != nil {
			t.Fatal(err)
		}
		equal(t, c.key, strings.ToUpper(hex.EncodeToString(p.PrivacyKey)))
	}
}

// snmpDevice beantwortet GETNEXT und GETBULK. Mit loop liefert es immer wieder dasselbe.
func snmpDevice(t *testing.T, values []gosnmp.SnmpPDU, loop bool) int {
	c, err := net.ListenPacket("udp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { c.Close() })
	go func() {
		buffer := make([]byte, 65536)
		for {
			n, from, err := c.ReadFrom(buffer)
			if err != nil {
				return
			}
			g := &gosnmp.GoSNMP{Logger: gosnmp.NewLogger(nil)}
			asked, err := g.SnmpDecodePacket(buffer[:n])
			if err != nil {
				continue
			}
			start, many := oidNumbers(oidOf(asked.Variables[0])), 1
			if asked.PDUType == gosnmp.GetBulkRequest {
				many = int(asked.MaxRepetitions)
			}
			var next []gosnmp.SnmpPDU
			if asked.PDUType == gosnmp.GetRequest {
				for _, v := range values {
					if oidOf(v) == oidOf(asked.Variables[0]) {
						next = append(next, v)
					}
				}
				if len(next) == 0 {
					next = append(next, gosnmp.SnmpPDU{Name: asked.Variables[0].Name, Type: gosnmp.NoSuchInstance})
				}
				many = 0
			}
			for _, v := range values {
				if len(next) < many && (loop || slices.Compare(oidNumbers(oidOf(v)), start) > 0) {
					next = append(next, v)
				}
			}
			if len(next) < many {
				next = append(next, gosnmp.SnmpPDU{Name: asked.Variables[0].Name, Type: gosnmp.EndOfMibView})
			}
			answer := gosnmp.SnmpPacket{Version: asked.Version, Community: asked.Community, PDUType: gosnmp.GetResponse, RequestID: asked.RequestID, Variables: next, Logger: g.Logger}
			if data, err := answer.MarshalMsg(); err == nil {
				_, _ = c.WriteTo(data, from)
			}
		}
	}()
	return c.LocalAddr().(*net.UDPAddr).Port
}

func deviceValues(vendor int) []gosnmp.SnmpPDU {
	list := []gosnmp.SnmpPDU{{Name: ".1.3.6.1.2.1.1.5.0", Type: gosnmp.OctetString, Value: "NAS-01"}}
	for i := 1; i <= vendor; i++ {
		list = append(list, gosnmp.SnmpPDU{Name: fmt.Sprintf(".1.3.6.1.4.1.99999.5.%d", i), Type: gosnmp.Integer, Value: i})
	}
	return append(list, gosnmp.SnmpPDU{Name: ".1.3.6.1.6.3.1.1.6.1.0", Type: gosnmp.Integer, Value: 7})
}

func walkAll(t *testing.T, port int, vendor bool) ([]string, error) {
	ctx, stop := context.WithTimeout(context.Background(), 20*time.Second)
	defer stop()
	c := newSnmp(ctx, addr("127.0.0.1"), snmpAccess{Version: "2c", Port: port, Community: "public"})
	defer c.close()
	var list []string
	err := c.walk(vendor, func(v snmpValue) bool { list = append(list, v.Value); return true })
	return list, err
}

func TestWalk(t *testing.T) {
	port := snmpDevice(t, deviceValues(57), false)
	all, err := walkAll(t, port, true)
	if len(all) != 59 || err != nil {
		t.Error(len(all), err)
	}
	some, err := walkAll(t, port, false)
	equal(t, []string{"NAS-01", "7"}, some)
	equal(t, nil, err)
	if _, err = walkAll(t, snmpDevice(t, deviceValues(57), true), true); err == nil || !strings.Contains(err.Error(), "immer wieder") {
		t.Error(err)
	}
}

// Eine SNMP-Vorlage liest nur ihre eigenen Nummern: einzelne Werte direkt, Spalten samt allem darunter.
func TestWalkOnlySomeRoots(t *testing.T) {
	port := snmpDevice(t, deviceValues(57), false)
	c := newSnmp(context.Background(), addr("127.0.0.1"), snmpAccess{Version: "2c", Port: port, Community: "public"})
	defer c.close()
	c.patience(500, nil)
	var list []string
	take := func(v snmpValue) bool { list = append(list, v.Value); return true }
	equal(t, nil, c.walkRoots([]string{"1.3.6.1.2.1.1.5.0", "1.3.6.1.2.1.1.9.0", "1.3.6.1.4.1.99999.5", "1.3.6.1.4.1.99999.5.3", "1.3.6.1.4.1.99999.6"}, take))
	equal(t, 58, len(list))
	equal(t, "NAS-01", list[0])
}

// Jeder weitere Versuch wartet länger als der davor.
func TestSnmpWaitsLongerEachTime(t *testing.T) {
	c, _ := net.ListenPacket("udp4", "127.0.0.1:0")
	defer c.Close()
	s := newSnmp(context.Background(), addr("127.0.0.1"), snmpAccess{Version: "2c", Port: c.LocalAddr().(*net.UDPAddr).Port, Community: "public"})
	defer s.close()
	two := 2
	s.patience(100, &two)
	start := time.Now()
	if err := s.check(); err == nil || !strings.HasPrefix(err.Error(), "Keine Antwort per SNMP.") {
		t.Error(err)
	}
	if took := time.Since(start); took < 550*time.Millisecond || took > 1500*time.Millisecond {
		t.Error(took)
	}
}

func TestWalkReportsInParts(t *testing.T) {
	port := snmpDevice(t, deviceValues(1200), false)
	var parts []walkPart
	total := 0
	runWalk(context.Background(), walkOrder{Id: "a", Device: "b", Host: "127.0.0.1", Access: &snmpAccess{Version: "2c", Port: port, Community: "public"}, Max: 1100, Vendor: true},
		func(p walkPart) (bool, error) { total += len(p.Values); parts = append(parts, p); return true, nil })
	last := parts[len(parts)-1]
	if total != 1100 || len(parts) < 3 || !last.Finished || !last.Limited || last.Error != nil {
		t.Errorf("%d Werte in %d Teilen, %+v", total, len(parts), last)
	}
	// Kennt der Server den Lauf nicht mehr, kommt kein weiterer Teil.
	count := 0
	runWalk(context.Background(), walkOrder{Host: "127.0.0.1", Access: &snmpAccess{Version: "2c", Port: port, Community: "public"}, Max: 1100, Vendor: true},
		func(walkPart) (bool, error) { count++; return false, nil })
	equal(t, 1, count)
}

func TestSnmpWithoutService(t *testing.T) {
	c, _ := net.ListenPacket("udp4", "127.0.0.1:0")
	port := c.LocalAddr().(*net.UDPAddr).Port
	c.Close()
	s := newSnmp(context.Background(), addr("127.0.0.1"), snmpAccess{Version: "2c", Port: port, Community: "public"})
	defer s.close()
	if err := s.check(); err == nil || err.Error() != "Am Gerät ist SNMP auf diesem Port nicht eingeschaltet." {
		t.Error(err)
	}
}

// ---- Router ----

func TestRouterDescription(t *testing.T) {
	root := parseXML(`<root xmlns="urn:dslforum-org:device-1-0"><systemVersion><Display>154.08.02</Display></systemVersion>
		<device><friendlyName>Musterbox</friendlyName><modelName>Musterbox 7000</modelName><serviceList><service>
		<serviceType>urn:dslforum-org:service:DeviceInfo:1</serviceType><controlURL>/upnp/control/deviceinfo</controlURL></service></serviceList></device></root>`)
	info := describeInfo(root)
	equal(t, []string{"Musterbox", "Musterbox 7000", "154.08.02"}, []string{*info.Name, *info.Model, *info.Firmware})
	equal(t, []service{{"urn:dslforum-org:service:DeviceInfo:1", "/upnp/control/deviceinfo", ""}}, routerServices(root))
	hosts := parseHosts(parseXML(`<List><Item><IPAddress>192.0.2.11</IPAddress><MACAddress>02:00:00:00:00:01</MACAddress><Active>1</Active><HostName>host1</HostName>
		<InterfaceType>802.11</InterfaceType><X_AVM-DE_FriendlyName>Drucker</X_AVM-DE_FriendlyName></Item><Item><HostName>host2</HostName><Active>0</Active></Item></List>`))
	equal(t, []routerHost{{sys.Ptr("Drucker"), sys.Ptr("192.0.2.11"), sys.Ptr("02:00:00:00:00:01"), true, sys.Ptr("802.11"), nil}, {Name: sys.Ptr("host2")}}, hosts)
	for _, bad := range []string{`<!DOCTYPE x [<!ENTITY e SYSTEM "file:///etc/passwd">]><x>&e;</x>`, "kein xml", "<a>", ""} {
		if parseXML(bad) != nil {
			t.Error(bad)
		}
	}
}

func TestEnvelope(t *testing.T) {
	plain := envelope("urn:dslforum-org:service:Hosts:1", "Test", "", "NewName", "<a&b>")
	equal(t, "<a&b>", parseXML(plain).find("NewName").value())
	equal(t, false, strings.Contains(plain, "Header"))
	token := parseXML(envelope("urn:dslforum-org:service:Hosts:1", "Test", "abc")).find("token")
	equal(t, []string{"abc", "avm.de"}, []string{token.value(), token.space})
	equal(t, 866, errorCode(parseXML(`<e><detail><UPnPError xmlns="urn:dslforum-org:control-1-0"><errorCode>866</errorCode></UPnPError></detail></e>`)))
	equal(t, 0, errorCode(nil))
	// Die Namen der Parameter zählen nicht als Aktion.
	equal(t, map[string]bool{"Reboot": true}, actionNames(parseXML(`<scpd><actionList><action><name>Reboot</name><argumentList><argument><name>NewX</name></argument></argumentList></action></actionList></scpd>`)))
}

func TestRouterLocation(t *testing.T) {
	for reply, ok := range map[string]bool{
		"LOCATION: http://192.0.2.1:5000/desc.xml\r\nST: urn:dslforum-org:device:InternetGatewayDevice:1":     true,
		"location: http://192.0.2.1:5000/desc.xml\r\nst: urn:dslforum-org:device:InternetGatewayDevice:1":     true,
		"LOCATION: http://192.0.2.2:5000/desc.xml\r\nST: urn:dslforum-org:device:InternetGatewayDevice:1":     false,
		"LOCATION: http://192.0.2.1:5000/desc.xml\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1": false,
		"LOCATION: file:///etc/passwd\r\nST: urn:dslforum-org:device:InternetGatewayDevice:1":                 false,
		"ST: urn:dslforum-org:device:InternetGatewayDevice:1":                                                 false,
	} {
		if at := routerLocation("HTTP/1.1 200 OK\r\n"+reply+"\r\n\r\n", addr("192.0.2.1")); (at != nil) != ok {
			t.Error(reply)
		}
	}
}

func TestMacWifi(t *testing.T) {
	lines := []string{"", "Hardware Port: Ethernet", "Device: en1", "", "Hardware Port: Wi-Fi", "Device: en0"}
	equal(t, []bool{true, false}, []bool{macWifi(lines, "en0"), macWifi(lines, "en1")})
}

// fakeRouter spielt eine FRITZ!Box: Beschreibung offen, alles andere nur mit Digest, dazu ein Port mit TLS.
type fakeRouter struct {
	port     int
	mu       sync.Mutex
	forwards map[string]string
	denyFrom int  // ab diesem Port lehnt sie Freigaben ab
	confirm  bool // verlangt eine Bestätigung
	calls    []string
}

var digestResponse = regexp.MustCompile(`nc=(\w+), cnonce="(\w+)", response="(\w+)"`)

func newFakeRouter(t *testing.T) *fakeRouter {
	f := &fakeRouter{forwards: map[string]string{}, denyFrom: 70000}
	var secure *httptest.Server
	handler := func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/tr64desc.xml" {
			var services strings.Builder
			for _, name := range []string{"DeviceInfo", "DeviceConfig", "Hosts", "WANPPPConnection", "WANIPConnection", "WLANConfiguration", "UserInterface", "X_AVM-DE_Auth"} {
				fmt.Fprintf(&services, "<service><serviceType>urn:dslforum-org:service:%s:1</serviceType><controlURL>/control/%s</controlURL><SCPDURL>/scpd/%s</SCPDURL></service>", name, name, name)
			}
			fmt.Fprintf(w, "<root><systemVersion><Display>8.02</Display></systemVersion><device><friendlyName>Musterbox</friendlyName><serviceList>%s</serviceList></device></root>", &services)
			return
		}
		body, _ := io.ReadAll(r.Body)
		_, action, _ := strings.Cut(strings.Trim(r.Header.Get("SOAPAction"), `"`), "#")
		if action != "GetSecurityPort" {
			m := digestResponse.FindStringSubmatch(r.Header.Get("Authorization"))
			good := m != nil && m[3] == md5Hex(strings.Join([]string{md5Hex("admin:Musterbox:geheim"), "n1", m[1], m[2], "auth", md5Hex(r.Method + ":" + r.URL.RequestURI())}, ":"))
			if !good {
				w.Header().Set("WWW-Authenticate", `Digest realm="Musterbox", nonce="n1", algorithm=MD5, qop="auth"`)
				w.WriteHeader(401)
				return
			}
		}
		if name, ok := strings.CutPrefix(r.URL.Path, "/scpd/"); ok {
			var names strings.Builder
			for _, k := range knownActions {
				if slices.Contains(k.services, name) {
					for _, n := range k.needs {
						fmt.Fprintf(&names, "<action><name>%s</name></action>", n)
					}
				}
			}
			fmt.Fprintf(w, "<scpd>%s</scpd>", &names)
			return
		}
		if r.URL.Path == "/sicherung" {
			_, _ = w.Write([]byte("**** Musterbox ****"))
			return
		}
		root := parseXML(string(body))
		arg := func(name string) string { return root.find(name).value() }
		f.mu.Lock()
		defer f.mu.Unlock()
		f.calls = append(f.calls, action)
		fail := func(code int) {
			w.WriteHeader(500)
			fmt.Fprintf(w, "<e><errorCode>%d</errorCode></e>", code)
		}
		out := map[string]string{}
		switch action {
		case "GetSecurityPort":
			_, port, _ := net.SplitHostPort(secure.Listener.Addr().String())
			out["NewSecurityPort"] = port
		case "GetInfo":
			out = map[string]string{"NewModelName": "Musterbox 7000", "NewSerialNumber": "S1", "NewUpTime": "77", "NewConnectionStatus": "Connected", "NewUptime": "55", "NewExternalIPAddress": "198.51.100.7", "NewSSID": "Büro", "NewEnable": "1", "NewUpgradeAvailable": "0"}
		case "AddPortMapping":
			port, _ := strconv.Atoi(arg("NewExternalPort"))
			if f.confirm && root.find("token") == nil {
				fail(866)
				return
			}
			if port >= f.denyFrom {
				fail(718)
				return
			}
			f.forwards[arg("NewExternalPort")] = arg("NewInternalClient")
		case "GetSpecificPortMappingEntry":
			out["NewInternalClient"] = f.forwards[arg("NewExternalPort")]
		case "DeletePortMapping":
			if f.forwards[arg("NewExternalPort")] == "" {
				fail(714)
				return
			}
			delete(f.forwards, arg("NewExternalPort"))
		case "SetConfig":
			out = map[string]string{"NewToken": "T1", "NewMethods": "button,dtmf;*11234", "NewState": "waitingforauth"}
		case "GetState":
			out["NewState"] = "authenticated"
		case "X_AVM-DE_GetConfigFile":
			if arg("NewX_AVM-DE_Password") != "lang-genug" || r.TLS == nil {
				fail(402)
				return
			}
			out["NewX_AVM-DE_ConfigFileUrl"] = "https://fremd.example/sicherung"
		case "Reboot":
		default:
			fail(401)
			return
		}
		fmt.Fprintf(w, `<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><u:%sResponse xmlns:u="x">`, action)
		for k, v := range out {
			fmt.Fprintf(w, "<%s>%s</%s>", k, escaped(v), k)
		}
		fmt.Fprintf(w, `</u:%sResponse></s:Body></s:Envelope>`, action)
	}
	secure = httptest.NewTLSServer(http.HandlerFunc(handler))
	plain := httptest.NewServer(http.HandlerFunc(handler))
	t.Cleanup(secure.Close)
	t.Cleanup(plain.Close)
	f.port = plain.Listener.Addr().(*net.TCPAddr).Port
	return f
}

func (f *fakeRouter) control(action, password string, args map[string]string, step string, token *string) routerAnswer {
	ctx, stop := context.WithTimeout(context.Background(), 20*time.Second)
	defer stop()
	return controlRouter(ctx, addr("127.0.0.1"), routerCommand{Access: &tr064Access{"admin", password}, Action: action, Args: args, Step: step, Token: token}, f.port)
}

func TestReadRouter(t *testing.T) {
	f := newFakeRouter(t)
	info, problem := readRouter(context.Background(), addr("127.0.0.1"), tr064Access{"admin", "geheim"}, true, f.port)
	if info == nil || problem != "" {
		t.Fatal(problem)
	}
	equal(t, []any{"Musterbox 7000", "S1", int64(77), true, "198.51.100.7", int64(55)}, []any{*info.Model, *info.Serial, *info.UptimeSeconds, *info.Connected, *info.ExternalIp, *info.ConnectedSeconds})
	equal(t, []string{"reboot", "reconnect", "wlan", "wake", "update.search", "update.install", "backup", "forward.add", "forward.remove"}, info.Features.Actions)
	equal(t, []any{"Büro", true, true}, []any{*info.Features.Wlans[0].Name, info.Features.Wlans[0].Enabled, info.Features.OwnForwardsOnly})
	equal(t, (*string)(nil), info.Notice)
	info, _ = readRouter(context.Background(), addr("127.0.0.1"), tr064Access{"admin", "falsch"}, true, f.port)
	if info.Notice == nil || !strings.HasPrefix(*info.Notice, "Benutzer oder Kennwort stimmt nicht") {
		t.Error(info.Notice)
	}
}

func TestControlRouter(t *testing.T) {
	f := newFakeRouter(t)
	equal(t, "done", f.control("reboot", "geheim", nil, "run", nil).State)
	if a := f.control("reboot", "falsch", nil, "run", nil); !strings.Contains(a.Message, "lehnt die Anmeldung ab") {
		t.Error(a)
	}
	add := map[string]string{"external": "5000", "internal": "6000", "count": "3", "client": "192.0.2.20", "protocol": "TCP"}
	equal(t, "3 Portfreigaben sind eingetragen.", f.control("forward.add", "geheim", add, "run", nil).Message)
	equal(t, map[string]string{"5000": "192.0.2.20", "5001": "192.0.2.20", "5002": "192.0.2.20"}, f.forwards)
	equal(t, "3 Portfreigaben sind entfernt.", f.control("forward.remove", "geheim", add, "run", nil).Message)
	equal(t, 0, len(f.forwards))
	// Geht es mittendrin nicht weiter, bleibt nichts zurück.
	f.denyFrom = 5002
	equal(t, "Port 5002: Der Port ist schon für ein anderes Gerät freigegeben. Es ist nichts freigegeben.", f.control("forward.add", "geheim", add, "run", nil).Message)
	equal(t, 0, len(f.forwards))
	f.denyFrom, f.confirm = 70000, true
	ask := f.control("forward.add", "geheim", add, "run", nil)
	equal(t, routerAnswer{State: "confirm", Message: "Der Router verlangt eine Bestätigung vor Ort.", Token: sys.Ptr("T1"), Methods: []string{"button", "dtmf;*11234"}}, ask)
	equal(t, "done", f.control("forward.add", "geheim", add, "confirm", ask.Token).State)
	backup := f.control("backup", "geheim", map[string]string{"password": "lang-genug"}, "run", nil)
	if backup.File == nil {
		t.Fatal(backup.Message)
	}
	packed, _ := base64.StdEncoding.DecodeString(*backup.File)
	zip, _ := gzip.NewReader(bytes.NewReader(packed))
	content, _ := io.ReadAll(zip)
	equal(t, "**** Musterbox ****", string(content))
}

// ---- Aufträge ----

type nobody struct{ feature.Host }

func (nobody) Invoke(any, string, ...any) error { return nil }

func TestScanOfAnOwnRange(t *testing.T) {
	listener, err := net.Listen("tcp4", "0.0.0.0:0")
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	var own string
	for ip := range ownAddresses() {
		if _, ok := usable(toNumber(ip), toNumber(ip), ""); ok {
			own = ip.String()
		}
	}
	if own == "" {
		t.Skip("keine eigene Adresse")
	}
	port := listener.Addr().(*net.TCPAddr).Port
	args := map[string]string{"op": "start", "ranges": own, "ports": strconv.Itoa(port)}
	if r := scanAction(context.Background(), nobody{}, feature.Request{Args: args}); !r.Ok || r.Output == nil {
		t.Fatal(r)
	}
	for range 100 {
		r := scanAction(context.Background(), nobody{}, feature.Request{Args: map[string]string{"op": "state"}})
		var scan scanDto
		if err := json.Unmarshal([]byte(*r.Output), &scan); err != nil {
			t.Fatal(err)
		}
		if scan.FinishedUtc != nil {
			if len(scan.Hosts) != 1 || !scan.Hosts[0].Self || !slices.Equal(scan.Hosts[0].Ports, []int{port}) || scan.Error != nil {
				t.Error(*r.Output)
			}
			return
		}
		time.Sleep(100 * time.Millisecond)
	}
	t.Error("der Scan wird nicht fertig")
}

func TestOrdersAreChecked(t *testing.T) {
	for _, r := range []feature.Result{
		devicesAction(context.Background(), nil, feature.Request{}),
		devicesAction(context.Background(), nil, feature.Request{Args: map[string]string{"targets": "[]"}}),
		controlAction(context.Background(), nil, feature.Request{Args: map[string]string{"command": `{"Host":"x"}`}}),
		walkAction(context.Background(), nil, feature.Request{Args: map[string]string{"op": "start", "order": "null"}}),
	} {
		equal(t, feature.Failed(badOrder), r)
	}
	r := devicesAction(context.Background(), nil, feature.Request{Args: map[string]string{"targets": `[{"Id":"x","Host":"127.0.0.1","Ping":true,"Snmp":null,"Tr064":null,"Full":true}]`}})
	var results []deviceResult
	if err := json.Unmarshal([]byte(*r.Output), &results); err != nil || results[0].Id != "x" || sys.Val(results[0].Ip) != "127.0.0.1" || results[0].Error != nil {
		t.Error(*r.Output)
	}
}
