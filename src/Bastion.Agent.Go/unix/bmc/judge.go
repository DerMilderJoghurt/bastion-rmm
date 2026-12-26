//go:build unix

package bmc

import (
	"cmp"
	"fmt"
	"maps"
	"regexp"
	"slices"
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
	mostDetail = 3900
	logSpan    = 24 * time.Hour
)

// areas nennt Art, Beschriftung, Überschrift und Schalter im Check.
var areas = []struct{ kind, label, many, key string }{
	{kPower, "Netzteil", "Netzteile", "power"},
	{kPowerSpare, "Redundanz der Netzteile", "Redundanz der Netzteile", "power"},
	{kVoltage, "Spannung", "Spannungen", "power"},
	{kFan, "Lüfter", "Lüfter", "fans"},
	{kFanSpare, "Redundanz der Lüfter", "Redundanz der Lüfter", "fans"},
	{kTemperature, "Temperatur", "Temperaturen", "temperature"},
	{kVolume, "RAID-Verbund", "RAID-Verbünde", "storage"},
	{kDrive, "Laufwerk", "Laufwerke", "storage"},
	{kController, "Speicher-Controller", "Speicher-Controller", "storage"},
	{kBattery, "Akku", "Akkus", "storage"},
	{kMemory, "Arbeitsspeicher", "Arbeitsspeicher", "memory"},
	{kProcessor, "Prozessor", "Prozessoren", "processors"},
	{kOther, "", "Weiteres", ""},
}

// judge macht aus dem Gelesenen ein Ergebnis. Das Gegenstück steht in Judge.cs, beide müssen dasselbe melden.
func judge(m *machine, in map[string]string, now time.Time, zone *time.Location) Reading {
	skip := patterns(in["skip"])
	off := func(key string) bool { return key != "" && in[key] == "false" }
	// Den Gesamtzustand erklärt meist ein Bauteil, auch eines, das der Check auslassen soll.
	if m.health > fine && !m.notable(func(string) bool { return true }) {
		m.add(part{kind: kOther, name: "Gesamtzustand", level: m.health})
	}
	var faults []part
	for _, a := range areas {
		for _, p := range m.parts {
			// Einem ausgeschalteten Server fehlen Lüfterdrehzahl und Redundanz zu Recht.
			resting := m.off && slices.Contains([]string{kFan, kFanSpare, kPowerSpare, kVoltage, kTemperature}, p.kind)
			skipped := slices.ContainsFunc(skip, func(s *regexp.Regexp) bool {
				return s.MatchString(p.name) || s.MatchString(strings.TrimSpace(a.label+" "+p.name))
			})
			if p.kind == a.kind && p.level > fine && !resting && !off(a.key) && !skipped {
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
	for key, v := range maps.All(map[string]*float64{"inlet": m.inlet, "power": m.watts, "fan": m.fanPercent, "life": m.life}) {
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
	return Reading{strings.Join(words, " · "), values, status, detail(m, log, zone)}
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

// line ist „PSU1: 120 W“, „PSU2: kein Strom“ oder „DIMM A1“.
func (p part) line() string {
	about := either(p.value, p.state)
	if p.value != "" && p.state != "" {
		about = p.value + " (" + p.state + ")"
	}
	switch {
	case p.name == "":
		return either(about, "in Ordnung")
	case about == "":
		return p.name
	}
	return p.name + ": " + about
}

func detail(m *machine, log []incident, zone *time.Location) string {
	var head []string
	add := func(before, text string) {
		if text != "" {
			head = append(head, before+text)
		}
	}
	if m.model != "" && m.maker != "" && !startsWith(m.model, m.maker) {
		add("", m.maker+" "+m.model)
	} else {
		add("", either(m.model, m.maker))
	}
	add("Seriennummer ", m.serial)
	add("BIOS ", m.bios)
	if m.card != "" {
		add("", strings.TrimSpace(m.card+" "+m.firmware))
	}
	add("über ", m.way)
	lines := []string{strings.Join(head, " · ")}
	for _, a := range areas {
		var list []string
		for _, p := range m.parts {
			if p.kind == a.kind {
				list = append(list, p.line())
			}
		}
		if len(list) > 0 {
			lines = append(lines, a.many+": "+strings.Join(list, " · "))
		}
	}
	for _, l := range log[:min(len(log), 10)] {
		lines = append(lines, "Protokoll "+l.at.In(zone).Format("02.01.2006 15:04")+": "+l.text)
	}
	if len(m.missed) > 0 {
		var once []string
		for _, area := range m.missed {
			if !slices.Contains(once, area) && len(once) < 10 {
				once = append(once, area)
			}
		}
		lines = append(lines, "Nicht lesbar: "+strings.Join(once, " · "))
	}
	text := short(strings.Join(lines, "\n"), mostDetail, "")
	// Zuletzt, damit er immer hineinpasst: Diesen Wert trägt man in den Check ein.
	if m.certificate != "" {
		text += "\nZertifikat: " + m.certificate
	}
	return text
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
