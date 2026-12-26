//go:build unix

package ha

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"net/url"
	"time"

	"bastion-agent/unix/sys"
)

// Update ist ein Teil von Home Assistant, für den es eine neuere Version gibt.
type Update struct {
	ID, Title, From, To string
	Restart             bool // braucht danach einen Neustart des Geräts
}

// Updates nennt alles, was sich von hier aus aktualisieren lässt, in der Reihenfolge, in der es gefahrlos geht: zuerst der Supervisor, der alles
// andere einspielt, dann die Apps, Core und zuletzt das Betriebssystem. Die eigene App fehlt, der Supervisor lässt sie sich nicht selbst aktualisieren.
func Updates() ([]Update, error) {
	apps, err := Apps()
	if err != nil {
		return nil, err
	}
	var list []Update
	part := func(id string) error {
		n, err := State(infoPath(id))
		if err != nil {
			return err
		}
		if n.Get("update_available").Bool() && n.Get("version_latest").Text() != "" {
			list = append(list, Update{id, Title(id), n.Get("version").Text(), n.Get("version_latest").Text(), id == System})
		}
		return nil
	}
	if err := part(Supervisor); err != nil {
		return nil, err
	}
	for _, a := range apps {
		if a.Update && !a.Own && a.Latest != "" {
			list = append(list, Update{ID: a.Slug, Title: a.Name, From: a.Version, To: a.Latest})
		}
	}
	if err := part(Core); err != nil {
		return nil, err
	}
	// Ohne Home Assistant OS gibt es diesen Teil nicht.
	if err := part(System); err != nil && !Refused(err) {
		return nil, err
	}
	return list, nil
}

func infoPath(id string) string { return "/" + id + "/info" }

// Search lässt Home Assistant nach neuen Versionen sehen.
func Search(ctx context.Context) error {
	ctx, stop := context.WithTimeout(ctx, 5*time.Minute)
	defer stop()
	defer Forget()
	_, err := Post(ctx, "/refresh_updates", nil)
	return err
}

// Note schreibt eine Zeile in die Ausgabe des Auftrags.
type Note func(text string)

// steps schreibt den Fortschritt höchstens alle fünf Prozent, sonst bestünde die Ausgabe nur daraus.
func steps(note Note, title, doing string) func(int, string) {
	last := 0
	return func(percent int, _ string) {
		if percent >= last+5 && percent <= 100 {
			last = percent
			note(fmt.Sprintf("%s: %s %d %%", title, doing, percent))
		}
	}
}

// Upgrade spielt die neueste Version ein. Vor Core und vor jeder App legt es eine Sicherung davon an.
func Upgrade(ctx context.Context, id string, note Note) error {
	ctx, stop := context.WithTimeout(ctx, 4*time.Hour)
	defer stop()
	defer Forget()
	if Title(id) == "" && !ValidSlug(id) {
		return errors.New("Diesen Teil von Home Assistant gibt es nicht.")
	}
	path := "/addons/" + id + "/info"
	if Title(id) != "" {
		path = infoPath(id)
	} else if id == Self() {
		return errors.New("Die App „Bastion Agent“ kann sich nicht selbst aktualisieren. Das geht in Home Assistant unter „Einstellungen“, „Apps“.")
	}
	now, err := Get(ctx, path)
	if err != nil {
		return err
	}
	title := Title(id)
	if title == "" {
		title = now.Get("name").Text()
	}
	from, to := now.Get("version").Text(), now.Get("version_latest").Text()
	if !now.Get("update_available").Bool() || to == "" {
		note("[hinweis] " + title + " ist schon auf dem neuesten Stand.")
		return nil
	}
	switch id {
	case Supervisor:
		return upgradeSupervisor(ctx, to, note)
	case System:
		note("[hinweis] Das Betriebssystem wird eingespielt. Das dauert einige Minuten.")
		if _, err := Post(ctx, "/os/update", nil); err != nil {
			return err
		}
		note("[hinweis] Die neue Version " + to + " läuft erst nach einem Neustart des Geräts.")
		return nil
	}
	drop, err := backupBefore(ctx, id, title, from, note)
	if err != nil {
		return fmt.Errorf("Das Update ist nicht gestartet, weil die Sicherung davor gescheitert ist: %w", err)
	}
	path = "/store/addons/" + id + "/update"
	if id == Core {
		path = "/core/update"
	}
	note(title + " wird heruntergeladen")
	answer, err := Post(ctx, path, map[string]any{"background": true})
	if err != nil {
		return err
	}
	if job := answer.Get("job_id").Text(); job != "" {
		if _, err := Follow(ctx, job, steps(note, title, "wird heruntergeladen")); err != nil && !Gone(err) {
			return err
		}
	}
	// Ob es geklappt hat, sagt am Ende nur die Version. Core geht nach einem gescheiterten Update von selbst auf die alte zurück.
	if now, err = Get(ctx, map[bool]string{true: "/core/info", false: "/addons/" + id + "/info"}[id == Core]); err == nil {
		if v := now.Get("version").Text(); v != to {
			return fmt.Errorf("Danach läuft weiter die Version %s. Warum, steht im Protokoll des Supervisors.", v)
		}
	}
	drop()
	return nil
}

