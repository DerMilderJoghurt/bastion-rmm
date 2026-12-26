//go:build unix

// Package ha spricht mit dem Supervisor von Home Assistant. Dort läuft der Agent als App in einem eigenen Container, alles über das Gerät und
// die anderen Apps erfährt er nur auf diesem Weg.
package ha

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/sys"
)

const maxAnswer = 32 << 20

// Base ist die Adresse des Supervisors, im Test eine andere.
var Base = "http://supervisor"

// Der Supervisor steht im Netz des Containers und nie hinter einem Proxy.
var client = &http.Client{Transport: &http.Transport{MaxIdleConns: 4, MaxIdleConnsPerHost: 4, IdleConnTimeout: 30 * time.Second}}

// Refusal ist eine Absage des Supervisors, im Unterschied zu einer Verbindung, die nicht zustande kam.
type Refusal struct {
	Status int
	Text   string
}

func (r *Refusal) Error() string { return r.Text }

// Refused sagt, ob der Supervisor geantwortet, den Auftrag aber abgelehnt hat.
func Refused(err error) bool { _, ok := errors.AsType[*Refusal](err); return ok }

// Gone: Das Gefragte gibt es nicht oder nicht mehr.
func Gone(err error) bool {
	r, ok := errors.AsType[*Refusal](err)
	return ok && r.Status == http.StatusNotFound
}

func call(ctx context.Context, method, path, accept string, body any) (*http.Response, error) {
	var content io.Reader
	if body != nil {
		data, err := json.Marshal(body)
		if err != nil {
			return nil, err
		}
		content = bytes.NewReader(data)
	}
	request, err := http.NewRequestWithContext(ctx, method, Base+path, content)
	if err != nil {
		return nil, err
	}
	request.Header.Set("Authorization", "Bearer "+os.Getenv("SUPERVISOR_TOKEN"))
	request.Header.Set("Accept", accept)
	if body != nil {
		request.Header.Set("Content-Type", "application/json")
	}
	response, err := client.Do(request)
	if err != nil {
		if ctx.Err() != nil {
			return nil, errors.New("Home Assistant hat nicht rechtzeitig geantwortet.")
		}
		return nil, errors.New("Der Supervisor von Home Assistant ist nicht erreichbar.")
	}
	return response, nil
}

// Do ruft einen Weg des Supervisors auf und liefert, was unter „data“ steht.
func Do(ctx context.Context, method, path string, body any) (sys.Node, error) {
	response, err := call(ctx, method, path, "application/json", body)
	if err != nil {
		return sys.Node{}, err
	}
	defer response.Body.Close()
	data, err := io.ReadAll(io.LimitReader(response.Body, maxAnswer))
	if err != nil {
		return sys.Node{}, errors.New("Der Supervisor von Home Assistant hat die Verbindung getrennt.")
	}
	answer, err := sys.Parse(string(data))
	if err != nil || !answer.IsObject() {
		return sys.Node{}, &Refusal{response.StatusCode, fmt.Sprintf("Der Supervisor von Home Assistant antwortet mit %s.", response.Status)}
	}
	if answer.Get("result").Text() != "ok" {
		return sys.Node{}, &Refusal{response.StatusCode, explain(answer.Get("message").Text(), response.StatusCode)}
	}
	return answer.Get("data"), nil
}

func Get(ctx context.Context, path string) (sys.Node, error) {
	ctx, stop := context.WithTimeout(ctx, 20*time.Second)
	defer stop()
	return Do(ctx, http.MethodGet, path, nil)
}

func Post(ctx context.Context, path string, body any) (sys.Node, error) {
	return Do(ctx, http.MethodPost, path, body)
}

// Log holt die letzten Zeilen eines Protokolls, ohne Farben.
func Log(ctx context.Context, path string, lines int) (string, error) {
	response, err := call(ctx, http.MethodGet, path+"?no_colors&lines="+strconv.Itoa(lines), "text/plain", nil)
	if err != nil {
		return "", err
	}
	defer response.Body.Close()
	data, err := io.ReadAll(io.LimitReader(response.Body, 8<<20))
	if err != nil {
		return "", errors.New("Der Supervisor von Home Assistant hat die Verbindung getrennt.")
	}
	text := strings.ToValidUTF8(sys.StripControl(sys.Clean(string(data))), "\uFFFD")
	if response.StatusCode != http.StatusOK {
		// Ein Fehler kommt je nach Fassung als Text oder als JSON.
		if answer, err := sys.Parse(text); err == nil && answer.IsObject() {
			text = answer.Get("message").Text()
		}
		return "", &Refusal{response.StatusCode, explain(sys.Short(strings.TrimSpace(text), 300), response.StatusCode)}
	}
	all := strings.Split(strings.TrimRight(text, "\r\n"), "\n")
	return strings.Join(all[max(len(all)-lines, 0):], "\n"), nil
}

