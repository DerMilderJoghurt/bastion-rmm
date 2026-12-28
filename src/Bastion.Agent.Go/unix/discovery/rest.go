//go:build unix

package discovery

import (
	"context"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/cookiejar"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"
	"unicode/utf8"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// restOrder sind mehrere Aufrufe der REST-Schnittstelle eines Geräts, etwa von RouterOS. Die Zugangsdaten darin dürfen nie ins Log.
type restOrder struct {
	Host   string
	Access *struct {
		Tls                   bool
		Port                  int
		User                  string
		Password, Certificate string
		// Soap ist die Kopfzeile „SOAPAction“, etwa bei VMware. Leer heißt REST.
		Soap string
	}
	Calls []restCall
}

type restCall struct {
	Method, Path      string
	Body              *string
	Seconds, MaxBytes int
	MayDrop           bool
	// Must: Antwortet das Gerät mit einem Fehler, entfallen die übrigen Aufrufe.
	Must bool
}

type restAnswer struct {
	State, Message  string
	Ip, Certificate *string
	Results         []restResult
}

type restResult struct {
	Status    int
	Body      string
	Error     *string
	Truncated bool
}

const (
	restMaxSeconds = 70
	restMaxCalls   = 80
	restMaxBytes   = 4 << 20
	restMaxTotal   = 8 << 20
	soapPath       = "/sdk"
	soapMaxBytes   = 16 << 20
	soapMaxTotal   = 32 << 20
)

// soapAction erlaubt nur Namen wie „urn:vim25/6.0“.
var soapAction = regexp.MustCompile(`^urn:[A-Za-z0-9:/.]{1,60}$`)

func restAction(ctx context.Context, _ feature.Host, r feature.Request) feature.Result {
	var order restOrder
	if json.Unmarshal([]byte(r.Args["order"]), &order) != nil || !order.valid() {
		return feature.Failed(badOrder)
	}
	ctx, stop := context.WithTimeout(ctx, sshLimit)
	defer stop()
	result := restAnswer{State: sshFailed, Message: "Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig.", Results: []restResult{}}
	select {
	case sshSlots <- struct{}{}:
		result = runRest(ctx, order)
		<-sshSlots
	case <-ctx.Done():
	}
	logs.Debug(source, "REST: %s, %d von %d Aufrufen", result.State, len(result.Results), len(order.Calls))
	text := packJSON(result)
	return feature.Result{Ok: result.State == sshOk, Message: result.Message, Output: &text}
}

func (o *restOrder) valid() bool {
	if o.Access != nil && o.Access.Soap != "" && !soapAction.MatchString(o.Access.Soap) {
		return false
	}
	return o.Host != "" && o.Access != nil && o.Access.User != "" && o.Access.Port > 0 && o.Access.Port <= 65535 && len(o.Calls) > 0 && len(o.Calls) <= restMaxCalls &&
		!slices.ContainsFunc(o.Calls, func(c restCall) bool { return !c.valid(o.Access.Soap != "") })
}

// valid lässt nur die REST-Schnittstelle zu, nicht andere Seiten des Geräts.
func (c *restCall) valid(soap bool) bool {
	if soap {
		return c.Method == "POST" && c.Path == soapPath && c.Body != nil
	}
	return slices.Contains([]string{"GET", "POST", "PUT", "PATCH", "DELETE"}, c.Method) && strings.HasPrefix(c.Path, "/rest/") && !strings.Contains(c.Path, "..") &&
		!strings.ContainsFunc(c.Path, func(r rune) bool { return r <= ' ' || r == '#' || r == '\\' || r == 127 })
}

func runRest(ctx context.Context, order restOrder) (result restAnswer) {
	result.Results = []restResult{}
	done := func(state, message string) restAnswer {
		result.State, result.Message = state, message
		return result
	}
	ip, ok := resolve(ctx, order.Host)
	if !ok {
		return done(sshUnresolved, unresolved)
	}
	result.Ip = sys.Ptr(ip.String())
	access, seen := order.Access, ""
	// Router weisen sich mit einem selbst ausgestellten Zertifikat aus. Es zählt darum, dass es dasselbe bleibt.
	transport := &http.Transport{
		DialContext: (&net.Dialer{Timeout: 10 * time.Second}).DialContext, TLSHandshakeTimeout: 15 * time.Second, MaxConnsPerHost: 1,
		TLSClientConfig: &tls.Config{InsecureSkipVerify: true, VerifyPeerCertificate: func(raw [][]byte, _ [][]*x509.Certificate) error {
			if len(raw) == 0 {
				return errHostKey
			}
			sum := sha256.Sum256(raw[0])
			seen = strings.ToUpper(hex.EncodeToString(sum[:]))
			result.Certificate = sys.Ptr(seen)
			if access.Certificate != "" && access.Certificate != seen {
				return errHostKey
			}
			return nil
		}},
	}
	defer transport.CloseIdleConnections()
	client := &http.Client{Transport: transport, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}
	most, total := restMaxBytes, restMaxTotal
	if access.Soap != "" {
		// Die Sitzung nach der Anmeldung gilt nur für diesen Auftrag.
		client.Jar, _ = cookiejar.New(nil)
		most, total = soapMaxBytes, soapMaxTotal
	}
	scheme := "http"
	if access.Tls {
		scheme = "https"
	}
	base, left := scheme+"://"+net.JoinHostPort(ip.String(), strconv.Itoa(access.Port)), total
	for _, call := range order.Calls {
		status, body, cut, err := call.run(ctx, client, base, access.User, access.Password, access.Soap, min(max(1, min(call.MaxBytes, most)), left))
		switch {
		case err == nil && status == http.StatusUnauthorized && access.Soap == "":
			return done(sshLogin, "Benutzer oder Kennwort stimmt nicht, oder dem Benutzer fehlt das Recht „rest-api“.")
		case err == nil:
			result.Results = append(result.Results, restResult{Status: status, Body: body, Truncated: cut})
			if call.Must && status >= 400 {
				return done(sshOk, "")
			}
			if left -= len(body); left <= 0 {
				return done(sshFailed, "Das Gerät hat zu viel auf einmal geantwortet.")
			}
		case ctx.Err() != nil:
			return done(sshFailed, "Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig.")
		case errors.Is(err, errHostKey):
			return done(sshHostKey, "Das Gerät zeigt ein anderes Zertifikat als bisher. Bastion hat sich nicht angemeldet.")
		case errors.Is(err, context.DeadlineExceeded):
			slow := restResult{}
			if !call.MayDrop {
				slow.Error = sys.Ptr(fmt.Sprintf("Nach %d Sekunden abgebrochen.", int(call.limit().Seconds())))
			}
			result.Results = append(result.Results, slow)
			if len(result.Results) == 1 && !call.MayDrop {
				return done(sshUnreachable, fmt.Sprintf("Port %d antwortet nicht rechtzeitig.", access.Port))
			}
		case call.MayDrop && len(result.Results) > 0:
			result.Results = append(result.Results, restResult{})
			return done(sshOk, "")
		case len(result.Results) > 0:
			return done(sshFailed, sshDropped)
		default:
			return done(explainRest(err, access.Tls, access.Soap != "", access.Port))
		}
	}
	return done(sshOk, "")
}

func explainRest(err error, secure, soap bool, port int) (state, message string) {
	var alert tls.AlertError
	var header tls.RecordHeaderError
	var timeout net.Error
	switch {
	case errors.Is(err, syscall.ECONNREFUSED):
		return sshUnreachable, fmt.Sprintf("An Port %d nimmt das Gerät keine Verbindung an. Ist der Dienst dort eingeschaltet?", port)
	case soap && (errors.As(err, &alert) || errors.As(err, &header) || errors.Is(err, io.EOF)):
		return sshMethods, "Die verschlüsselte Verbindung kam nicht zustande. Ist das der Port der Weboberfläche?"
	case errors.As(err, &alert), errors.As(err, &header), secure && errors.Is(err, io.EOF):
		return sshMethods, "Die verschlüsselte Verbindung kam nicht zustande. Hat der Dienst „www-ssl“ ein Zertifikat?"
	case errors.As(err, &timeout) && timeout.Timeout():
		return sshUnreachable, fmt.Sprintf("Port %d antwortet nicht rechtzeitig.", port)
	}
	if soap {
		return sshUnreachable, "Das Gerät ist im Netz nicht erreichbar."
	}
	return sshUnreachable, "Das Gerät ist über REST nicht erreichbar."
}

func (c *restCall) limit() time.Duration {
	return time.Duration(max(1, min(c.Seconds, restMaxSeconds))) * time.Second
}

func (c *restCall) run(ctx context.Context, client *http.Client, base, user, password, soap string, most int) (status int, body string, cut bool, err error) {
	ctx, stop := context.WithTimeout(ctx, c.limit())
	defer stop()
	var content io.Reader
	if c.Body != nil {
		content = strings.NewReader(*c.Body)
	}
	request, err := http.NewRequestWithContext(ctx, c.Method, base+c.Path, content)
	if err != nil {
		return 0, "", false, err
	}
	switch {
	case soap != "":
		request.Header.Set("Content-Type", "text/xml; charset=utf-8")
		request.Header.Set("SOAPAction", `"`+soap+`"`)
	case c.Body != nil:
		request.Header.Set("Content-Type", "application/json")
		fallthrough
	default:
		request.SetBasicAuth(user, password)
	}
	response, err := client.Do(request)
	if err != nil {
		return 0, "", false, err
	}
	defer response.Body.Close()
	data, err := io.ReadAll(io.LimitReader(response.Body, int64(most)+1))
	if err != nil {
		return 0, "", false, err
	}
	if cut = len(data) > most; cut {
		data = data[:most]
	}
	if !utf8.Valid(data) {
		return response.StatusCode, strings.ToValidUTF8(string(data), "\uFFFD"), cut, nil
	}
	return response.StatusCode, string(data), cut, nil
}
