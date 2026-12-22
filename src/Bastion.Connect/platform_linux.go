package main

// Linux dient zum Testen des Tunnels: bastion-connect open <Link>. Ein Setup gibt es nur für Windows.

import (
	"context"
	"fmt"
	"net"
	"os"
	"os/exec"
	"strconv"

	"golang.zx2c4.com/wireguard/tun"
)

func settingsPath() string {
	if p := os.Getenv("BASTION_CONNECT_CONFIG"); p != "" {
		return p
	}
	return "/etc/bastion-connect.json"
}

func platformMain(ctx context.Context, args []string) int {
	var err error
	switch {
	case len(args) == 1 && args[0] == "agent":
		err = runForAgent(ctx, os.Stdin)
	case len(args) == 2 && args[0] == "direct":
		var o Order
		if o, err = orderFromArg(args[1]); err == nil {
			err = o.run(ctx)
		}
	case len(args) == 2 && args[0] == "open":
		var r Request
		if r, err = parseLink(args[1]); err == nil {
			err = r.run(ctx)
		}
	default:
		fmt.Println("bastion-connect", version, "\nAufruf: bastion-connect open <Link>")
		return 2
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	return 0
}

func openTun(plan Plan) (tun.Device, error) {
	dev, err := tun.CreateTUN("bastion0", mtu)
	if err != nil {
		return nil, err
	}
	cmds := [][]string{{"addr", "add", ownAddress.String() + "/32", "dev", "bastion0"}, {"link", "set", "bastion0", "up"}}
	for _, p := range plan.Prefixes() {
		cmds = append(cmds, []string{"route", "add", p.String(), "dev", "bastion0"})
	}
	for _, c := range cmds {
		if out, err := exec.Command("ip", c...).CombinedOutput(); err != nil {
			dev.Close()
			return nil, fmt.Errorf("ip %v: %s", c, out)
		}
	}
	return dev, nil
}

func launch(ctx context.Context, c Config, addr *net.TCPAddr) error {
	if c.Mode == "ssh" {
		cmd := exec.CommandContext(ctx, "ssh", sshArgs(c, addr)...)
		cmd.Stdin, cmd.Stdout, cmd.Stderr = os.Stdin, os.Stdout, os.Stderr
		_ = cmd.Run()
		return nil
	}
	fmt.Println("RDP auf " + net.JoinHostPort(addr.IP.String(), strconv.Itoa(addr.Port)))
	<-ctx.Done()
	return nil
}
