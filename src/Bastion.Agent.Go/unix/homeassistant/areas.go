//go:build unix

// Package homeassistant ist, was die App unter Home Assistant OS zusätzlich zum übrigen Agent kann: Überblick, Apps, Sicherungen und Meldungen
// des Supervisors ansehen, eine Sicherung anstoßen und Protokolle lesen.
package homeassistant

import (
	"cmp"
	"context"
	"slices"
	"strings"
	"time"

	"bastion-agent/feature"
	"bastion-agent/unix/ha"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

func init() {
	if !sys.HomeAssistant() {
		return
	}
	parts.Area("ha.system", func(context.Context) (any, error) { return overview() })
	parts.Area("ha.apps", func(context.Context) (any, error) { return apps() })
	parts.Area("ha.backups", func(context.Context) (any, error) { return backups() })
	parts.Area("ha.issues", func(context.Context) (any, error) { return issues() })
	feature.RegisterAction("sys.action", change)
	feature.OnRefresh(ha.Forget)
}

const maxRows = 500

type row map[string]any

// put setzt nur, was es gibt.
func (r row) put(key, value string) row {
	if value != "" {
		r[key] = sys.Short(sys.Single(value), 500)
	}
	return r
}

func (r row) badge(tone, text string) row {
	if text != "" {
		r["tone"], r["state"] = tone, text
	}
	return r
}

// ---------- Überblick ----------

func overview() (any, error) {
	info, err := ha.State("/info")
	if err != nil {
		return nil, err
	}
	rows := []row{}
	add := func(title, value, tone, state string) {
		if value != "" || state != "" {
			rows = append(rows, row{"title": title}.put("value", value).badge(tone, state))
		}
	}
	for _, id := range []string{ha.Core, ha.Supervisor, ha.System} {
		n, err := ha.State("/" + id + "/info")
		if err != nil && (id != ha.System || !ha.Refused(err)) {
			return nil, err
		}
		version, latest := n.Get("version").Text(), n.Get("version_latest").Text()
		if version == "" {
			continue
		}
		pending := n.Get("version_pending").Text()
		switch {
		case pending != "":
			add(ha.Title(id), version, "warn", "Neustart nötig für "+pending)
		case n.Get("update_available").Bool():
			add(ha.Title(id), version, "warn", "Neu: "+latest)
		default:
			add(ha.Title(id), version, "ok", "Aktuell")
		}
	}
	switch state := info.Get("state").Text(); state {
	case "running":
		add("Zustand", "", "ok", "Läuft")
	case "freeze":
		add("Zustand", "", "info", "Sicherung läuft")
	case "initialize", "setup", "startup":
		add("Zustand", "", "warn", "Startet")
	default:
		add("Zustand", state, "", "")
	}
	if problems, err := ha.State("/resolution/info"); err == nil {
		switch bad, odd := len(problems.Get("unhealthy").Items()), len(problems.Get("unsupported").Items()); {
		case bad > 0:
			add("Prüfung des Supervisors", "", "bad", "Nicht in Ordnung")
		case odd > 0:
			add("Prüfung des Supervisors", "", "warn", "Nicht unterstützt")
		default:
			add("Prüfung des Supervisors", "", "ok", "In Ordnung")
		}
	}
	if list, err := ha.State("/backups"); err == nil {
		last := time.Time{}
		for _, b := range list.Get("backups").Items() {
			if at := when(b.Get("date").Text()); at.After(last) {
				last = at
			}
		}
		switch age := time.Since(last); {
		case last.IsZero():
			add("Letzte Sicherung", "", "warn", "Keine vorhanden")
		case age > 7*24*time.Hour:
			add("Letzte Sicherung", local(last), "warn", "Älter als eine Woche")
		default:
			add("Letzte Sicherung", local(last), "ok", "Vorhanden")
		}
	}
	add("Update-Kanal", map[string]string{"stable": "Stabil", "beta": "Beta", "dev": "Entwicklung"}[info.Get("channel").Text()], "", "")
	add("Gerät", Machine(info.Get("machine").Text()), "", "")
	host := ha.Info("/host/info")
	add("Bootdatenträger", ha.Info("/os/info").Get("data_disk").Text(), "", "")
	if used := host.Get("disk_life_time").Real(); used != nil && *used > 0 {
		tone, state := "ok", "In Ordnung"
		if *used >= 80 {
			tone, state = "warn", "Bald verbraucht"
		}
		add("Abnutzung des Datenträgers", host.Get("disk_life_time").Text()+" %", tone, state)
	}
	if port := ha.Info("/core/info").Get("port").Text(); port != "" {
		add("Port der Oberfläche", port, "", "")
	}
	add("Docker", info.Get("docker").Text(), "", "")
	return rows, nil
}

func when(text string) time.Time {
	at, _ := time.Parse(time.RFC3339, text)
	return at
}

func local(at time.Time) string {
	if zone, err := time.LoadLocation(ha.Info("/info").Get("timezone").Text()); err == nil {
		at = at.In(zone)
	}
	return at.Format("02.01.2006 15:04")
}

// Machine nennt das Gerät so, wie es heißt, statt mit der Kennung von Home Assistant.
func Machine(id string) string {
	names := map[string]string{"green": "Home Assistant Green", "yellow": "Home Assistant Yellow", "generic-x86-64": "PC (x86-64)", "generic-aarch64": "ARM-Gerät (64 Bit)", "qemux86-64": "Virtuelle Maschine",
		"qemuarm-64": "Virtuelle Maschine (ARM)", "ova": "Virtuelle Maschine", "khadas-vim3": "Khadas VIM3", "odroid-c2": "ODROID-C2", "odroid-c4": "ODROID-C4", "odroid-m1": "ODROID-M1", "odroid-m1s": "ODROID-M1S",
		"odroid-n2": "ODROID-N2", "tinker": "ASUS Tinker Board"}
	if name := names[id]; name != "" {
		return name
	}
	if rest, ok := strings.CutPrefix(id, "raspberrypi"); ok {
		rest, _, _ = strings.Cut(rest, "-")
		return strings.TrimSpace("Raspberry Pi " + rest)
	}
	return id
}

// ---------- Apps ----------

func apps() (any, error) {
	list, err := ha.Apps()
	if err != nil {
		return nil, err
	}
	sources := ha.Repositories()
	rows := []row{}
	for _, a := range list[:min(len(list), maxRows)] {
		r := row{"title": sys.Short(a.Name, 200), "ident": a.Slug}.put("version", a.Version).put("about", a.Description).put("source", or(sources[a.Repository], a.Repository))
		if a.Update {
			r.put("newer", a.Latest)
		}
		switch a.State {
		case "started":
			r.badge("ok", "Läuft")
		case "startup":
			r.badge("info", "Startet")
		case "stopping":
			r.badge("info", "Stoppt")
		case "error":
			r.badge("bad", "Fehler")
		case "stopped":
			// Eine App, die beim Start laufen soll und steht, fällt auf, mehr nicht: Manche erledigen nur kurz etwas.
			r.badge("", "Gestoppt")
		default:
			r.badge("", "Unbekannt")
		}
		r["boot"] = yes(a.Auto)
		r["auto"], r["watchdog"], r["guarded"] = yes(a.AutoUpdate), yes(a.Watchdog), yes(a.Protected)
		if a.Own {
			r["own"] = "1"
		}
		rows = append(rows, r)
	}
	return rows, nil
}

func yes(on bool) string {
	if on {
		return "Ja"
	}
	return "Nein"
}

// ---------- Sicherungen ----------

func backups() (any, error) {
	list, err := ha.State("/backups")
	if err != nil {
		return nil, err
	}
	names := map[string]string{}
	if known, err := ha.Apps(); err == nil {
		for _, a := range known {
			names[a.Slug] = a.Name
		}
	}
	items := list.Get("backups").Items()
	slices.SortStableFunc(items, func(a, b sys.Node) int { return when(b.Get("date").Text()).Compare(when(a.Get("date").Text())) })
	rows := []row{}
	for _, b := range items[:min(len(items), maxRows)] {
		r := row{"title": sys.Short(or(b.Get("name").Text(), b.Get("slug").Text()), 200)}.put("ident", b.Get("slug").Text())
		if at := when(b.Get("date").Text()); !at.IsZero() {
			r["changed"] = sys.Millis(at)
		}
		r["kind"] = map[bool]string{true: "Vollständig", false: "Teilweise"}[b.Get("type").Text() == "full"]
		if size := b.Get("size_bytes").Int(); size != nil {
			r["size"] = *size
		} else if size := b.Get("size").Real(); size != nil {
			r["size"] = int64(*size * 1024 * 1024)
		}
		if b.Get("protected").Bool() {
			r.badge("ok", "Verschlüsselt")
		} else {
			r.badge("", "Ohne Kennwort")
		}
		r["place"] = places(b)
		var content []string
		if b.Get("content", "homeassistant").Bool() {
			content = append(content, "Home Assistant")
		}
		for _, a := range b.Get("content", "addons").Items() {
			content = append(content, or(names[a.Text()], a.Text()))
		}
		for _, f := range b.Get("content", "folders").Items() {
			content = append(content, "Ordner "+f.Text())
		}
		if len(content) > 0 {
			r["content"] = strings.Join(content[:min(len(content), 100)], "\n")
		}
		rows = append(rows, r)
	}
	return rows, nil
}

func places(b sys.Node) string {
	locations := b.Get("locations").Items()
	if len(locations) == 0 {
		locations = []sys.Node{b.Get("location")}
	}
	var list []string
	for _, l := range locations {
		name := l.Text()
		if name == "" || name == ".local" {
			name = "Auf dem Gerät"
		}
		if !slices.Contains(list, name) {
			list = append(list, name)
		}
	}
	return strings.Join(list, "\n")
}

func or(a, b string) string { return cmp.Or(a, b) }
