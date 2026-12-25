//go:build unix

package autostart

import (
	"bytes"
	"context"
	"encoding/xml"
	"errors"
	"fmt"
	"math"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"time"

	"bastion-agent/unix/plist"
	"bastion-agent/unix/services"
	"bastion-agent/unix/sys"
)

// Mac: LaunchDaemons und LaunchAgents, die nicht zu macOS gehören. Anmeldeobjekte aus den Systemeinstellungen gibt macOS nur dem angemeldeten
// Benutzer preis, sie fehlen hier. Neue Aufgaben werden LaunchDaemons, bearbeiten lassen sich die, die Bastion angelegt hat.

const (
	daemonFolder = "/Library/LaunchDaemons"
	overrides    = "/private/var/db/com.apple.xpc.launchd/"
	labelPrefix  = "de.bastion-rmm.task."
	plistMark    = "<!--Angelegt mit Bastion RMM "
	absentUser   = "Lässt sich nur ändern, solange der Benutzer am Mac angemeldet ist."
)

var (
	macLabel = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9._@+ -]{0,199}$`)
	macUser  = regexp.MustCompile(`^[A-Za-z0-9_][A-Za-z0-9._-]{0,63}$`)
)

func launchctl(args ...string) func(ctx context.Context) error {
	return func(ctx context.Context) error { return run(ctx, services.Launchctl, args...) }
}

func switchTarget(target string) func(ctx context.Context, on bool) error {
	return func(ctx context.Context, on bool) error {
		if on {
			return launchctl("enable", target)(ctx)
		}
		return launchctl("disable", target)(ctx)
	}
}

func readMac(ctx context.Context) []item {
	var items []item
	loaded, off := services.Loaded(ctx), disabled("disabled.plist")
	for _, file := range plists(daemonFolder) {
		if e := plistEntry(file, "daemon", ""); e != nil {
			items = append(items, daemonItem(*e, file, loaded, off))
		}
	}
	// LaunchAgents laufen in der Sitzung eines Benutzers, geschaltet wird deshalb bei dem, der gerade am Bildschirm sitzt.
	console := strings.TrimSpace(sys.Read(ctx, toolLimit, "/usr/bin/stat", "-f", "%Su", "/dev/console"))
	uid := uidOf(ctx, console)
	for _, file := range plists("/Library/LaunchAgents") {
		if e := plistEntry(file, "agent", ""); e != nil {
			items = append(items, agentItem(*e, file, uid, uid))
		}
	}
	homes, _ := filepath.Glob("/Users/*")
	for _, home := range homes {
		files := plists(home + "/Library/LaunchAgents")
		if len(files) == 0 {
			continue
		}
		user := filepath.Base(home)
		if own := uidOf(ctx, user); own != "" {
			for _, file := range files {
				if e := plistEntry(file, "agent", user); e != nil {
					items = append(items, agentItem(*e, file, own, uid))
				}
			}
		}
	}
	return items
}

const toolLimit = 15 * time.Second

func uidOf(ctx context.Context, user string) string {
	if user == "root" || !macUser.MatchString(user) {
		return ""
	}
	text := strings.TrimSpace(sys.Read(ctx, toolLimit, "/usr/bin/id", "-u", user))
	if uid, ok := number(text); !ok || uid < 500 {
		return ""
	}
	return text
}

func daemonItem(e Entry, file string, loaded map[string]int, off map[string]bool) item {
	label := e.Name
	if value, known := off[label]; known {
		e.Enabled = !value
	}
	pid, isLoaded := loaded[label]
	e.Running = pid > 0
	if label == "de.bastion-rmm.agent" {
		e.Note = "Der Bastion-Agent selbst ist geschützt."
		return item{Entry: e}
	}
	i := item{Entry: e, plan: readMacPlan(file, label), toggle: switchTarget("system/" + label)}
	if i.Enabled {
		i.run = func(ctx context.Context) error {
			for _, command := range services.Commands("start", label, file, isLoaded) {
				if err := launchctl(command...)(ctx); err != nil {
					return err
				}
			}
			return nil
		}
	}
	i.remove = func(ctx context.Context) error {
		if isLoaded {
			if err := launchctl("bootout", "system/"+label)(ctx); err != nil {
				return err
			}
		}
		return os.Remove(file)
	}
	if i.plan != nil {
		old := *i.plan
		i.Name, i.Command = old.Name, clip(old.command(), 400)
		i.edit = func(ctx context.Context, next Plan) error {
			return editMac(ctx, file, label, old.changed(next), isLoaded, e.Enabled)
		}
	}
	return i
}

// agentItem: uid ist der Benutzer, dem der Eintrag gehört, console der, der gerade am Bildschirm sitzt.
func agentItem(e Entry, file, uid, console string) item {
	if value, known := disabled("disabled." + uid + ".plist")[e.Name]; known && uid != "" {
		e.Enabled = !value
	}
	if uid == "" || uid != console {
		e.Note = absentUser
		return item{Entry: e}
	}
	target := "gui/" + uid + "/" + e.Name
	i := item{Entry: e, toggle: switchTarget(target)}
	if e.Enabled {
		i.run = launchctl("kickstart", target)
	}
	i.remove = func(ctx context.Context) error {
		// Ob er in der Sitzung geladen ist, sagt launchctl nur dort. Ein Fehler beim Beenden heißt: nicht geladen.
		_ = launchctl("bootout", target)(ctx)
		if e.User == "" {
			return os.Remove(file)
		}
		// Dateien eines Benutzers löscht er selbst, damit eine Umleitung nicht woandershin führt.
		return run(ctx, "/usr/bin/sudo", "-n", "-u", e.User, "/bin/rm", "--", file)
	}
	return i
}

func plists(folder string) []string {
	files, _ := filepath.Glob(folder + "/*.plist")
	return files
}

func disabled(file string) map[string]bool {
	off := map[string]bool{}
	for k, v := range plist.ReadFile(overrides + file) {
		if value, ok := v.(bool); ok {
			off[k] = value
		}
	}
	return off
}

func plistEntry(file, kind, user string) *Entry {
	if isLink(file) {
		return nil
	}
	return fromPlist(file, plist.ReadFile(file), kind, user)
}

func fromPlist(file string, d plist.Dict, kind, user string) *Entry {
	label := d.Text("Label")
	if !macLabel.MatchString(label) {
		return nil
	}
	var command []string
	for _, a := range d.List("ProgramArguments") {
		if s, ok := a.(string); ok {
			command = append(command, s)
		}
	}
	if program := d.Text("Program"); program != "" {
		if len(command) == 0 {
			command = []string{""}
		}
		command[0] = program
	}
	if kind == "daemon" {
		if user = d.Text("UserName"); user == "" {
			user = "root"
		}
	}
	task, schedule := macSchedule(d, kind)
	return &Entry{Id: kind + "|" + file, Task: task, Type: kind, Name: label, Enabled: !d.On("Disabled"), Command: clip(strings.Join(command, " "), 400), User: user, Location: clip(file, 400), Schedule: schedule}
}

func macSchedule(d plist.Dict, kind string) (task bool, text string) {
	var all []string
	if seconds, _ := d["StartInterval"].(int64); seconds > 0 {
		all = append(all, "Alle "+duration(seconds))
	}
	times := d.List("StartCalendarInterval")
	if one, ok := d["StartCalendarInterval"].(plist.Dict); ok {
		times = []any{one}
	}
	for _, x := range times[:min(len(times), 4)] {
		if c, ok := x.(plist.Dict); ok {
			all = append(all, calendarText(c))
		}
	}
	task = all != nil
	switch {
	case d.On("KeepAlive"):
		all = append(all, "Läuft dauernd")
	case d.On("RunAtLoad") && kind == "daemon":
		all = append(all, "Beim Start des Geräts")
	case d.On("RunAtLoad"):
		all = append(all, "Bei der Anmeldung")
	}
	if d["WatchPaths"] != nil || d["QueueDirectories"] != nil {
		all = append(all, "Wenn sich eine Datei ändert")
	}
	if all == nil {
		return false, "Bei Bedarf"
	}
	return task, strings.TrimSpace(strings.Join(all, "; "))
}

func calendarText(c plist.Dict) string {
	get := func(key string) (int64, bool) { n, ok := c[key].(int64); return n, ok }
	month, hasMonth := get("Month")
	day, hasDay := get("Day")
	weekday, hasWeekday := get("Weekday")
	hour, hasHour := get("Hour")
	minute, hasMinute := get("Minute")
	clock := ""
	if hasHour {
		clock = fmt.Sprintf("um %02d:%02d", hour, minute)
	} else if hasMinute {
		clock = fmt.Sprintf("Minute %d", minute)
	}
	switch {
	case hasMonth && !hasDay:
		return fmt.Sprintf("Jährlich am 1.%d. %s", month, clock)
	case hasMonth:
		return fmt.Sprintf("Jährlich am %d.%d. %s", day, month, clock)
	case hasDay:
		return fmt.Sprintf("Monatlich am %d. %s", day, clock)
	case hasWeekday && weekday >= 0 && weekday <= 7:
		return "Wöchentlich: " + dayNames[weekday] + " " + clock
	case hasHour:
		return "Täglich " + clock
	}
	return "Stündlich, " + clock
}

func duration(seconds int64) string {
	const minute, hour, day = 60, 3600, 86400
	round := func(by int64) int64 { return int64(math.Round(float64(seconds) / float64(by))) }
	switch {
	case seconds < minute:
		return fmt.Sprintf("%d Sekunden", seconds)
	case seconds == minute:
		return "Minute"
	case seconds < hour || seconds%hour != 0:
		return fmt.Sprintf("%d Minuten", round(minute))
	case seconds == hour:
		return "Stunde"
	case seconds == day:
		return "24 Stunden"
	case seconds < day || seconds%day != 0:
		return fmt.Sprintf("%d Stunden", seconds/hour)
	}
	return fmt.Sprintf("%d Tage", seconds/day)
}

// ---- Eigene Aufgaben ----

// plistText schreibt die Datei Zeichen für Zeichen wie der .NET-Agent, daran erkennen beide ihre Aufgaben wieder.
func plistText(p Plan, label string) (string, error) {
	var b strings.Builder
	line := func(depth int, tag, text string) {
		b.WriteString(strings.Repeat("  ", depth) + "<" + tag + ">" + escape(text) + "</" + tag + ">\n")
	}
	raw := func(depth int, text string) { b.WriteString(strings.Repeat("  ", depth) + text + "\n") }
	fmt.Fprintf(&b, "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n%s%s -->\n", plistMark, p.encode())
	raw(0, `<plist version="1.0">`)
	raw(1, "<dict>")
	line(2, "key", "Label")
	line(2, "string", label)
	line(2, "key", "ProgramArguments")
	raw(2, "<array>")
	for _, s := range []string{"/bin/sh", "-c", p.command()} {
		line(3, "string", s)
	}
	raw(2, "</array>")
	if p.User != asSystem {
		line(2, "key", "UserName")
		line(2, "string", p.User)
	}
	hour, minute := p.clock()
	at := func(depth int, key string, value int) {
		raw(depth, "<dict>")
		for _, x := range []struct {
			key   string
			value int
		}{{"Hour", hour}, {"Minute", minute}, {key, value}} {
			if x.key != "" {
				line(depth+1, "key", x.key)
				line(depth+1, "integer", fmt.Sprint(x.value))
			}
		}
		raw(depth, "</dict>")
	}
	days := func(key string, list []int) {
		line(2, "key", "StartCalendarInterval")
		raw(2, "<array>")
		for _, d := range list {
			at(3, key, d)
		}
		raw(2, "</array>")
	}
	switch p.Kind {
	case boot:
		line(2, "key", "RunAtLoad")
		raw(2, "<true />")
	case interval:
		line(2, "key", "StartInterval")
		line(2, "integer", fmt.Sprint(p.Minutes*60))
	case daily:
		line(2, "key", "StartCalendarInterval")
		at(2, "", 0)
	case weekly:
		days("Weekday", p.Weekdays)
	case monthly:
		days("Day", p.Days)
	default:
		return "", errors.New("Diesen Zeitplan gibt es auf dem Mac nicht.")
	}
	raw(1, "</dict>")
	raw(0, "</plist>")
	return b.String(), nil
}

// escape ersetzt nur, was in einem Text zwingend ist.
func escape(s string) string {
	var b bytes.Buffer
	_ = xml.EscapeText(&b, []byte(s))
	return strings.NewReplacer("&#34;", `"`, "&#39;", "'").Replace(b.String())
}

