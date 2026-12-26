//go:build unix

// Package bmc fragt die Fernwartungskarte eines Servers nach dem Zustand der Hardware. Es ist das Gegenstück zu src/Bastion.Sensors.Hardware:
// dieselben Wege, Meldungen und Messwerte. Beide lesen in den Tests dieselben Dateien aus tests/hardware.
package bmc

import (
	"math"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"
	"unicode"
)

type level int

const (
	fine level = iota
	warn
	bad
)

// Arten von Bauteilen. Welcher Schalter im Check dazu gehört, steht in areas.
const (
	kFan         = "fan"
	kPower       = "power"
	kVoltage     = "voltage"
	kTemperature = "temperature"
	kDrive       = "drive"
	kVolume      = "volume"
	kController  = "controller"
	kBattery     = "battery"
	kMemory      = "memory"
	kProcessor   = "processor"
	kFanSpare    = "fanspare"
	kPowerSpare  = "powerspare"
	kOther       = "other"
)

// part ist ein Bauteil des Servers.
type part struct {
	kind, name string
	level      level
	state      string // was daran nicht stimmt
	value      string // Messwert als Text, etwa „23 %“
	serial     string // damit eine Platte nicht doppelt zählt, die auf zwei Wegen gemeldet wird

	life   *float64 // Restlebensdauer einer SSD in Prozent
	doubt  bool     // die Karte meldet 0 % Restlebensdauer, sonst spricht nichts dafür
	unworn bool     // der Hersteller nennt den Verschleiß ausdrücklich in Ordnung
	size   *float64 // in GB, um denselben Verbund auf einem zweiten Weg wiederzuerkennen
	place  string   // Steckplatz, wenn er nicht schon im Namen steht
	note   string   // was sonst noch dazugehört, etwa das Modell
}

// worse ist dasselbe Bauteil auf einem zweiten Weg: Der schlimmere Zustand zählt.
func (p part) worse(other part) part {
	if other.level > p.level {
		p.level, p.state = other.level, other.state
	}
	return p
}

// incident ist ein Eintrag im Hardwareprotokoll, der eine Störung meldet.
type incident struct {
	at   time.Time
	text string
}

// machine ist alles, was die Fernwartungskarte über den Server verrät. Auf welchem Weg es kam, spielt danach keine Rolle mehr.
type machine struct {
	maker, model, serial, bios, card, firmware, way, certificate string
	off                                                          bool
	health                                                       level
	inlet, watts, fanPercent                                     *float64
	parts                                                        []part
	log                                                          []incident
	clock                                                        time.Time // Uhr der Karte. Sie geht oft anders, deshalb zählt sie beim Alter der Einträge.
	missed                                                       []string  // Bereiche, die sich nicht lesen ließen
}

func (m *machine) add(p part) {
	if p = p.tidy(); p.serial == "" || !slices.ContainsFunc(m.parts, func(o part) bool { return o.kind == p.kind && o.serial == p.serial }) {
		m.parts = append(m.parts, p)
	}
}

func (p part) tidy() part {
	p.serial = strings.TrimSpace(p.serial)
	// „PS1 Status“ sagt nicht mehr als „PS1“.
	p.name = clean(p.name)
	if n := len(p.name) - len(" Status"); n >= 0 && strings.EqualFold(p.name[n:], " Status") {
		p.name = p.name[:n]
	}
	switch {
	case p.level == fine:
		p.state = ""
	case p.state == "" && p.level == bad:
		p.state = "Störung"
	case p.state == "":
		p.state = "Warnung"
	}
	return p
}

func (m *machine) notable(match func(kind string) bool) bool {
	return slices.ContainsFunc(m.parts, func(p part) bool { return p.level > fine && match(p.kind) })
}

// sum ist eine Sammelmeldung der Karte. Sie zählt nur, wenn nicht schon ein einzelnes Bauteil dieser Art auffällt.
func (m *machine) sum(kind, name string, l level, state string) {
	same := func(other string) bool {
		return other == kind || kind == kController && (other == kDrive || other == kVolume || other == kBattery)
	}
	if l > fine && !m.notable(same) {
		m.add(part{kind: kind, name: name, level: l, state: state})
	}
}

func (m *machine) temperature(name string, celsius float64, l level, state string) {
	if m.inlet == nil && inlets.MatchString(name) {
		m.inlet = &celsius
	}
	m.add(part{kind: kTemperature, name: name, level: l, state: state, value: show(celsius) + " °C"})
}

func (m *machine) fanAt(percent float64) { m.fanPercent = new(max(or(m.fanPercent, 0), percent)) }

