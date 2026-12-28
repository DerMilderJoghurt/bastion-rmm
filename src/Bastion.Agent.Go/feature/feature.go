// Package feature ist die Stelle, an der Funktionen des Agents angemeldet werden.
//
// Ein Paket mit Funktionen für ein System meldet sie in seiner init an und wird in einer Datei features_<system>.go des Hauptpakets
// eingebunden. Der Kern verteilt danach Aufträge, Kanäle und Nachrichten des Servers und trägt die Inventarteile zusammen. Er selbst
// kennt diese Pakete nicht. Eine Anmeldung ersetzt eine frühere mit demselben Namen, so lässt sich auch ein Teil des Kerns ablösen.
package feature

import (
	"context"
	"encoding/json"
	"fmt"
	"slices"
	"sync"
)

// Request ist ein Auftrag des Servers (AgentActionRequest).
type Request struct {
	Kind        string            `json:"kind"`
	Args        map[string]string `json:"args"`
	RequestedBy string            `json:"requestedBy"`
}

// Result ist die Antwort darauf (AgentActionResult).
type Result struct {
	Ok      bool     `json:"ok"`
	Message string   `json:"message"`
	Output  *string  `json:"output"`
	Partial []string `json:"partial"`
}

func Done(text string) Result   { return Result{Ok: true, Message: text} }
func Failed(text string) Result { return Result{Message: text} }

// Answer liefert v als JSON.
func Answer(message string, v any) Result {
	data, err := json.Marshal(v)
	if err != nil {
		return Failed(err.Error())
	}
	text := string(data)
	return Result{Ok: true, Message: message, Output: &text}
}

// Host ist der Kern aus Sicht einer Funktion.
type Host interface {
	// Send ruft eine Methode des Servers auf, ohne auf sie zu warten.
	Send(method string, args ...any) error
	// Invoke wartet auf die Antwort und liest sie nach result, wenn das nicht nil ist.
	Invoke(result any, method string, args ...any) error
	// Connected sagt, ob gerade eine Verbindung zum Server steht.
	Connected() bool
	// WantInventory stößt ein vollständiges Inventar an.
	WantInventory()
	// Version ist die Version des Agents, Rid die Kennung seines Pakets, z. B. „go-linux-x64“.
	Version() string
	Rid() string
	// DataDir ist der Ordner für Daten, die einen Neustart überdauern.
	DataDir() string
	// Download holt eine Datei vom eigenen Server, mit den Zugangsdaten des Geräts und geprüfter Prüfsumme (SHA-256, hexadezimal).
	Download(ctx context.Context, path, target, sha256 string) error
}

// Channel ist die Verbindung eines Kanals (Shell, Dateien, Tunnel …) zum Browser. Send darf von mehreren Seiten zugleich kommen.
type Channel interface {
	Receive(ctx context.Context) ([]byte, error)
	Send(kind byte, data []byte) error
	// SendID setzt hinter die Art eine Nummer mit 32 Bit, das niedrigste Byte zuerst.
	SendID(kind byte, id uint32, data []byte) error
	// SendText schickt eine Textnachricht ohne Art davor.
	SendText(text string) error
	SendRaw(data []byte) error
}

type (
	Action  func(ctx context.Context, h Host, r Request) Result
	Session func(ctx context.Context, h Host, c Channel, option string) error
	Message func(ctx context.Context, h Host, args []json.RawMessage)
	// Collector liefert etwas, das sich als JSON schreiben lässt. nil heißt: gibt es auf diesem System nicht. Mit einem Fehler
	// Incomplete behält der Server den alten Stand oder ergänzt damit, was trotzdem kam, jeden anderen Fehler zeigt er an.
	// Bei einem Bereich geht ein Text unverändert an den Server, für alles, was gepackt ankommen soll.
	Collector func() (any, error)
)

