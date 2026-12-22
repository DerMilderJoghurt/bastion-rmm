package main

// Linux dient zum Testen des Tunnels: bastion-connect open <Link>. Ein Setup gibt es nur für Windows.

import (
	"context"
	"fmt"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"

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
	case len(args) == 1 && args[0] == "status":
		w := newWatcher(dialStatus, func() {})
		w.look()
		for _, s := range w.list() {
			fmt.Println(s.Slot, s.Device, s.label(), s.Address, s.Routes)
		}
	case len(args) == 2 && args[0] == "stop":
		slot, _ := strconv.Atoi(args[1])
		w := newWatcher(dialStatus, func() {})
		w.look()
		w.stop(slot)
		time.Sleep(300 * time.Millisecond)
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

func statusSocket(slot int) string {
	return filepath.Join("/run/bastion-connect", strconv.Itoa(slot)+".sock")
}

func listenStatus(slot int) (net.Listener, error) {
	path := statusSocket(slot)
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return nil, err
	}
	_ = os.Remove(path) // Rest eines abgebrochenen Programms, der Platz gehört jetzt uns
	return net.Listen("unix", path)
}

func dialStatus(slot int) (net.Conn, error) { return net.Dial("unix", statusSocket(slot)) }

func interfaceName(slot int) string { return "bastion" + strconv.Itoa(slot) }

func lockPC() (func(), error) {
	f, err := os.OpenFile(filepath.Join(os.TempDir(), "bastion-connect.lock"), os.O_CREATE|os.O_RDWR, 0o600)
	if err != nil {
		return nil, err
	}
	if err := syscall.Flock(int(f.Fd()), syscall.LOCK_EX); err != nil {
		f.Close()
		return nil, err
	}
	return func() { f.Close() }, nil
}

// tunnelRoutes sind die Adressen, die andere offene VPNs schon benutzen.
func tunnelRoutes() (out []netip.Prefix) {
	text, _ := exec.Command("ip", "-4", "route", "show").Output()
	for _, line := range strings.Split(string(text), "\n") {
		f := strings.Fields(line)
		if i := slices.Index(f, "dev"); i < 1 || i+1 >= len(f) || !strings.HasPrefix(f[i+1], "bastion") {
			continue
		}
		if !strings.Contains(f[0], "/") {
			f[0] += "/32"
		}
		if p, err := netip.ParsePrefix(f[0]); err == nil {
			out = append(out, p)
		}
	}
	return out
}

func openTun(plan Plan, slot int) (tun.Device, error) {
	name := interfaceName(slot)
	dev, err := tun.CreateTUN(name, mtu)
	if err != nil {
		return nil, err
	}
	cmds := [][]string{{"addr", "add", ownAddress(slot).String() + "/32", "dev", name}, {"link", "set", name, "up"}}
	for _, p := range plan.Prefixes() {
		cmds = append(cmds, []string{"route", "add", p.String(), "dev", name})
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
