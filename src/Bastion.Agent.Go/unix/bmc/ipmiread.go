//go:build unix

package bmc

import (
	"cmp"
	"encoding/binary"
	"fmt"
	"math"
	"slices"
	"strings"
	"time"
)

// ipmiCommand beantwortet einen Befehl, Code 0 = in Ordnung. Die Tests spielen damit Aufzeichnungen ab.
type ipmiCommand func(function, command, lun byte, data ...byte) (code byte, answer []byte, err error)

// probe ist die Beschreibung eines Fühlers aus dem Sensor Data Repository (IPMI 2.0, Kapitel 43).
type probe struct {
	number, lun byte
	kind        byte // was er misst, siehe Tabelle 42-3: 1 Temperatur, 2 Spannung, 4 Lüfter, 8 Netzteil …
	event       byte // 1 = Messwert mit Schwellen, 0x6F = Zustände, die zum Typ gehören, sonst allgemeine Zustände
	name        string
	units1      byte
	units2      byte
	linear      byte
	m, b        int
	expB, expR  int
}

func (p probe) percent() bool { return p.units1&1 != 0 }

// convert meldet false, wenn sich der Wert so nicht umrechnen lässt.
func (p probe) convert(raw byte) (float64, bool) {
	x := float64(raw)
	switch p.units1 >> 6 {
	case 1:
		if raw&0x80 != 0 {
			x = -float64(^raw)
		}
	case 2:
		x = float64(int8(raw))
	case 3:
		return 0, false
	}
	y := (float64(p.m)*x + float64(p.b)*math.Pow10(p.expB)) * math.Pow10(p.expR)
	formulas := []func(float64) float64{
		func(y float64) float64 { return y }, math.Log, math.Log10, math.Log2, math.Exp, func(y float64) float64 { return math.Pow(10, y) }, math.Exp2,
		func(y float64) float64 { return 1 / y }, func(y float64) float64 { return y * y }, func(y float64) float64 { return y * y * y }, math.Sqrt, math.Cbrt,
	}
	i := int(p.linear & 0x7F)
	if i >= len(formulas) {
		return 0, false
	}
	y = formulas[i](y)
	return y, !math.IsNaN(y) && !math.IsInf(y, 0)
}

func parseProbe(r []byte) (probe, bool) {
	// Nur Fühler der Karte selbst (0x20). Andere hängen an Nebenprozessoren, die über LAN meist nicht antworten.
	if len(r) < 32 || r[3] != 1 && r[3] != 2 || r[5] != 0x20 {
		return probe{}, false
	}
	p := probe{number: r[7], lun: r[6] & 3, kind: r[12], event: r[13], units1: r[20], units2: r[21]}
	if r[3] == 2 {
		p.name = ipmiText(r, 31)
		return p, true
	}
	p.name = ipmiText(r, 47)
	if len(r) >= 48 {
		signed := func(value, bits int) int {
			if value >= 1<<(bits-1) {
				return value - 1<<bits
			}
			return value
		}
		p.linear = r[23]
		p.m, p.b = signed(int(r[24])|int(r[25]&0xC0)<<2, 10), signed(int(r[26])|int(r[27]&0xC0)<<2, 10)
		p.expB, p.expR = signed(int(r[29]&0xF), 4), signed(int(r[29]>>4), 4)
	}
	return p, true
}

// ipmiText liest Texte in SDR und FRU, mit einem Byte für Art und Länge davor.
func ipmiText(data []byte, at int) string {
	if at >= len(data) {
		return ""
	}
	kind, text := data[at]>>6, data[at+1:]
	text = text[:min(int(data[at]&0x3F), len(text))]
	var b strings.Builder
	switch kind {
	case 1:
		const digits = "0123456789 -.   "
		for _, x := range text {
			b.WriteByte(digits[x>>4])
			b.WriteByte(digits[x&0xF])
		}
	case 2:
		for i := range len(text) * 8 / 6 {
			bits := int(text[i*6/8])
			if i*6/8+1 < len(text) {
				bits |= int(text[i*6/8+1]) << 8
			}
			b.WriteByte(byte(0x20 + bits>>(i*6%8)&0x3F))
		}
	case 3:
		b.WriteString(latin1(text))
	}
	return clean(b.String())
}

func latin1(b []byte) string {
	r := make([]rune, len(b))
	for i, x := range b {
		r[i] = rune(x)
	}
	return string(r)
}

// ---- Was Zustände bedeuten ----

type state struct {
	level level
	text  string
}