// upgradeSupervisor: Der Supervisor ersetzt sich dabei selbst. Die Antwort kommt deshalb oft nicht mehr an, es zählt die Version danach.
func upgradeSupervisor(ctx context.Context, to string, note Note) error {
	note("[hinweis] Der Supervisor startet danach neu, das dauert ein paar Minuten.")
	limit, stop := context.WithTimeout(ctx, 20*time.Minute)
	defer stop()
	if _, err := Post(limit, "/supervisor/update", nil); Refused(err) {
		return err
	}
	for limit.Err() == nil {
		if n, err := Get(limit, "/supervisor/info"); err == nil && n.Get("version").Text() == to && Ready(limit) {
			return nil
		}
		select {
		case <-limit.Done():
		case <-time.After(3 * time.Second):
		}
	}
	return errors.New("Der Supervisor hat sich danach nicht mit der neuen Version gemeldet.")
}

// Uninstall entfernt eine App. Ihre Einstellungen und Daten gehen mit, so wie in Home Assistant selbst.
func Uninstall(ctx context.Context, slug string) error {
	ctx, stop := context.WithTimeout(ctx, 30*time.Minute)
	defer stop()
	defer Forget()
	if !ValidSlug(slug) || slug == Self() {
		return errors.New("Diese App kann Bastion nicht entfernen.")
	}
	_, err := Post(ctx, "/addons/"+slug+"/uninstall", map[string]any{"remove_config": false})
	return err
}

// ---------- Sicherungen ----------

// BackupRequest: Full nimmt alles, sonst zählen Core und Apps.
type BackupRequest struct {
	Name       string
	Full, Core bool
	NoDatabase bool
	Apps       []string
}

// Backup legt eine Sicherung an und liefert ihre Kennung.
func Backup(ctx context.Context, r BackupRequest, progress func(int, string)) (string, error) {
	ctx, stop := context.WithTimeout(ctx, 6*time.Hour)
	defer stop()
	path, body := "/backups/new/full", map[string]any{"name": r.Name, "background": true}
	if r.NoDatabase {
		body["homeassistant_exclude_database"] = true
	}
	if !r.Full {
		path = "/backups/new/partial"
		body["homeassistant"] = r.Core
		if len(r.Apps) > 0 {
			body["addons"] = r.Apps
		}
	}
	answer, err := Post(ctx, path, body)
	if err != nil {
		return "", err
	}
	slug := answer.Get("slug").Text()
	if job := answer.Get("job_id").Text(); job != "" && slug == "" {
		done, err := Follow(ctx, job, progress)
		if Gone(err) {
			return "", errors.New("Der Supervisor kennt den Auftrag nicht mehr. Ob die Sicherung fertig wurde, zeigt die Liste.")
		}
		if err != nil {
			return "", err
		}
		slug = done.Get("reference").Text()
	}
	return slug, nil
}

// Kept merkt sich je Teil die Sicherung, die Bastion vor dessen letztem Update angelegt hat. Nur diese räumt es wieder weg, nie eine andere.
type kept map[string]string

func keptFile() string { return sys.DataDir() + "/ha-backups.json" }

func backupBefore(ctx context.Context, id, title, from string, note Note) (drop func(), err error) {
	note("[hinweis] Vor dem Update wird " + title + " gesichert.")
	r := BackupRequest{Name: "Bastion: " + title + " " + from + " vor dem Update", Core: id == Core}
	if id != Core {
		r.Apps = []string{id}
	}
	slug, err := Backup(ctx, r, nil)
	if err != nil {
		return nil, err
	}
	return func() {
		list := kept{}
		sys.Load(keptFile(), &list)
		old := list[id]
		if slug == "" || slug == old {
			return
		}
		list[id] = slug
		_ = sys.Save(keptFile(), list)
		if !ValidSlug(old) {
			return
		}
		if _, err := Do(ctx, http.MethodDelete, "/backups/"+url.PathEscape(old), nil); err != nil && !Gone(err) {
			note("[hinweis] Die vorige Sicherung ließ sich nicht löschen: " + err.Error())
		}
	}, nil
}
