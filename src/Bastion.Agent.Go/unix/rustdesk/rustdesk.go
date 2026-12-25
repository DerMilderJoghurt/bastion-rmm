//go:build linux || darwin

// Package rustdesk richtet RustDesk nach der Vorgabe des Servers ein. Ein RustDesk, das schon vor Bastion da war, fasst es nur nach
// „Übernehmen“ an, und deinstalliert wird nur, was es selbst installiert hat.
package rustdesk

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

const (
	source         = "RustDesk"
	downloadPrefix = "https://github.com/rustdesk/rustdesk/releases/download/"
	// updateRetry: So oft schaut der Agent nach, ob die Verbindung zu Ende ist, auf die ein Update wartet.
	updateRetry = 2 * time.Minute

	modeManaged  = "managed"
	modeExisting = "existing"
	modeRemove   = "remove"

	off         = "off"
	installing  = "installing"
	waiting     = "waiting"
	ready       = "ready"
	present     = "present"
	unsupported = "unsupported"
	failed      = "failed"
)

var (
	managed = []string{"custom-rendezvous-server", "key", "relay-server", "api-server", "approve-mode", "verification-method"}
	retries = []time.Duration{10 * time.Second, 30 * time.Second, time.Minute, 5 * time.Minute, 15 * time.Minute}
)

type (
	// Package ist eine Installationsdatei des Herstellers. Kind ist dmg, deb, rpm oder suse.
	Package struct {
		Kind      string `json:"kind"`
		Url       string `json:"url"`
		Sha256    string `json:"sha256"`
		SizeBytes int64  `json:"sizeBytes"`
	}
	// config ist RustDeskConfigDto.
	config struct {
		Mode       string    `json:"mode"`
		Unattended bool      `json:"unattended"`
		Host       *string   `json:"host"`
		Key        *string   `json:"key"`
		Password   *string   `json:"password"`
		TakeOver   bool      `json:"takeOver"`
		Version    *string   `json:"version"`
		Packages   []Package `json:"packages"`
	}
	status struct {
		State   string  `json:"state"`
		Id      *string `json:"id"`
		Version *string `json:"version"`
		Own     bool    `json:"own"`
		Message *string `json:"message"`
	}
	// ownership ist, was Bastion an diesem Gerät mit RustDesk gemacht hat. Die Namen stehen so auch in der Datei des .NET-Agents.
	ownership struct {
		// Installed: von Bastion installiert, sonst übernommen.
		Installed bool
		// Applied ist die Prüfsumme der zuletzt eingetragenen Vorgabe.
		Applied *string
		// Before sind die Einstellungen vor der Übernahme, sie kommen beim Abschalten zurück.
		Before map[string]string
	}
	// program ist der Zugriff auf das installierte RustDesk. Eigene Schnittstelle, damit sich der Ablauf ohne RustDesk testen lässt.
	program interface {
		// unsupported ist der Grund, warum es auf diesem Gerät nicht geht.
		unsupported() string
		installed() bool
		// kind ist die Art der Installationsdatei, die dieses Gerät braucht.
		kind() string
		version(context.Context) string
		id(context.Context) string
		option(ctx context.Context, key string) string
		setOption(ctx context.Context, key, value string)
		// setPassword: false, solange RustDesk das Passwort noch nicht annimmt.
		setPassword(ctx context.Context, password string) bool
		// inUse: Ist gerade jemand über RustDesk mit diesem Gerät verbunden?
		inUse(context.Context) (bool, error)
		install(ctx context.Context, file string) error
		uninstall(context.Context) error
	}
	manager struct {
		program program
		gate    sync.Mutex // eine Änderung nach der anderen

		latest   sync.Mutex
		revision int
		stop     context.CancelFunc

		updatePending bool
		failed        struct {
			version, message string
			at               time.Time
		}
	}
)

var own = &manager{program: native{}}

