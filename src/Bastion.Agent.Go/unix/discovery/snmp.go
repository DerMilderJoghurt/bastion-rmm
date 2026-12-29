//go:build unix

package discovery

import (
	"bytes"
	"context"
	"encoding/binary"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"log"
	"math"
	"net"
	"net/netip"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"
	"unicode"
	"unicode/utf8"

	"github.com/gosnmp/gosnmp"

	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// snmpAccess ist der Zugang per SNMP. Der Agent merkt sich nichts davon, der Server schickt ihn bei jeder Abfrage mit.
type snmpAccess struct {
	Version         string // 1, 2c oder 3
	Port            int
	Community       string // nur v1 und v2c
	User            string
	Level           string // noAuthNoPriv, authNoPriv oder authPriv
	Auth            string
	AuthPassword    string
	Privacy         string
	PrivacyPassword string
}

type snmpSystem struct {
	Name, Description *string
	// Springt nach 497 Tagen auf 0.
	UptimeSeconds     *int64
	Contact, Location *string
	ObjectId          *string
	// Zeitpunkt, zu dem die Zähler der Schnittstellen gelesen wurden.
	MeasuredUtc time.Time
}

type snmpInterface struct {
	Index   int
	Name    string
	Alias   *string
	Type    int
	Speed   int64 // Bit pro Sekunde, 0 = unbekannt
	Mac     *string
	Enabled bool
	Status  string
	// Ohne Wide laufen die Zähler nach 4 GB über.
	InBytes, OutBytes                            *uint64
	Wide                                         bool
	InErrors, OutErrors, InDiscards, OutDiscards int64
}

// snmpValue ist ein gelesener Wert, Type einer aus SnmpTypes.
type snmpValue struct{ Oid, Type, Value string }

// snmpFailure ist ein Fehler mit einem Text, den Bastion so anzeigen kann.
type snmpFailure string

func (e snmpFailure) Error() string { return string(e) }

const (
	maxInterfaces = 1024
	repetitions   = 20
	snmpTimeout   = 2 * time.Second

	oidSystem   = "1.3.6.1.2.1.1"
	oidUptime   = oidSystem + ".3.0"
	oidIfTable  = "1.3.6.1.2.1.2.2.1"
	oidIfXTable = "1.3.6.1.2.1.31.1.1.1"
	oidVendors  = "1.3.6.1.4.1"
	oidAfter    = "1.3.6.1.4.2"

	maxSnmpValue = 1000
	maxOid       = 512
)

// Kennwörter und daraus berechnete Schlüssel bleiben nicht im Speicher liegen.
func init() { gosnmp.PasswordCaching(false) }

// snmpClient liest per SNMP v1, v2c und v3. Es wird nur gelesen, nie gesetzt.
type snmpClient struct {
	g     *gosnmp.GoSNMP
	ctx   context.Context
	ready bool
	// reason ist die Nummer des letzten Berichts, mit dem das Gerät eine Anfrage abgelehnt hat (v3).
	reason byte
	// first ist die Wartezeit des ersten Versuchs, wenn der Auftrag eine nennt.
	first time.Duration
	again int
}

// reportConn liest Berichte mit. Lehnt ein Gerät Benutzer oder Kennwort ab, ist sein Bericht nicht unterschrieben, und gosnmp verwirft ihn
// samt dem Grund. Für die Anzeige darf er trotzdem zählen, mehr geschieht damit nicht.
type reportConn struct {
	net.Conn
	reason *byte
}

// usmStats ist 1.3.6.1.6.3.15.1.1, dahinter folgen die Nummer des Berichts und eine Null.
var usmStats = []byte{0x2B, 6, 1, 6, 3, 15, 1, 1}

func (c reportConn) Read(b []byte) (int, error) {
	n, err := c.Conn.Read(b)
	if at := bytes.Index(b[:max(n, 0)], usmStats); at >= 0 && at+len(usmStats)+1 < n && b[at+len(usmStats)+1] == 0 {
		*c.reason = b[at+len(usmStats)]
	}
	return n, err
}

func newSnmp(ctx context.Context, ip netip.Addr, a snmpAccess) *snmpClient {
	g := &gosnmp.GoSNMP{
		Target: ip.String(), Port: uint16(a.Port), Community: a.Community, Version: gosnmp.Version2c, Context: ctx, Timeout: snmpTimeout, Retries: 1,
		MaxOids: gosnmp.MaxOids, Logger: gosnmp.NewLogger(log.New(io.Discard, "", 0)),
	}
	switch a.Version {
	case "1":
		g.Version = gosnmp.Version1
	case "3":
		g.Version, g.Community, g.SecurityModel = gosnmp.Version3, "", gosnmp.UserSecurityModel
		g.MsgFlags, g.SecurityParameters = security(a)
	}
	return &snmpClient{g: g, ctx: ctx}
}

func security(a snmpAccess) (gosnmp.SnmpV3MsgFlags, *gosnmp.UsmSecurityParameters) {
	p := &gosnmp.UsmSecurityParameters{UserName: a.User, AuthenticationProtocol: gosnmp.NoAuth, PrivacyProtocol: gosnmp.NoPriv}
	if a.Level != "authNoPriv" && a.Level != "authPriv" {
		return gosnmp.NoAuthNoPriv, p
	}
	p.AuthenticationPassphrase = a.AuthPassword
	switch a.Auth {
	case "MD5":
		p.AuthenticationProtocol = gosnmp.MD5
	case "SHA-1":
		p.AuthenticationProtocol = gosnmp.SHA
	case "SHA-512":
		p.AuthenticationProtocol = gosnmp.SHA512
	default:
		p.AuthenticationProtocol = gosnmp.SHA256
	}
	if a.Level != "authPriv" {
		return gosnmp.AuthNoPriv, p
	}
	p.PrivacyPassphrase = a.PrivacyPassword
	switch a.Privacy {
	case "DES":
		p.PrivacyProtocol = gosnmp.DES
	// Reicht der Hash nicht für den Schlüssel, wird er nach Reeder verlängert, wie im .NET-Agent und bei Cisco. gosnmp hängt dafür ein C an.
	case "AES-192":
		p.PrivacyProtocol = gosnmp.AES192C
	case "AES-256":
		p.PrivacyProtocol = gosnmp.AES256C
	default:
		p.PrivacyProtocol = gosnmp.AES
	}
	return gosnmp.AuthPriv, p
}

func (c *snmpClient) close() {
	if c.g.Conn != nil {
		c.g.Conn.Close()
	}
}

func (c *snmpClient) old() bool { return c.g.Version == gosnmp.Version1 }

func (c *snmpClient) request(send func() (*gosnmp.SnmpPacket, error)) ([]gosnmp.SnmpPDU, error) {
	if !c.ready {
		if err := c.g.Connect(); err != nil {
			return nil, c.explain(err)
		}
		c.g.Conn, c.ready = reportConn{c.g.Conn, &c.reason}, true
	}
	c.reason = 0
	reply, err := send()
	// gosnmp kann die Wartezeit nur verdoppeln, deshalb wiederholt Bastion hier selbst.
	for try := 1; try <= c.again && errors.Is(err, gosnmp.ErrMaxRetriesExceeded) && c.ctx.Err() == nil; try++ {
		c.g.Timeout = c.first * time.Duration(try+1)
		reply, err = send()
	}
	if c.first > 0 {
		c.g.Timeout = c.first
	}
	if err == nil && reply.PDUType == gosnmp.Report {
		err = gosnmp.ErrUnknownReportPDU
	}
	if err != nil {
		return nil, c.explain(err)
	}
	switch {
	case reply.Error == gosnmp.NoError:
		return reply.Variables, nil
	case c.old() && reply.Error == gosnmp.NoSuchName: // gibt es an diesem Gerät nicht
		return nil, nil
	case reply.Error == gosnmp.AuthorizationError:
		return nil, snmpFailure("Der Benutzer darf diese Werte nicht lesen.")
	}
	return nil, snmpFailure(fmt.Sprintf("Das Gerät meldet den SNMP-Fehler %d.", reply.Error))
}

func (c *snmpClient) explain(err error) error {
	v3 := c.g.Version == gosnmp.Version3
	pick := func(new, old string) error {
		if v3 {
			return snmpFailure(new)
		}
		return snmpFailure(old)
	}
	switch {
	case c.ctx.Err() != nil:
		return c.ctx.Err()
	case errors.Is(err, syscall.ECONNREFUSED):
		return snmpFailure("Am Gerät ist SNMP auf diesem Port nicht eingeschaltet.")
	case c.reason == 1:
		return snmpFailure("Das Gerät verlangt eine andere Sicherheitsstufe.")
	case c.reason == 3:
		return snmpFailure("Den Benutzer kennt das Gerät nicht.")
	case c.reason == 5:
		return snmpFailure("Das Passwort oder das Verfahren für die Anmeldung stimmt nicht.")
	case c.reason == 6:
		return snmpFailure("Das Passwort oder das Verfahren für die Verschlüsselung stimmt nicht.")
	case errors.Is(err, gosnmp.ErrNotInTimeWindow), errors.Is(err, gosnmp.ErrUnknownEngineID), errors.Is(err, gosnmp.ErrUnknownReportPDU),
		errors.Is(err, gosnmp.ErrUnknownSecurityModels), errors.Is(err, gosnmp.ErrInvalidMsgs), errors.Is(err, gosnmp.ErrUnknownPDUHandlers):
		return snmpFailure("Das Gerät lehnt die Anfrage ab.")
	case errors.Is(err, gosnmp.ErrMaxRetriesExceeded), errors.Is(err, context.DeadlineExceeded):
		return pick("Keine Antwort per SNMP. Ist es am Gerät eingeschaltet, stimmen Port, Verfahren und Passwort für die Verschlüsselung?",
			"Keine Antwort per SNMP. Ist es am Gerät eingeschaltet, stimmen Port und Community?")
	}
	if network := syscall.Errno(0); errors.As(err, &network) {
		return snmpFailure(network.Error())
	}
	return pick("Die Antwort ließ sich nicht lesen. Stimmen Verfahren und Passwörter?", "Die Antwort des Geräts ist kein gültiges SNMP.")
}

func (c *snmpClient) get(ids ...string) ([]gosnmp.SnmpPDU, error) {
	return c.request(func() (*gosnmp.SnmpPacket, error) { return c.g.Get(ids) })
}

func (c *snmpClient) next(from string, size uint32) ([]gosnmp.SnmpPDU, error) {
	return c.request(func() (*gosnmp.SnmpPacket, error) {
		if size == 1 {
			return c.g.GetNext([]string{from})
		}
		return c.g.GetBulk([]string{from}, 0, size)
	})
}

// check fragt, ob das Gerät mit diesen Zugangsdaten antwortet.
func (c *snmpClient) check() error { _, err := c.get(oidUptime); return err }

func oidOf(v gosnmp.SnmpPDU) string { return strings.TrimPrefix(v.Name, ".") }

func (c *snmpClient) read() (*snmpSystem, []snmpInterface, error) {
	// v1 lehnt die ganze Anfrage ab, wenn das Gerät eine der Angaben nicht kennt. Darum dort einzeln.
	var asked [][]string
	for n := 1; n <= 6; n++ {
		id := fmt.Sprintf("%s.%d.0", oidSystem, n)
		if n == 1 || c.old() {
			asked = append(asked, nil)
		}
		asked[len(asked)-1] = append(asked[len(asked)-1], id)
	}
	values := map[string]gosnmp.SnmpPDU{}
	for _, ids := range asked {
		answer, err := c.get(ids...)
		if err != nil {
			return nil, nil, err
		}
		for _, v := range answer {
			values[oidOf(v)] = v
		}
	}
	text := func(n int) *string { return snmpText(values[fmt.Sprintf("%s.%d.0", oidSystem, n)]) }
	system := &snmpSystem{Name: text(5), Description: text(1), Contact: text(4), Location: text(6), MeasuredUtc: time.Now().UTC()}
	if v := values[oidSystem+".2.0"]; v.Type == gosnmp.ObjectIdentifier {
		system.ObjectId = snmpText(v)
	}
	if v := values[oidUptime]; v.Type == gosnmp.TimeTicks {
		system.UptimeSeconds = sys.Ptr(int64(sys.Val(snmpNumber(v)) / 100))
	}

	var failed error
	column := func(table string, n int) map[int]gosnmp.SnmpPDU {
		if failed != nil {
			return nil
		}
		list, err := c.column(fmt.Sprintf("%s.%d", table, n))
		failed = err
		return list
	}
	// Die Zähler zuerst, damit sie möglichst zum selben Zeitpunkt gehören.
	var inHigh, outHigh, inLow, outLow map[int]gosnmp.SnmpPDU
	if !c.old() {
		inHigh, outHigh = column(oidIfXTable, 6), column(oidIfXTable, 10)
	}
	status := column(oidIfTable, 8)
	if len(inHigh) < len(status) {
		inLow = column(oidIfTable, 10)
	}
	if len(outHigh) < len(status) {
		outLow = column(oidIfTable, 16)
	}
	description, kind, speed, mac, enabled := column(oidIfTable, 2), column(oidIfTable, 3), column(oidIfTable, 5), column(oidIfTable, 6), column(oidIfTable, 7)
	inDiscards, inErrors, outDiscards, outErrors := column(oidIfTable, 13), column(oidIfTable, 14), column(oidIfTable, 19), column(oidIfTable, 20)
	name, highSpeed, alias := column(oidIfXTable, 1), column(oidIfXTable, 15), column(oidIfXTable, 18)
	if failed != nil {
		return nil, nil, failed
	}

	indexes := make([]int, 0, len(status))
	for i := range status {
		indexes = append(indexes, i)
	}
	slices.Sort(indexes)
	number := func(v gosnmp.SnmpPDU) uint64 { return sys.Val(snmpNumber(v)) }
	count := func(v gosnmp.SnmpPDU) int64 { return int64(min(number(v), math.MaxInt64)) }
	cards := make([]snmpInterface, 0, len(indexes))
	for _, i := range indexes {
		_, inWide := inHigh[i]
		_, outWide := outHigh[i]
		in, out := inLow[i], outLow[i]
		if inWide && outWide {
			in, out = inHigh[i], outHigh[i]
		}
		bits := count(speed[i])
		if mega := number(highSpeed[i]); mega > 0 {
			bits = int64(min(mega, 10_000_000)) * 1_000_000
		}
		cards = append(cards, snmpInterface{
			Index: i, Name: tool.FirstOf(tool.Value(snmpText(name[i])), tool.Value(snmpText(description[i])), fmt.Sprintf("Schnittstelle %d", i)), Alias: snmpText(alias[i]),
			Type: int(number(kind[i])), Speed: bits, Mac: snmpMac(mac[i]), Enabled: number(enabled[i]) != 2, Status: snmpStatus(snmpNumber(status[i])),
			InBytes: snmpNumber(in), OutBytes: snmpNumber(out), Wide: inWide && outWide,
			InErrors: count(inErrors[i]), OutErrors: count(outErrors[i]), InDiscards: count(inDiscards[i]), OutDiscards: count(outDiscards[i]),
		})
	}
	return system, cards, nil
}

// column ist eine Spalte der Schnittstellentabelle: Nummer der Schnittstelle und Wert.
func (c *snmpClient) column(column string) (map[int]gosnmp.SnmpPDU, error) {
	values := map[int]gosnmp.SnmpPDU{}
	from, prefix := column, column+"."
	size := uint32(repetitions)
	if c.old() {
		size = 1
	}
	for len(values) < maxInterfaces {
		answer, err := c.next(from, size)
		if err != nil {
			return nil, err
		}
		if len(answer) == 0 {
			break
		}
		for _, v := range answer {
			from = oidOf(v)
			rest, inside := strings.CutPrefix(from, prefix)
			index, err := strconv.Atoi(rest)
			_, known := values[index]
			// Hinter der Spalte ist Schluss. Eine Nummer, die schon da war, hieße: Das Gerät dreht sich im Kreis.
			if !inside || err != nil || known || v.Type == gosnmp.EndOfMibView {
				return values, nil
			}
			if len(values) < maxInterfaces {
				values[index] = v
			}
		}
	}
	return values, nil
}

// walk liest alle Werte des Geräts der Reihe nach. Mit vendor auch den Zweig der Hersteller, der oft den größten Teil ausmacht. Sagt take
// nein, ist Schluss.
func (c *snmpClient) walk(vendor bool, take func(snmpValue) bool) error {
	// Von ganz vorn, damit auch LLDP und Ähnliches außerhalb von 1.3.6.1 dabei ist. Manches Gerät kennt diesen Anfang nicht.
	from, starts := "1.0", []string{"1.3.6.1.2.1"}
	restart := func() bool {
		if len(starts) == 0 {
			return false
		}
		from, starts = starts[0], starts[1:]
		return true
	}
	var last []uint64
	any, size := false, uint32(repetitions)
	if c.old() {
		size = 1
	}
	for {
		answer, err := c.next(from, size)
		if failure := snmpFailure(""); errors.As(err, &failure) {
			switch {
			// Zu große Antworten gehen unterwegs verloren oder das Gerät lehnt sie ab. Dann mit kleineren weiter.
			case size > 5:
				size = 5
				continue
			case size > 1:
				size = 1
				continue
			case !any && restart():
				continue
			}
		}
		if err != nil {
			return err
		}
		ended, jump := len(answer) == 0, false
		for _, v := range answer {
			if v.Type == gosnmp.EndOfMibView {
				ended = true
				break
			}
			oid := oidOf(v)
			id := oidNumbers(oid)
			if last != nil && slices.Compare(id, last) <= 0 {
				return snmpFailure("Das Gerät liefert dieselben Werte immer wieder. Hier endet das Lesen.")
			}
			if !vendor && strings.HasPrefix(oid, oidVendors+".") {
				from, last, jump = oidAfter, oidNumbers(oidAfter), true
				break
			}
			last, from, any = id, oid, true
			if len(oid) <= maxOid {
				if kind, text, ok := snmpValueOf(v); ok && !take(snmpValue{oid, kind, text}) {
					return nil
				}
			}
		}
		if jump || !ended {
			continue
		}
		if any || !restart() {
			return nil
		}
	}
}

// patience wartet beim ersten Versuch first Millisekunden, beim zweiten doppelt so lang und so weiter.
func (c *snmpClient) patience(first int, retries *int) {
	step := time.Duration(min(max(first, 100), 60_000)) * time.Millisecond
	again := 1
	if retries != nil {
		again = min(max(*retries, 0), 10)
	}
	c.first, c.again, c.g.Retries, c.g.Timeout = step, again, 0, step
}

// walkRoots liest nur diese Nummern und was darunter steht. Kennt das Gerät eine davon nicht, geht es mit der nächsten weiter.
func (c *snmpClient) walkRoots(roots []string, take func(snmpValue) bool) error {
	seen := map[string]bool{}
	// Sagt take nein, ist Schluss.
	pass := func(v gosnmp.SnmpPDU) bool {
		oid := oidOf(v)
		kind, text, ok := snmpValueOf(v)
		if !ok || seen[oid] || len(oid) > maxOid {
			return true
		}
		seen[oid] = true
		return take(snmpValue{oid, kind, text})
	}
	full := uint32(repetitions)
	if c.old() {
		full = 1
	}
	for _, root := range roots {
		// Einen einzelnen Wert findet „der nächste nach“ nur von der Nummer davor aus, also direkt fragen.
		own, err := c.get(root)
		if err != nil {
			return err
		}
		for _, v := range own {
			if v.Type != gosnmp.NoSuchObject && v.Type != gosnmp.NoSuchInstance && v.Type != gosnmp.EndOfMibView && !pass(v) {
				return nil
			}
		}
		if strings.HasSuffix(root, ".0") {
			continue
		}
		from, last, size := root, oidNumbers(root), full
		for inside := true; inside; {
			answer, err := c.next(from, size)
			if failure := snmpFailure(""); errors.As(err, &failure) && size > 1 {
				if size > 5 {
					size = 5
				} else {
					size = 1
				}
				continue
			}
			if err != nil {
				return err
			}
			inside = len(answer) > 0
			for _, v := range answer {
				oid := oidOf(v)
				if v.Type == gosnmp.EndOfMibView || !strings.HasPrefix(oid, root+".") {
					inside = false
					break
				}
				id := oidNumbers(oid)
				if slices.Compare(id, last) <= 0 {
					return snmpFailure("Das Gerät liefert dieselben Werte immer wieder. Hier endet das Lesen.")
				}
				last, from = id, oid
				if !pass(v) {
					return nil
				}
			}
		}
	}
	return nil
}

func oidNumbers(oid string) []uint64 {
	var list []uint64
	for p := range strings.SplitSeq(oid, ".") {
		n, _ := strconv.ParseUint(p, 10, 64)
		list = append(list, n)
	}
	return list
}

func snmpNumber(v gosnmp.SnmpPDU) *uint64 {
	var n uint64
	switch v.Type {
	case gosnmp.Counter64, gosnmp.Counter32, gosnmp.Gauge32, gosnmp.TimeTicks, gosnmp.Uinteger32:
		n = gosnmp.ToBigInt(v.Value).Uint64()
	case gosnmp.Integer:
		if i := gosnmp.ToBigInt(v.Value).Int64(); i > 0 {
			n = uint64(i)
		}
	default:
		return nil
	}
	return &n
}

func snmpStatus(n *uint64) string {
	switch sys.Val(n) {
	case 1:
		return "up"
	case 2:
		return "down"
	case 3:
		return "testing"
	case 5:
		return "dormant"
	case 6:
		return "notPresent"
	case 7:
		return "lowerLayerDown"
	}
	return "unknown"
}

func snmpMac(v gosnmp.SnmpPDU) *string {
	raw, _ := v.Value.([]byte)
	return macText(raw)
}

// snmpText: Texte kommen vom Gerät, also UTF-8, sonst Latin-1, ohne Steuerzeichen und mit begrenzter Länge.
func snmpText(v gosnmp.SnmpPDU) *string {
	raw, ok := v.Value.([]byte)
	if !ok || v.Type != gosnmp.OctetString {
		_, text, _ := snmpValueOf(v)
		return sys.Str(text)
	}
	text := string(raw)
	if !utf8.Valid(raw) {
		text = latin1(raw)
	}
	return sys.Str(tool.Clip(sys.Single(text), 500))
}

// snmpValueOf nennt Art (SnmpTypes) und Text eines Werts. Was es nicht gibt, hat keinen.
func snmpValueOf(v gosnmp.SnmpPDU) (kind, text string, ok bool) {
	cut := func(s string) string {
		if short := tool.Clip(s, maxSnmpValue); short == s {
			return s
		}
		return tool.Clip(s, maxSnmpValue-1) + "…"
	}
	asHex := func(raw []byte) string { return cut(strings.ToUpper(hex.EncodeToString(raw))) }
	switch v.Type {
	case gosnmp.Integer:
		return "int", gosnmp.ToBigInt(v.Value).String(), true
	case gosnmp.Counter32:
		kind = "counter"
	case gosnmp.Counter64:
		kind = "counter64"
	case gosnmp.TimeTicks:
		kind = "ticks"
	case gosnmp.Gauge32, gosnmp.Uinteger32:
		kind = "gauge"
	case gosnmp.ObjectIdentifier:
		id, _ := v.Value.(string)
		return "oid", cut(strings.TrimPrefix(id, ".")), true
	case gosnmp.IPAddress:
		ip, _ := v.Value.(string)
		return "ip", ip, ip != ""
	case gosnmp.OctetString:
		raw, _ := v.Value.([]byte)
		if text, ok = readable(raw); ok {
			return "text", cut(text), true
		}
		return "hex", asHex(raw), true
	case gosnmp.Opaque:
		raw, _ := v.Value.([]byte)
		return "hex", asHex(raw), true
	// Diese beiden packt gosnmp schon aus. Der .NET-Agent zeigt sie so, wie sie ankommen.
	case gosnmp.OpaqueFloat:
		f, _ := v.Value.(float32)
		return "hex", asHex(binary.BigEndian.AppendUint32([]byte{0x9F, 0x78, 4}, math.Float32bits(f))), true
	case gosnmp.OpaqueDouble:
		f, _ := v.Value.(float64)
		return "hex", asHex(binary.BigEndian.AppendUint64([]byte{0x9F, 0x79, 8}, math.Float64bits(f))), true
	default:
		return "", "", false
	}
	return kind, gosnmp.ToBigInt(v.Value).String(), true
}

// readable liefert Text, wenn die Bytes wirklich einer sind. MAC-Adressen, Uhrzeiten und Bitfelder gehen als Hex weiter.
func readable(raw []byte) (string, bool) {
	// Viele Geräte hängen ein Nullzeichen an ihre Texte.
	bytes := raw
	for len(bytes) > 0 && bytes[len(bytes)-1] == 0 {
		bytes = bytes[:len(bytes)-1]
	}
	if len(bytes) == 0 {
		return "", len(raw) == 0
	}
	text := string(bytes)
	if !utf8.Valid(bytes) {
		plain := 0
		for _, b := range bytes {
			if b >= 0x20 && b < 0x7F {
				plain++
			} else if b < 0xA0 {
				return "", false
			}
		}
		if len(bytes) < 4 || plain*4 < len(bytes)*3 {
			return "", false
		}
		text = latin1(bytes)
	}
	return text, !strings.ContainsFunc(text, func(r rune) bool { return unicode.IsControl(r) && r != '\r' && r != '\n' && r != '\t' })
}