var notReady = regexp.MustCompile(`(?i)system is not ready with state: (\w+)`)

// explain übersetzt die Absagen, die im Alltag vorkommen. Alles andere steht so da, wie Home Assistant es schreibt.
func explain(text string, status int) string {
	if m := notReady.FindStringSubmatch(text); m != nil {
		if m[1] == "shutdown" || m[1] == "stopping" || m[1] == "close" {
			return "Home Assistant fährt gerade herunter."
		}
		return "Home Assistant startet gerade noch."
	}
	low := strings.ToLower(text)
	switch {
	case strings.Contains(low, "free space"):
		return "Auf dem Gerät ist zu wenig Speicherplatz frei."
	case strings.Contains(low, "no host internet connection"), strings.Contains(low, "no supervisor internet connection"):
		return "Das Gerät hat keine Verbindung zum Internet."
	case strings.Contains(low, "another job is running"), strings.Contains(low, "already running"), strings.Contains(low, "currently in progress"):
		return "Home Assistant arbeitet gerade an etwas anderem. Bitte später noch einmal versuchen."
	case strings.Contains(low, "offline db migration"), strings.Contains(low, "database migration"):
		return "Home Assistant stellt gerade seine Datenbank um. Bis das fertig ist, darf es nicht neu starten."
	case text != "":
		return "Home Assistant meldet: " + strings.TrimSpace(text)
	case status == http.StatusForbidden, status == http.StatusUnauthorized:
		return "Home Assistant erlaubt der App das nicht."
	}
	return fmt.Sprintf("Home Assistant hat den Auftrag ohne Angabe von Gründen abgelehnt (%d).", status)
}

// ---------- Stand ----------

type known struct {
	sync.Mutex
	at    time.Time
	value sys.Node
	err   error
}

var states struct {
	sync.Mutex
	known map[string]*known
}

const fresh = 20 * time.Second

// State liefert eine Antwort, die höchstens ein paar Sekunden alt ist. Ein Inventar fragt vieles mehrfach.
func State(path string) (sys.Node, error) { return StateWithin(path, fresh) }

// StateWithin ist State mit eigener Frist. Antwortet der Supervisor gerade nicht, gilt der letzte Stand weiter, der Fehler steht dabei.
func StateWithin(path string, age time.Duration) (sys.Node, error) {
	states.Lock()
	if states.known == nil {
		states.known = map[string]*known{}
	}
	k := states.known[path]
	if k == nil {
		k = &known{}
		states.known[path] = k
	}
	states.Unlock()
	k.Lock()
	defer k.Unlock()
	limit := age
	if k.err != nil {
		limit = min(age, 5*time.Second)
	}
	if !k.at.IsZero() && time.Since(k.at) < limit {
		return k.value, k.err
	}
	value, err := Get(context.Background(), path)
	if err == nil {
		k.value = value
	}
	k.at, k.err = time.Now(), err
	return k.value, k.err
}

// Info ist State ohne Fehler, für Angaben, die dann eben fehlen.
func Info(path string) sys.Node { n, _ := State(path); return n }

// Forget verwirft, was gemerkt ist.
func Forget() {
	states.Lock()
	defer states.Unlock()
	states.known = nil
}

// ---------- Teile von Home Assistant ----------

// Die drei Teile, die keine App sind. Kennungen von Apps enthalten immer einen Unterstrich.
const (
	Core       = "core"
	Supervisor = "supervisor"
	System     = "os"
)

var slugPattern = regexp.MustCompile(`^[a-z0-9][a-z0-9_-]{0,127}$`)

// ValidSlug prüft die Kennung einer App, bevor sie in einen Weg kommt.
func ValidSlug(slug string) bool { return slugPattern.MatchString(slug) && slug != "self" }

// Title ist der Name eines Teils, leer bei einer App.
func Title(id string) string {
	return map[string]string{Core: "Home Assistant Core", Supervisor: "Home Assistant Supervisor", System: "Home Assistant OS"}[id]
}

// App ist eine installierte App.
type App struct {
	Slug, Name, Description, Version, Latest, State, Repository string
	Update                                                      bool
	// Aus den Einzelheiten:
	Auto, BootFixed, AutoUpdate, Watchdog, Protected bool
	Ingress                                          bool
	Own                                              bool
}

