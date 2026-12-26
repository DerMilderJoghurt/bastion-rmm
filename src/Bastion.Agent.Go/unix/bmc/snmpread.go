//go:build unix

package bmc

import (
	"bytes"
	"context"
	_ "embed"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"net/netip"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/gosnmp/gosnmp"
)

// Was jeder Hersteller über SNMP meldet, steht in snmp.json. Die Datei ist dieselbe wie beim Gegenstück SnmpReader.cs, ein Test vergleicht beide.
// Alle Nummern stehen hinter Root.

//go:embed snmp.json
var snmpFile []byte

type snmpVendor struct {
	Maker, Card, Root                    string
	Model, Serial, Firmware, Bios, Watts string
	Health                               []string // Gesamtzustand, mit Warn und Bad als Werten für Warnung und Störung
	Warn, Bad                            []string
	Off                                  *struct{ At, Is string }
	Tables                               []snmpTable
	Log                                  *snmpLog
}

type snmpLog struct {
	At         string
	Level      int
	Is         []string // nur Einträge mit diesem Schweregrad
	Time, Text int
}

type snmpNames struct {
	Column int
	Names  map[string]string
}

// snmpTable ist eine Tabelle mit Bauteilen, die Zahlen sind Spalten.
type snmpTable struct {
	Kind, At                 string
	Level, Name, Value       int // ohne Name heißt das Bauteil nach Place und seiner Nummer
	Scale                    float64
	Unit                     string
	Size, Serial, Life, Used int
	Instead                  bool // nur lesen, wenn es noch kein Bauteil dieser Art gibt
	Fault                    string
	Warn, Bad                []string
	Place, States            *snmpNames
	Only, Not                map[string][]string // nur Zeilen, die in dieser Spalte einen dieser Werte haben oder eben nicht
	When                     map[string][]string // nur dann stimmt die Restlebensdauer
	Soon                     map[string][]string
}

var snmpVendors = sync.OnceValue(func() []snmpVendor {
	var file struct{ Vendors []snmpVendor }
	if err := json.Unmarshal(snmpFile, &file); err != nil {
		panic(err)
	}
	return file.Vendors
})

type cell struct{ row, value string }

// snmpReader liest eine Karte. column gibt alle Zeilen einer Spalte zurück, die Zeile ohne die Nummer der Spalte davor.
type snmpReader struct {
	column func(id string) ([]cell, error)
	m      machine
	failed error
}

func (r *snmpReader) cells(id string) []cell {
	if r.failed != nil {
		return nil
	}
	list, err := r.column(id)
	r.failed = err
	return list
}

func (r *snmpReader) read() (*machine, error) {
	for _, v := range snmpVendors() {
		// Der Gesamtzustand steht bei allen, nur nicht jede Karte füllt den Namen.
		probes := []string{v.Model, v.Tables[0].At + ".2"}
		if len(v.Health) > 0 {
			probes = slices.Insert(probes, 1, v.Health[0])
		}
		for _, id := range probes {
			if id != "" && len(r.cells(v.Root+"."+id)) > 0 {
				r.vendor(v)
				return &r.m, r.failed
			}
		}
	}
	if r.failed != nil {
		return nil, r.failed
	}
	return nil, cardError{text: "Über SNMP antwortet das Gerät, meldet aber keine Hardware einer bekannten Fernwartungskarte"}
}

func (r *snmpReader) vendor(v snmpVendor) {
	first := func(at string) string {
		if at != "" {
			for _, c := range r.cells(v.Root + "." + at) {
				if text := clean(c.value); text != "" {
					return text
				}
			}
		}
		return ""
	}
	m := &r.m
	m.way, m.maker, m.card, m.model, m.serial, m.firmware, m.bios = "SNMP", v.Maker, v.Card, first(v.Model), first(v.Serial), first(v.Firmware), first(v.Bios)
	m.off = v.Off != nil && first(v.Off.At) == v.Off.Is
	if watts := number(first(v.Watts)); watts != nil && *watts > 0 {
		m.watts = watts
	}
	for _, at := range v.Health {
		if text := first(at); text != "" {
			l, _ := snmpLevel(text, v.Warn, v.Bad)
			m.health = max(m.health, l)
		}
	}
	for _, t := range v.Tables {
		if !t.Instead || !slices.ContainsFunc(m.parts, func(p part) bool { return p.kind == t.Kind }) {
			r.table(v.Root+"."+t.At, t)
		}
	}
	if v.Log != nil {
		r.log(v.Root+"."+v.Log.At, *v.Log)
	}
}

