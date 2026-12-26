//go:build unix

package homeassistant

import (
	"cmp"
	"context"
	"encoding/json"
	"slices"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/ha"
	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
)

// order sind die Angaben aller Aufträge in den Bereichen, jeder nimmt sich seine.
type order struct {
	// Sicherung: full nimmt alles, sonst zählen core und apps.
	Name           string   `json:"name"`
	Full           bool     `json:"full"`
	Core           bool     `json:"core"`
	WithoutHistory bool     `json:"withoutHistory"`
	Apps           []string `json:"apps"`
	// App oder Protokoll:
	Ident string `json:"ident"`
	Lines int    `json:"lines"`
}

// change beantwortet sys.action für die Bereiche hier.
func change(ctx context.Context, h feature.Host, r feature.Request) feature.Result {
	var o order
	if json.Unmarshal([]byte(cmp.Or(r.Args["data"], "{}")), &o) != nil {
		return feature.Failed("Der Auftrag ist unvollständig.")
	}
	switch area, op := r.Args["area"], r.Args["op"]; {
	case area == "ha.backups" && op == "create":
		return backup(h, o)
	case area == "ha.system" && op == "log", area == "ha.apps" && op == "log":
		return logText(ctx, o)
	case area == "ha.apps" && (op == "start" || op == "stop" || op == "restart"):
		return withRows(Control(o.Ident, op), area, apps)
	}
	return feature.Failed("Diesen Bereich kennt der Agent nicht.")
}

var saving atomic.Bool

// backup legt eine Sicherung an. Es dauert Minuten, das Ergebnis kommt nach.
func backup(h feature.Host, o order) feature.Result {
	request := ha.BackupRequest{Name: cmp.Or(sys.Single(sys.UserText(o.Name, 100)), "Bastion "+local(time.Now())), Full: o.Full, NoDatabase: o.WithoutHistory}
	if !o.Full {
		request.Core = o.Core
		for _, slug := range o.Apps {
			if !ha.ValidSlug(slug) {
				return feature.Failed("Ungültige App.")
			}
			if !slices.Contains(request.Apps, slug) {
				request.Apps = append(request.Apps, slug)
			}
		}
		if !request.Core && len(request.Apps) == 0 {
			return feature.Failed("Es ist nichts zum Sichern ausgewählt.")
		}
	}
	if !saving.CompareAndSwap(false, true) {
		return feature.Failed("Es läuft schon eine Sicherung.")
	}
	done := make(chan string, 1)
	go func() {
		defer saving.Store(false)
		problem := ""
		if _, err := ha.Backup(context.Background(), request, nil); err != nil {
			problem = err.Error()
			logs.Info("Home Assistant", "Sicherung gescheitert: %s", problem)
		}
		ha.Forget()
		done <- problem
		h.WantInventory()
	}()
	select {
	case problem := <-done:
		if problem != "" {
			return feature.Failed(problem)
		}
		return withRows(feature.Done("Die Sicherung ist fertig."), "ha.backups", backups)
	case <-time.After(patience):
	}
	id := sys.NewId()
	go func() {
		problem := <-done
		// Der Server muss den Auftrag erst eingetragen haben, sonst ginge das Ergebnis verloren.
		time.Sleep(patience)
		pkgs.Complete(id, problem)
	}()
	return feature.Result{Ok: true, Message: "Die Sicherung läuft. Sie steht in der Liste, sobald sie fertig ist.", Output: sys.Ptr(sys.JobPrefix + id)}
}

// patience: So lange wartet die Antwort auf ein schnelles Ergebnis, zum Beispiel eine Ablehnung.
const patience = 2 * time.Second

// withRows hängt den neuen Stand der Liste an, damit Bastion ihn gleich zeigt.
func withRows(result feature.Result, area string, read func() (any, error)) feature.Result {
	if !result.Ok {
		return result
	}
	if list, err := read(); err == nil {
		result.Output = sys.Ptr(sys.JSON(map[string]any{area: list}))
	}
	return result
}

// Mehr nimmt der Server bei einem Auftrag nicht an.
const maxLog = 190_000

// logText liefert das Ende des Protokolls von Core, Supervisor, Gerät oder einer App.
func logText(ctx context.Context, o order) feature.Result {
	path := map[string]string{ha.Core: "/core/logs", ha.Supervisor: "/supervisor/logs", "host": "/host/logs"}[o.Ident]
	if path == "" {
		if !ha.ValidSlug(o.Ident) {
			return feature.Failed("Dieses Protokoll gibt es nicht.")
		}
		path = "/addons/" + o.Ident + "/logs"
	}
	text, err := ha.Log(ctx, path, min(max(cmp.Or(o.Lines, 500), 10), 5000))
	if err != nil {
		return feature.Failed(err.Error())
	}
	// Als JSON werden manche Zeichen länger. Gekürzt wird vorne und nur um ganze Zeilen, das Ende zählt.
	for {
		answer := sys.JSON(map[string]string{"text": text})
		_, rest, more := strings.Cut(text[max(len(text)-max(len(text)*9/10, 1), 0):], "\n")
		if len(answer) <= maxLog || !more {
			return feature.Result{Ok: true, Output: &answer}
		}
		text = rest
	}
}

