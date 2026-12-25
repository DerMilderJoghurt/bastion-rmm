//go:build unix

package basics

import (
	"context"
	"errors"
	"fmt"
	"net"
	"regexp"
	"strings"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

var consoleOption = regexp.MustCompile(`^([A-Za-z0-9][A-Za-z0-9.\-]{0,62}):([0-9]{1,9})$`)

var pvesh = "/usr/bin/pvesh"

// console öffnet die Konsole einer Proxmox-VM: Proxmox macht einen VNC-Port auf, der Agent reicht ihn unverändert durch. Der Browser bekommt
// zuerst das Einmal-Kennwort als JSON-Text.
func console(ctx context.Context, _ feature.Host, c feature.Channel, option string) error {
	fail := func(message string) error { return c.SendText(sys.JSON(map[string]string{"error": message})) }
	m := consoleOption.FindStringSubmatch(option)
	if m == nil || !sys.IsFile(pvesh) {
		return fail("Ungültige VM oder kein Proxmox-Host.")
	}
	node, vm := m[1], m[2]
	code, out, errs := sys.Command{File: pvesh, Timeout: 30 * time.Second,
		Args: []string{"create", "/nodes/" + node + "/qemu/" + vm + "/vncproxy", "--generate-password", "1", "--output-format", "json"}}.Split(ctx)
	if code == -1 && errs == sys.Timeout {
		return fail("pvesh hat nicht rechtzeitig geantwortet.")
	}
	proxy, _ := sys.Parse(out)
	port, _ := sys.Int(proxy.Get("port").Text())
	if code != 0 || port <= 0 || port > 65535 {
		if errs = strings.TrimSpace(errs); errs == "" {
			errs = "Proxmox hat keinen VNC-Zugang geöffnet (läuft die VM?)."
		}
		return fail(errs)
	}
	conn, err := dialVnc(ctx, fmt.Sprintf("127.0.0.1:%d", port))
	if err != nil {
		return fail("Der VNC-Port der VM ist nicht erreichbar: " + err.Error())
	}
	defer conn.Close()
	logs.Info("Konsole", "VM-Konsole für %s/%s auf Port %d geöffnet", node, vm, port)
	defer logs.Info("Konsole", "VM-Konsole für %s/%s beendet", node, vm)
	password := proxy.Get("password").Text()
	if password == "" {
		password = proxy.Get("ticket").Text()
	}
	if err := c.SendText(sys.JSON(map[string]string{"password": password, "vmid": vm})); err != nil {
		return err
	}
	ctx, stop := context.WithCancel(ctx)
	defer stop()
	go func() {
		defer stop()
		for {
			data, err := c.Receive(ctx)
			if err != nil {
				return
			}
			if _, err := conn.Write(data); err != nil {
				return
			}
		}
	}()
	// Endet die Seite des Browsers, muss auch das Lesen von der VM enden.
	context.AfterFunc(ctx, func() { conn.Close() })
	buffer := make([]byte, 64<<10)
	for {
		n, err := conn.Read(buffer)
		if n > 0 && c.SendRaw(buffer[:n]) != nil || err != nil {
			return nil
		}
	}
}

// dialVnc versucht es ein paar Sekunden lang: vncproxy braucht einen Moment, bis es horcht.
func dialVnc(ctx context.Context, address string) (net.Conn, error) {
	var dialer net.Dialer
	for attempt := 0; ; attempt++ {
		conn, err := dialer.DialContext(ctx, "tcp", address)
		if err == nil {
			return conn, nil
		}
		if attempt >= 20 || ctx.Err() != nil {
			var op *net.OpError
			if errors.As(err, &op) {
				err = op.Err
			}
			return nil, err
		}
		select {
		case <-ctx.Done():
		case <-time.After(250 * time.Millisecond):
		}
	}
}
