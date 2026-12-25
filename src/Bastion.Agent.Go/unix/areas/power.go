//go:build unix

package areas

import (
	"cmp"
	"context"
	"errors"
	"fmt"
	"maps"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"

	"bastion-agent/unix/sys"
)

// Energieeinstellungen. Linux: Tasten und Deckel über eine eigene Datei für logind, der Plan über power-profiles-daemon, Zeiten für den
// Bildschirm verwaltet dort jede Oberfläche selbst. macOS: pmset, es zählt in Minuten, Tasten und Deckel lassen sich nicht einstellen.

// powerOrder ist PowerOrder. Was nicht dabei ist, bleibt, wie es ist.
type powerOrder struct {
	Plan   *string
	Reset  bool
	Values map[string]int
}

type powerSetting struct {
	key, title, kind string // time, action oder switch
	split            bool   // für Netzbetrieb (_ac) und Akku (_dc) getrennt
}

var (
	powerSettings = []powerSetting{
		{"screen", "Bildschirm ausschalten", "time", true}, {"sleep", "Energie sparen", "time", true}, {"hibernate", "Ruhezustand", "time", true},
		{"button", "Netzschalter", "action", true}, {"sleepbutton", "Energiespartaste", "action", true}, {"lid", "Zuklappen", "action", true},
		{"hibernation", "Ruhezustand möglich", "switch", false}, {"fast", "Schnellstart", "switch", false},
		{"menusleep", "„Energie sparen“ im Energiemenü", "switch", false}, {"menuhibernate", "„Ruhezustand“ im Energiemenü", "switch", false}, {"menulock", "„Sperren“ im Profilmenü", "switch", false},
	}
	// Name in Bastion, Titel, Profil unter Linux.
	powerPlans  = [][3]string{{"balanced", "Ausbalanciert", "balanced"}, {"high", "Höchstleistung", "performance"}, {"saver", "Energiesparmodus", "power-saver"}, {"ultimate", "Ultimative Leistung", ""}}
	powerAction = map[string]int{"ignore": 0, "suspend": 1, "hibernate": 2, "poweroff": 3, "lock": 5}
	actionText  = []string{"Nichts unternehmen", "Energie sparen", "Ruhezustand", "Herunterfahren", "Bildschirm ausschalten", "Sperren"}
	planName    = regexp.MustCompile(`^[A-Za-z0-9_-]{1,64}$`)
)

// findPower zerlegt den Schlüssel eines Werts, nil = kennt Bastion nicht.
func findPower(key string) *powerSetting {
	name := strings.TrimSuffix(strings.TrimSuffix(key, "_dc"), "_ac")
	if i := slices.IndexFunc(powerSettings, func(s powerSetting) bool { return s.key == name && s.split == (name != key) }); i >= 0 {
		return &powerSettings[i]
	}
	return nil
}

func (s powerSetting) format(value int) string {
	switch s.kind {
	case "time":
		if value <= 0 {
			return "Nie"
		}
		var p []string
		for _, u := range []struct {
			n    int
			unit string
		}{{value / 3600, "Std."}, {value % 3600 / 60, "Min."}, {value % 60, "Sek."}} {
			if u.n > 0 {
				p = append(p, strconv.Itoa(u.n)+" "+u.unit)
			}
		}
		return strings.Join(p, " ")
	case "action":
		if value < 0 || value >= len(actionText) {
			return "Unbekannt"
		}
		return actionText[value]
	}
	return map[bool]string{true: "Ein", false: "Aus"}[value != 0]
}

// text ist ein Wert für die Tabelle: „10 Min.“ oder, wenn er sich unterscheidet, „Netz: 30 Min., Akku: 5 Min.“
func (s powerSetting) text(values map[string]int) string {
	ac, hasAc := values[s.key+"_ac"]
	dc, hasDc := values[s.key+"_dc"]
	switch {
	case hasAc && hasDc && ac != dc:
		return "Netz: " + s.format(ac) + ", Akku: " + s.format(dc)
	case hasAc:
		return s.format(ac)
	case hasDc:
		return s.format(dc)
	}
	return ""
}