// Incomplete sagt, dass sich ein Teil gerade nicht vollständig lesen ließ, z. B. weil die Paketverwaltung beschäftigt ist.
type Incomplete struct{ Reason string }

func (e Incomplete) Error() string { return "unvollständig: " + e.Reason }

// Section ist ein Teil des Inventars mit eigenem Feld (InventoryDto), z. B. Field „roles“ mit Sum „roles.list“.
type Section struct {
	Field   string
	Sum     string // Name in der Liste der Prüfsummen, leer = kommt bei jedem Inventar mit
	Collect Collector
}

var registry = struct {
	sync.RWMutex
	actions   map[string]Action
	channels  map[string]Session
	messages  map[string]Message
	areas     map[string]Collector
	sections  map[string]Section
	health    map[string]Collector
	connected []func(ctx context.Context, h Host)
	workers   []func(ctx context.Context, h Host)
	complete  bool
	refresh   []func()
	update    []func(ctx context.Context) (func(), bool)
	uninstall []func() error
}{actions: map[string]Action{}, channels: map[string]Session{}, messages: map[string]Message{}, areas: map[string]Collector{}, sections: map[string]Section{}, health: map[string]Collector{}}

func register[T any](to map[string]T, name string, what T) {
	registry.Lock()
	defer registry.Unlock()
	to[name] = what
}

func find[T any](in map[string]T, name string) (T, bool) {
	registry.RLock()
	defer registry.RUnlock()
	what, ok := in[name]
	return what, ok
}

func names[T any](in map[string]T) []string {
	registry.RLock()
	defer registry.RUnlock()
	list := []string{}
	for name := range in {
		list = append(list, name)
	}
	slices.Sort(list)
	return list
}

// RegisterAction meldet einen Auftrag an (AgentActions), z. B. „docker.list“. Er darf höchstens 45 Sekunden dauern, danach gibt der Server auf.
func RegisterAction(kind string, run Action) { register(registry.actions, kind, run) }

// RegisterChannel meldet eine Art von Kanal an (RemoteChannelKinds), z. B. „tunnel“. Endet run, schließt der Kern die Verbindung.
func RegisterChannel(kind string, run Session) { register(registry.channels, kind, run) }

// RegisterMessage meldet eine Methode an, die der Server am Agent aufruft (IAgentHubClient), z. B. „ConfigureChecks“. Sie läuft nebenher.
func RegisterMessage(method string, run Message) { register(registry.messages, method, run) }

// RegisterArea meldet einen Bereich des Inventars an, der als Snapshot ankommt, z. B. „sys.shares“ oder „docker.list“.
// Bereiche mit „sys.“ beantwortet auch der Auftrag „sys.list“.
func RegisterArea(kind string, collect Collector) { register(registry.areas, kind, collect) }

// RegisterSection meldet ein eigenes Feld des Inventars an oder ersetzt eines des Kerns, das er dann nicht mehr selbst sammelt.
func RegisterSection(s Section) { register(registry.sections, s.Field, s) }

// RegisterHealth meldet ein Feld des Zustands an (AgentHealthDto), z. B. „firewall“ oder „appUpdates“.
func RegisterHealth(field string, collect Collector) { register(registry.health, field, collect) }

// OnConnected läuft nach jedem Verbinden, ctx endet mit der Verbindung.
func OnConnected(run func(ctx context.Context, h Host)) {
	registry.Lock()
	defer registry.Unlock()
	registry.connected = append(registry.connected, run)
}

// OnStart läuft einmal beim Start des Agents, ctx endet mit ihm.
func OnStart(run func(ctx context.Context, h Host)) {
	registry.Lock()
	defer registry.Unlock()
	registry.workers = append(registry.workers, run)
}

// OnRefresh läuft vor einem Inventar, das jemand ausdrücklich angefordert hat: Gemerkte Ergebnisse gelten dann nicht mehr.
func OnRefresh(run func()) {
	registry.Lock()
	defer registry.Unlock()
	registry.refresh = append(registry.refresh, run)
}

