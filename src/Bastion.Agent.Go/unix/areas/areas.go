//go:build unix

// Package areas liest die Bereiche des Reiters „System“ aus und führt dort Änderungen aus. Jeder Bereich steht für sich: Fehlt einer oder
// dauert er zu lange, kommen die übrigen trotzdem. Kennwörter, private Schlüssel und Inhalte von Dateien gehören nicht dazu.
package areas

import (
	"cmp"
	"context"
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"time"

	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

const (
	// So viele Zeilen hat ein Bereich höchstens, mit fester Form und mit freien Spalten.
	maxFixed, maxRows = 500, 5000
	toolLimit         = 20 * time.Second
)

// Row ist eine Zeile eines Bereichs mit freien Spalten: Text, Zahl oder Millisekunden seit 1970. Leeres fehlt.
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
	case *string:
		return r.put(key, sys.Val(v))
	case []string:
		return r.put(key, strings.Join(v, "\n"))
	case time.Time:
		if v.Year() <= 1980 || v.Year() >= 9000 {
			return r
		}
		value = v.UnixMilli()
	case *time.Time:
		return r.put(key, sys.Val(v))
	case *int64:
		if v == nil {
			return r
		}
		value = *v
	}
	r[key] = value
	return r
}

func (r Row) text(key string) string { s, _ := r[key].(string); return s }
func (r Row) number(key string) int64 {
	n, _ := r[key].(int64)
	return n
}

func byText(keys ...string) func(a, b Row) int {
	return func(a, b Row) int {
		for _, k := range keys {
			if c := cmp.Compare(strings.ToLower(a.text(k)), strings.ToLower(b.text(k))); c != 0 {
				return c
			}
		}
		return 0
	}
}

// reader liest einen Bereich. nil = gibt es auf diesem Gerät nicht, eine leere Liste = nachgesehen, nichts da.
type reader func(ctx context.Context) (any, error)

type area struct {
	hours int
	read  reader
}

// rows passt einen Bereich mit freien Spalten an.
func rows(read func(ctx context.Context) []Row) reader {
	return func(ctx context.Context) (any, error) {
		list := read(ctx)
		if list == nil {
			return nil, nil
		}
		return list[:min(len(list), maxRows)], nil
	}
}

// fixed passt einen Bereich mit fester Form an.
func fixed[T any](read func(ctx context.Context) []T) reader {
	return func(ctx context.Context) (any, error) {
		list := read(ctx)
		if list == nil {
			return nil, nil
		}
		return list[:min(len(list), maxFixed)], nil
	}
}

// known sind die Bereiche und wie viele Stunden ein Stand gilt, 0 = bei jedem Inventar neu.
var known = map[string]area{
	"sys.security": {0, fixed(security)}, "sys.shares": {0, fixed(shares)}, "sys.printers": {0, fixed(printers)},
	avArea: {0, antivirus}, "sys.certs": {1, fixed(certificates)}, "sys.events": {1, fixed(events)},
	"sys.extensions": {6, rows(extensions)}, "sys.remotetools": {0, rows(remoteTools)}, "sys.containers": {0, containers}, "sys.runtimes": {6, rows(runtimes)},
	"sys.attached": {0, rows(attached)}, "sys.memory": {24, rows(memory)}, "sys.power": {1, rows(power)}, "sys.battery": {12, rows(battery)}, "sys.time": {6, rows(clock)},
	"sys.cron": {1, rows(crons)}, "sys.sshkeys": {1, rows(sshKeys)}, "sys.profiles": {24, profiles}, "sys.drives": {0, rows(drives)}, "sys.wifi": {6, rows(wifi)}, "sys.vpn": {6, rows(vpn)},
}

func init() {
	addBackups()
	// Auf NAS und OpenWrt verwaltet das System das alles selbst, und Ordner zu zählen hielte dort die Festplatten wach.
	if sys.Appliance() {
		if !sys.HomeAssistant() {
			applianceBackups()
		}
		return
	}
	if sys.Mac {
		known["sys.drivers"] = area{12, fixed(macDrivers)}
		known["sys.usage"] = area{12, rows(macUsage)}
		known["sys.macsecurity"] = area{1, rows(macSecurity)}
		known["sys.macprofiles"] = area{6, rows(macProfiles)}
	} else {
		known["sys.mobile"] = area{12, rows(mobile)}
	}
	for kind, a := range known {
		if a.hours > 0 {
			parts.SlowArea(kind, a.hours, parts.Collect(a.read))
		} else {
			parts.Area(kind, parts.Collect(a.read))
		}
	}
	parts.Actions(sys.Actions{"sys.action": change})
}

