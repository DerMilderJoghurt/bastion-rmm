//go:build linux || darwin

package main

import (
	"context"
	"debug/buildinfo"
	"errors"
	"net"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/screen"
	"bastion-agent/unix/sys"
)

// Der Wechsel vom .NET-Agent hierher und zurück. Hin geht es mit einem gewöhnlichen Update: Der .NET-Agent lädt dieses Programm, prüft es,
// tauscht sich aus, und sein Wächter tauscht zurück, wenn sich hier niemand meldet. Danach bleibt sein Programm liegen, damit ein Gerät
// auch später noch zurück kann. Bis der Bildschirmteil geladen ist, übernimmt es auch dessen Arbeit.

const oldSuffix = "-dotnet"

func oldAgent() string { return ownProgram + oldSuffix }

func init() {
	keepOld = func(previous string) {
		// Ein eigenes Programm trägt die Angaben des Go-Compilers, das des .NET-Agents nicht.
		if _, err := buildinfo.ReadFile(previous); err == nil || !tool.Exists(previous) {
			return
		}
		// Der Wächter läuft noch einen Moment aus der alten Datei, deshalb nur ein zweiter Name.
		if err := duplicate(previous, oldAgent()); err != nil {
			logs.Warn("Update", "Der bisherige Agent ließ sich nicht aufheben: %v", err)
			return
		}
		logs.Info("Update", "Der bisherige Agent bleibt als %s liegen", oldAgent())
	}
	feature.OnStart(func(context.Context, feature.Host) {
		reportReady()
		for _, rest := range []string{".old", ".failed"} { // so nennt der .NET-Agent, was er beiseitelegt
			_ = os.Remove(ownProgram + rest)
		}
	})

	program := screen.Program
	screen.Program = func() string {
		if found := program(); found != "" || !screen.Fits(oldVersion()) {
			return found
		}
		return oldAgent()
	}
	if !completeHere() {
		return
	}
	feature.RegisterSection(feature.Section{Field: "oldAgent", Sum: "", Collect: func() (any, error) {
		if text := oldVersion(); text != "" {
			return text, nil
		}
		return nil, nil
	}})
	feature.RegisterAction("agent.old", func(_ context.Context, h feature.Host, r feature.Request) feature.Result {
		a, ok := h.(*agent)
		to := oldVersion()
		if !ok || to == "" {
			return feature.Failed("Der bisherige Agent liegt auf diesem Gerät nicht mehr.")
		}
		run, err := a.updater.claim(to)
		if err != nil {
			return feature.Failed(err.Error())
		}
		logs.Warn("Update", "%s stellt das Gerät auf den bisherigen Agent %s zurück", r.RequestedBy, to)
		go func() {
			if err := a.updater.goBack(a.stopped, run); err != nil {
				logs.Warn("Update", "Zurückstellen auf %s gescheitert: %v", to, err)
				a.updater.report(to, "failed", err.Error())
			}
		}()
		return feature.Done("Das Gerät wechselt zurück auf den bisherigen Agent " + to + ".")
	})
	feature.OnUninstall(func() error { removeTraces(); return nil })
}

// completeHere: Ein vollständiger Agent ist er nur dort, wo er alles darf.
func completeHere() bool { return sys.Mac || sys.IsDir("/run/systemd/system") && !sys.Appliance() }

// reportReady sagt systemd, dass der Agent läuft. Der Dienst des .NET-Agents (Type=notify) wartet darauf und bräche den Start sonst ab.
func reportReady() {
	address := os.Getenv("NOTIFY_SOCKET")
	if address == "" {
		return
	}
	_ = os.Unsetenv("NOTIFY_SOCKET") // geht die gestarteten Programme nichts an
	if strings.HasPrefix(address, "@") {
		address = "\x00" + address[1:]
	}
	conn, err := net.DialUnix("unixgram", nil, &net.UnixAddr{Name: address, Net: "unixgram"})
	if err == nil {
		_, err = conn.Write([]byte("READY=1"))
		conn.Close()
	}
	if err != nil {
		logs.Warn("Agent", "systemd nicht erreichbar: %v", err)
	}
}

var known struct {
	sync.Mutex
	at      time.Time
	version string
}

// oldVersion ist die Version des aufgehobenen Agents, leer, wenn es keinen gibt.
func oldVersion() string {
	info, err := os.Stat(oldAgent())
	if err != nil {
		return ""
	}
	known.Lock()
	defer known.Unlock()
	if known.version != "" && known.at.Equal(info.ModTime()) {
		return known.version
	}
	text, err := tool.Output(time.Minute, oldAgent(), "version")
	if text = strings.TrimSpace(text); err != nil || !tool.ValidVersion(text) {
		return ""
	}
	known.at, known.version = info.ModTime(), text
	return text
}

