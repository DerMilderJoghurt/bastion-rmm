//go:build unix

// Package checks misst, was der Server als Check eingerichtet hat, im Takt, zu festen Uhrzeiten oder ständig. Was zu tun ist, steht auch auf dem
// Gerät: Ist der Server nicht erreichbar, misst der Agent weiter und reicht die Ergebnisse nach.
package checks

import (
	"cmp"
	"encoding/json"
	"math"
	"slices"
	"strconv"
	"strings"
	"time"
)

// Die Felder heißen in den Dateien wie beim .NET-Agent, damit nach einem Wechsel beide Seiten weitermachen können. An den Server gehen Ergebnisse
// von selbst als wireResult, dort beginnen die Namen klein.

type Check struct {
	Id              string
	Sensor          string
	Name            string
	IntervalSeconds int
	Settings        map[string]string
	Limits          map[string]float64 // nur eingeschaltete
	DailyAt         []int              // täglich zu diesen Minuten des Tages statt im Takt
	CatchUp         *bool              `json:",omitempty"` // war das Gerät zur Uhrzeit aus, misst es beim nächsten Hochfahren; fehlt es, gilt ja
	LiveSeconds     *int               // misst ständig in diesem Abstand
	Confirm         int                // nur im Live-Betrieb: so viele Messungen in Folge für einen anderen Status
}

func (c Check) catchUp() bool { return c.CatchUp == nil || *c.CatchUp }

const minInterval, maxInterval, maxPerAgent, maxMessage, maxDetail = 60, 7 * 24 * 3600, 1000, 1000, 20_000

func (c Check) interval() time.Duration {
	if c.LiveSeconds != nil {
		return time.Duration(min(max(*c.LiveSeconds, 1), 300)) * time.Second
	}
	return time.Duration(min(max(c.IntervalSeconds, minInterval), maxInterval)) * time.Second
}

// measuresLike: Ändert sich nur der Name, läuft der Check weiter wie bisher.
func (c Check) measuresLike(o Check) bool {
	live := func(p *int) int {
		if p == nil {
			return 0
		}
		return *p
	}
	return c.Sensor == o.Sensor && c.IntervalSeconds == o.IntervalSeconds && slices.Equal(c.DailyAt, o.DailyAt) && live(c.LiveSeconds) == live(o.LiveSeconds) && same(c.Settings, o.Settings) && same(c.Limits, o.Limits)
}

func same[T comparable](a, b map[string]T) bool {
	for k, v := range a {
		if w, ok := b[k]; !ok || w != v {
			return false
		}
	}
	return len(a) == len(b)
}

// Offer ist ein Sensor, den ein Check braucht. Programs gibt es ab Server 0.88.0: je System, etwa linux-arm64, das Programm für Geräte, deren Agent ihn
// nicht oder nur in einer älteren Fassung mitbringt.
type Offer struct {
	Id, Version, Sha256, MinAgent, Signature string
	Programs                                 map[string]Program `json:",omitempty"`
	ProgramsSignature                        string             `json:",omitempty"`
}

type Setup struct {
	Checks  []Check
	Sensors []Offer
	Offsets []Offset
}

type Result struct {
	CheckId    string
	AtUtc      time.Time
	Status     Status
	Message    string
	Values     map[string]float64
	DurationMs int
	Manual     bool
	Detail     string `json:",omitempty"`
}

type wireResult struct {
	CheckId    string             `json:"checkId"`
	AtUtc      time.Time          `json:"atUtc"`
	Status     Status             `json:"status"`
	Message    string             `json:"message"`
	Values     map[string]float64 `json:"values"`
	DurationMs int                `json:"durationMs"`
	Manual     bool               `json:"manual"`
	Detail     string             `json:"detail,omitempty"`
}

type sensorState struct {
	Id            string  `json:"id"`
	Version       *string `json:"version"`
	FailedVersion *string `json:"failedVersion"`
	Error         *string `json:"error"`
	Note          *string `json:"note,omitempty"` // warum dieses Gerät nicht die vorgegebene Fassung nimmt
}

// ---- Sensoren ----

type Status int

const (
	Ok Status = iota
	Warning
	Bad
	Unknown      // es ließ sich nicht messen
	NotAvailable // das Gerät kann es nicht, kein Fehler
)

// Reading ist, was ein Sensor meldet. Grenzwerte können seinen Status nur verschärfen.
type Reading struct {
	Message string
	Values  map[string]float64
	Status  Status
	Detail  string // längerer Text dazu, etwa der Weg zum Ziel
}

func unknown(message string) Reading {
	return Reading{Message: message, Values: map[string]float64{}, Status: Unknown}
}

func missing(message string) Reading {
	return Reading{Message: message, Values: map[string]float64{}, Status: NotAvailable}
}

// manifest ist der Teil aus sensor.json, den der Agent braucht.
type manifest struct {
	Format, Api    int
	Id, Version    string
	TimeoutSeconds int
	Values         []struct {
		Key, Label, Unit string
		Decimals         int
	}
	Limits []sensorLimit
	View   struct {
		Main  string
		Tiles []struct{ Value, Of string }
	}
}

type sensorLimit struct {
	Key, Value, Level string
	Below             bool
}

func (l sensorLimit) status() Status {
	if l.Level == "error" {
		return Bad
	}
	return Warning
}