func (o powerOrder) problem() string {
	if o.Plan != nil && !planName.MatchString(*o.Plan) {
		return "Diesen Energiesparplan kennt Bastion nicht."
	}
	if o.Plan == nil && !o.Reset && len(o.Values) == 0 {
		return "Es gibt nichts zu ändern."
	}
	for _, key := range slices.Sorted(maps.Keys(o.Values)) {
		s, value := findPower(key), o.Values[key]
		if s == nil {
			return "Diese Einstellung kennt Bastion nicht."
		}
		if value < 0 || value > map[string]int{"time": 24 * 3600, "action": 5, "switch": 1}[s.kind] {
			return s.title + ": Der Wert ist nicht erlaubt."
		}
		if s.key == "lid" && value == 4 {
			return "Zuklappen: Der Bildschirm ist dann ohnehin aus."
		}
	}
	return ""
}

func powerNames(keys []string) string {
	var list []string
	for _, k := range keys {
		name := "Energiesparplan"
		if s := findPower(k); s != nil {
			name = s.title
		}
		if !slices.Contains(list, name) {
			list = append(list, name)
		}
	}
	return strings.Join(list, ", ")
}

// powerState ist der Stand. values enthält nur, was es auf dem Gerät gibt.
type powerState struct {
	plan, title, note string
	plans             []string
	values            map[string]int
	battery           bool
}

func power(ctx context.Context) []Row {
	s := readPower(ctx)
	if s == nil {
		return nil
	}
	return []Row{s.row()}
}

func planTitle(profile string) string {
	for _, p := range powerPlans {
		if p[2] == profile {
			return p[1]
		}
	}
	return profile
}

func (s powerState) row() Row {
	r := row("title", s.title, "note", s.note, "plan", s.plan)
	for _, p := range powerSettings {
		if p.split {
			r.put(p.key, p.text(s.values))
		}
	}
	var plans []string
	for _, p := range s.plans {
		plans = append(plans, p+"|"+planTitle(p))
	}
	r.put("plans", plans).put("battery", map[bool]int{true: 1, false: 0}[s.battery]).put("reset", 0)
	for key, v := range s.values {
		r.put(key, v)
	}
	return r
}

func readPower(ctx context.Context) *powerState {
	if sys.Mac {
		text := tool(ctx, pmset, "-g", "custom")
		if text == "" {
			return nil
		}
		return &powerState{title: "macOS", values: parsePmset(text), battery: strings.Contains(text, "Battery Power")}
	}
	logind := sys.First("/usr/lib/systemd/systemd-logind", "/lib/systemd/systemd-logind") != ""
	plans, active := parsePlans(tool(ctx, profilesTool, "list"))
	if !logind && len(plans) == 0 {
		return nil
	}
	s := &powerState{plan: active, title: "Vom System verwaltet", plans: plans, values: map[string]int{}, battery: hasBattery(),
		note: "Zeiten für Bildschirm und Energiesparmodus verwaltet unter Linux die Oberfläche jedes Benutzers selbst. Auch die Tasten kann sie an sich ziehen, solange jemand angemeldet ist."}
	if active != "" {
		s.title = planTitle(active)
	}
	if logind {
		lid := len(folders("/proc/acpi/button/lid")) > 0
		s.values = logindValues(logindConfig(logindFiles()...), s.battery, lid)
	}
	return s
}

func hasBattery() bool { return len(inside("/sys/class/power_supply", "BAT*", true)) > 0 }