func init() {
	if sys.Appliance() {
		return
	}
	feature.RegisterMessage("ConfigureRustDesk", func(ctx context.Context, h feature.Host, args []json.RawMessage) {
		var c config
		if len(args) == 0 || sys.Unmarshal(args[0], &c) != nil {
			return
		}
		own.configure(ctx, c, func(s status) error { return h.Invoke(nil, "ReportRustDesk", s) })
	})
}

func (m *manager) renew(ctx context.Context) (revision int, retry context.Context) {
	m.latest.Lock()
	defer m.latest.Unlock()
	m.revision++
	if m.stop != nil {
		m.stop()
	}
	retry, m.stop = context.WithCancel(ctx)
	return m.revision, retry
}

func (m *manager) current(revision int) bool {
	m.latest.Lock()
	defer m.latest.Unlock()
	return m.revision == revision
}

// configure: Nur die neueste Vorgabe zählt. Eine laufende Installation wird zu Ende geführt.
func (m *manager) configure(ctx context.Context, c config, report func(status) error) {
	revision, retry := m.renew(ctx)
	for attempt := 0; ; attempt++ {
		m.gate.Lock()
		if !m.current(revision) {
			m.gate.Unlock()
			return
		}
		s := m.apply(ctx, c, report)
		pending := m.updatePending
		m.gate.Unlock()
		if err := report(s); err != nil {
			logs.Warn(source, "Stand von RustDesk nicht gemeldet: %v", err)
			return
		}
		if s.State != waiting && !pending {
			return
		}
		pause := retries[min(attempt, len(retries)-1)]
		if pending {
			pause = updateRetry
		}
		select {
		case <-retry.Done():
			return
		case <-time.After(pause):
		}
	}
}

// Release nimmt beim Entfernen des Agents den Zugriff zurück, denn danach verwaltet ihn niemand mehr.
func Release(ctx context.Context) error { return own.release(ctx) }

func (m *manager) release(ctx context.Context) error {
	if m.load() == nil {
		return nil
	}
	m.renew(ctx)
	m.gate.Lock()
	defer m.gate.Unlock()
	_, err := m.off(ctx, false)
	return err
}

func (m *manager) apply(ctx context.Context, c config, report func(status) error) status {
	m.updatePending = false
	var s status
	var err error
	switch c.Mode {
	case modeManaged:
		s, err = m.manage(ctx, c, report)
	case modeExisting:
		if s = m.status(ctx, ready, false, ""); !m.program.installed() {
			s = status{State: failed, Message: sys.Ptr("RustDesk ist auf diesem Gerät nicht mehr installiert.")}
		}
	default:
		s, err = m.off(ctx, c.Mode == modeRemove)
	}
	if err != nil {
		logs.Warn(source, "%v", err)
		o := m.load()
		return status{State: failed, Own: o != nil && o.Installed, Message: sys.Ptr(err.Error())}
	}
	return s
}

func (m *manager) status(ctx context.Context, state string, own bool, message string) status {
	if !m.program.installed() {
		return status{State: state, Own: own, Message: sys.Str(message)}
	}
	return status{state, sys.Str(m.program.id(ctx)), sys.Str(m.program.version(ctx)), own, sys.Str(message)}
}

