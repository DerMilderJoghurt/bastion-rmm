//go:build unix

// Package tools verwaltet Zusatzprogramme: „Bastion Connect“ für Fenster, Links und VPN sowie den Bildschirmteil des .NET-Agents.
// Sie liegen unter tools/<name>/<version>/ neben dem Agent, die aktive Version steht in tools/<name>/current. So stört ein Update kein
// laufendes Programm. Der Aufbau ist derselbe wie beim .NET-Agent, nach dem Wechsel ist also alles noch da.
package tools

import (
	"context"
	"crypto/ed25519"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"net/url"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/device"
	"bastion-agent/unix/sys"
)

const (
	Connect = "connect"
	// Screen ist der .NET-Agent, der hier nur noch als Helfer für die Bildschirm-Fernwartung startet.
	Screen = "screen"
)

// ConnectFile ist die Programmdatei von Bastion Connect innerhalb ihres Ordners.
var ConnectFile = map[bool]string{true: "Bastion Connect.app/Contents/MacOS/bastion-connect", false: "bastion-connect"}[sys.Mac]

var (
	// Root ist der Ordner aller Zusatzprogramme.
	Root = sync.OnceValue(func() string {
		exe, err := os.Executable()
		if err != nil {
			return "/usr/local/bastion-agent/tools"
		}
		if real, err := filepath.EvalSymlinks(exe); err == nil {
			exe = real
		}
		return filepath.Join(filepath.Dir(exe), "tools")
	})
	// publicKey ist der beim ersten Verbinden gemerkte Schlüssel des Servers.
	publicKey = func() string {
		var state struct{ UpdatePublicKey string }
		sys.Load(filepath.Join(sys.DataDir(), "state.json"), &state)
		return state.UpdatePublicKey
	}
	// Busy sagt, ob gerade eine Fernwartung läuft. Dann bleibt der Bildschirmteil, wie er ist.
	Busy = func() bool { return false }
)

// Version ist die aktive Version, leer, wenn das Programm fehlt.
func Version(name string) string {
	return strings.TrimSpace(sys.File(filepath.Join(Root(), name, "current")))
}

// Folder ist der Ordner der aktiven Version, leer, wenn das Programm fehlt.
func Folder(name string) string {
	version := Version(name)
	if version == "" {
		return ""
	}
	return filepath.Join(Root(), name, folderName(version))
}

// Find ist der Pfad einer Datei der aktiven Version, leer, wenn sie fehlt.
func Find(name, file string) string {
	if folder := Folder(name); folder != "" && sys.IsFile(filepath.Join(folder, file)) {
		return filepath.Join(folder, file)
	}
	return ""
}

// ConnectAt ist der Pfad von Bastion Connect, wenn es mindestens diese Version hat. Kennt es einen Aufruf noch nicht, zählt es als nicht da.
func ConnectAt(least ...int) string {
	if !AtLeast(Version(Connect), least...) {
		return ""
	}
	return Find(Connect, ConnectFile)
}

func folderName(version string) string {
	return strings.Map(func(r rune) rune {
		if r < 128 && (r == '.' || r == '-' || r == '_' || r >= '0' && r <= '9' || r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z') {
			return r
		}
		return '_'
	}, version)
}

// AtLeast vergleicht die Zahlen vorn. Dahinter steht ein Teil der Prüfsumme, z. B. „1.1.0-0a1b2c“.
func AtLeast(version string, least ...int) bool {
	version, _, _ = strings.Cut(version, "-")
	parts := strings.Split(version, ".")
	if len(parts) < 2 || len(parts) > 4 {
		return false
	}
	numbers := make([]int, max(len(parts), len(least)))
	for i, part := range parts {
		n, err := strconv.Atoi(part)
		if err != nil || n < 0 {
			return false
		}
		numbers[i] = n
	}
	for i, want := range least {
		if numbers[i] != want {
			return numbers[i] > want
		}
	}
	return true
}

// ---- Vom Server ----

// Offer ist ein Zusatzprogramm, das der Server anbietet (ToolOfferDto).
type Offer struct {
	Name              string `json:"name"`
	Version           string `json:"version"`
	RuntimeIdentifier string `json:"runtimeIdentifier"`
	Sha256            string `json:"sha256"`
	SizeBytes         int64  `json:"sizeBytes"`
	Signature         string `json:"signature"`
	Now               bool   `json:"now"`
}

type installer struct {
	sync.Mutex
	later   map[string]Offer
	waiting bool
}

var install = installer{later: map[string]Offer{}}

func init() {
	if sys.Appliance() {
		return
	}
	feature.RegisterMessage("OfferTools", func(ctx context.Context, h feature.Host, args []json.RawMessage) {
		var offers []Offer
		if len(args) == 0 || sys.Unmarshal(args[0], &offers) != nil {
			return
		}
		for _, offer := range offers {
			install.take(ctx, h, offer)
		}
	})
}

// wanted: PowerShell und ffmpeg braucht nur Windows, die übrigen nur ein Gerät mit Bildschirm.
func wanted(offer Offer) bool {
	return (offer.Name == Connect || offer.Name == Screen) && offer.Version != "" && offer.Version != Version(offer.Name) && device.HasDesktop()
}