// snmpLevel: Ohne Listen steht der Zustand in Worten da.
func snmpLevel(value string, warnings, faults []string) (level, bool) {
	switch {
	case warnings == nil && faults == nil:
		return word(value)
	case slices.Contains(faults, value):
		return bad, true
	case slices.Contains(warnings, value):
		return warn, true
	}
	return fine, true
}

func (r *snmpReader) table(at string, t snmpTable) {
	if t.Scale == 0 {
		t.Scale = 1
	}
	columns := map[int]map[string]string{}
	get := func(number int, row string) (string, bool) {
		if number == 0 {
			return "", false
		}
		cells := columns[number]
		if cells == nil {
			cells = map[string]string{}
			for _, c := range r.cells(fmt.Sprintf("%s.%d", at, number)) {
				if _, twice := cells[c.row]; !twice {
					cells[c.row] = c.value
				}
			}
			columns[number] = cells
		}
		value, found := cells[row]
		return value, found
	}
	text := func(number int, row string) string { value, _ := get(number, row); return value }
	is := func(rules map[string][]string, row string) bool {
		for column, wanted := range rules {
			n, _ := strconv.Atoi(column)
			if value, found := get(n, row); !found || !slices.Contains(wanted, value) {
				return false
			}
		}
		return true
	}
	m := &r.m
	for _, c := range r.cells(fmt.Sprintf("%s.%d", at, t.Level)) {
		row := c.row
		l, here := snmpLevel(c.value, t.Warn, t.Bad)
		if !is(t.Only, row) || t.Not != nil && is(t.Not, row) || !here {
			continue
		}
		value := number(text(t.Value, row))
		if value != nil {
			value = new(*value * t.Scale)
		}
		switch t.Kind {
		case "watts":
			if m.watts == nil && value != nil && *value > 0 {
				m.watts = value
			}
			continue
		case kFanSpare, kPowerSpare:
			m.sum(t.Kind, "", l, t.Fault)
			continue
		}
		name := clean(text(t.Name, row))
		if name == "" {
			name = row[strings.LastIndexByte(row, '.')+1:]
			if t.Place != nil {
				place, found := get(t.Place.Column, row)
				if len(t.Place.Names) > 0 {
					name = strings.TrimSpace(t.Place.Names[place] + " " + name)
				} else if found {
					name = place
				}
			}
		}
		state := ""
		if t.States != nil {
			state = t.States.Names[text(t.States.Column, row)]
		}
		if t.Soon != nil && is(t.Soon, row) {
			l, state = max(l, warn), "Ausfall angekündigt"
		}
		switch t.Kind {
		case kTemperature:
			if value != nil && *value != 0 {
				m.temperature(name, *value, l, show(*value)+" °C, zu heiß")
			}
		case kDrive:
			life := number(text(t.Life, row))
			if used := number(text(t.Used, row)); life == nil && used != nil {
				life = new(max(0, 100-*used))
			}
			if life != nil && (*life < 0 || *life > 100 || !is(t.When, row)) {
				life = nil
			}
			size := number(text(t.Size, row))
			if size != nil {
				size = new(*size * 1.048576 / 1000)
			}
			m.add(part{kind: t.Kind, name: name, level: l, state: state, value: sized(size), serial: text(t.Serial, row), life: life})
		default:
			if t.Kind == kFan && t.Unit == "%" && value != nil {
				m.fanAt(*value)
			}
			about := with(value, t.Unit)
			if value == nil && t.Unit == "" {
				about = clean(text(t.Value, row))
			}
			m.add(part{kind: t.Kind, name: name, level: l, state: either(state, t.Fault), value: about})
		}
	}
}

