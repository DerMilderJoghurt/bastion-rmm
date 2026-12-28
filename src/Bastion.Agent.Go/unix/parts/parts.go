//go:build unix

// Package parts verbindet die Pakete dieses Ordners mit dem Kern (Paket feature): Aufträge, Bereiche des Inventars und Angaben zum Zustand.
// Es merkt sich Langsames für ein paar Stunden und sagt dem Server, wenn etwas gerade nicht geantwortet hat.
package parts

import (
	"context"
	"encoding/json"
	"fmt"
	"maps"
	"slices"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

const (
	source = "Inventar"
	// So oft hintereinander gilt ein Bereich als vorübergehend unvollständig. Danach ist es auf diesem Gerät eben so, und der Server
	// nimmt, was da ist.
	maxGaps = 3
	// Länger als das braucht auf einem gesunden Gerät nichts.
	limit = 5 * time.Minute
)

// Actions meldet Aufträge an. whole nennt die, deren Antwort den gespeicherten Stand ersetzt: Fehlt darin etwas, steht das dabei, und der
// Server behält den Rest.
func Actions(actions sys.Actions, whole ...string) {
	for kind, run := range actions {
		watched := slices.Contains(whole, kind)
		feature.RegisterAction(kind, func(ctx context.Context, _ feature.Host, r feature.Request) feature.Result {
			gap := func() bool { return false }
			if watched {
				ctx, gap = sys.Watch(ctx)
			}
			got := feature.Result(run(ctx, sys.Request{Kind: r.Kind, Args: sys.Args(notNil(r.Args)), User: r.RequestedBy}))
			if watched && got.Ok && gap() {
				got.Partial = []string{kind}
			}
			return got
		})
	}
}

func notNil(m map[string]string) map[string]string {
	if m == nil {
		return map[string]string{}
	}
	return m
}

// Collect liest einen Teil. Sein Kontext sammelt Lücken (sys.Note). nil = gibt es hier nicht.
type Collect func(ctx context.Context) (any, error)

var gaps = struct {
	sync.Mutex
	count map[string]int
}{count: map[string]int{}}

// doubtful sagt, ob der Server den Teil nicht für bare Münze nehmen soll.
func doubtful(name string, gap bool) bool {
	gaps.Lock()
	defer gaps.Unlock()
	if !gap {
		delete(gaps.count, name)
		return false
	}
	gaps.count[name]++
	return gaps.count[name] <= maxGaps
}

func collector(name string, collect Collect) feature.Collector {
	return func() (any, error) {
		ctx, stop := context.WithTimeout(context.Background(), limit)
		defer stop()
		ctx, gap := sys.Watch(ctx)
		v, err := collect(ctx)
		if err != nil {
			return nil, err
		}
		if doubtful(name, gap()) {
			return v, feature.Incomplete{Reason: "nicht alles hat geantwortet"}
		}
		return v, nil
	}
}

// Section meldet ein Feld des Inventars an, sum ist sein Name in der Liste der Prüfsummen.
func Section(field, sum string, collect Collect) {
	run := collector(field, collect)
	feature.RegisterSection(feature.Section{Field: field, Sum: sum, Collect: func() (any, error) {
		v, err := run()
		if v != nil {
			last.Lock()
			last.known[field] = seen{v, time.Now()}
			last.Unlock()
		}
		return v, err
	}})
}

type seen struct {
	value any
	at    time.Time
}

var last = struct {
	sync.Mutex
	known map[string]seen
}{known: map[string]seen{}}

// Last ist, was ein Feld beim letzten Inventar enthielt, und wann das war. nil = noch nicht gelesen.
func Last(field string) (any, time.Time) {
	last.Lock()
	defer last.Unlock()
	return last.known[field].value, last.known[field].at
}

// Health meldet eine Angabe zum Zustand an.
func Health(field string, collect Collect) {
	feature.RegisterHealth(field, collector("health."+field, collect))
}

// Area meldet einen Bereich an, der bei jedem Inventar neu gelesen wird. Text (string) geht unverändert an den Server.
func Area(kind string, collect Collect) { feature.RegisterArea(kind, collector(kind, collect)) }

// ---------- Was lange dauert ----------

type stored struct {
	at   time.Time
	text string
}

var slow = struct {
	sync.Mutex
	known map[string]stored
}{known: map[string]stored{}}

// Forget lässt beim nächsten Inventar alles neu lesen oder nur die genannten Bereiche.
func Forget(kinds ...string) {
	slow.Lock()
	defer slow.Unlock()
	if len(kinds) == 0 {
		clear(slow.known)
	}
	for _, kind := range kinds {
		delete(slow.known, kind)
	}
}

// Unfinished ist ein Wert, an dem noch gearbeitet wird, z. B. weil Ordner noch gezählt werden: Das nächste Inventar liest ihn wieder.
type Unfinished struct{ Value any }

// SlowArea ist wie Area, liest aber höchstens alle hours Stunden neu, beim Start und auf Knopfdruck sofort.
func SlowArea(kind string, hours int, collect Collect) {
	feature.RegisterArea(kind, collector(kind, func(ctx context.Context) (any, error) {
		slow.Lock()
		known, ok := slow.known[kind]
		slow.Unlock()
		// Etwas kürzer als volle Stunden, sonst rutscht es bei stündlichem Inventar immer um einen Lauf weiter.
		if ok && time.Since(known.at) < time.Duration(hours)*time.Hour-5*time.Minute {
			return text(known.text), nil
		}
		inner, gap := sys.Watch(ctx)
		v, err := collect(inner)
		if err != nil || v == nil {
			return nil, err
		}
		open, unfinished := v.(Unfinished)
		if unfinished {
			v = open.Value
		}
		now := sys.JSON(v)
		if !gap() && !unfinished {
			slow.Lock()
			slow.known[kind] = stored{time.Now(), now}
			slow.Unlock()
		}
		return text(now), nil
	}))
}

func text(s string) any {
	if s == "" {
		return nil
	}
	return json.RawMessage(s)
}

// Merge übernimmt neue Einzelheiten und wirft weg, was es nicht mehr gibt. Sonst käme mit dem nächsten Inventar wieder der ältere Stand.
func Merge(kind string, changed map[string]string, present []string) {
	slow.Lock()
	defer slow.Unlock()
	known, ok := slow.known[kind]
	if !ok || known.text == "" {
		return
	}
	known.text = merge(known.text, changed, present)
	slow.known[kind] = known
}

// Put übernimmt die eben live geholten Einzelheiten zu einem Eintrag, sonst käme mit dem nächsten Inventar wieder der ältere Stand.
func Put(kind, id, data string) {
	slow.Lock()
	defer slow.Unlock()
	known, ok := slow.known[kind]
	if !ok || known.text == "" || id == "" || !json.Valid([]byte(data)) {
		return
	}
	all := map[string]json.RawMessage{}
	_ = json.Unmarshal([]byte(known.text), &all)
	all[id] = json.RawMessage(data)
	known.text = sys.JSON(all)
	slow.known[kind] = known
}

func merge(known string, changed map[string]string, present []string) string {
	all := map[string]json.RawMessage{}
	_ = json.Unmarshal([]byte(known), &all)
	maps.DeleteFunc(all, func(id string, _ json.RawMessage) bool { return !slices.Contains(present, id) })
	for id, data := range changed {
		if slices.Contains(present, id) && json.Valid([]byte(data)) {
			all[id] = json.RawMessage(data)
		}
	}
	return sys.JSON(all)
}

// Details fragt zu jedem Eintrag einer Liste die Einzelheiten ab, höchstens anderthalb Minuten lang.
func Details[T any](ctx context.Context, list []T, id func(T) string, query func(context.Context, T) sys.Result) map[string]json.RawMessage {
	all, begun := map[string]json.RawMessage{}, time.Now()
	for n, x := range list {
		if time.Since(begun) > 90*time.Second {
			logs.Debug(source, "nach 90 s bei %d von %d Einträgen aufgehört", n, len(list))
			break
		}
		if got := query(ctx, x); got.Ok && sys.Val(got.Output) != "" && json.Valid([]byte(*got.Output)) {
			all[id(x)] = json.RawMessage(*got.Output)
		} else {
			sys.Note(ctx)
		}
	}
	return all
}

// Output macht aus der Antwort auf einen Auftrag den Bereich des Inventars.
func Output(got sys.Result) (any, error) {
	if !got.Ok {
		return nil, fmt.Errorf("%s", got.Message)
	}
	return text(sys.Val(got.Output)), nil
}
