//go:build unix

package checks

import (
	"math"
	"slices"
	"strings"
	"time"
)

const (
	inARow  = 3
	enough  = 8
	perLine = time.Minute
)

type measured struct {
	at      time.Time
	reading Reading
	status  Status
	ms      int
}

// liveWindow fasst die Messungen eines Checks im Live-Betrieb zusammen: einmal je Minute ein Ergebnis für den Verlauf, ein anderer Status geht sofort
// hinaus. Dafür muss er aber mehrmals hintereinander gemessen sein, ein einzelner verlorener Ping zählt nicht.
type liveWindow struct {
	open   []measured
	known  bool // ob schon ein Status feststeht
	status Status
	other  int // so viele Messungen in Folge weichen davon ab
}

func (w *liveWindow) add(m *manifest, c Check, now measured) []Result {
	w.open = append(w.open, now)
	// Die allererste Messung zeigt gleich etwas an, schlecht darf sie allein aber nicht sein.
	if !w.known && now.status == Ok {
		w.known = true
		return []Result{w.close(m, c, len(w.open), Ok)}
	}
	if now.status == w.status {
		w.other = 0
	} else {
		w.other++
	}
	if w.other >= max(inARow, c.Confirm) {
		// Zwischen Warnung und Kritisch schwankt es: Gemeldet wird, was alle bestätigen.
		tail := min(len(w.open), w.other)
		agreed := now.status
		if last := w.open[len(w.open)-tail:]; !slices.ContainsFunc(last, func(m measured) bool { return m.status >= Unknown }) {
			for _, m := range last {
				agreed = min(agreed, m.status)
			}
		}
		if !w.known || agreed != w.status {
			var results []Result
			if len(w.open) > tail && w.known {
				results = append(results, w.close(m, c, len(w.open)-tail, w.status))
			}
			results = append(results, w.close(m, c, len(w.open), agreed))
			w.known, w.status, w.other = true, agreed, 0
			return results
		}
	}
	if !w.known || now.at.Sub(w.open[0].at) < perLine {
		return nil
	}
	// Bei wenigen Messungen in der Minute wöge eine einzelne zu schwer.
	if len(w.open) >= enough {
		if whole := w.whole(m, c); whole != w.status {
			w.status, w.other = whole, 0
		}
	}
	return []Result{w.close(m, c, len(w.open), w.status)}
}

func values(list []measured) []map[string]float64 {
	out := make([]map[string]float64, len(list))
	for i, m := range list {
		out[i] = m.reading.Values
	}
	return out
}

// whole bewertet die Minute als Ganzes: Verliert jeder zweite Ping, ist das schlecht, auch wenn nie drei hintereinander ausblieben.
func (w *liveWindow) whole(m *manifest, c Check) Status {
	count, said := map[Status]int{}, Ok
	for _, one := range w.open {
		if s := one.reading.Status; count[s]*2 <= len(w.open) {
			if count[s]++; count[s]*2 > len(w.open) {
				said = s
			}
		}
	}
	if m == nil {
		return said
	}
	return m.rate(c.Limits, Reading{Values: m.combine(values(w.open)), Status: said})
}

func (w *liveWindow) close(m *manifest, c Check, count int, status Status) Result {
	part := slices.Clone(w.open[:count])
	w.open = slices.Delete(w.open, 0, count)
	all, last := m.combine(values(part)), part[len(part)-1]
	r := Result{CheckId: c.Id, AtUtc: last.at, Status: status, Message: last.reading.Message, Values: all}
	sum := 0
	for _, one := range part {
		if sum += one.ms; one.reading.Detail != "" {
			r.Detail = one.reading.Detail
		}
	}
	r.DurationMs = sum / len(part)
	for _, one := range slices.Backward(part) {
		if one.status == status {
			r.Message = one.reading.Message
			return r
		}
	}
	if m == nil {
		return r
	}
	// Schlecht nur im Mittel: dann sagt der Messwert, warum.
	for _, l := range m.Limits {
		at, on := c.Limits[l.Key]
		v, ok := all[l.Value]
		if !on || !ok || l.status() != status || !l.hit(v, at) {
			continue
		}
		for _, value := range m.Values {
			if value.Key == l.Value {
				r.Message = strings.TrimSpace("In der letzten Minute: " + value.Label + " " + german(v, max(1, value.Decimals)) + " " + value.Unit)
				return r
			}
		}
	}
	return r
}

// finite lässt weg, was sich nicht als JSON schreiben lässt.
func finite(values map[string]float64) map[string]float64 {
	out := map[string]float64{}
	for k, v := range values {
		if !math.IsNaN(v) && !math.IsInf(v, 0) {
			out[k] = v
		}
	}
	return out
}