func changePower(ctx context.Context, op string, data []byte, _ string) sys.Result {
	if op != "save" {
		return sys.Fail("Diese Aktion kennt der Agent nicht.")
	}
	o, err := decode[powerOrder](data)
	if err != nil {
		return sys.Fail(err.Error())
	}
	if problem := o.problem(); problem != "" {
		return sys.Fail(problem)
	}
	s := readPower(ctx)
	if s == nil {
		return sys.Fail("Dieses Gerät hat keine Energieeinstellungen, die sich ändern lassen.")
	}
	if o.Reset {
		return sys.Fail("Zurücksetzen geht nur unter Windows.")
	}
	var missing []string
	values, plan := map[string]int{}, sys.Val(o.Plan)
	if plan != "" && s.plan == "" {
		missing, plan = append(missing, "plan"), ""
	}
	for _, key := range slices.Sorted(maps.Keys(o.Values)) {
		// „Bildschirm ausschalten“ als Wirkung einer Taste kennt nur Windows.
		if _, there := s.values[key]; !there || findPower(key).kind == "action" && o.Values[key] == 4 {
			missing = append(missing, key)
		} else {
			values[key] = o.Values[key]
		}
	}
	if plan == "" && len(values) == 0 {
		return sys.Fail("Auf diesem Gerät gibt es davon nichts: " + powerNames(missing) + ".")
	}
	write := writeLinuxPower
	if sys.Mac {
		write = writeMacPower
	}
	if err := write(ctx, plan, s.plans, values); err != nil {
		return sys.Fail(err.Error())
	}
	if len(missing) > 0 {
		return sys.Ok("Gespeichert. Auf diesem Gerät nicht möglich: " + powerNames(missing) + ".")
	}
	return sys.Ok("Energieeinstellungen gespeichert.")
}

// call führt ein Programm aus und macht aus seinem Fehler einen lesbaren.
func call(ctx context.Context, file string, args ...string) error {
	code, _, problem := sys.Command{File: file, Args: args, Timeout: toolLimit}.Split(ctx)
	if code != 0 {
		return errors.New(filepath.Base(file) + ": " + cmp.Or(strings.TrimSpace(problem), fmt.Sprintf("Fehler %d", code)))
	}
	return nil
}

// ---- macOS ----

const pmset = "/usr/bin/pmset"

var pmsetLine = regexp.MustCompile(`^\s+(sleep|displaysleep)\s+(\d+)`)

func parsePmset(text string) map[string]int {
	values, side := map[string]int{}, "_ac"
	for _, line := range strings.Split(text, "\n") {
		if strings.HasPrefix(line, "Battery") {
			side = "_dc"
		} else if strings.HasPrefix(line, "AC") {
			side = "_ac"
		} else if m := pmsetLine.FindStringSubmatch(line); m != nil {
			if minutes, err := strconv.Atoi(m[2]); err == nil {
				values[map[string]string{"sleep": "sleep", "displaysleep": "screen"}[m[1]]+side] = minutes * 60
			}
		}
	}
	return values
}

func writeMacPower(ctx context.Context, _ string, _ []string, values map[string]int) error {
	for _, side := range [][2]string{{"_ac", "-c"}, {"_dc", "-b"}} {
		args := []string{side[1]}
		for _, name := range [][2]string{{"screen", "displaysleep"}, {"sleep", "sleep"}} {
			if seconds, ok := values[name[0]+side[0]]; ok {
				args = append(args, name[1], strconv.Itoa((seconds+59)/60))
			}
		}
		if len(args) > 1 {
			if err := call(ctx, pmset, args...); err != nil {
				return err
			}
		}
	}
	return nil
}

// ---- Linux ----

const profilesTool, logindOwn = "/usr/bin/powerprofilesctl", "/etc/systemd/logind.conf.d/90-bastion.conf"

var profileHead = regexp.MustCompile(`(?m)^\s*(\*?)\s*([a-z][a-z-]+):\s*$`)

// parsePlans: „* balanced:“ ist das gewählte Profil.
func parsePlans(text string) (all []string, active string) {
	for _, m := range profileHead.FindAllStringSubmatch(text, -1) {
		if all = append(all, m[2]); m[1] == "*" && active == "" {
			active = m[2]
		}
	}
	return all, active
}

