//go:build unix

// Package sessions beobachtet, wer am Gerät angemeldet ist, und ob gesperrt oder getrennt. Der Server erfährt jede Änderung sofort,
// gespeichert wird hier nichts. Dazu kommt, woran ein Mac erkennt, dass er gerade herunterfährt.
package sessions

import (
	"cmp"
	"context"
	"reflect"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/plist"
	"bastion-agent/unix/sys"
)

type (
	// Session ist ein angemeldeter Benutzer (DeviceSessionDto). Since ist leer, wenn es schon vor dem Start des Agents so war.
	Session struct {
		User  string     `json:"user"`
		State string     `json:"state"`
		Since *time.Time `json:"since"`
	}
	// Sessions sagt, wer gerade da ist, oder seit wann niemand (DeviceSessionsDto).
	Sessions struct {
		Users      []Session  `json:"users"`
		EmptySince *time.Time `json:"emptySince"`
	}
)

const (
	active       = "active"
	locked       = "locked"
	disconnected = "disconnected"

	maxSessions = 100
	every       = 10 * time.Second
	readLimit   = 5 * time.Second
)

var (
	// BootTime setzt das Hauptpaket.
	BootTime = func() time.Time { return time.Time{} }

	watch struct {
		sync.Mutex
		current *Sessions
		host    feature.Host
	}
)

func init() {
	feature.OnStart(func(ctx context.Context, _ feature.Host) {
		go func() {
			tick := time.NewTicker(every)
			defer tick.Stop()
			for {
				if found, ok := read(ctx); ok {
					seen(found, BootTime(), time.Now())
				}
				select {
				case <-ctx.Done():
					return
				case <-tick.C:
				}
			}
		}()
	})
	// Nach jedem Verbinden zuerst der ganze Stand.
	feature.OnConnected(func(_ context.Context, h feature.Host) {
		watch.Lock()
		watch.host = h
		now := watch.current
		watch.Unlock()
		if now != nil {
			send(h, *now)
		}
	})
}

func seen(found []Session, boot, now time.Time) {
	watch.Lock()
	fresh := next(watch.current, found, now, boot)
	if watch.current != nil && reflect.DeepEqual(*watch.current, fresh) {
		watch.Unlock()
		return
	}
	watch.current = &fresh
	host := watch.host
	watch.Unlock()
	if host != nil && host.Connected() {
		send(host, fresh)
	}
}

func send(h feature.Host, now Sessions) {
	if err := h.Send("ReportSessions", now); err != nil {
		logs.Debug("Sitzungen", "Angemeldete Benutzer nicht gemeldet: %v", err) // kommt mit der nächsten Verbindung
	}
}

func order(state string) int {
	if at := slices.Index([]string{active, locked, disconnected}, state); at >= 0 {
		return at
	}
	return 9
}

// next ist der neue Stand. Was gleich geblieben ist, behält seinen Zeitpunkt, was sich geändert hat, zählt ab jetzt.
func next(before *Sessions, found []Session, now, boot time.Time) Sessions {
	// Ist jemand mehrfach angemeldet, zählt die Sitzung, in der er am ehesten arbeitet.
	best := map[string]Session{}
	for _, s := range found {
		key := strings.ToLower(s.User)
		if have, ok := best[key]; !ok || order(s.State) < order(have.State) {
			best[key] = s
		}
	}
	users := []Session{}
	for key, s := range best {
		var old *Session
		if before != nil {
			if at := slices.IndexFunc(before.Users, func(o Session) bool { return strings.ToLower(o.User) == key }); at >= 0 {
				old = &before.Users[at]
			}
		}
		switch {
		case old != nil && old.State == s.State:
			s.Since = old.Since
		case s.Since == nil && before != nil:
			s.Since = &now
		}
		users = append(users, s)
	}
	slices.SortFunc(users, func(a, b Session) int {
		return cmp.Or(cmp.Compare(order(a.State), order(b.State)), cmp.Compare(strings.ToLower(a.User), strings.ToLower(b.User)))
	})
	if len(users) > 0 {
		return Sessions{Users: users[:min(len(users), maxSessions)]}
	}
	switch {
	case before == nil && !boot.IsZero() && now.Sub(boot) < 3*time.Minute:
		// Kurz nach dem Einschalten war sicher noch niemand da, sonst weiß es der Agent bei seinem Start nicht.
		return Sessions{Users: users, EmptySince: &boot}
	case before == nil:
		return Sessions{Users: users}
	case len(before.Users) == 0:
		return Sessions{Users: users, EmptySince: before.EmptySince}
	}
	return Sessions{Users: users, EmptySince: &now}
}