// OnBeforeUpdate läuft, bevor sich der Agent selbst austauscht und neu startet, z. B. um eine laufende Installation abzuwarten. Mit false
// bleibt es beim alten Stand, das Update folgt später. release darf nil sein und läuft nur, wenn der Austausch doch nicht zustande kommt.
func OnBeforeUpdate(run func(ctx context.Context) (release func(), ok bool)) {
	registry.Lock()
	defer registry.Unlock()
	registry.update = append(registry.update, run)
}

// OnUninstall läuft beim Entfernen des Agents, wenn der Dienst schon steht und bevor seine Dateien verschwinden, für alles, was außerhalb
// seiner Ordner angelegt wurde. Eine Verbindung zum Server gibt es dann nicht mehr. Ein Fehler steht danach in Bastion am Gerät.
func OnUninstall(run func() error) {
	registry.Lock()
	defer registry.Unlock()
	registry.uninstall = append(registry.uninstall, run)
}

// Complete sagt, dass der Agent auf diesem System alles kann, was der Server anbietet. Er meldet dann nicht mehr einzeln, was geht, und der
// Server behandelt das Gerät wie eines mit dem .NET-Agent. Gehört in eine init, damit es schon beim ersten Inventar gilt.
func Complete() {
	registry.Lock()
	defer registry.Unlock()
	registry.complete = true
}

// ---- Für den Kern ----

func IsComplete() bool {
	registry.RLock()
	defer registry.RUnlock()
	return registry.complete
}

func FindAction(kind string) (Action, bool)     { return find(registry.actions, kind) }
func FindChannel(kind string) (Session, bool)   { return find(registry.channels, kind) }
func FindMessage(method string) (Message, bool) { return find(registry.messages, method) }
func FindArea(kind string) (Collector, bool)    { return find(registry.areas, kind) }
func FindSection(field string) (Section, bool)  { return find(registry.sections, field) }
func FindHealth(field string) (Collector, bool) { return find(registry.health, field) }

func Actions() []string  { return names(registry.actions) }
func Channels() []string { return names(registry.channels) }
func Areas() []string    { return names(registry.areas) }
func Sections() []string { return names(registry.sections) }
func Health() []string   { return names(registry.health) }

func Connected(ctx context.Context, h Host) { start(registry.connected, ctx, h) }
func Start(ctx context.Context, h Host)     { start(registry.workers, ctx, h) }

func Refresh() {
	registry.RLock()
	list := slices.Clone(registry.refresh)
	registry.RUnlock()
	for _, run := range list {
		run()
	}
}

// Uninstall räumt alles weg. Scheitert ein Teil, laufen die übrigen trotzdem, und der Grund kommt zurück.
func Uninstall() (failed []string) {
	registry.RLock()
	list := slices.Clone(registry.uninstall)
	registry.RUnlock()
	for _, run := range list {
		func() {
			defer func() {
				if r := recover(); r != nil {
					failed = append(failed, fmt.Sprint(r))
				}
			}()
			if err := run(); err != nil {
				failed = append(failed, err.Error())
			}
		}()
	}
	return failed
}

// BeforeUpdate fragt alle nacheinander. Sagt eine Funktion nein, sind die davor schon wieder freigegeben.
func BeforeUpdate(ctx context.Context) (release func(), ok bool) {
	registry.RLock()
	list := slices.Clone(registry.update)
	registry.RUnlock()
	var held []func()
	release = func() {
		for _, r := range slices.Backward(held) {
			r()
		}
	}
	for _, run := range list {
		r, ok := run(ctx)
		if r != nil && ok {
			held = append(held, r)
		}
		if !ok {
			release()
			return nil, false
		}
	}
	return release, true
}

func start(list []func(context.Context, Host), ctx context.Context, h Host) {
	for _, run := range list {
		go run(ctx, h)
	}
}