// ---------- Starten und Stoppen ----------

// Path ist der Weg zu Core oder einer App.
func Path(name, op string) (string, bool) {
	if name == ha.Core {
		return "/core/" + op, true
	}
	return "/addons/" + name + "/" + op, ha.ValidSlug(name)
}

// Title ist der Name von Core oder einer App.
func Title(name string) string {
	if title := ha.Title(name); title != "" {
		return title
	}
	if list, err := ha.Apps(); err == nil {
		for _, a := range list {
			if a.Slug == name {
				return a.Name
			}
		}
	}
	return name
}

// Control startet, stoppt oder startet neu und wartet eine Weile auf das Ergebnis. Ein Neustart von Core dauert oft Minuten, so lange hält der Server die Anfrage nicht offen.
func Control(name, op string) feature.Result {
	path, ok := Path(name, op)
	if !ok {
		return feature.Failed("Ungültiger Dienstname.")
	}
	// Danach liefe hier nichts mehr, was sie wieder starten könnte.
	if name == ha.Self() {
		return feature.Failed("Das ist der Agent selbst. In Home Assistant geht es unter „Einstellungen“, „Apps“.")
	}
	title := Title(name)
	done := make(chan error, 1)
	go func() {
		ctx, stop := context.WithTimeout(context.Background(), 20*time.Minute)
		defer stop()
		_, err := ha.Post(ctx, path, nil)
		ha.Forget()
		Renew()
		if err != nil {
			logs.Info("Dienste", "%s (%s): %v", title, op, err)
		}
		done <- err
	}()
	select {
	case err := <-done:
		if err != nil {
			return feature.Failed("„" + title + "“: " + err.Error())
		}
		return feature.Done("„" + title + "“ " + map[string]string{"start": "gestartet.", "stop": "gestoppt.", "restart": "neu gestartet."}[op])
	case <-time.After(35 * time.Second):
		return feature.Done("„" + title + "“ " + map[string]string{"start": "startet", "stop": "stoppt", "restart": "startet neu"}[op] + ". Das dauert noch einen Moment.")
	}
}

// ---------- Auslastung ----------

// Load ist der Verbrauch einer App oder eines Teils von Home Assistant.
type Load struct {
	CPU    float64 // Anteil am ganzen Gerät in Prozent
	Memory int64
}

var usage struct {
	sync.Mutex
	at   time.Time
	busy chan struct{}
	last map[string]Load
}

// Usage misst im Hintergrund, eine Messung dauert je App ein bis zwei Sekunden. Beim ersten Mal wartet es darauf, danach gilt bis zur nächsten der letzte Stand.
func Usage() map[string]Load {
	usage.Lock()
	if usage.busy == nil && time.Since(usage.at) > 10*time.Second {
		done := make(chan struct{})
		usage.busy = done
		go func() {
			found := measure()
			usage.Lock()
			usage.last, usage.at, usage.busy = found, time.Now(), nil
			usage.Unlock()
			close(done)
		}()
	}
	last, busy := usage.last, usage.busy
	usage.Unlock()
	if last == nil && busy != nil {
		select {
		case <-busy:
		case <-time.After(8 * time.Second):
		}
		usage.Lock()
		last = usage.last
		usage.Unlock()
	}
	return last
}

// Renew lässt beim nächsten Mal neu messen, etwa nach einem Neustart.
func Renew() { usage.Lock(); usage.at, usage.last = time.Time{}, nil; usage.Unlock() }

func measure() map[string]Load {
	paths := map[string]string{ha.Core: "/core/stats", ha.Supervisor: "/supervisor/stats"}
	if list, err := ha.State("/addons"); err == nil {
		for _, a := range list.Get("addons").Items() {
			if slug := a.Get("slug").Text(); a.Get("state").Text() == "started" && ha.ValidSlug(slug) {
				paths[slug] = "/addons/" + slug + "/stats"
			}
		}
	}
	found := map[string]Load{}
	var mu sync.Mutex
	var all sync.WaitGroup
	slots := make(chan struct{}, 6)
	for id, path := range paths {
		all.Add(1)
		go func() {
			defer all.Done()
			slots <- struct{}{}
			defer func() { <-slots }()
			n, err := ha.Get(context.Background(), path)
			if err != nil {
				return
			}
			var l Load
			if v := n.Get("cpu_percent").Real(); v != nil {
				l.CPU = min(max(*v, 0), 100)
			}
			if v := n.Get("memory_usage").Int(); v != nil {
				l.Memory = *v
			}
			mu.Lock()
			found[id] = l
			mu.Unlock()
		}()
	}
	all.Wait()
	return found
}