// ---- Ändern ----

type changer func(ctx context.Context, op string, data []byte, by string) sys.Result

var changers = map[string]changer{"sys.shares": changeShare, "sys.printers": changePrinter, "sys.power": changePower, "sys.profiles": changeProfile, "sys.cron": changeCron, avArea: changeAntivirus}

var errOrder = errors.New("Der Auftrag ist unvollständig.")

// decode liest die Angaben eines Auftrags.
func decode[T any](data []byte) (T, error) {
	var v T
	if json.Unmarshal(data, &v) != nil {
		return v, errOrder
	}
	return v, nil
}

// change beantwortet sys.action. Eine Abfrage antwortet mit ihrer eigenen Ausgabe. Nach einer Änderung kommt der neue Stand des Bereichs gleich
// mit, damit ihn der Server speichert.
func change(ctx context.Context, r sys.Request) sys.Result {
	kind, data := r.Args["area"], cmp.Or(r.Args["data"], "{}")
	run := changers[kind]
	if run == nil {
		return sys.Fail("Diesen Bereich kennt der Agent nicht.")
	}
	// Ein abgebrochener Auftrag soll nichts Halbes hinterlassen.
	ctx = context.WithoutCancel(ctx)
	got := run(ctx, r.Args["op"], []byte(data), r.User)
	if !got.Ok || got.Output != nil {
		return got
	}
	parts.Forget(kind)
	inner, gap := sys.Watch(ctx)
	if v, err := known[kind].read(inner); err == nil && v != nil && !gap() {
		got.Output = sys.Ptr(sys.JSON(map[string]any{kind: v}))
	}
	return got
}

// ---- Dateien und Programme ----

// tool ist die Ausgabe eines Programms, leer, wenn es das nicht gibt oder es nichts sagt.
func tool(ctx context.Context, file string, args ...string) string {
	if !sys.Exists(file) {
		return ""
	}
	code, out := sys.Stdout(ctx, toolLimit, file, args...)
	if sys.Killed(code) {
		sys.Note(ctx)
		if code < 0 {
			return ""
		}
	}
	return out
}

func value(path ...string) string { return strings.TrimSpace(sys.File(filepath.Join(path...))) }

// inside sind die ganzen Pfade in einem Ordner, die dem Muster entsprechen; dirs nur Ordner, sonst nur Dateien. Verknüpfungen zählen als ihr Ziel.
func inside(folder, pattern string, dirs bool) []string {
	entries, err := os.ReadDir(folder)
	if err != nil {
		return nil
	}
	var list []string
	for _, e := range entries {
		if ok, _ := filepath.Match(pattern, e.Name()); !ok {
			continue
		}
		if path := filepath.Join(folder, e.Name()); sys.IsDir(path) == dirs {
			list = append(list, path)
		}
	}
	return list
}

func folders(folder string) []string { return inside(folder, "*", true) }

func isLink(path string) bool {
	info, err := os.Lstat(path)
	return err == nil && info.Mode()&os.ModeSymlink != 0
}

func jsonFile(path string) sys.Node {
	n, _ := sys.Parse(sys.File(path))
	return n
}

func distinct[T any, K comparable](list []T, key func(T) K) []T {
	seen := map[K]bool{}
	return slices.DeleteFunc(list, func(x T) bool {
		k := key(x)
		if seen[k] {
			return true
		}
		seen[k] = true
		return false
	})
}

// ---- Benutzer ----

type person struct{ name, home string }

// people sind alle Menschen mit einem Ordner auf dem Gerät.
func people() []person {
	if !sys.Mac {
		return parsePeople(sys.File("/etc/passwd"))
	}
	var list []person
	for _, d := range folders("/Users") {
		if name := filepath.Base(d); name != "Shared" && name != "Guest" && name[0] != '.' {
			list = append(list, person{name, d})
		}
	}
	return append(list, person{"root", "/var/root"})
}

// parsePeople nimmt root und normale Benutzer mit Anmeldung.
func parsePeople(passwd string) []person {
	var list []person
	for _, line := range sys.Lines(passwd) {
		p := strings.Split(line, ":")
		if len(p) < 7 || strings.HasSuffix(p[6], "/nologin") || strings.HasSuffix(p[6], "/false") {
			continue
		}
		if id, ok := sys.Int(p[2]); ok && (id == 0 || id >= 1000 && id < 60000) {
			list = append(list, person{p[0], p[5]})
		}
	}
	return distinct(list, func(p person) string { return p.name })
}