// ---- Lesen ----

// read liest die Sitzungen; false, wenn es sich hier nicht feststellen lässt.
func read(ctx context.Context) ([]Session, bool) {
	if sys.Mac {
		out, ok := run(ctx, "/usr/sbin/ioreg", "-n", "Root", "-d1", "-a")
		if !ok || out == "" {
			return nil, false
		}
		return parseMac(out), true
	}
	if list, ok := run(ctx, "loginctl", "list-sessions", "--no-legend"); ok {
		args := []string{"show-session"}
		for _, line := range sys.Lines(list) {
			if fields := strings.Fields(line); len(fields) > 0 && len(args) <= maxSessions {
				args = append(args, fields[0])
			}
		}
		if len(args) == 1 {
			return nil, true
		}
		out, _ := run(ctx, "loginctl", append(args, "-p", "Name", "-p", "Class", "-p", "State", "-p", "Active", "-p", "Seat", "-p", "LockedHint")...)
		return parseLogind(out), true
	}
	if out, ok := run(ctx, "who"); ok {
		return parseWho(out), true
	}
	return nil, false
}

func run(ctx context.Context, file string, args ...string) (string, bool) {
	if !sys.Which(file) {
		return "", false
	}
	code, out := sys.Command{File: file, Args: args, Timeout: readLimit, StdoutOnly: true, Quiet: true}.Run(ctx)
	return out, code == 0
}

// parseLogind liest je Sitzung einen Absatz „Name=…“. Ohne eigenen Bildschirm (SSH) ist eine Sitzung immer aktiv.
func parseLogind(output string) []Session {
	list := []Session{}
	for _, block := range strings.Split(strings.ReplaceAll(output, "\r", ""), "\n\n") {
		p := map[string]string{}
		for _, line := range strings.Split(block, "\n") {
			if key, value, ok := strings.Cut(line, "="); ok {
				if _, twice := p[key]; !twice {
					p[key] = strings.TrimSpace(value)
				}
			}
		}
		if !slices.Contains([]string{"user", "user-early", "user-light"}, p["Class"]) || p["State"] == "closing" || p["Name"] == "" {
			continue
		}
		state := active
		if p["LockedHint"] == "yes" {
			state = locked
		} else if p["Seat"] != "" && p["Active"] == "no" {
			state = disconnected
		}
		list = append(list, Session{User: p["Name"], State: state})
	}
	return list
}

func parseWho(output string) []Session {
	list := []Session{}
	for _, line := range strings.Split(output, "\n") {
		if name, _, _ := strings.Cut(line, " "); strings.TrimSpace(name) != "" {
			list = append(list, Session{User: strings.TrimSpace(name), State: active})
		}
	}
	return list
}

// parseMac liest IOConsoleUsers aus ioreg: alle am Bildschirm angemeldeten Benutzer, auch die beim schnellen Benutzerwechsel im Hintergrund.
func parseMac(text string) []Session {
	list := []Session{}
	root, _ := plist.Parse([]byte(text)).(plist.Dict)
	for _, item := range root.List("IOConsoleUsers") {
		u, _ := item.(plist.Dict)
		name := u.Text("kCGSSessionUserNameKey")
		if uid, _ := u.Int("kCGSSessionUserIDKey"); name == "" || uid < 500 {
			continue
		}
		if done, known := u.Bool("kCGSessionLoginDoneKey"); known && !done {
			continue
		}
		state := active
		if console, known := u.Bool("kCGSSessionOnConsoleKey"); known && !console {
			state = disconnected
		} else if u.On("CGSSessionScreenIsLocked") {
			state = locked
		}
		list = append(list, Session{User: name, State: state})
	}
	return list
}