var sensorKinds = map[byte]string{0x01: kTemperature, 0x02: kVoltage, 0x03: kVoltage, 0x04: kFan, 0x07: kProcessor, 0x08: kPower, 0x09: kPower, 0x0C: kMemory, 0x0D: kDrive, 0x29: kBattery}

// Zustände, die zum Typ gehören (IPMI 2.0, Tabelle 42-3). Nur die, an denen etwas nicht stimmt.
var typeStates = map[[2]byte]state{
	{0x07, 0}:  {bad, "interner Fehler"},
	{0x07, 1}:  {bad, "wegen Überhitzung abgeschaltet"},
	{0x07, 2}:  {bad, "Fehler beim Selbsttest"},
	{0x07, 3}:  {bad, "Fehler beim Selbsttest"},
	{0x07, 4}:  {bad, "Fehler beim Selbsttest"},
	{0x07, 5}:  {bad, "falsch bestückt"},
	{0x07, 6}:  {bad, "nicht behebbarer Fehler"},
	{0x07, 11}: {bad, "nicht behebbarer Fehler"},
	{0x08, 1}:  {bad, "ausgefallen"},
	{0x08, 2}:  {warn, "Ausfall angekündigt"},
	{0x08, 3}:  {bad, "kein Strom"},
	{0x08, 4}:  {bad, "kein Strom"},
	{0x08, 5}:  {bad, "kein Strom"},
	{0x08, 6}:  {warn, "passt nicht zu den anderen"},
	{0x0C, 1}:  {bad, "nicht behebbarer Fehler"},
	{0x0C, 2}:  {bad, "Fehler gemeldet"},
	{0x0C, 3}:  {bad, "Fehler gemeldet"},
	{0x0C, 4}:  {bad, "abgeschaltet"},
	{0x0C, 5}:  {warn, "viele behobene Fehler"},
	{0x0C, 7}:  {warn, "falsch bestückt"},
	{0x0C, 10}: {bad, "zu heiß"},
	{0x0D, 1}:  {bad, "ausgefallen"},
	{0x0D, 2}:  {warn, "Ausfall angekündigt"},
	{0x0D, 5}:  {warn, "RAID nicht vollständig"},
	{0x0D, 6}:  {bad, "RAID ausgefallen"},
	{0x0D, 7}:  {warn, "wird wiederhergestellt"},
	{0x0D, 8}:  {bad, "Wiederherstellung abgebrochen"},
	{0x29, 0}:  {warn, "schwach"},
	{0x29, 1}:  {bad, "ausgefallen"},
}

// Allgemeine Zustände (Tabelle 42-2): Ausfall angekündigt, Schweregrad, Redundanz.
var commonStates = map[[2]byte]state{
	{0x04, 1}: {warn, "Ausfall angekündigt"},
	{0x07, 1}: {warn, "Warnung"},
	{0x07, 4}: {warn, "Warnung"},
	{0x07, 2}: {bad, "Störung"},
	{0x07, 3}: {bad, "Störung"},
	{0x07, 5}: {bad, "Störung"},
	{0x07, 6}: {bad, "Störung"},
	{0x0B, 1}: {warn, "verloren"},
	{0x0B, 2}: {warn, "verloren"},
	{0x0B, 3}: {warn, "verloren"},
	{0x0B, 4}: {warn, "verloren"},
	{0x0B, 5}: {bad, "zu wenige in Betrieb"},
}

func stateOf(kind, event, bit byte) (state, bool) {
	list, key := commonStates, event
	if event == 0x6F {
		list, key = typeStates, kind
	}
	s, known := list[[2]byte{key, bit}]
	return s, known
}

// threshold ist eine überschrittene Schwelle in einem Protokolleintrag. Gerade Nummern heißen „darunter gefallen“, ungerade „darüber gestiegen“.
func threshold(kind, bit byte) (state, bool) {
	low, high := "zu niedrig", "zu hoch"
	switch kind {
	case 0x04:
		low = "dreht zu langsam"
	case 0x01:
		high = "zu heiß"
	}
	switch bit {
	case 0:
		return state{warn, low}, true
	case 2, 4:
		return state{bad, low}, true
	case 7:
		return state{warn, high}, true
	case 9, 11:
		return state{bad, high}, true
	}
	return state{}, false
}

// ---- Lesen ----

const (
	fChassis = 0x00
	fSensor  = 0x04
	fApp     = 0x06
	fStorage = 0x0A
	fGroup   = 0x2C

	mostRecords = 1000
	mostEvents  = 128
	lastRecord  = 0xFFFF
)