func (r *snmpReader) log(at string, l snmpLog) {
	column := func(number int) []cell { return r.cells(fmt.Sprintf("%s.%d", at, number)) }
	rows := map[string]string{}
	for _, c := range column(l.Level) {
		if slices.Contains(l.Is, c.value) {
			rows[c.row] = ""
		}
	}
	if len(rows) == 0 {
		return
	}
	times := column(l.Time)
	for _, c := range column(l.Text) {
		if text, wanted := rows[c.row]; wanted && text == "" {
			rows[c.row] = clean(c.value)
		}
	}
	for _, c := range times {
		if at := snmpDate(c.value); !at.IsZero() && rows[c.row] != "" {
			r.m.log = append(r.m.log, incident{at, short(rows[c.row], 160, "…")})
		}
	}
}

// snmpDate liest „20261226123000.000000+060“, die Zahl am Ende sind Minuten zu UTC.
func snmpDate(text string) time.Time {
	if len(text) < 14 {
		return time.Time{}
	}
	t, err := time.Parse("20060102150405", text[:14])
	if err != nil {
		return time.Time{}
	}
	if len(text) >= 25 {
		if minutes, err := strconv.Atoi(text[21:25]); err == nil {
			t = t.Add(-time.Duration(minutes) * time.Minute)
		}
	}
	return t
}

// ---- Abfragen ----

// snmpLogin ist der Zugang per SNMP, so wie er im Check steht.
type snmpLogin struct{ version, community, user, password, method, secret, cipher string }

const (
	snmpAttempts    = 2
	snmpRepetitions = 20
	snmpTimeout     = 3 * time.Second
	mostRows        = 1000
)

// usmReport ist 1.3.6.1.6.3.15.1.1, darunter stehen die Berichte, mit denen ein Gerät eine Anmeldung ablehnt.
var usmReport = []byte{0x2B, 6, 1, 6, 3, 15, 1, 1}

// reportConn liest Berichte mit. Lehnt ein Gerät Benutzer oder Kennwort ab, ist sein Bericht nicht unterschrieben, und gosnmp verwirft ihn samt dem Grund.
type reportConn struct {
	net.Conn
	reason *byte
}

func (c reportConn) Read(b []byte) (int, error) {
	n, err := c.Conn.Read(b)
	if at := bytes.Index(b[:max(n, 0)], usmReport); at >= 0 && at+len(usmReport) < n {
		*c.reason = b[at+len(usmReport)]
	}
	return n, err
}

type snmpCard struct {
	g      *gosnmp.GoSNMP
	reason byte
}

func overSnmp(ctx context.Context, to netip.AddrPort, login snmpLogin) (*machine, error) {
	g := &gosnmp.GoSNMP{
		Target: to.Addr().String(), Port: to.Port(), Community: login.community, Version: gosnmp.Version2c, Context: ctx, Timeout: snmpTimeout, Retries: snmpAttempts - 1,
		MaxOids: gosnmp.MaxOids, Logger: gosnmp.NewLogger(log.New(io.Discard, "", 0)),
	}
	switch login.version {
	case "1":
		g.Version = gosnmp.Version1
	case "3":
		g.Version, g.Community, g.SecurityModel = gosnmp.Version3, "", gosnmp.UserSecurityModel
		g.MsgFlags, g.SecurityParameters = login.security()
	}
	c := &snmpCard{g: g}
	if err := g.Connect(); err != nil {
		return nil, c.explain(err)
	}
	defer g.Conn.Close()
	g.Conn = reportConn{g.Conn, &c.reason}
	return (&snmpReader{column: c.column}).read()
}

func (l snmpLogin) security() (gosnmp.SnmpV3MsgFlags, *gosnmp.UsmSecurityParameters) {
	p := &gosnmp.UsmSecurityParameters{UserName: l.user, AuthenticationProtocol: gosnmp.NoAuth, PrivacyProtocol: gosnmp.NoPriv}
	if l.password == "" {
		return gosnmp.NoAuthNoPriv, p
	}
	p.AuthenticationPassphrase, p.AuthenticationProtocol = l.password, gosnmp.SHA256
	switch l.method {
	case "MD5":
		p.AuthenticationProtocol = gosnmp.MD5
	case "SHA-1":
		p.AuthenticationProtocol = gosnmp.SHA
	case "SHA-512":
		p.AuthenticationProtocol = gosnmp.SHA512
	}
	if l.secret == "" {
		return gosnmp.AuthNoPriv, p
	}
	p.PrivacyPassphrase, p.PrivacyProtocol = l.secret, gosnmp.AES
	switch l.cipher {
	case "DES":
		p.PrivacyProtocol = gosnmp.DES
	// Reicht der Hash nicht für den Schlüssel, wird er nach Reeder verlängert, wie im .NET-Agent. gosnmp hängt dafür ein C an.
	case "AES-256":
		p.PrivacyProtocol = gosnmp.AES256C
	}
	return gosnmp.AuthPriv, p
}