func (i *installer) take(ctx context.Context, h feature.Host, offer Offer) {
	if !wanted(offer) {
		if offer.Name == Connect || offer.Name == Screen {
			cleanUp(offer.Name)
		}
		return
	}
	// Fehlt der Bildschirmteil noch, stört das Einrichten nichts. Ein Update wartet auf das Ende der Fernwartung.
	if offer.Name == Screen && Version(Screen) != "" && Busy() {
		i.Lock()
		defer i.Unlock()
		i.later[offer.Name] = offer
		if !i.waiting {
			i.waiting = true
			logs.Info("Programme", "Das Update des Bildschirmteils wartet, bis die Fernwartung beendet ist")
			go i.wait(ctx, h)
		}
		return
	}
	i.Lock()
	defer i.Unlock()
	if !wanted(offer) { // inzwischen erledigt
		return
	}
	if err := i.install(ctx, h, offer); err != nil && ctx.Err() == nil {
		logs.Warn("Programme", "Zusatzprogramm %s %s ließ sich nicht einrichten: %v", offer.Name, offer.Version, err)
	}
}

func (i *installer) wait(ctx context.Context, h feature.Host) {
	tick := time.NewTicker(30 * time.Second)
	defer tick.Stop()
	for Busy() {
		select {
		case <-ctx.Done():
			i.Lock()
			i.waiting = false
			i.Unlock()
			return
		case <-tick.C:
		}
	}
	i.Lock()
	list := i.later
	i.later, i.waiting = map[string]Offer{}, false
	i.Unlock()
	for _, offer := range list {
		i.take(ctx, h, offer)
	}
}

// valid prüft die Signatur. Sie deckt Name, Plattform, Version und Prüfsumme ab.
func valid(offer Offer, key string) bool {
	public, err := base64.StdEncoding.DecodeString(key)
	if err != nil || len(public) != ed25519.PublicKeySize {
		return false
	}
	signature, err := base64.StdEncoding.DecodeString(offer.Signature)
	return err == nil && ed25519.Verify(public, payload(offer), signature)
}

func payload(offer Offer) []byte {
	return []byte(strings.Join([]string{"bastion-agent-tool:v1", strings.ToLower(offer.Name), strings.ToLower(offer.RuntimeIdentifier), offer.Version, strings.ToLower(offer.Sha256)}, "\n"))
}

func (i *installer) install(ctx context.Context, h feature.Host, offer Offer) error {
	if !valid(offer, publicKey()) {
		return errors.New("Signatur ungültig oder Server-Schlüssel unbekannt.")
	}
	root := filepath.Join(Root(), offer.Name)
	target := filepath.Join(root, folderName(offer.Version))
	staging, zip := target+".neu", filepath.Join(h.DataDir(), "tool-"+offer.Name+".zip")
	defer func() { os.Remove(zip); os.RemoveAll(staging) }()
	path := "/api/agent/tools/" + url.PathEscape(offer.Name) + "/" + url.PathEscape(offer.RuntimeIdentifier) + "?version=" + url.QueryEscape(offer.Version)
	logs.Info("Programme", "Lade Zusatzprogramm %s %s (%d MB) vom Server", offer.Name, offer.Version, offer.SizeBytes>>20)
	if err := h.Download(ctx, path, zip, offer.Sha256); err != nil {
		return err
	}
	os.RemoveAll(staging)
	// Benutzer müssen die Programme starten können, ändern darf sie nur root.
	if err := os.MkdirAll(root, 0o755); err != nil {
		return err
	}
	if err := extract(zip, staging); err != nil {
		return err
	}
	if offer.Name == Screen {
		if err := try(ctx, filepath.Join(staging, ScreenFile)); err != nil {
			return err
		}
	}
	os.RemoveAll(target)
	if err := os.Rename(staging, target); err != nil {
		return err
	}
	for name, text := range map[string]string{"current": offer.Version, "source": "server"} {
		if err := os.WriteFile(filepath.Join(root, name), []byte(text), 0o644); err != nil {
			return err
		}
	}
	logs.Info("Programme", "Zusatzprogramm %s %s eingerichtet", offer.Name, offer.Version)
	cleanUp(offer.Name)
	return nil
}

// ScreenFile ist die Programmdatei des Bildschirmteils.
const ScreenFile = "bastion-agent"

// try startet den Bildschirmteil einmal: Fehlt ihm etwas, bleibt die alte Version aktiv.
func try(ctx context.Context, program string) error {
	if !sys.IsFile(program) {
		return errors.New("Im Paket fehlt " + filepath.Base(program) + ".")
	}
	if code, out := sys.Run(ctx, 2*time.Minute, program, "version"); code != 0 {
		return fmt.Errorf("%s startet auf diesem Gerät nicht (Code %d): %s", filepath.Base(program), code, sys.Short(sys.LastLine(out), 200))
	}
	return nil
}

// cleanUp löscht alte Versionen. Ein laufendes Programm stört das unter Linux und macOS nicht.
func cleanUp(name string) {
	current := Folder(name)
	if current == "" || name == Screen && Busy() {
		return
	}
	entries, _ := os.ReadDir(filepath.Join(Root(), name))
	for _, e := range entries {
		if path := filepath.Join(Root(), name, e.Name()); e.IsDir() && path != current {
			os.RemoveAll(path)
		}
	}
}