func readMacPlan(file, label string) *Plan {
	if !strings.HasPrefix(label, labelPrefix) || file != daemonFolder+"/"+label+".plist" {
		return nil
	}
	return decode(fileText(file), plistMark, func(p Plan) string { s, _ := plistText(p, label); return s })
}

func checkMacUser(ctx context.Context, user string) error {
	if user != asSystem && uidOf(ctx, user) == "" {
		return gone(user)
	}
	return nil
}

func createMac(ctx context.Context, p Plan) error {
	if err := checkMacUser(ctx, p.User); err != nil {
		return err
	}
	label := labelPrefix + slug(p.Name)
	file := daemonFolder + "/" + label + ".plist"
	if sys.Exists(file) {
		return exists(p.Name)
	}
	text, err := plistText(p, label)
	if err != nil {
		return err
	}
	if err = replacePlist(file, text); err == nil {
		if err = launchctl("enable", "system/"+label)(ctx); err == nil {
			err = launchctl("bootstrap", "system", file)(ctx)
		}
	}
	if err != nil {
		_ = os.Remove(file)
	}
	return err
}

func editMac(ctx context.Context, file, label string, next Plan, loaded, on bool) error {
	if err := checkMacUser(ctx, next.User); err != nil {
		return err
	}
	text, err := plistText(next, label)
	if err != nil {
		return err
	}
	if loaded {
		if err := launchctl("bootout", "system/"+label)(ctx); err != nil {
			return err
		}
	}
	if err := replacePlist(file, text); err != nil || !on {
		return err
	}
	return launchctl("bootstrap", "system", file)(ctx)
}

// replacePlist: launchd lehnt Dateien ab, die andere ändern dürfen.
func replacePlist(file, text string) error {
	next := file + ".bastion"
	if err := os.WriteFile(next, []byte(text), 0o644); err != nil {
		return err
	}
	return errors.Join(os.Chmod(next, 0o644), os.Rename(next, file))
}
