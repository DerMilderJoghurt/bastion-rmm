//go:build unix

// Package window ist alles, was ein Mensch am Gerät von Bastion sieht: das Agent-Fenster, der Chat, Nachrichten des IT-Supports, die Frage vor
// einer Fernwartung und die Links aus dem Menü „VPN“. Gezeichnet wird es von „Bastion Connect“, das mit den Rechten des Benutzers läuft und
// über einen Socket fragt. Ihm ist nicht zu trauen: Was erlaubt ist, entscheidet sich hier bei jeder Anfrage neu.
package window

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/desk"
	"bastion-agent/unix/device"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

const source = "Agent-Fenster"

// Base sind die Angaben zum Gerät, die der Kern sammelt.
type Base struct {
	Os, OsVersion, Architecture, Cpu string
	Memory                           int64
	Drives                           any
}

var (
	// Device setzt das Hauptpaket.
	Device = func() Base { return Base{} }
	// Uninstalling sagt, ob der Agent gerade entfernt wird. Dann beenden sich alle Fenster.
	Uninstalling = func() bool { return false }

	clock = time.Now
	start = desk.Start
	who   = func(ctx context.Context) *desk.User { return desk.At(ctx) }
	// name ist der volle Name eines Kontos.
	name = desk.NameOf
)

// server ist der Zugang zum Server aus Sicht dieses Pakets.
type server interface {
	Connected() bool
	Invoke(result any, method string, args ...any) error
}

var current atomic.Pointer[feature.Host]

type offline struct{}

func (offline) Connected() bool                  { return false }
func (offline) Invoke(any, string, ...any) error { return errOffline }

type offlineError struct{}

func (offlineError) Error() string { return "keine Verbindung zum Server" }

var errOffline error = offlineError{}

// online ist die Verbindung zum Server, auch wenn gerade keine steht. Für Tests austauschbar.
var online = func() server {
	if h := current.Load(); h != nil {
		return *h
	}
	return offline{}
}

// access ist der Zugang zum Server für Dateien im Chat und die Adresse für Bastion Connect. Für Tests austauschbar.
var access = func() (client *http.Client, base string, login http.Header, err error) {
	if h := current.Load(); h != nil {
		if s, ok := (*h).(interface {
			Server() (*http.Client, string, http.Header, error)
		}); ok {
			return s.Server()
		}
	}
	return nil, "", nil, errOffline
}

func init() {
	if sys.Appliance() {
		return
	}
	message("ConfigureInterface", func(c *Rules) { configure(c) })
	message("ConfigureChat", func(c *chatConfig) { chat.configure(*c) })
	message("ChatChanged", func(r *room) { chat.changed(*r) })
	message("ChatTyping", func(t *typing) { chat.typing(*t) })
	parts.Actions(sys.Actions{
		"notice": func(ctx context.Context, r sys.Request) sys.Result { return board.add(ctx, r.Args["notice"]) },
		"chat.people": func(ctx context.Context, _ sys.Request) sys.Result {
			list := []person{}
			if u := who(ctx); u != nil {
				list = append(list, person{u.Account, name(ctx, u.Account), "active"})
			}
			return sys.Data("", list)
		},
		"connect.unlink": func(_ context.Context, r sys.Request) sys.Result { return unlink(r.Args["userId"]) },
		"connect.link":   func(ctx context.Context, r sys.Request) sys.Result { return own.link(ctx, r.Args) },
		"connect.open":   func(ctx context.Context, r sys.Request) sys.Result { return own.open(ctx, r.Args, nil) },
	})
	feature.OnConnected(func(ctx context.Context, h feature.Host) { go own.claim(ctx) })
	feature.OnStart(func(ctx context.Context, h feature.Host) {
		current.Store(&h)
		loadRules()
		go board.serve(ctx)
		if os.Geteuid() != 0 {
			return
		}
		// Ein Desktop kann später dazukommen.
		for !device.HasDesktop() {
			if !pause(ctx, time.Minute) {
				return
			}
		}
		go listen(ctx, "ui.sock", answer)
		go listen(ctx, "link.sock", openLink)
		go registerLoop(ctx)
		go panelLoop(ctx)
		go visitorLoop(ctx)
		go chatLoop(ctx)
	})
}

type person struct {
	Account string `json:"account"`
	Name    string `json:"name"`
	State   string `json:"state"`
}

func message[T any](method string, run func(*T)) {
	feature.RegisterMessage(method, func(_ context.Context, _ feature.Host, args []json.RawMessage) {
		var v T
		if len(args) == 0 || sys.Unmarshal(args[0], &v) != nil {
			logs.Warn(source, "%s nicht lesbar", method)
			return
		}
		run(&v)
	})
}

// pause wartet und meldet false, wenn vorher Schluss ist.
func pause(ctx context.Context, d time.Duration) bool {
	select {
	case <-ctx.Done():
		return false
	case <-time.After(d):
		return true
	}
}

func file(name string) string { return filepath.Join(sys.DataDir(), name) }

// idOf ist ein Kennzeichen, das sich mit dem Bild ändert, leer = kein eigenes.
func idOf(image *string) string {
	if sys.Val(image) == "" {
		return ""
	}
	sum := sha256.Sum256([]byte(*image))
	return hex.EncodeToString(sum[:8])
}

func same(a, b string) bool { return strings.EqualFold(strings.TrimSpace(a), strings.TrimSpace(b)) }
func key(account string) string {
	return strings.ToLower(strings.TrimSpace(account))
}

// pulse weckt alle, die auf Neues warten.
type pulse struct{ c chan struct{} }

func (p *pulse) next() <-chan struct{} {
	if p.c == nil {
		p.c = make(chan struct{})
	}
	return p.c
}

func (p *pulse) beat() {
	if p.c != nil {
		close(p.c)
	}
	p.c = make(chan struct{})
}