// ipmiReader merkt sich den ersten Abbruch, danach antwortet jeder Befehl leer.
type ipmiReader struct {
	send   ipmiCommand
	m      machine
	failed error
}

func (r *ipmiReader) command(function, command, lun byte, data ...byte) (byte, []byte) {
	if r.failed != nil {
		return 0xFF, nil
	}
	code, answer, err := r.send(function, command, lun, data...)
	if err != nil {
		r.failed = err
		return 0xFF, nil
	}
	return code, answer
}

// ask ist nil bei jedem Fehler der Karte und bei zu kurzen Antworten.
func (r *ipmiReader) ask(least int, function, command, lun byte, data ...byte) []byte {
	if code, answer := r.command(function, command, lun, data...); code == 0 && len(answer) >= least {
		return answer
	}
	return nil
}

func word16(b []byte) int { return int(b[0]) | int(b[1])<<8 }

var makers = map[int]string{11: "HPE", 47196: "HPE", 674: "Dell", 10368: "Fujitsu", 2: "IBM", 20301: "IBM", 19046: "Lenovo", 10876: "Supermicro", 47488: "Supermicro", 343: "Intel", 5771: "Cisco",
	2623: "ASUS", 15370: "Gigabyte", 49622: "ASRock Rack", 42817: "OpenBMC", 2011: "Huawei"}

// readIpmi liest den Zustand über IPMI. Das Gegenstück steht in IpmiReader.cs.
func readIpmi(send ipmiCommand) (*machine, error) {
	r := &ipmiReader{send: send}
	m := &r.m
	m.way = "IPMI"
	id := r.ask(11, fApp, 0x01, 0)
	if r.failed != nil {
		return nil, r.failed
	}
	if id == nil {
		return nil, cardError{text: "Die Karte gibt über IPMI nichts heraus. Darf der Benutzer lesen?"}
	}
	m.firmware = fmt.Sprintf("%d.%d%d", id[2]&0x7F, id[3]>>4, id[3]&0xF)
	m.maker = makers[word16(id[6:])|int(id[8]&0xF)<<16]
	r.board()
	m.card = cardOf(m.maker)

	if s := r.ask(3, fChassis, 0x01, 0); s != nil {
		m.off = s[0]&1 == 0
		if s[0]&0x02 != 0 {
			m.add(part{kind: kPower, level: bad, state: "überlastet"})
		}
		if s[0]&0x18 != 0 {
			m.add(part{kind: kPower, level: bad, state: "Störung"})
		}
	}
	probes := r.probes()
	for _, p := range probes {
		if reading := r.ask(3, fSensor, 0x2D, p.lun, p.number); reading != nil {
			m.probe(p, reading)
		}
	}
	// Die Sammelmeldung des Gehäuses zählt nur, wenn kein Fühler schon mehr sagt.
	if s := r.ask(3, fChassis, 0x01, 0); s != nil {
		if s[2]&0x04 != 0 {
			m.sum(kDrive, "", bad, "ausgefallen")
		}
		if s[2]&0x08 != 0 {
			m.sum(kFan, "", bad, "Kühlung gestört")
		}
	}
	if power := r.ask(3, fGroup, 0x02, 0, 0xDC, 1, 0, 0); power != nil {
		if watts := word16(power[1:]); watts > 0 {
			m.watts = new(float64(watts))
		}
	}
	r.log(probes)
	return m, r.failed
}

// ---- Name und Seriennummer ----

func (r *ipmiReader) board() {
	info := r.ask(3, fStorage, 0x10, 0, 0)
	if info == nil {
		return
	}
	size, unit, chunk := min(word16(info), 4096), 1, byte(16)
	if info[2]&1 != 0 {
		unit, chunk = 2, 8
	}
	var data []byte
	for len(data) < size {
		at := len(data) / unit
		piece := r.ask(2, fStorage, 0x11, 0, 0, byte(at), byte(at>>8), chunk)
		if piece == nil || piece[0] == 0 {
			break
		}
		data = append(data, piece[1:]...)
	}
	r.m.fru(data)
}