func (l sensorLimit) hit(value, at float64) bool {
	if l.Below {
		return value <= at
	}
	return value >= at
}

// rate ergibt den schlimmsten überschrittenen Grenzwert.
func (m *manifest) rate(limits map[string]float64, r Reading) Status {
	if r.Status >= Bad {
		return r.Status
	}
	status := r.Status
	for _, l := range m.Limits {
		at, on := limits[l.Key]
		if value, ok := r.Values[l.Value]; on && ok && l.hit(value, at) {
			status = max(status, l.status())
		}
	}
	return status
}

// combine ist der Mittelwert mehrerer Messungen, bei Höchst- und Tiefstwerten des Sensors der höchste und tiefste.
func (m *manifest) combine(all []map[string]float64) map[string]float64 {
	groups := map[string][]float64{}
	for _, values := range all {
		for k, v := range values {
			groups[k] = append(groups[k], v)
		}
	}
	out := map[string]float64{}
	for k, list := range groups {
		switch m.kind(k) {
		case "max":
			out[k] = slices.Max(list)
		case "min":
			out[k] = slices.Min(list)
		default:
			out[k] = round(average(list), 4)
		}
	}
	return out
}

func (m *manifest) kind(value string) string {
	if m != nil && m.View.Main != value {
		for _, t := range m.View.Tiles {
			if t.Value == value && (t.Of == "min" || t.Of == "max") {
				return t.Of
			}
		}
	}
	return "avg"
}

func average(list []float64) float64 {
	sum := 0.0
	for _, v := range list {
		sum += v
	}
	return sum / float64(len(list))
}

func round(v float64, digits int) float64 {
	by := math.Pow10(digits)
	return math.RoundToEven(v*by) / by
}

// german schreibt eine Zahl mit Komma, ohne Nullen am Ende.
func german(v float64, digits int) string {
	return strings.Replace(strconv.FormatFloat(round(v, digits), 'f', -1, 64), ".", ",", 1)
}

// ---- Uhrzeiten ----

// Offset: Ab diesem Zeitpunkt gilt dieser Abstand zu UTC, bis zum nächsten Eintrag. Der Server schickt die Zeitumstellungen mit: Das Gerät kann in
// einer anderen Zeitzone stehen, als für den Check gilt.
type Offset struct {
	FromUtc time.Time
	Minutes int
}

func sameOffsets(a, b []Offset) bool {
	return slices.EqualFunc(a, b, func(x, y Offset) bool { return x.Minutes == y.Minutes && x.FromUtc.Equal(y.FromUtc) })
}

// next ist der erste Termin nach diesem Zeitpunkt.
func next(at time.Time, minutes []int, offsets []Offset) time.Time {
	for _, t := range around(at, minutes, offsets) {
		if t.After(at) {
			return t
		}
	}
	return at.Add(24 * time.Hour)
}

// last ist der letzte Termin bis zu diesem Zeitpunkt.
func last(at time.Time, minutes []int, offsets []Offset) time.Time {
	var found time.Time
	for _, t := range around(at, minutes, offsets) {
		if !t.After(at) {
			found = t
		}
	}
	return found
}

func around(at time.Time, minutes []int, offsets []Offset) []time.Time {
	if len(offsets) == 0 {
		offsets = []Offset{{}}
	}
	at = at.UTC()
	shift := offsets[0].Minutes
	for _, o := range offsets {
		if !o.FromUtc.After(at) {
			shift = o.Minutes
		}
	}
	y, m, d := at.Add(time.Duration(shift) * time.Minute).Date()
	var list []time.Time
	for day := -2; day <= 2; day++ {
		for _, minute := range minutes {
			list = append(list, toUtc(time.Date(y, m, d+day, 0, minute, 0, 0, time.UTC), offsets))
		}
	}
	slices.SortFunc(list, time.Time.Compare)
	return list
}

// toUtc: Gibt es die Uhrzeit im Herbst zweimal, gilt die erste. Fehlt sie im Frühjahr, gilt die Stunde danach.
func toUtc(local time.Time, offsets []Offset) time.Time {
	with := func(i int) time.Time { return local.Add(-time.Duration(offsets[i].Minutes) * time.Minute) }
	for i := range offsets {
		if t := with(i); i == len(offsets)-1 || t.Before(offsets[i+1].FromUtc) {
			if i > 0 && t.Before(offsets[i].FromUtc) {
				return with(i - 1)
			}
			return t
		}
	}
	return local
}

// ---- Versionen ----

// older vergleicht Major.Minor.Patch. Eine Vorabversion ist älter als dieselbe Version ohne Zusatz.
func older(version, needed string) bool {
	parse := func(s string) (n [4]int) {
		s, _, _ = strings.Cut(s, "+")
		s, _, pre := strings.Cut(s, "-")
		for i, part := range strings.SplitN(s, ".", 3) {
			n[i], _ = strconv.Atoi(part)
		}
		if !pre {
			n[3] = 1
		}
		return
	}
	a, b := parse(version), parse(needed)
	return slices.CompareFunc(a[:], b[:], cmp.Compare[int]) < 0
}

func lines(list []Result) []byte {
	var out []byte
	for _, r := range list {
		data, _ := json.Marshal(r)
		out = append(append(out, data...), '\n')
	}
	return out
}
