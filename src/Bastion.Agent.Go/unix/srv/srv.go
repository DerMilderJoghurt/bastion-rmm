//go:build linux

// Package srv liest Serverdienste aus und bedient sie: PostgreSQL, MySQL, MariaDB, nginx, Apache und Caddy, als Dienst und in
// Docker-Containern. Welche Tabellen und Aktionen es gibt, beschreibt ServerServices im gemeinsamen Teil des Servers.
//
// Kennwörter aus Containern bleiben dort: Der Befehl liest sie im Container selbst aus dessen Umgebung. Inhalte von Datenbanken gehen
// nie an den Server, in laufenden Abfragen ersetzt der Agent Werte durch „…“.
package srv

import (
	"cmp"
	"context"
	"encoding/json"
	"fmt"
	"math"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

const (
	source = "Serverdienste"
	prefix = "srv."
	// Wie ServerServices.MaxRows und MaxIds.
	maxRows, maxIds = 5000, 500
)

// Row ist eine Zeile: Text, Zahl oder Millisekunden seit 1970. Leeres fehlt.
type Row map[string]any

func row(values ...any) Row {
	r := Row{}
	for i := 0; i+1 < len(values); i += 2 {
		r.put(values[i].(string), values[i+1])
	}
	return r
}

func (r Row) put(key string, value any) Row {
	switch v := value.(type) {
	case nil:
		return r
	case string:
		if v = strings.TrimSpace(sys.Clean(v)); v == "" {
			return r
		}
		value = v
	case []string:
		return r.put(key, strings.Join(v, "\n"))
	case bool:
		value = int64(0)
		if v {
			value = int64(1)
		}
	case int:
		value = int64(v)
	case *int64:
		if v == nil {
			return r
		}
		value = *v
	case float64:
		if math.IsNaN(v) || math.IsInf(v, 0) {
			return r
		}
		value = int64(math.Round(v))
	case time.Time:
		if v.Year() <= 1980 || v.Year() >= 9000 {
			return r
		}
		value = v.UnixMilli()
	}
	r[key] = value
	return r
}

func (r Row) text(key string) string  { s, _ := r[key].(string); return s }
func (r Row) number(key string) int64 { n, _ := r[key].(int64); return n }

// tone setzt Text und Farbe zusammen.
func (r Row) tone(state, tone string) Row { return r.put("state", state).put("tone", tone) }

// State ist ServiceStateDto: der Stand eines Dienstes.
type State struct {
	Facts  map[string]any    `json:"facts"`
	Tables map[string][]Row  `json:"tables"`
	Cut    map[string]int    `json:"cut,omitempty"`
	Errors map[string]string `json:"errors,omitempty"`
}

func newState(tables ...string) *State {
	s := &State{Facts: map[string]any{}, Tables: map[string][]Row{}, Cut: map[string]int{}, Errors: map[string]string{}}
	for _, t := range tables {
		s.Tables[t] = []Row{}
	}
	return s
}

func (s *State) add(table string, rows ...Row) { s.Tables[table] = append(s.Tables[table], rows...) }

// miss merkt, warum eine Tabelle fehlt. Der erste Grund gilt.
func (s *State) miss(table, why string) {
	if s.Errors[table] == "" {
		s.Errors[table] = sys.Short(why, 300)
	}
}

// each liest Instanzen nebeneinander, damit eine langsame die anderen nicht aufhält. Die Reihenfolge bleibt.
func each[T any](s *State, places []T, read func(*State, T)) *State {
	parts := make([]*State, len(places))
	var all sync.WaitGroup
	slots := make(chan struct{}, 4)
	for i, p := range places {
		parts[i] = newState()
		all.Go(func() {
			slots <- struct{}{}
			defer func() { <-slots }()
			read(parts[i], p)
		})
	}
	all.Wait()
	for _, p := range parts {
		for name, rows := range p.Tables {
			s.add(name, rows...)
		}
		for name, why := range p.Errors {
			s.miss(name, why)
		}
	}
	return s
}

func (s *State) find(table, id string) Row {
	for _, r := range s.Tables[table] {
		if r.text("id") == id {
			return r
		}
	}
	return nil
}

func (s *State) finish() *State {
	for name, rows := range s.Tables {
		if len(rows) > maxRows {
			s.Cut[name] = len(rows)
			s.Tables[name] = rows[:maxRows]
		}
	}
	return s
}

// Reply ist ServiceReplyDto.
type Reply struct {
	State  *State            `json:"state,omitempty"`
	Facts  map[string]any    `json:"facts,omitempty"`
	Rows   []Row             `json:"rows,omitempty"`
	Failed map[string]string `json:"failed,omitempty"`
}

// job ist ein Auftrag. rows sind die gewählten Zeilen, frisch gelesen: Was es nicht mehr gibt, erreicht keine Aktion.
type job struct {
	op     string
	rows   []Row
	values map[string]string
	by     string
	state  *State
}

type action struct {
	table string
	// one ändert eine Zeile, die Antwort ist die Erfolgsmeldung.
	one func(ctx context.Context, j *job, r Row) (string, error)
	// ask fragt nur ab.
	ask func(ctx context.Context, j *job) (*Reply, string, error)
	// long arbeitet im Hintergrund weiter, siehe runs.go.
	long func(ctx context.Context, j *job) ([]*work, error)
	// check muss bei der Zeile stimmen: Name einer verborgenen Spalte, die 1 ist.
	check string
}

type service struct {
	key, title string
	// read gibt nil zurück, wenn es den Dienst hier nicht gibt.
	read    func(ctx context.Context) *State
	actions map[string]action
}

var services = []service{postgres, mysql, web}

func init() {
	for _, s := range services {
		parts.Area(prefix+s.key, func(ctx context.Context) (any, error) {
			if state := s.load(ctx); state != nil {
				return state, nil
			}
			return nil, nil
		})
	}
	parts.Health("roles", func(ctx context.Context) (any, error) { return present(ctx), nil })
	parts.Actions(sys.Actions{"srv.list": list, "srv.action": change})
}

// here merkt sich, welche Dienste es beim letzten Lesen gab.
var here = struct {
	sync.Mutex
	known map[string]bool
}{known: map[string]bool{}}

// present sind die Dienste auf diesem Gerät. Sie stehen schon im kurzen Zustand, damit der Reiter auch ohne Inventar stimmt.
func present(ctx context.Context) []string {
	keys := []string{}
	for _, s := range services {
		here.Lock()
		found, asked := here.known[s.key]
		here.Unlock()
		if !asked {
			found = s.load(ctx) != nil
		}
		if found {
			keys = append(keys, s.key)
		}
	}
	return keys
}

func (s service) load(ctx context.Context) *State {
	begun := time.Now()
	state := s.read(ctx)
	here.Lock()
	here.known[s.key] = state != nil
	here.Unlock()
	if state == nil {
		return nil
	}
	state.Tables["runs"] = history(s.key)
	state.finish()
	var counts []string
	for name, rows := range state.Tables {
		counts = append(counts, fmt.Sprintf("%s %d", name, len(rows)))
	}
	slices.Sort(counts)
	logs.Debug(source, "%s gelesen in %d ms: %s", s.title, time.Since(begun).Milliseconds(), strings.Join(counts, ", "))
	for name, why := range state.Errors {
		logs.Debug(source, "%s, %s fehlt: %s", s.title, name, why)
	}
	return state
}

func find(key string) *service {
	for i := range services {
		if services[i].key == key {
			return &services[i]
		}
	}
	return nil
}

func list(ctx context.Context, r sys.Request) sys.Result {
	s := find(r.Args["service"])
	if s == nil {
		return sys.Fail("Diesen Dienst kennt der Agent auf diesem Gerät nicht.")
	}
	state := s.load(ctx)
	if state == nil {
		return sys.Fail(s.title + " gibt es auf diesem Gerät nicht mehr.")
	}
	return sys.Data("", state)
}

func change(ctx context.Context, r sys.Request) sys.Result {
	s := find(r.Args["service"])
	if s == nil {
		return sys.Fail("Diesen Dienst kennt der Agent auf diesem Gerät nicht.")
	}
	do, ok := s.actions[r.Args["op"]]
	if !ok {
		return sys.Fail("Diese Aktion kennt der Agent nicht. Vielleicht ist er zu alt.")
	}
	var ids []string
	values := map[string]string{}
	if json.Unmarshal([]byte(cmp.Or(r.Args["ids"], "[]")), &ids) != nil || json.Unmarshal([]byte(cmp.Or(r.Args["values"], "{}")), &values) != nil {
		return sys.Fail("Der Auftrag ist unvollständig.")
	}
	if len(ids) == 0 || len(ids) > maxIds {
		return sys.Fail("Es ist nichts ausgewählt.")
	}
	// Ein abgebrochener Auftrag soll nichts Halbes hinterlassen.
	ctx = context.WithoutCancel(ctx)
	state := s.read(ctx)
	if state == nil {
		return sys.Fail(s.title + " gibt es auf diesem Gerät nicht mehr.")
	}
	j := &job{op: r.Args["op"], values: values, by: r.User, state: state}
	failed := map[string]string{}
	for _, id := range ids {
		switch found := state.find(do.table, id); {
		case found == nil:
			failed[id] = "Diesen Eintrag gibt es nicht mehr."
		case do.check != "" && found.number(do.check) != 1:
			failed[id] = "Das geht bei diesem Eintrag gerade nicht."
		default:
			j.rows = append(j.rows, found)
		}
	}
	if do.ask != nil {
		if len(j.rows) != 1 {
			return sys.Fail(firstReason(failed))
		}
		reply, message, err := do.ask(ctx, j)
		if err != nil {
			logs.Info(source, "%s, %s: %s", s.title, j.op, err)
			return sys.Fail(err.Error())
		}
		return sys.Data(message, reply)
	}
	message, done := "", 0
	if do.long != nil && len(j.rows) > 0 {
		all, err := do.long(ctx, j)
		if err != nil {
			return sys.Fail(err.Error())
		}
		var ok bool
		if message, ok = start(s, all, j.by); !ok {
			return sys.Fail(message)
		}
		done = len(j.rows)
	} else {
		for _, r := range j.rows {
			text, err := do.one(ctx, j, r)
			logs.Info(source, "%s, %s bei „%v“ durch %s: %s", s.title, j.op, r["title"], cmp.Or(j.by, "unbekannt"), outcome(err))
			if err != nil {
				failed[r.text("id")] = err.Error()
				continue
			}
			message = text
			done++
		}
	}
	if done == 0 {
		return sys.Fail(firstReason(failed))
	}
	if done > 1 && do.long == nil {
		message = fmt.Sprintf("%d Einträge erledigt.", done)
	}
	if len(failed) > 0 {
		message += fmt.Sprintf(" Bei %d ging es nicht: %s", len(failed), firstReason(failed))
	}
	parts.Forget(prefix + s.key)
	return sys.Data(message, Reply{State: s.load(ctx), Failed: failed})
}

func outcome(err error) string {
	if err == nil {
		return "erledigt"
	}
	return "gescheitert, " + err.Error()
}

func firstReason(failed map[string]string) string {
	reasons := []string{}
	for _, why := range failed {
		reasons = append(reasons, why)
	}
	slices.Sort(reasons)
	if len(reasons) == 0 {
		return "Es ist nichts ausgewählt."
	}
	return reasons[0]
}

// ---- Texte ----

func plural(n int64, one, many string) string {
	if n == 1 {
		return "1 " + one
	}
	return strconv.FormatInt(n, 10) + " " + many
}

// span ist eine Dauer in einfachen Worten.
func span(seconds int64) string {
	switch {
	case seconds < 60:
		return plural(max(seconds, 0), "Sekunde", "Sekunden")
	case seconds < 5400:
		return plural(seconds/60, "Minute", "Minuten")
	case seconds < 172800:
		return plural(seconds/3600, "Stunde", "Stunden")
	}
	return plural(seconds/86400, "Tag", "Tage")
}

func percent(value float64) string {
	return strings.Replace(strconv.FormatFloat(value, 'f', 1, 64), ".", ",", 1) + " %"
}

func day(text string) any {
	t, err := time.Parse("2006-01-02", text)
	if err != nil {
		return nil
	}
	return t
}