// claim belegt das Update, damit nicht gleichzeitig eines vom Server läuft.
func (u *updater) claim(to string) (*updateRun, error) {
	u.mu.Lock()
	defer u.mu.Unlock()
	if u.busy != nil {
		return nil, errors.New("Es läuft gerade ein Update des Agents. Bitte danach noch einmal versuchen.")
	}
	u.busy = &updateRun{version: to, since: time.Now(), cancel: func() {}, done: make(chan struct{}), installing: true}
	return u.busy, nil
}

// goBack stellt das Gerät auf den aufgehobenen .NET-Agent zurück. Abgesichert ist das wie jedes Update: Meldet er sich nicht, kommt dieser
// Agent wieder.
func (u *updater) goBack(ctx context.Context, run *updateRun) (err error) {
	c, old, to := u.cfg, oldAgent(), run.version
	defer func() {
		close(run.done)
		if err != nil {
			u.mu.Lock()
			u.busy = nil
			u.mu.Unlock()
		}
	}()
	u.report(to, "testing", "")
	if err := tryProgram(ctx, old, to); err != nil {
		return err
	}
	hold, stop := context.WithTimeout(ctx, holdLimit)
	release, ok := feature.BeforeUpdate(hold)
	stop()
	if !ok {
		return errors.New("Auf dem Gerät läuft noch eine Installation. Bitte danach noch einmal versuchen.")
	}
	defer func() {
		if err != nil {
			release()
		}
	}()
	u.report(to, "installing", "")
	installed := c.program()
	staged, previous := installed+".new", previousOf(installed)
	// Ein zweiter Name für dieselbe Datei. Kein Update schreibt in sie hinein, die aufgehobene bleibt also für das nächste Mal.
	if err := duplicate(old, staged); err != nil {
		return err
	}
	defer os.Remove(staged)
	if err := duplicate(installed, previous); err != nil {
		return err
	}
	if err := writeJSON(c.updateFile("probation.json"), probation{version, to, installed, time.Now().UTC()}); err != nil {
		return err
	}
	if err = startGuard(c, previous); err == nil {
		err = os.Rename(staged, installed)
	}
	if err != nil {
		c.confirmUpdate()
		return err
	}
	syncFolder(filepath.Dir(installed))
	logs.Info("Update", "Agent %s ist eingesetzt, starte neu", to)
	u.agent.reexec.Store(true)
	u.agent.leave()
	return nil
}

// removeTraces nimmt mit, was der .NET-Agent und seine Teile außerhalb der Ordner des Agents hinterlassen, wie uninstall.sh.
func removeTraces() {
	p, err := newPlace("")
	if err != nil || p.program != ownProgram {
		return
	}
	if sys.Mac {
		// Die Freigaben in „Datenschutz & Sicherheit“, solange macOS das Programm noch kennt.
		_, _ = tool.Output(20*time.Second, "/usr/bin/tccutil", "reset", "All", "rmm.bastion.remote")
	}
	entries, _ := os.ReadDir(filepath.Dir(ownProgram))
	for _, e := range entries {
		if e.Name() != programName {
			_ = os.RemoveAll(filepath.Join(filepath.Dir(ownProgram), e.Name()))
		}
	}
	homes := []string{"/root", "/home/*"}
	remove := []string{"/run/bastion-agent", "/tmp/bastion-brew-*", "/tmp/bastion-cron-*", "/tmp/CoreFxPipe_bastion-*"}
	windows := ".config/Bastion"
	if sys.Mac {
		homes = []string{"/var/root", "/Users/*"}
		remove = append(remove, "/var/run/bastion-agent", "/Library/Logs/BastionRMM", "/tmp/bastion-rustdesk-*")
		windows = "Library/Application Support/Bastion"
	}
	for _, home := range homes {
		remove = append(remove, home+"/.net/bastion-agent*", home+"/"+windows+"/agent-window*.json", home+"/.local/share/bastion/remote-desktop")
	}
	for _, pattern := range remove {
		found, _ := filepath.Glob(pattern)
		for _, path := range found {
			_ = os.RemoveAll(path)
		}
	}
	for _, home := range homes {
		for _, folder := range []string{"/.net", "/" + windows, "/.local/share/bastion"} {
			found, _ := filepath.Glob(home + folder)
			for _, path := range found {
				_ = os.Remove(path) // nur, wenn nichts mehr darin liegt
			}
		}
	}
}
