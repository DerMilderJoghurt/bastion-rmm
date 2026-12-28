//go:build !windows

package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
)

func platformMain(ctx context.Context, args []string) int {
	command, rest := "", args
	if len(args) > 0 {
		command, rest = args[0], args[1:]
	}
	var err error
	switch {
	case command == "" || command == "list":
		showList(newWatcher(dialStatus, func() {}).ready(), nil)
	case command == "service" && len(rest) == 0:
		err = runService(ctx)
	case command == "agent" && len(rest) == 0:
		if runForAgent(ctx, os.Stdin) != nil { // Fehler stehen auf der Webseite
			return 1
		}
		return 0
	case command == "tray" && len(rest) == 0:
		return runTray()
	case command == "panel" && len(rest) == 0:
		if !loadDesktop() {
			return 1
		}
		return runPanel()
	case command == "remote" && len(rest) == 0:
		if !loadDesktop() {
			return 1
		}
		return runRemote()
	case (command == "chat" || command == "chat-window") && len(rest) == 0:
		if command == "chat-window" {
			return runChatWindow()
		}
		if !loadDesktop() {
			return 1
		}
		return runChatNotice(false)
	case command == "restart" && len(rest) == 0:
		if !loadDesktop() {
			return 1
		}
		return runRestart()
	case command == "message" && len(rest) == 0:
		if !loadDesktop() {
			return 1
		}
		return runMessage()
	case command == "ask" && len(rest) == 1:
		return ask(rest[0])
	case command == "in-terminal" && len(rest) > 1:
		return inTerminal(rest[0], rest[1:])
	case command == "add-server" && len(rest) == 1:
		if err := addServer(rest[0]); err != nil { // läuft im Paketmanager, dort gibt es kein Fenster
			fmt.Fprintln(os.Stderr, err)
			return 1
		}
		return 0
	case command == "status":
		for _, s := range newWatcher(dialStatus, func() {}).ready().list() {
			fmt.Println(s.Slot, s.Device, tr(s.label()), s.Address, s.Routes)
		}
		return 0
	case command == "version" || command == "--version":
		fmt.Println(appName, version)
		return 0
	case command == "direct" && len(rest) == 1:
		var o Order
		if o, err = orderFromArg(rest[0]); err == nil {
			err = o.run(ctx)
		}
	case command == "agent-link" && len(rest) == 0: // aus dem Startmenü
		showList(newWatcher(dialStatus, func() {}).ready(), nil)
	case command == "agent-link" && len(rest) == 1:
		err = openWithAgent(rest[0])
	case command == "open" && len(rest) == 1:
		err = open(ctx, rest[0])
	default:
		fmt.Fprintln(os.Stderr, tr("Aufruf: bastion-connect [list|status|version|open <Link>]"))
		return 2
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, tr(err.Error()))
		if command != "service" {
			showError("Verbindung nicht möglich", err)
		}
		return 1
	}
	return 0
}

// ready sucht einmal, bevor etwas angezeigt wird.
func (w *Watcher) ready() *Watcher {
	w.look()
	return w
}

func open(ctx context.Context, link string) error {
	r, err := parseLink(link)
	if err != nil {
		return err
	}
	if r.Add {
		return addThisComputer(ctx, r)
	}
	if r.isVPN() {
		startTray()
		return askService(r)
	}
	return r.run(ctx)
}

// addServer trägt den Server ein, der im Paket steht. Bereits eingetragene bleiben.
func addServer(path string) error {
	data, err := os.ReadFile(path)
	if err != nil {
		return err
	}
	var s Server
	if json.Unmarshal(data, &s) != nil {
		return errors.New("Im Paket fehlt die Adresse des Servers. Bitte in Bastion neu herunterladen.")
	}
	if s.URL, err = normalizeURL(s.URL); err != nil {
		return err
	}
	settings := loadSettings().with(s)
	config, _ := json.MarshalIndent(settings, "", "  ")
	if err := os.MkdirAll(filepath.Dir(settingsPath()), 0o755); err != nil {
		return err
	}
	if err := os.WriteFile(settingsPath(), append(config, '\n'), 0o644); err != nil {
		return err
	}
	// Klappt das nicht, geht alles andere trotzdem: In Bastion lässt sich der Computer auch von Hand hinzufügen.
	if err := claimComputer(settings.Servers[0], s.Claim); err != nil {
		fmt.Fprintln(os.Stderr, "Computer nicht in Bastion eingetragen:", err)
	} else if s.Claim != "" {
		fmt.Println("Der Computer steht jetzt in Bastion in deinem Profil.")
	}
	return nil
}