// logindFiles liest in der Reihenfolge von systemd: erst die Hauptdatei, dann alle Ergänzungen nach Namen. Die spätere gewinnt.
func logindFiles() []string {
	drops := map[string]string{}
	for _, folder := range []string{"/usr/lib/systemd/logind.conf.d", "/usr/local/lib/systemd/logind.conf.d", "/run/systemd/logind.conf.d", "/etc/systemd/logind.conf.d"} {
		for _, file := range inside(folder, "*.conf", false) {
			drops[filepath.Base(file)] = file
		}
	}
	texts := []string{sys.File(sys.First("/etc/systemd/logind.conf", "/run/systemd/logind.conf", "/usr/lib/systemd/logind.conf"))}
	for _, name := range slices.Sorted(maps.Keys(drops)) {
		texts = append(texts, sys.File(drops[name]))
	}
	return texts
}

func logindConfig(texts ...string) map[string]string {
	all := map[string]string{}
	for _, text := range texts {
		for _, line := range sys.Lines(text) {
			line = strings.TrimSpace(line)
			key, v, ok := strings.Cut(line, "=")
			if !ok || line[0] == '#' || line[0] == ';' {
				continue
			}
			if key, v = strings.TrimSpace(key), strings.TrimSpace(v); v == "" {
				delete(all, key)
			} else {
				all[key] = v
			}
		}
	}
	return all
}

func logindValues(config map[string]string, battery, lid bool) map[string]int {
	values := map[string]int{}
	add := func(key, text string) {
		if v, ok := powerAction[strings.ToLower(text)]; ok {
			values[key] = v
		}
	}
	add("button_ac", cmp.Or(config["HandlePowerKey"], "poweroff"))
	add("sleepbutton_ac", cmp.Or(config["HandleSuspendKey"], "suspend"))
	if lid {
		closed := cmp.Or(config["HandleLidSwitch"], "suspend")
		if battery {
			add("lid_dc", closed)
			add("lid_ac", cmp.Or(config["HandleLidSwitchExternalPower"], closed))
		} else {
			add("lid_ac", closed)
		}
	}
	return values
}

func writeLinuxPower(ctx context.Context, plan string, plans []string, values map[string]int) error {
	if plan != "" {
		for _, p := range powerPlans {
			if p[0] == plan {
				plan = p[2]
			}
		}
		if !slices.Contains(plans, plan) {
			return errors.New("Diesen Energiesparplan gibt es auf dem Gerät nicht.")
		}
		if err := call(ctx, profilesTool, "set", plan); err != nil {
			return err
		}
	}
	if len(values) == 0 {
		return nil
	}
	config := logindConfig(sys.File(logindOwn))
	for key, v := range values {
		name := map[string]string{"button_ac": "HandlePowerKey", "sleepbutton_ac": "HandleSuspendKey", "lid_ac": "HandleLidSwitch", "lid_dc": "HandleLidSwitch"}[key]
		if key == "lid_ac" && hasBattery() {
			name = "HandleLidSwitchExternalPower"
		}
		for text, action := range powerAction {
			if action == v {
				config[name] = text
			}
		}
	}
	if err := os.MkdirAll(filepath.Dir(logindOwn), 0o755); err != nil {
		return err
	}
	if err := writeLike(logindOwn+".neu", logindOwn, composeLogind(config), 0o644); err != nil {
		return err
	}
	if err := os.Rename(logindOwn+".neu", logindOwn); err != nil {
		return err
	}
	// logind liest seine Einstellungen dabei neu ein, angemeldete Benutzer merken davon nichts. Ein Neustart des Dienstes würde sie trennen.
	if sys.IsDir("/run/systemd/system") {
		return call(ctx, "/usr/bin/systemctl", "kill", "-s", "HUP", "systemd-logind")
	}
	return nil
}

func composeLogind(values map[string]string) string {
	text := "# Angelegt von Bastion. Änderungen in Bastion überschreiben diese Datei.\n[Login]\n"
	for _, key := range slices.Sorted(maps.Keys(values)) {
		text += key + "=" + values[key] + "\n"
	}
	return text
}