func (m *machine) fru(fru []byte) {
	if len(fru) < 8 || fru[0] != 1 {
		return
	}
	fields := func(start, skip int) [8]string {
		var list [8]string
		if start == 0 {
			return list
		}
		for i, at := 0, start+skip; i < len(list) && at < len(fru) && fru[at] != 0xC1; i, at = i+1, at+1+int(fru[at]&0x3F) {
			list[i] = ipmiText(fru, at)
		}
		return list
	}
	// Bereich „Produkt“: Hersteller, Name, Teilenummer, Version, Seriennummer. Fehlt er, tut es der Bereich „Platine“.
	product, board := fields(int(fru[4])*8, 3), fields(int(fru[3])*8, 6)
	m.maker = either(m.maker, product[0], board[0])
	m.model = either(product[1], board[1])
	m.serial = either(product[4], board[2])
}

// ---- Fühler ----

func (r *ipmiReader) probes() []probe {
	var list []probe
	// Fast alle führen ein eigenes Verzeichnis. Einige wenige geben nur die Fühler der Karte selbst heraus.
	for _, from := range []sdr{{r: r, function: fStorage, read: 0x23}, {r: r, function: fSensor, read: 0x21}} {
		from.chunk = 32
		for n, id := 0, 0; n < mostRecords && id != lastRecord; n++ {
			record, next := from.record(id)
			if record == nil {
				if n > 0 {
					r.m.missed = append(r.m.missed, "Fühler")
				}
				break
			}
			if p, known := parseProbe(record); known && !slices.ContainsFunc(list, func(o probe) bool { return o.number == p.number && o.lun == p.lun }) {
				list = append(list, p)
			}
			if next == id {
				break
			}
			id = next
		}
		if len(list) > 0 {
			return list
		}
	}
	r.m.missed = append(r.m.missed, "Fühler")
	return list
}

// sdr ist ein Verzeichnis mit Fühlern.
type sdr struct {
	r              *ipmiReader
	function, read byte
	hold           [2]byte // Reservierung
	chunk          int
}

func (s *sdr) record(id int) (record []byte, next int) {
	var data []byte
	next, size := lastRecord, 5
	for tries := 0; len(data) < size; tries++ {
		if tries >= 100 {
			return nil, lastRecord
		}
		want := min(s.chunk, size-len(data))
		if len(data) < 5 {
			want = 5 - len(data)
		}
		code, piece := s.r.command(s.function, s.read, 0, s.hold[0], s.hold[1], byte(id), byte(id>>8), byte(len(data)), byte(want))
		tooMuch := slices.Contains([]byte{0xCA, 0xFF, 0xC7, 0xC8, 0xC9}, code)
		switch {
		case code == 0 && len(piece) > 2:
			next = word16(piece)
			data = append(data, piece[2:]...)
			if len(data) >= 5 {
				size = 5 + int(data[4])
			}
		// Reservierung abgelaufen oder noch keine da.
		case tries < 90 && (code == 0xC5 || tooMuch && (want <= 5 || s.chunk <= 8)):
			fresh := s.r.ask(2, s.function, 0x22, 0)
			if fresh == nil || tries > 5 && len(data) == 0 {
				return nil, lastRecord
			}
			s.hold = [2]byte(fresh)
		// So viel auf einmal gibt diese Karte nicht heraus.
		case tooMuch && s.chunk > 8:
			s.chunk /= 2
		default:
			return nil, lastRecord
		}
	}
	return data[:size], next
}

