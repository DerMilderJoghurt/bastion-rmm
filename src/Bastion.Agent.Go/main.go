// Ältere Fernwartungskarten zeigen Zertifikate mit einer negativen Seriennummer, die Go sonst schon beim Lesen ablehnt:
//go:debug x509negativeserial=1

// Bastion Agent für Systeme, auf denen .NET nicht läuft: OPNsense und andere mit FreeBSD, NAS, Router, Linux ohne systemd, 32 Bit.
// Er spricht dasselbe Protokoll wie der große Agent (src/Bastion.Agent), kann aber weniger. Was er kann, steht in README.md.
package main

import (
	"context"
	"encoding/json"
	"fmt"
	"os"
	"os/signal"
	"path/filepath"
	"syscall"
	"time"

	"bastion-agent/logs"
	"bastion-agent/tool"
)

// Beim Bauen gesetzt (build.sh): dieselbe Nummer wie beim .NET-Agent und die Kennung des Pakets.
var (
	version = "0.0.0"
	rid     = ""
)

func main() { os.Exit(run(os.Args[1:])) }

func run(args []string) int {
	command := "run"
	if len(args) > 0 {
		command = args[0]
	}
	switch command {
	case "version", "--version":
		fmt.Println(version)
		return 0
	case "rid":
		fmt.Println(ownRid())
		return 0
	case "help", "--help", "-h":
		fmt.Println("bastion-agent [run | start | stop | status | version | rid | trial-connection | inventory | install | uninstall]")
		return 0
	}

	switch command {
	case "detach":
		return detachCommand(args[1:])
	case "install":
		return installCommand(args[1:])
	case "truenas-task":
		return trueNASTask(args[1:])
	}

	cfg, err := loadConfig()
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	switch command {
	case "run":
		return runAgent(cfg)
	case "trial-connection":
		return trialCommand(cfg)
	case "guard-update":
		cfg.openLog(true)
		return guardCommand(cfg)
	case "opn-change":
		return opnChangeCommand(cfg)
	case "inventory":
		// Zum Nachsehen am Gerät: genau das, was an den Server ginge.
		out, _ := json.MarshalIndent(collectInventory(context.Background(), true), "", "  ")
		fmt.Println(string(out))
		return 0
	case "uninstall":
		return uninstallCommand(cfg, args[1:])
	case "start":
		return startCommand(cfg)
	case "stop":
		return stopCommand(cfg)
	case "status":
		return statusCommand(cfg)
	case "supervise":
		return superviseCommand(cfg)
	case "watch":
		return watchCommand(cfg)
	}
	fmt.Fprintf(os.Stderr, "Unbekannter Befehl: %s\n", command)
	return 2
}

func runAgent(cfg *config) int {
	cfg.openLog(false)
	if cfg.ServerURL == "" {
		logs.Error("Agent", "In %s fehlt die Server-Adresse.", cfg.file)
		return 1
	}
	if other := otherInstance(cfg); other != 0 {
		logs.Error("Agent", "Der Agent läuft schon (Prozess %d).", other)
		return 1
	}
	logs.Info("Agent", "Bastion Agent %s (%s) startet auf %s", version, ownRid(), osDescription())
	cfg.guardBegin()
	writePid(cfg)

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	os.Remove(cfg.path(uninstallMark))
	os.Remove(cfg.path(removalFile)) // eine frühere Deinstallation ist nicht fertig geworden
	a := newAgent(cfg)
	a.updater.started()
	stop := make(chan os.Signal, 2)
	signal.Notify(stop, syscall.SIGTERM, syscall.SIGINT)
	// Nicht ignorieren, das erbten alle aufgerufenen Programme samt der Shells.
	signal.Notify(make(chan os.Signal, 1), syscall.SIGHUP, syscall.SIGPIPE)
	go func() {
		<-stop
		a.stopping()
		a.removed()
		cancel()
		// Mehr Zeit gibt kaum ein System beim Herunterfahren.
		time.Sleep(8 * time.Second)
		cfg.guardEnded("")
		removePid(cfg)
		os.Exit(0)
	}()
	go a.watchHang()
	a.run(ctx)
	if a.reexec.Load() {
		restartSelf(cfg)
	}
	cfg.guardEnded("")
	removePid(cfg)
	logs.Info("Agent", "Agent beendet")
	return 0
}

// restartSelf startet die Programmdatei am selben Platz neu. Der Prozess behält seine Nummer, deshalb merkt keine Dienstverwaltung etwas davon.
func restartSelf(cfg *config) {
	exe := cfg.program()
	logs.Close()
	if err := syscall.Exec(exe, append([]string{exe}, os.Args[1:]...), os.Environ()); err != nil {
		cfg.openLog(false)
		logs.Error("Agent", "Neustart des Agents gescheitert: %v", err)
	}
}

func (c *config) openLog(guard bool) {
	logs.Open(c.logFolder(), c.LogMegabytes, guard)
}

func (c *config) logFolder() string { return tool.FirstOf(c.LogDirectory, c.path("log")) }

func (c *config) program() string { return ownProgram }

// ownProgram steht vor dem ersten Update fest, denn danach nennt das System für den laufenden Prozess die alte Datei.
var ownProgram = func() string {
	exe, err := os.Executable()
	if err != nil {
		return os.Args[0]
	}
	if real, err := filepath.EvalSymlinks(exe); err == nil {
		return real
	}
	return exe
}()