func (m *manager) manage(ctx context.Context, c config, report func(status) error) (status, error) {
	if why := m.program.unsupported(); why != "" {
		return status{State: unsupported, Message: &why}, nil
	}
	o, note, wanted := m.load(), "", sys.Val(c.Version)
	switch {
	case !m.program.installed():
		// War es übernommen und wurde inzwischen entfernt, ist die neue Installation unsere.
		o = &ownership{Installed: true}
		if err := m.save(o); err != nil {
			return status{}, err
		}
		if err := m.install(ctx, c, report); err != nil {
			return status{}, err
		}
	case o == nil:
		if !c.TakeOver {
			return m.status(ctx, present, false, ""), nil
		}
		o = &ownership{Before: map[string]string{}}
		for _, key := range managed {
			o.Before[key] = m.program.option(ctx, key)
		}
		if err := m.save(o); err != nil {
			return status{}, err
		}
		logs.Info(source, "Vorhandenes RustDesk wird von Bastion übernommen")
	case o.Installed && older(m.program.version(ctx), wanted):
		// Das Update beendet RustDesk. Eine laufende Verbindung soll das nicht treffen.
		busy, err := m.program.inUse(ctx)
		if err != nil {
			return status{}, err
		}
		if busy {
			m.updatePending = true
			note = "Das Update auf " + wanted + " wartet, bis die laufende RustDesk-Verbindung endet."
		} else if err := m.install(ctx, c, report); err != nil {
			if !m.program.installed() {
				return status{}, err
			}
			// Die bisherige Version ist noch da und bleibt benutzbar.
			logs.Warn(source, "Update auf %s: %v", wanted, err)
			note = "Das Update auf " + wanted + " hat nicht geklappt, die bisherige Version läuft weiter. " + err.Error()
		}
	}
	for _, option := range options(c) {
		if m.program.option(ctx, option.key) == option.value {
			continue
		}
		m.program.setOption(ctx, option.key, option.value)
		if m.program.option(ctx, option.key) != option.value {
			return status{}, errors.New("RustDesk hat die Einstellung „" + option.key + "“ nicht übernommen.")
		}
	}
	if print := fingerprint(c); sys.Val(o.Applied) != print {
		if c.Unattended {
			if c.Password == nil {
				return status{}, errors.New("Das Passwort fehlt.")
			}
			if !m.program.setPassword(ctx, *c.Password) {
				return m.status(ctx, waiting, o.Installed, "RustDesk nimmt das Passwort noch nicht an. Der Agent versucht es weiter, meist klappt es, sobald sich jemand am Gerät anmeldet."), nil
			}
		}
		o.Applied = &print
		if err := m.save(o); err != nil {
			return status{}, err
		}
		logs.Info(source, "RustDesk eingerichtet (%s)", map[bool]string{true: "unbeaufsichtigt", false: "mit Abfrage"}[c.Unattended])
	}
	return m.status(ctx, ready, o.Installed, note), nil
}

// off nimmt zurück, was Bastion getan hat. Mit foreign verschwindet auch ein RustDesk, das nicht von Bastion ist.
func (m *manager) off(ctx context.Context, foreign bool) (status, error) {
	o := m.load()
	if o == nil && !foreign {
		return status{State: off}, nil
	}
	if m.program.installed() {
		if foreign || o.Installed {
			if err := m.program.uninstall(ctx); err != nil {
				return status{}, err
			}
			logs.Info(source, "RustDesk deinstalliert")
		} else {
			// Das Passwort von Bastion soll nicht weiter gelten. Nimmt RustDesk gerade keins an, bleibt nur die Abfrage.
			var b [16]byte
			_, _ = rand.Read(b[:])
			replaced := m.program.setPassword(ctx, hex.EncodeToString(b[:]))
			for key, value := range o.Before {
				if key == "approve-mode" && !replaced {
					value = "click"
				}
				m.program.setOption(ctx, key, value)
			}
			logs.Info(source, "RustDesk bleibt installiert, das Passwort von Bastion gilt nicht mehr")
		}
	}
	_ = os.Remove(m.file())
	return status{State: off}, nil
}

type option struct{ key, value string }

func options(c config) []option {
	approve := "click"
	if c.Unattended {
		approve = "password"
	}
	return []option{{"custom-rendezvous-server", sys.Val(c.Host)}, {"key", sys.Val(c.Key)}, {"relay-server", ""}, {"api-server", ""}, {"approve-mode", approve},
		// Sonst gälte zusätzlich das wechselnde Passwort aus dem RustDesk-Fenster.
		{"verification-method", "use-permanent-password"}}
}

