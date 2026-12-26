//go:build unix

package bmc

import (
	"encoding/json"
	"math"
	"net/url"
	"strconv"
	"strings"
	"time"
)

// Nachsichtiger Zugriff: Jede Karte lässt andere Felder weg, schreibt Zahlen als Text oder „N/A“ statt einer Zahl.

// page ist ein Stück JSON, der Nullwert steht für „gibt es nicht“.
type page struct{ v any }

func (p page) at(path ...string) page {
	for _, key := range path {
		o, _ := p.v.(map[string]any)
		p = page{o[key]}
	}
	return p
}

func (p page) object() bool { _, yes := p.v.(map[string]any); return yes }
func (p page) fields() int  { o, _ := p.v.(map[string]any); return len(o) }

func (p page) str(path ...string) string {
	switch v := p.at(path...).v.(type) {
	case string:
		return clean(v)
	case json.Number:
		return v.String()
	}
	return ""
}

func (p page) num(path ...string) *float64 {
	var text string
	switch v := p.at(path...).v.(type) {
	case string:
		text = strings.TrimSpace(v)
	case json.Number:
		text = v.String()
	}
	if n, err := strconv.ParseFloat(text, 64); err == nil && !math.IsInf(n, 0) && !math.IsNaN(n) {
		return &n
	}
	return nil
}

func (p page) positive(path ...string) *float64 {
	if n := p.num(path...); n != nil && *n > 0 {
		return n
	}
	return nil
}

func (p page) yes(path ...string) bool { v, _ := p.at(path...).v.(bool); return v }

func (p page) list(path ...string) []page {
	all, _ := p.at(path...).v.([]any)
	list := make([]page, len(all))
	for i, v := range all {
		list[i] = page{v}
	}
	return list
}

func (p page) objects(path ...string) []page {
	var list []page
	for _, one := range p.list(path...) {
		if one.object() {
			list = append(list, one)
		}
	}
	return list
}

// link ist der Verweis auf eine andere Seite, bei alten iLO heißt er href.
func (p page) link(path ...string) string {
	p = p.at(path...)
	return local(either(p.str("@odata.id"), p.str("href")))
}

// local ist der Pfad auf derselben Karte, sonst leer. Die Anmeldung geht nie an eine andere Adresse.
func local(to string) string {
	if u, err := url.Parse(to); err == nil && (u.Scheme == "http" || u.Scheme == "https") {
		to = u.RequestURI()
	}
	if strings.HasPrefix(to, "/redfish/") && !strings.Contains(to, "..") {
		return to
	}
	return ""
}

func (p page) time(path ...string) time.Time {
	text := p.str(path...)
	for _, layout := range []string{time.RFC3339, "2006-01-02T15:04:05Z0700", "2006-01-02T15:04:05", "2006-01-02 15:04:05Z07:00", "2006-01-02 15:04:05", "2006-01-02T15:04Z07:00", "2006-01-02T15:04"} {
		if t, err := time.Parse(layout, text); err == nil {
			return t.UTC()
		}
	}
	return time.Time{}
}
