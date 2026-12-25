//go:build unix

package discovery

import (
	"bytes"
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"strconv"
	"strings"
	"time"

	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// tr064Access ist der Zugang per TR-064. Ohne Benutzer und Kennwort verrät eine FRITZ!Box nur Modell und Version.
type tr064Access struct{ User, Password string }

// tr064Dto ist, was eine FRITZ!Box oder ein anderer Router über TR-064 verrät. Ab Serial nur mit Anmeldung.
type tr064Dto struct {
	Name, Manufacturer, Model, Firmware *string
	Serial                              *string
	UptimeSeconds                       *int64
	Connected                           *bool
	ExternalIp                          *string
	ConnectedSeconds                    *int64
	Down, Up                            *int64 // Bit pro Sekunde
	Hosts                               []routerHost
	Notice                              *string // warum die Angaben mit Anmeldung fehlen
	Features                            *routerFeatures
}

// routerHost ist ein Gerät, das der Router aus seinem Netz kennt. Blocked: Internet gesperrt, null = der Router sagt es nicht.
type routerHost struct {
	Name, Ip, Mac *string
	Active        bool
	Link          *string
	Blocked       *bool
}

const (
	tr064Port     = 49000
	maxHosts      = 1024
	maxForwards   = 256
	maxPlugs      = 64
	maxWlans      = 8
	maxAnswer     = 8 << 20
	describeLimit = 4 * time.Second
	routerLimit   = 25 * time.Second
	// Diesen Benutzernamen schreibt TR-064 für Router vor, die nur ein Kennwort kennen.
	defaultUser = "dslf-config"
	rootDevice  = "urn:dslforum-org:device:InternetGatewayDevice:1"
)

// service ist ein Dienst des Routers, kind zum Beispiel „urn:dslforum-org:service:DeviceInfo:1“, scpd die Beschreibung seiner Aktionen.
type service struct{ kind, url, scpd string }

func (s service) is(name string) bool {
	return strings.HasSuffix(s.kind, ":service:"+name) || strings.Contains(s.kind, ":service:"+name+":")
}

// routerFailure: Der Router hat die Aktion mit einem Fehler aus seiner Dokumentation abgelehnt.
type routerFailure int

func (e routerFailure) Error() string { return fmt.Sprintf("TR-064-Fehler %d", int(e)) }

var errDenied = errors.New("der Router lehnt die Anmeldung ab")

// router ist die Beschreibung eines Routers und wo sie liegt. Alles andere muss auf demselben Gerät liegen.
type router struct {
	base     *url.URL
	info     tr064Dto
	services []service
}

// routerClient liest einen Router aus und steuert ihn (control.go). Welche Dienste und Aktionen er anbietet, steht in seiner eigenen
// Beschreibung, darum geht es mit jedem Router, der den Standard kennt. Die FRITZ!Box bringt eigene Erweiterungen (X_AVM-DE) mit.
type routerClient struct {
	router
	http    *http.Client
	control *url.URL
	token   string
}

// routerHTTP geht direkt ins lokale Netz, nicht über einen Proxy, und nur zu dem Gerät, das gemeint ist.
func routerHTTP(a *tr064Access) *http.Client {
	var t http.RoundTripper = &http.Transport{
		// Router haben im lokalen Netz nur ein selbst ausgestelltes Zertifikat. Verschlüsselt ist es trotzdem, und das Kennwort geht auch
		// hier nur per Digest hinaus.
		TLSClientConfig: &tls.Config{InsecureSkipVerify: true, MinVersion: tls.VersionTLS10},
		MaxIdleConns:    4, IdleConnTimeout: 30 * time.Second,
	}
	if a != nil && a.Password != "" {
		t = &digestLogin{user: tool.FirstOf(a.User, defaultUser), password: a.Password, next: t}
	}
	return &http.Client{Transport: t, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
}

// open meldet sich am Router an, verschlüsselt, wenn er einen Port dafür nennt.
func (r router) open(a *tr064Access, securePort int) *routerClient {
	control := r.base
	if securePort > 0 {
		control = &url.URL{Scheme: "https", Host: net.JoinHostPort(r.base.Hostname(), strconv.Itoa(securePort)), Path: "/"}
	}
	return &routerClient{router: r, http: routerHTTP(a), control: control}
}

func (c *routerClient) close() { c.http.CloseIdleConnections() }

// ---- Finden ----

// findRouter: Üblich ist Port 49000. Liegt die Beschreibung woanders, verrät der Router es auf Nachfrage (SSDP).
func findRouter(ctx context.Context, ip netip.Addr, port int) (found *router, problem string) {
	client := routerHTTP(nil)
	defer client.CloseIdleConnections()
	found, answered := describe(ctx, client, &url.URL{Scheme: "http", Host: net.JoinHostPort(ip.String(), strconv.Itoa(port)), Path: "/tr64desc.xml"})
	if found == nil {
		if location := searchRouter(ctx, ip); location != nil {
			var replied bool
			found, replied = describe(ctx, client, location)
			answered = answered || replied
		}
	}
	switch {
	case found != nil:
		return found, ""
	case answered:
		return nil, "Das Gerät antwortet, aber nicht mit TR-064."
	}
	return nil, "Keine Antwort über TR-064. Bei einer FRITZ!Box muss unter Heimnetz, Netzwerk der Zugriff für Anwendungen eingeschaltet sein, bei anderen Routern TR-064 selbst."
}

func describe(ctx context.Context, client *http.Client, at *url.URL) (found *router, answered bool) {
	ctx, stop := context.WithTimeout(ctx, describeLimit)
	defer stop()
	status, body, err := fetch(ctx, client, at)
	if err != nil {
		return nil, status != 0
	}
	root := parseXML(string(body))
	info, services := describeInfo(root), routerServices(root)
	if info == nil || len(services) == 0 {
		return nil, true
	}
	return &router{base: &url.URL{Scheme: at.Scheme, Host: at.Host, Path: "/"}, info: *info, services: services}, true
}

// fetch holt eine Datei. Der Status ist 0, wenn gar keine Antwort kam. Alles außer Erfolg ist ein Fehler.
func fetch(ctx context.Context, client *http.Client, at *url.URL) (status int, body []byte, err error) {
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, at.String(), nil)
	if err != nil {
		return 0, nil, err
	}
	reply, err := client.Do(request)
	if err != nil {
		return 0, nil, err
	}
	defer reply.Body.Close()
	if reply.StatusCode < 200 || reply.StatusCode > 299 {
		return reply.StatusCode, nil, errors.New(reply.Status)
	}
	body, err = readAnswer(reply)
	return reply.StatusCode, body, err
}

func readAnswer(reply *http.Response) ([]byte, error) {
	body, err := io.ReadAll(io.LimitReader(reply.Body, maxAnswer+1))
	if err == nil && len(body) > maxAnswer {
		err = errors.New("die Antwort ist zu groß")
	}
	return body, err
}

// searchRouter fragt nur dieses eine Gerät, nicht das ganze Netz.
func searchRouter(ctx context.Context, ip netip.Addr) *url.URL {
	c, err := net.ListenUDP("udp4", nil)
	if err != nil {
		return nil
	}
	defer c.Close()
	until := time.Now().Add(2 * time.Second)
	if end, ok := ctx.Deadline(); ok && end.Before(until) {
		until = end
	}
	_ = c.SetDeadline(until)
	question := fmt.Sprintf("M-SEARCH * HTTP/1.1\r\nHOST: %s:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: %s\r\n\r\n", ip, rootDevice)
	if _, err = c.WriteToUDPAddrPort([]byte(question), netip.AddrPortFrom(ip, 1900)); err != nil {
		return nil
	}
	buffer := make([]byte, 4096)
	for {
		n, from, err := c.ReadFromUDPAddrPort(buffer)
		if err != nil {
			return nil
		}
		if from.Addr().Unmap() == ip {
			if at := routerLocation(string(buffer[:n]), ip); at != nil {
				return at
			}
		}
	}
}

// routerLocation ist die Adresse der Beschreibung aus einer SSDP-Antwort, aber nur auf dem gefragten Gerät.
func routerLocation(reply string, ip netip.Addr) *url.URL {
	header := func(name string) string {
		for line := range strings.SplitSeq(reply, "\n") {
			key, value, ok := strings.Cut(strings.TrimSpace(line), ":")
			if ok && strings.EqualFold(key, name) {
				return strings.TrimSpace(value)
			}
		}
		return ""
	}
	if !strings.HasPrefix(strings.ToLower(header("ST")), "urn:dslforum-org:") {
		return nil
	}
	at, err := url.Parse(header("LOCATION"))
	if err != nil || at.Scheme != "http" {
		return nil
	}
	if host, err := netip.ParseAddr(at.Hostname()); err != nil || host != ip {
		return nil
	}
	return at
}

func describeInfo(root *element) *tr064Dto {
	value := func(name string) *string { return clipped(root.find(name).value()) }
	info := &tr064Dto{Name: value("friendlyName"), Manufacturer: value("manufacturer"), Model: value("modelName"), Firmware: value("Display")}
	if info.Name == nil && info.Model == nil {
		return nil
	}
	return info
}

func routerServices(root *element) []service {
	var list []service
	for _, e := range root.all("service") {
		if s := (service{e.child("serviceType").value(), e.child("controlURL").value(), e.child("SCPDURL").value()}); s.kind != "" && s.url != "" {
			list = append(list, s)
		}
	}
	return list
}

// ---- Lesen ----

func readRouter(ctx context.Context, ip netip.Addr, a tr064Access, full bool, port int) (*tr064Dto, string) {
	found, problem := findRouter(ctx, ip, port)
	if found == nil {
		return nil, problem
	}
	if !full || a.Password == "" {
		return &found.info, ""
	}
	c := found.open(&a, 0)
	defer c.close()
	ctx, stop := context.WithTimeout(ctx, routerLimit)
	defer stop()
	c.details(ctx)
	if ctx.Err() != nil {
		c.info.Notice = sys.Ptr("Das Gerät antwortet zu langsam, darum sind nicht alle Angaben da.")
	}
	return &c.info, ""
}

func (c *routerClient) details(ctx context.Context) {
	info, err := c.call(ctx, c.first("DeviceInfo:1"), "GetInfo")
	if err != nil {
		if errors.Is(err, errDenied) {
			c.info.Notice = sys.Ptr("Benutzer oder Kennwort stimmt nicht, oder dem Benutzer fehlt das Recht für die Einstellungen.")
		}
		return
	}
	if model := info.text("NewModelName"); model != nil {
		c.info.Model = model
	}
	if version := info.text("NewSoftwareVersion"); version != nil {
		c.info.Firmware = version
	}
	c.info.Serial, c.info.UptimeSeconds = info.text("NewSerialNumber"), info.number("NewUpTime")

	// Jeder Teil für sich: Fehlt dem Benutzer ein Recht, etwa für Smart Home, soll der Rest trotzdem da sein.
	denied := false
	part := func(read func() error) {
		if ctx.Err() == nil && errors.Is(read(), errDenied) {
			denied = true
		}
	}
	part(func() error {
		line, err := c.call(ctx, c.first("WANCommonInterfaceConfig:1"), "GetCommonLinkProperties")
		c.info.Down, c.info.Up = line.number("NewLayer1DownstreamMaxBitRate"), line.number("NewLayer1UpstreamMaxBitRate")
		return err
	})
	part(func() error {
		_, wan, err := c.wan(ctx)
		if status := wan.text("NewConnectionStatus"); status != nil {
			c.info.Connected = sys.Ptr(*status == "Connected")
		}
		if sys.Val(c.info.Connected) {
			c.info.ConnectedSeconds = wan.number("NewUptime")
			if ip, bad := netip.ParseAddr(sys.Val(wan.text("NewExternalIPAddress"))); bad == nil && ip != netip.IPv4Unspecified() {
				c.info.ExternalIp = sys.Ptr(ip.String())
			}
		}
		return err
	})
	part(func() (err error) { c.info.Hosts, err = c.hosts(ctx); return })
	c.features(ctx, part)
	if denied {
		c.info.Notice = sys.Ptr("Dem Benutzer fehlen Rechte, darum sind nicht alle Angaben da.")
	}
}

// wan: Je nach Anschluss meldet sich die Einwahl (DSL) oder die IP-Verbindung (Kabel, Glasfaser, hinter einem Modem).
func (c *routerClient) wan(ctx context.Context) (best *service, state fields, err error) {
	lines := append(c.every("WANPPPConnection"), c.every("WANIPConnection")...)
	for _, s := range lines[:min(len(lines), 8)] {
		found, err := c.call(ctx, &s, "GetInfo")
		if err != nil {
			return nil, nil, err
		}
		if found == nil {
			continue
		}
		if sys.Val(found.text("NewConnectionStatus")) == "Connected" {
			return &s, found, nil
		}
		if best == nil {
			best, state = &s, found
		}
	}
	return best, state, nil
}

// hosts sind die bekannten Geräte. Die FRITZ!Box gibt die ganze Liste auf einmal heraus, andere Router nur einzeln.
func (c *routerClient) hosts(ctx context.Context) ([]routerHost, error) {
	s := c.first("Hosts:1")
	list, err := c.call(ctx, s, "X_AVM-DE_GetHostListPath")
	if err != nil {
		return nil, err
	}
	// Nur ein Pfad auf demselben Gerät, nie eine fremde Adresse.
	if path := sys.Val(list.text("NewX_AVM-DE_HostListPath")); strings.HasPrefix(path, "/") {
		if at := c.address(path); at != nil {
			if _, body, err := fetch(ctx, c.http, at); err == nil {
				return parseHosts(parseXML(string(body))), nil
			}
		}
	}
	state, err := c.call(ctx, s, "GetHostNumberOfEntries")
	count := state.number("NewHostNumberOfEntries")
	if err != nil || count == nil {
		return nil, err
	}
	hosts := []routerHost{}
	for i := range min(*count, 128) {
		h, err := c.call(ctx, s, "GetGenericHostEntry", "NewIndex", strconv.FormatInt(i, 10))
		if err != nil {
			return hosts, err
		}
		if h != nil {
			hosts = append(hosts, routerHost{h.text("NewHostName"), h.text("NewIPAddress"), h.text("NewMACAddress"), h.flag("NewActive"), h.text("NewInterfaceType"), nil})
		}
	}
	return hosts, nil
}

func parseHosts(root *element) []routerHost {
	if root == nil {
		return nil
	}
	hosts := []routerHost{}
	items := root.all("Item")
	for _, e := range items[:min(len(items), maxHosts)] {
		value := func(name string) *string { return clipped(e.child(name).value()) }
		h := routerHost{value("X_AVM-DE_FriendlyName"), value("IPAddress"), value("MACAddress"), sys.Val(value("Active")) == "1", value("InterfaceType"), nil}
		// Der Name, den der Besitzer in der FRITZ!Box vergeben hat, ist der bessere.
		if h.Name == nil {
			h.Name = value("HostName")
		}
		if blocked := value("X_AVM-DE_Disallow"); blocked != nil {
			h.Blocked = sys.Ptr(*blocked == "1")
		}
		hosts = append(hosts, h)
	}
	return hosts
}

// ---- Aufrufe ----

// fields ist die Antwort auf einen Aufruf.
type fields map[string]string

func (f fields) text(name string) *string { return clipped(f[name]) }

func (f fields) number(name string) *int64 {
	n, err := strconv.ParseInt(strings.TrimSpace(f[name]), 10, 64)
	if err != nil || n < 0 {
		return nil
	}
	return &n
}

func (f fields) flag(name string) bool {
	v := sys.Val(f.text(name))
	return v == "1" || v == "true" || v == "True"
}

func (c *routerClient) every(name string) []service {
	return filter(c.services, func(s service) bool { return s.is(name) })
}

func (c *routerClient) first(name string) *service {
	if list := c.every(name); len(list) > 0 {
		return &list[0]
	}
	return nil
}

// address ist eine Adresse auf dem Router, für die Anmeldung verschlüsselt, wenn er das kann. nil = sie zeigt auf ein anderes Gerät.
func (c *routerClient) address(path string) *url.URL {
	at, err := c.base.Parse(path)
	if err != nil || at.Host != c.base.Host || at.Scheme != c.base.Scheme {
		return nil
	}
	return onControl(c.control, at)
}

func onControl(control, at *url.URL) *url.URL {
	return &url.URL{Scheme: control.Scheme, Host: control.Host, Path: at.Path, RawPath: at.RawPath, RawQuery: at.RawQuery}
}

// call liefert nil, wenn es den Dienst oder die Abfrage an dem Gerät nicht gibt. Ein Fehler heißt: Anmeldung abgelehnt oder Zeit abgelaufen.
func (c *routerClient) call(ctx context.Context, s *service, action string, args ...string) (fields, error) {
	if s == nil {
		return nil, nil
	}
	found, err := c.invoke(ctx, *s, action, args...)
	if err != nil && !errors.Is(err, errDenied) && ctx.Err() == nil {
		return nil, nil
	}
	return found, err
}

// invoke meldet, woran es lag. args sind abwechselnd Name und Wert.
func (c *routerClient) invoke(ctx context.Context, s service, action string, args ...string) (fields, error) {
	at := c.address(s.url)
	if at == nil {
		return nil, routerFailure(401)
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, at.String(), bytes.NewReader([]byte(envelope(s.kind, action, c.token, args...))))
	if err != nil {
		return nil, err
	}
	request.Header.Set("Content-Type", "text/xml; charset=utf-8")
	request.Header["SOAPAction"] = []string{fmt.Sprintf(`"%s#%s"`, s.kind, action)}
	reply, err := c.http.Do(request)
	if err != nil {
		return nil, err
	}
	defer reply.Body.Close()
	if reply.StatusCode == http.StatusUnauthorized || reply.StatusCode == http.StatusForbidden {
		return nil, errDenied
	}
	body, err := readAnswer(reply)
	if err != nil {
		return nil, err
	}
	root := parseXML(string(body))
	if reply.StatusCode < 200 || reply.StatusCode > 299 {
		return nil, routerFailure(errorCode(root))
	}
	answer := root.find(action + "Response")
	if answer == nil {
		return nil, routerFailure(0)
	}
	found := fields{}
	for _, e := range answer.nodes {
		if _, known := found[e.name]; !known {
			found[e.name] = e.value()
		}
	}
	return found, nil
}

// envelope: token ist der Nachweis der Bestätigung an der FRITZ!Box (X_AVM-DE_Auth).
func envelope(kind, action, token string, args ...string) string {
	var b strings.Builder
	b.WriteString(`<?xml version="1.0" encoding="utf-8"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">`)
	if token != "" {
		fmt.Fprintf(&b, `<s:Header><avm:token xmlns:avm="avm.de" s:mustUnderstand="1">%s</avm:token></s:Header>`, escaped(token))
	}
	fmt.Fprintf(&b, `<s:Body><u:%s xmlns:u="%s">`, action, escaped(kind))
	for i := 0; i+1 < len(args); i += 2 {
		fmt.Fprintf(&b, "<%s>%s</%s>", args[i], escaped(args[i+1]), args[i])
	}
	fmt.Fprintf(&b, `</u:%s></s:Body></s:Envelope>`, action)
	return b.String()
}

// errorCode ist die Fehlernummer aus einer SOAP-Antwort, 0 = keine angegeben.
func errorCode(root *element) int {
	n, _ := strconv.Atoi(root.find("errorCode").value())
	return n
}
