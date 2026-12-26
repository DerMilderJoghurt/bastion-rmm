//go:build unix

package bmc

import (
	"cmp"
	"fmt"
	"maps"
	"math"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"
)

// Status eines Ergebnisses. Die Reihenfolge ist dieselbe wie bei den anderen Sensoren.
type Status int

const (
	Ok Status = iota
	Warning
	Bad
	Unknown
)

// Reading ist das Ergebnis einer Messung.
type Reading struct {
	Message string
	Values  map[string]float64
	Status  Status
	Detail  string
}

const (
	mostNamed  = 5
	mostListed = 250

	// So beginnt die Liste der Einzelheiten und so endet sie. Fehlt das Ende, hat sie jemand unterwegs gekürzt.
	listLine        = "[Liste]"
	endLine         = "[Ende]"
	certificateLine = "Zertifikat: "
	// Unter diesen Namen gibt der Server die Grenzwerte des Checks mit (ab 0.92.0).
	limitPrefix = "limit."
	logSpan     = 24 * time.Hour

	kReading = "reading"
)

// areas nennt Art, Beschriftung, Überschrift und Schalter im Check.
var areas = []struct{ kind, label, many, key string }{
	{kReading, "", "Messwerte", ""},
	{kPower, "Netzteil", "Netzteile", "power"},
	{kPowerSpare, "Redundanz der Netzteile", "Netzteile", "power"},
	{kVoltage, "Spannung", "Spannungen", "power"},
	{kFan, "Lüfter", "Lüfter", "fans"},
	{kFanSpare, "Redundanz der Lüfter", "Lüfter", "fans"},
	{kTemperature, "Temperatur", "Temperaturen", "temperature"},
	{kVolume, "RAID-Verbund", "RAID-Verbünde", "storage"},
	{kDrive, "Laufwerk", "Laufwerke", "storage"},
	{kController, "Speicher-Controller", "Speicher-Controller", "storage"},
	{kBattery, "Akku", "Akkus", "storage"},
	{kMemory, "Arbeitsspeicher", "Arbeitsspeicher", "memory"},
	{kProcessor, "Prozessor", "Prozessoren", "processors"},
	{kOther, "", "Weiteres", ""},
}

type row struct {
	part
	skipped bool
}

// limited hebt den Zustand an, wenn ein Grenzwert des Checks erreicht ist. Anwenden tut ihn erst der Agent, hier steht er, damit die Meldung sagt, woran es liegt.
func (p part) limited(in map[string]string, value float64, key, unit string, below bool) part {
	value = round1(value)
	for _, at := range []struct {
		level level
		name  string
	}{{bad, "Error"}, {warn, "Warning"}} {
		limit, err := strconv.ParseFloat(in[limitPrefix+key+at.name], 64)
		if err != nil || math.IsNaN(limit) || at.level <= p.level || below && value > limit || !below && value < limit {
			continue
		}
		p.level = at.level
		p.state = when(below, "Restlebensdauer ") + fmt.Sprintf("%s %s, Grenzwert %s %s", show(value), unit, show(limit), unit)
		return p
	}
	return p
}

// judge macht aus dem Gelesenen ein Ergebnis. Das Gegenstück steht in Judge.cs, beide müssen dasselbe melden.
func judge(m *machine, in map[string]string, now time.Time, zone *time.Location) Reading {
	skip := patterns(in["skip"])
	off := func(key string) bool { return key != "" && in[key] == "false" }
	skipped := func(p part, label, key string) bool {
		// Einem ausgeschalteten Server fehlen Lüfterdrehzahl und Redundanz zu Recht.
		if p.level > fine && m.off && slices.Contains([]string{kFan, kFanSpare, kPowerSpare, kVoltage, kTemperature}, p.kind) {
			return true
		}
		// Die Messwerte prüft schon der Agent, die lassen sich nicht auslassen.
		return p.kind != kReading && (off(key) || slices.ContainsFunc(skip, func(s *regexp.Regexp) bool {
			return s.MatchString(p.name) || s.MatchString(strings.TrimSpace(label+" "+p.name)) || p.place != "" && s.MatchString(p.place)
		}))
	}
	// Den Gesamtzustand erklärt meist ein Bauteil, auch eines, das der Check auslassen soll.
	if m.health > fine && !m.notable(func(string) bool { return true }) {
		m.add(part{kind: kOther, name: "Gesamtzustand", level: m.health})
	}
	var parts []part
	if m.inlet != nil {
		parts = append(parts, part{kind: kReading, name: "Zuluft", value: with(m.inlet, "°C")}.limited(in, *m.inlet, "inlet", "°C", false))
	}
	if m.watts != nil {
		parts = append(parts, part{kind: kReading, name: "Verbrauch", value: with(m.watts, "W")}.limited(in, *m.watts, "power", "W", false))
	}
	parts = append(parts, m.parts...)

	var rows []row
	var faults []part
	var life *float64
	for _, a := range areas {
		for _, p := range parts {
			if p.kind != a.kind {
				continue
			}
			out := skipped(p, a.label, a.key)
			if p.life != nil && !out {
				p = p.limited(in, *p.life, "life", "%", true)
				life = new(min(or(life, 100), *p.life))
			}
			rows = append(rows, row{p, out})
			if !out && p.level > fine {
				faults = append(faults, p)
			}
		}
	}
	slices.SortStableFunc(faults, func(a, b part) int { return cmp.Compare(b.level, a.level) })
	var log []incident
	if !off("log") {
		clock := m.clock
		if clock.IsZero() {
			clock = now
		}
		for _, l := range m.log {
			if age := clock.Sub(l.at); age < logSpan && age > -logSpan {
				log = append(log, l)
			}
		}
		slices.SortStableFunc(log, func(a, b incident) int { return b.at.Compare(a.at) })
	}

	values := map[string]float64{"faults": float64(len(faults)), "log": float64(len(log))}
	for key, v := range maps.All(map[string]*float64{"inlet": m.inlet, "power": m.watts, "fan": m.fanPercent, "life": life}) {
		if v != nil {
			values[key] = round1(*v)
		}
	}

	var words []string
	for _, p := range faults[:min(len(faults), mostNamed)] {
		words = append(words, title(p)+": "+p.state)
	}
	if n := len(faults) - mostNamed; n > 0 {
		words = append(words, fmt.Sprintf("Weitere: %d", n))
	}
	status := Ok
	if len(faults) > 0 {
		status = Warning
		if faults[0].level == bad {
			status = Bad
		}
	}
	if len(log) > 0 {
		words = append(words, "Protokoll: "+log[0].text)
		if len(log) > 1 {
			words = append(words, fmt.Sprintf("Weitere im Protokoll: %d", len(log)-1))
		}
		status = max(status, Warning)
	}
	if m.off {
		words = slices.Insert(words, 0, "Der Server ist ausgeschaltet")
		if !off("off") {
			status = max(status, Warning)
		}
	}
	if len(words) == 0 {
		words = append(words, "Alles in Ordnung")
		if m.inlet != nil {
			words = append(words, "Zuluft "+with(m.inlet, "°C"))
		}
		if m.watts != nil {
			words = append(words, with(m.watts, "W"))
		}
	}
	if len(m.missed) > 0 {
		words = append(words, "Nicht alles ließ sich lesen")
	}
	return Reading{strings.Join(words, " · "), values, status, detail(m, rows, log, zone)}
}