// Apps liest alle installierten Apps. Einzelheiten, die gerade fehlen, ändern nichts an der Liste.
func Apps() ([]App, error) {
	list, err := State("/addons")
	if err != nil {
		return nil, err
	}
	own := Self()
	found := list.Get("addons").Items()
	apps := make([]App, len(found))
	var all sync.WaitGroup
	slots := make(chan struct{}, 4)
	for i, n := range found {
		a := &apps[i]
		*a = App{Slug: n.Get("slug").Text(), Name: n.Get("name").Text(), Description: n.Get("description").Text(), Version: n.Get("version").Text(), Latest: n.Get("version_latest").Text(),
			State: n.Get("state").Text(), Repository: n.Get("repository").Text(), Update: n.Get("update_available").Bool()}
		a.Own = a.Slug != "" && a.Slug == own
		if !ValidSlug(a.Slug) {
			continue
		}
		all.Add(1)
		go func() {
			defer all.Done()
			slots <- struct{}{}
			defer func() { <-slots }()
			d, err := StateWithin("/addons/"+a.Slug+"/info", time.Minute)
			if err != nil {
				a.Auto = true
				return
			}
			a.Auto, a.BootFixed = d.Get("boot").Text() == "auto", strings.HasSuffix(d.Get("boot_config").Text(), "_only")
			a.AutoUpdate, a.Watchdog, a.Protected, a.Ingress = d.Get("auto_update").Bool(), d.Get("watchdog").Bool(), d.Get("protected").Bool(), d.Get("ingress").Bool()
		}()
	}
	all.Wait()
	apps = slices.DeleteFunc(apps, func(a App) bool { return !ValidSlug(a.Slug) })
	for i := range apps {
		if apps[i].Name == "" {
			apps[i].Name = apps[i].Slug
		}
	}
	slices.SortStableFunc(apps, func(a, b App) int { return strings.Compare(strings.ToLower(a.Name), strings.ToLower(b.Name)) })
	return apps, nil
}

// Self ist die Kennung der eigenen App. Davor steht, aus welcher Quelle sie kommt, deshalb lässt sie sich nicht fest eintragen.
func Self() string {
	n, _ := StateWithin("/addons/self/info", time.Hour)
	return n.Get("slug").Text()
}

// Repositories nennt zu jeder Quelle ihren Namen.
func Repositories() map[string]string {
	n, _ := StateWithin("/store/repositories", 10*time.Minute)
	items := n.Items()
	if n.IsObject() {
		items = n.Get("repositories").Items()
	}
	names := map[string]string{"core": "Home Assistant", "local": "Eigene Apps"}
	for _, r := range items {
		if slug, name := r.Get("slug").Text(), r.Get("name").Text(); names[slug] == "" && name != "" {
			names[slug] = name
		}
	}
	return names
}

// HostName ist der Name des Geräts, nicht der des Containers.
func HostName() string {
	n, _ := StateWithin("/info", time.Minute)
	return n.Get("hostname").Text()
}

// Ready sagt, ob der Supervisor Aufträge annimmt.
func Ready(ctx context.Context) bool {
	n, err := Get(ctx, "/info")
	return err == nil && n.Get("state").Text() == "running"
}

// ---------- Aufträge ----------

// Follow wartet auf einen Auftrag, der im Hintergrund läuft, und liefert seinen letzten Stand. Startet der Supervisor dazwischen neu, kennt er
// den Auftrag danach nicht mehr, das meldet Gone.
func Follow(ctx context.Context, id string, progress func(percent int, stage string)) (sys.Node, error) {
	missing := 0
	for {
		job, err := Get(ctx, "/jobs/"+url.PathEscape(id))
		switch {
		case ctx.Err() != nil:
			return sys.Node{}, errors.New("Home Assistant ist nicht rechtzeitig fertig geworden.")
		case Gone(err):
			return sys.Node{}, err
		case err != nil:
			// Beim Update des Supervisors ist er kurz weg.
			if missing++; missing > 90 {
				return sys.Node{}, err
			}
		default:
			missing = 0
			if progress != nil {
				var percent int
				if v := job.Get("progress").Real(); v != nil {
					percent = int(*v)
				}
				progress(percent, job.Get("stage").Text())
			}
			if job.Get("done").Bool() {
				if errs := job.Get("errors").Items(); len(errs) > 0 {
					return job, &Refusal{http.StatusOK, explain(errs[0].Get("message").Text(), http.StatusOK)}
				}
				return job, nil
			}
		}
		select {
		case <-ctx.Done():
		case <-time.After(2 * time.Second):
		}
	}
}