// probe bewertet Rohwert, Zustand des Fühlers und Schwellen oder Zustände (zwei Bytes).
func (m *machine) probe(p probe, r []byte) {
	// Nicht belegt oder gerade nicht abgefragt.
	if r[1]&0x20 != 0 || r[1]&0x40 == 0 {
		return
	}
	kind := sensorKinds[p.kind]
	if p.event == 1 {
		value, known := p.convert(r[0])
		if kind == "" || !known {
			return
		}
		bits, l := r[2]&0x3F, fine
		if bits&0x36 != 0 {
			l = bad
		} else if bits != 0 {
			l = warn
		}
		low := bits&0x07 != 0
		say := func(under, over string) string {
			if low {
				return under
			}
			return over
		}
		if kind == kTemperature {
			// Zu kalt meldet nur ein Fühler, der nicht belegt ist, und viele Karten zeigen für den 0 Grad.
			if value != 0 && !(low && value < 1) {
				m.temperature(p.name, value, l, show(value)+" °C, "+say("zu kalt", "zu heiß"))
			}
			return
		}
		unit := map[byte]string{4: "V", 5: "A", 6: "W", 18: "U/min"}[p.units2]
		if p.percent() {
			unit = "%"
			if kind == kFan {
				m.fanAt(value)
			}
		}
		shown := with(&value, unit)
		about := shown + ", " + say("zu niedrig", "zu hoch")
		// Den Verbrauch führen viele als Strom oder Spannung.
		if p.units2 == 6 && !p.percent() {
			if l > fine {
				m.add(part{kind: kVoltage, name: p.name, level: l, state: about, value: shown})
			}
			return
		}
		if kind == kFan {
			about = say("dreht zu langsam", "dreht zu schnell")
			if value == 0 {
				about = "steht"
			}
		}
		m.add(part{kind: kind, name: p.name, level: l, state: about, value: shown})
		return
	}
	states := int(r[2])
	if len(r) > 3 {
		states |= int(r[3]&0x7F) << 8
	}
	var worst state
	for bit := range byte(15) {
		if s, known := stateOf(p.kind, p.event, bit); known && states&(1<<bit) != 0 && s.level > worst.level {
			worst = s
		}
	}
	name := p.name
	if p.event == 0x0B && (kind == kFan || kind == kPower) {
		name, kind = "", map[string]string{kFan: kFanSpare, kPower: kPowerSpare}[kind]
	}
	// Ohne „vorhanden“ sagen die übrigen Zustände eines Netzteils oder Laufwerks nichts.
	here := p.event == 0x6F && states&map[byte]int{0x08: 1, 0x0D: 1, 0x0C: 0x40, 0x07: 0x80}[p.kind] != 0
	if worst.level > fine {
		m.add(part{kind: either(kind, kOther), name: name, level: worst.level, state: worst.text})
	} else if here && kind != "" {
		m.add(part{kind: kind, name: p.name})
	}
}

// ---- Protokoll ----

func (r *ipmiReader) log(probes []probe) {
	info := r.ask(3, fStorage, 0x40, 0)
	if info == nil || word16(info[1:]) == 0 {
		return
	}
	if clock := r.ask(4, fStorage, 0x48, 0); clock != nil {
		r.m.clock = ipmiTime(clock)
	}
	entry := func(id int) []byte { return r.ask(18, fStorage, 0x43, 0, 0, 0, byte(id), byte(id>>8), 0, 0xFF) }
	start := 0
	// Volle Protokolle haben tausende Einträge, die neuesten reichen. Fehlt die errechnete Nummer, beginnt Bastion ein Stück weiter.
	if word16(info[1:]) > mostEvents {
		if last := entry(lastRecord); last != nil {
			end := word16(last[2:])
			for id := end - mostEvents; id > 0 && id < end; id += 16 {
				if entry(id) != nil {
					start = id
					break
				}
			}
		}
	}
	var events [][]byte
	for id := start; id != lastRecord && len(events) < 2*mostEvents; {
		e := entry(id)
		if e == nil {
			break
		}
		events = append(events, e[2:18])
		next := word16(e)
		if next == id {
			break
		}
		id = next
	}
	r.m.events(probes, events)
}

// ipmiTime ist die Zeit der Karte. Kleine Zahlen zählen nur die Sekunden seit ihrem Start.
func ipmiTime(b []byte) time.Time {
	if s := binary.LittleEndian.Uint32(b); s > 0x20000000 && s < math.MaxUint32 {
		return time.Unix(int64(s), 0).UTC()
	}
	return time.Time{}
}

// events bekommt je 16 Bytes, das älteste zuerst.
func (m *machine) events(probes []probe, events [][]byte) {
	type key struct{ number, event, bit byte }
	type open struct {
		incident
		order int
	}
	still := map[key]open{}
	for i, e := range events {
		at := ipmiTime(e[3:])
		if e[2] != 2 || at.IsZero() {
			continue
		}
		kind, k := e[10], key{e[11], e[12] & 0x7F, e[13] & 0xF}
		// Was wieder in Ordnung kam, ist erledigt.
		if e[12]&0x80 != 0 {
			delete(still, k)
			continue
		}
		s, known := threshold(kind, k.bit)
		if k.event != 1 {
			s, known = stateOf(kind, k.event, k.bit)
		}
		if !known {
			continue
		}
		name := fmt.Sprintf("Fühler %d", k.number)
		if i := slices.IndexFunc(probes, func(p probe) bool { return p.number == k.number }); i >= 0 {
			name = either(probes[i].name, name)
		}
		still[k] = open{incident{at, name + ": " + s.text}, i}
	}
	var list []open
	for _, o := range still {
		list = append(list, o)
	}
	slices.SortFunc(list, func(a, b open) int { return cmp.Compare(a.order, b.order) })
	for _, o := range list {
		m.log = append(m.log, o.incident)
	}
}