func title(p part) string {
	label := areas[slices.IndexFunc(areas, func(a struct{ kind, label, many, key string }) bool { return a.kind == p.kind })].label
	switch {
	case p.name == "":
		return label
	case label == "" || startsWith(p.name, label):
		return p.name
	}
	return label + " " + p.name
}

func startsWith(text, start string) bool {
	return len(text) >= len(start) && strings.EqualFold(text[:len(start)], start)
}

// detail ist eine Zeile je Bauteil: Zustand, Name, Wert, was nicht stimmt und was sonst dazugehört, dazwischen Tabulatoren. Überschriften beginnen mit #.
func detail(m *machine, rows []row, log []incident, zone *time.Location) string {
	lines := []string{listLine}
	// Gleich am Anfang, damit es auch ankommt, wenn ein älterer Agent den Text kürzt.
	if m.certificate != "" {
		lines = append(lines, certificateLine+m.certificate)
	}
	line := func(cells ...string) {
		for i, c := range cells {
			cells[i] = clean(c)
		}
		lines = append(lines, strings.TrimRight(strings.Join(cells, "\t"), "\t"))
	}
	lines = append(lines, "#Server")
	about := func(name, value string) {
		if value != "" {
			line("info", name, value)
		}
	}
	if m.model != "" && m.maker != "" && !startsWith(m.model, m.maker) {
		about("Modell", m.maker+" "+m.model)
	} else {
		about("Modell", either(m.model, m.maker))
	}
	about("Seriennummer", m.serial)
	about("BIOS", m.bios)
	about("Fernwartungskarte", strings.TrimSpace(m.card+" "+m.firmware))
	about("Abfrage über", m.way)

	// Passt nicht alles hinein, bleibt auf jeden Fall, was auffällt.
	left := len(rows) - mostListed
	kept := slices.Clone(rows)
	for i := len(kept) - 1; i >= 0 && left > 0; i-- {
		if kept[i].skipped || kept[i].level == fine {
			kept = slices.Delete(kept, i, i+1)
			left--
		}
	}
	last := ""
	for _, a := range areas {
		for _, r := range kept {
			if r.kind != a.kind {
				continue
			}
			if a.many != last {
				last = a.many
				lines = append(lines, "#"+last)
			}
			state := [...]string{"ok", "warn", "bad"}[r.level]
			if r.skipped {
				state = "skip"
			}
			name := r.name
			// „1“ allein sagt nichts.
			if strings.Trim(name, "0123456789") == "" {
				name = title(r.part)
			}
			value := r.value
			if r.life != nil {
				value = joined(", ", value, "Restlebensdauer "+with(r.life, "%"))
			}
			line(state, name, value, r.state, joined(" · ", r.note, before("Steckplatz ", r.place), before("Seriennummer ", r.serial)))
		}
	}
	for i, l := range log[:min(len(log), 10)] {
		if i == 0 {
			lines = append(lines, "#Protokoll")
		}
		line("warn", l.text, l.at.In(zone).Format("02.01.2006 15:04"))
	}
	var once []string
	for _, area := range m.missed {
		if !slices.Contains(once, area) && len(once) < 10 {
			once = append(once, area)
		}
	}
	for i, area := range once {
		if i == 0 {
			lines = append(lines, "#Nicht lesbar")
		}
		line("info", area)
	}
	if n := len(rows) - len(kept); n > 0 {
		lines = append(lines, "#Weitere")
		line("info", "Nicht aufgeführt, alle in Ordnung", strconv.Itoa(n))
	}
	return strings.Join(append(lines, endLine), "\n")
}

// patterns liest „Fan 3, *Riser*“.
func patterns(text string) []*regexp.Regexp {
	var list []*regexp.Regexp
	for p := range strings.FieldsFuncSeq(text, func(c rune) bool { return c == ',' || c == ';' || c == '\n' }) {
		if p = strings.TrimSpace(p); p != "" {
			list = append(list, regexp.MustCompile("(?i)^"+strings.ReplaceAll(regexp.QuoteMeta(p), `\*`, ".*")+"$"))
		}
	}
	return list
}
