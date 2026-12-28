// Bastion Connect: Programm für den PC des Technikers. Bastion öffnet es über Links der Form
// bastion-connect://open?server=…&mode=…&ticket=…; es baut dann SSH, RDP oder ein VPN zum Gerät auf.
package main

import (
	"context"
	_ "embed"
	"errors"
	"net/url"
	"os"
	"os/signal"
	"slices"
	"strings"
	"syscall"
)

//go:embed VERSION
var versionFile string

var version = strings.TrimSpace(versionFile)

const (
	appName     = "Bastion Connect"
	agentName   = "Bastion RMM Agent"
	adapterName = "Bastion VPN"
	urlScheme   = "bastion-connect"
)

// Request ist der Inhalt eines Links.
type Request struct {
	Server string `json:"server"`
	Mode   string `json:"mode"`
	Ticket string `json:"ticket"`
	// Add: nichts verbinden, nur diesen Computer beim Benutzer eintragen, siehe computer.go.
	Add bool `json:"-"`
}

func parseLink(link string) (Request, error) {
	u, err := url.Parse(link)
	if err != nil || u.Scheme != urlScheme || strings.Trim(u.Host+u.Path, "/") != "open" {
		return Request{}, errors.New("Unbekannter Link.")
	}
	q := u.Query()
	r := Request{Server: q.Get("server"), Mode: q.Get("mode"), Ticket: q.Get("ticket"), Add: q.Get("add") == "1"}
	return r, r.validate()
}

func (r Request) validate() error {
	if !slices.Contains([]string{"ssh", "rdp", "device", "network"}, r.Mode) || len(r.Ticket) != 64 || strings.Trim(r.Ticket, "0123456789abcdef") != "" {
		return errors.New("Unbekannter Link.")
	}
	return nil
}

func (r Request) isVPN() bool { return r.Mode == "device" || r.Mode == "network" }

// run löst das Ticket ein und bleibt, bis die Verbindung endet. Fehler stehen danach auch auf der Webseite.
func (r Request) run(ctx context.Context) error {
	server, err := findServer(r.Server)
	if err != nil {
		return err
	}
	return r.runWith(ctx, server)
}

func (r Request) runWith(ctx context.Context, server Server) error {
	link, err := Dial(ctx, server, r.Ticket)
	if err != nil {
		return err
	}
	defer link.Close()
	if link.Config.Mode != r.Mode {
		err = errors.New("Der Server hat etwas anderes geschickt als angefordert.")
	} else if r.isVPN() {
		err = runVPN(ctx, link, server)
	} else {
		err = runForward(ctx, link)
	}
	if err != nil {
		link.Report(State{State: "error", Message: err.Error()})
	} else {
		link.Report(State{State: "ended", Message: "Getrennt."})
	}
	return nil
}

func main() {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	os.Exit(platformMain(ctx, os.Args[1:]))
}