// column liest eine ganze Spalte. Es wird nur gelesen, nie gesetzt.
func (c *snmpCard) column(id string) ([]cell, error) {
	var list []cell
	for from, prefix := id, id+"."; len(list) < mostRows; {
		c.reason = 0
		var reply *gosnmp.SnmpPacket
		var err error
		if c.g.Version == gosnmp.Version1 {
			reply, err = c.g.GetNext([]string{from})
		} else {
			reply, err = c.g.GetBulk([]string{from}, 0, snmpRepetitions)
		}
		if err == nil && reply.PDUType == gosnmp.Report {
			err = gosnmp.ErrUnknownReportPDU
		}
		switch {
		case err != nil:
			return nil, c.explain(err)
		case c.g.Version == gosnmp.Version1 && reply.Error == gosnmp.NoSuchName: // gibt es an diesem Gerät nicht
			return list, nil
		case reply.Error == gosnmp.AuthorizationError:
			return nil, cardError{text: "Der SNMP-Benutzer darf den Zustand nicht lesen"}
		case reply.Error != gosnmp.NoError:
			return nil, cardError{text: fmt.Sprintf("Das Gerät meldet den SNMP-Fehler %d", reply.Error)}
		case len(reply.Variables) == 0:
			return list, nil
		}
		for _, v := range reply.Variables {
			next := strings.TrimPrefix(v.Name, ".")
			// Hinter der Spalte ist Schluss, ebenso, wenn sich das Gerät im Kreis dreht.
			if !strings.HasPrefix(next, prefix) || slices.Contains([]gosnmp.Asn1BER{gosnmp.EndOfMibView, gosnmp.NoSuchObject, gosnmp.NoSuchInstance}, v.Type) || !after(next, from) {
				return list, nil
			}
			list = append(list, cell{next[len(prefix):], snmpValue(v)})
			from = next
		}
	}
	return list, nil
}

func after(id, from string) bool {
	numbers := func(text string) []uint64 {
		var list []uint64
		for n := range strings.SplitSeq(text, ".") {
			v, _ := strconv.ParseUint(n, 10, 32)
			list = append(list, v)
		}
		return list
	}
	return slices.Compare(numbers(id), numbers(from)) > 0
}

func snmpValue(v gosnmp.SnmpPDU) string {
	switch x := v.Value.(type) {
	case nil:
		return ""
	case []byte:
		return latin1(x)
	case string:
		return strings.TrimPrefix(x, ".")
	}
	return fmt.Sprint(v.Value)
}

func (c *snmpCard) explain(err error) error {
	network := net.Error(nil)
	switch {
	case c.g.Context.Err() != nil:
		return c.g.Context.Err()
	// 2 heißt, dass nur die Uhr der Karte nicht passt, 4, dass sie noch nicht bekannt war. Beides klärt gosnmp selbst.
	case c.reason != 0 && c.reason != 2 && c.reason != 4, errors.Is(err, gosnmp.ErrUnknownReportPDU):
		return cardError{text: "Die Karte lehnt die Anmeldung über SNMP ab. Stimmen Benutzer, Kennwörter und Verfahren?"}
	case errors.Is(err, gosnmp.ErrMaxRetriesExceeded), errors.Is(err, context.DeadlineExceeded), errors.As(err, &network):
		return cardError{text: fmt.Sprintf("Die Karte antwortet nicht über SNMP (UDP %d)", c.g.Port), other: true}
	}
	return cardError{text: "Die Antwort über SNMP ließ sich nicht lesen. Stimmen Kennwörter und Verfahren?"}
}