func (m *manager) install(ctx context.Context, c config, report func(status) error) error {
	version := sys.Val(c.Version)
	// Die Vorgabe kommt bei jedem Verbinden neu, eine gescheiterte Installation soll sich nicht jedes Mal wiederholen.
	if m.failed.message != "" && m.failed.version == version && time.Since(m.failed.at) < 10*time.Minute {
		return errors.New(m.failed.message)
	}
	var found *Package
	for i := range c.Packages {
		if c.Packages[i].Kind == m.program.kind() {
			found = &c.Packages[i]
			break
		}
	}
	if found == nil {
		return errors.New("Für dieses Gerät gibt es kein RustDesk-Paket.")
	}
	_ = report(status{State: installing, Own: true})
	logs.Info(source, "Installiere RustDesk %s", version)
	ending := ".rpm"
	if found.Kind == "deb" || found.Kind == "dmg" {
		ending = "." + found.Kind
	}
	file := filepath.Join(sys.DataDir(), "rustdesk-setup"+ending)
	defer os.Remove(file)
	err := download(ctx, http.DefaultClient, *found, file)
	if err == nil {
		err = m.program.install(ctx, file)
	}
	if err == nil {
		m.failed.message = ""
		return nil
	}
	err = fmt.Errorf("Installation gescheitert: %w", err)
	m.failed.version, m.failed.message, m.failed.at = version, err.Error(), time.Now()
	// Installiert es jemand danach von Hand, gehört es nicht Bastion.
	if !m.program.installed() {
		_ = os.Remove(m.file())
	}
	return err
}

// download holt die Datei nur vom Hersteller und nur mit der Prüfsumme, die der Server vorgibt.
func download(ctx context.Context, client *http.Client, p Package, file string) error {
	if !strings.HasPrefix(p.Url, downloadPrefix) {
		return errors.New("Die Adresse gehört nicht zum Hersteller.")
	}
	ctx, stop := context.WithTimeout(ctx, time.Hour)
	defer stop()
	r, err := http.NewRequestWithContext(ctx, http.MethodGet, p.Url, nil)
	if err != nil {
		return err
	}
	answer, err := client.Do(r)
	if err != nil {
		return err
	}
	defer answer.Body.Close()
	if answer.StatusCode != http.StatusOK {
		return errors.New("Der Download antwortet mit " + answer.Status + ".")
	}
	out, err := os.OpenFile(file, os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0o600)
	if err != nil {
		return err
	}
	sum := sha256.New()
	_, err = io.Copy(io.MultiWriter(out, sum), io.LimitReader(answer.Body, 1<<30))
	if closed := out.Close(); err == nil {
		err = closed
	}
	if err != nil {
		return err
	}
	if !strings.EqualFold(hex.EncodeToString(sum.Sum(nil)), p.Sha256) {
		return errors.New("Die Prüfsumme der Datei stimmt nicht.")
	}
	return nil
}

func older(installed, wanted string) bool {
	a, b := numbers(installed), numbers(wanted)
	if a == nil || b == nil {
		return false
	}
	for i := range max(len(a), len(b)) {
		at := func(list []int) int {
			if i < len(list) {
				return list[i]
			}
			return -1
		}
		if at(a) != at(b) {
			return at(a) < at(b)
		}
	}
	return false
}

func numbers(version string) (list []int) {
	parts := strings.Split(version, ".")
	if len(parts) < 2 || len(parts) > 4 {
		return nil
	}
	for _, part := range parts {
		n, err := strconv.Atoi(part)
		if err != nil || n < 0 {
			return nil
		}
		list = append(list, n)
	}
	return list
}

// fingerprint ist dieselbe Prüfsumme wie im .NET-Agent: Nach dem Wechsel gilt eine unveränderte Vorgabe als eingetragen.
func fingerprint(c config) string {
	mode, password := "False", ""
	if c.Unattended {
		mode, password = "True", sys.Val(c.Password)
	}
	sum := sha256.Sum256([]byte(mode + "\n" + sys.Val(c.Host) + "\n" + sys.Val(c.Key) + "\n" + password))
	return hex.EncodeToString(sum[:])
}

func (m *manager) file() string { return filepath.Join(sys.DataDir(), "rustdesk.json") }

func (m *manager) load() (o *ownership) {
	sys.Load(m.file(), &o)
	return o
}

func (m *manager) save(o *ownership) error { return sys.Save(m.file(), o) }