// ---- Zahlen und Texte ----

var inlets = regexp.MustCompile(`(?i)inlet|ambient|intake|front panel temp`)

func or(v *float64, usual float64) float64 {
	if v == nil {
		return usual
	}
	return *v
}

// either nimmt den ersten Text, der nicht leer ist.
func either(texts ...string) string {
	for _, t := range texts {
		if t != "" {
			return t
		}
	}
	return ""
}

// first nimmt die erste Zahl, die es gibt.
func first(values ...*float64) *float64 {
	for _, v := range values {
		if v != nil {
			return v
		}
	}
	return nil
}

func when(yes bool, text string) string {
	if yes {
		return text
	}
	return ""
}

func round1(v float64) float64 { return math.RoundToEven(v*10) / 10 }

func show(v float64) string {
	text := strings.TrimSuffix(strconv.FormatFloat(round1(v), 'f', 1, 64), ".0")
	if text == "-0" {
		return "0"
	}
	return strings.Replace(text, ".", ",", 1)
}

// with ist die Zahl mit Einheit, ohne Zahl leer.
func with(v *float64, unit string) string {
	if v == nil {
		return ""
	}
	return strings.TrimSpace(show(*v) + " " + unit)
}

// word ist der Zustand in Worten, wie ihn iLO und Lenovo schreiben. false = nicht vorhanden.
func word(text string) (level, bool) {
	text = strings.ToLower(strings.TrimSpace(text))
	has := func(parts ...string) bool {
		return slices.ContainsFunc(parts, func(p string) bool { return strings.Contains(text, p) })
	}
	switch {
	case text == "", text == "n/a", text == "unknown", text == "other", has("not present", "not installed", "absent", "not available"):
		return fine, false
	// „Non-critical“ enthält auch „critical“.
	case has("non-critical", "noncritical", "warning", "degraded", "predict", "minor", "rebuild", "mismatch"):
		return warn, true
	case has("critical", "recoverable", "fail", "offline", "fault", "error"):
		return bad, true
	}
	return fine, true
}

// clean ist der Text ohne Steuerzeichen und doppelte Leerzeichen. Manche Karten füllen Namen mit Nullzeichen auf.
func clean(text string) string {
	return short(strings.Join(strings.FieldsFunc(text, func(c rune) bool { return c == ' ' || unicode.IsControl(c) }), " "), 200, "")
}

func short(text string, most int, end string) string {
	if r := []rune(text); len(r) > most {
		return string(r[:most]) + end
	}
	return text
}

// number liest auch „23% of maximum“.
func number(text string) *float64 {
	text = strings.TrimSpace(text)
	if i := strings.IndexFunc(text, func(c rune) bool { return (c < '0' || c > '9') && c != '.' && c != '-' }); i >= 0 {
		text = text[:i]
	}
	if n, err := strconv.ParseFloat(text, 64); err == nil {
		return &n
	}
	return nil
}

// sized ist „960 GB“ oder „1,9 TB“.
func sized(gigabytes *float64) string {
	switch {
	case gigabytes == nil || *gigabytes <= 0:
		return ""
	case *gigabytes >= 1000:
		return show(*gigabytes/1000) + " TB"
	}
	return show(math.RoundToEven(*gigabytes)) + " GB"
}

// core sind nur die Buchstaben und Ziffern, damit „RAID1“ und „RAID 1“ dasselbe sind.
func core(text string) string {
	return strings.Map(func(c rune) rune {
		if unicode.IsLetter(c) || unicode.IsDigit(c) {
			return unicode.ToLower(c)
		}
		return -1
	}, text)
}

// joined verbindet, was nicht leer ist.
func joined(between string, texts ...string) string {
	return strings.Join(slices.DeleteFunc(texts, func(t string) bool { return t == "" }), between)
}

// before stellt etwas vor den Text, wenn es einen gibt.
func before(start, text string) string {
	if text == "" {
		return ""
	}
	return start + text
}

// cardOf ist, wie die Karte bei diesem Hersteller heißt.
func cardOf(maker string) string {
	maker = strings.ToUpper(maker)
	for _, m := range [][2]string{{"DELL", "iDRAC"}, {"HP", "iLO"}, {"HEWLETT", "iLO"}, {"FUJITSU", "iRMC"}, {"FSC", "iRMC"}, {"LENOVO", "XClarity"}, {"IBM", "IMM"}, {"CISCO", "CIMC"}} {
		if strings.HasPrefix(maker, m[0]) {
			return m[1]
		}
	}
	return "BMC"
}
