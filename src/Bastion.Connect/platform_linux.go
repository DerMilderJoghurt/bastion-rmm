package main

import (
	"context"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"slices"
	"strconv"
	"strings"
	"syscall"

	"golang.zx2c4.com/wireguard/tun"
)

const (
	runDir    = "/run/bastion-connect"
	firstUser = 1000
	// Den Ordner legt der Agent an, er gehört root.
	agentSocket = "/run/bastion-agent/link.sock"
)

func settingsPath() string {
	if p := os.Getenv("BASTION_CONNECT_CONFIG"); p != "" {
		return p
	}
	return "/etc/bastion-connect/config.json"
}

func peerUID(conn *net.UnixConn) (int, error) {
	raw, err := conn.SyscallConn()
	if err != nil {
		return 0, err
	}
	var cred *syscall.Ucred
	var credErr error
	if err := raw.Control(func(fd uintptr) {
		cred, credErr = syscall.GetsockoptUcred(int(fd), syscall.SOL_SOCKET, syscall.SO_PEERCRED)
	}); err != nil {
		return 0, err
	}
	if credErr != nil {
		return 0, credErr
	}
	return int(cred.Uid), nil
}

func slotTaken(ifaces []net.Interface, slot int) bool {
	return slices.ContainsFunc(ifaces, func(i net.Interface) bool { return i.Name == interfaceName(slot) })
}

func interfaceName(slot int) string { return "bastion" + strconv.Itoa(slot) }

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
	for _, p := range append(plan.Prefixes(), netip.PrefixFrom(dnsAddress(slot), 32)) {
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

func hasDesktop() bool { return os.Getenv("DISPLAY") != "" || os.Getenv("WAYLAND_DISPLAY") != "" }

// launch startet SSH im Terminal und Remotedesktop mit dem Programm, das da ist.
func launch(ctx context.Context, c Config, addr *net.TCPAddr) error {
	if c.Mode == "ssh" {
		ssh, err := exec.LookPath("ssh")
		if err != nil {
			return errors.New("Auf diesem PC fehlt SSH. Installiere es mit: sudo apt install openssh-client")
		}
		args := append([]string{ssh}, sshArgs(c, addr)...)
		if hasDesktop() {
			return runInTerminal(ctx, args)
		}
		cmd := exec.CommandContext(ctx, args[0], args[1:]...)
		cmd.Stdin, cmd.Stdout, cmd.Stderr = os.Stdin, os.Stdout, os.Stderr
		_ = cmd.Run()
		return nil
	}
	if path := findFreeRDP(); path != "" && c.hasLogin() {
		return runFreeRDP(ctx, path, c, addr)
	}
	for _, viewer := range [][]string{{"remmina", "-c", "rdp://" + addr.String()}, {"krdc", "rdp://" + addr.String()}, {"gnome-connections", "rdp://" + addr.String()}} {
		if path, err := exec.LookPath(viewer[0]); err == nil {
			if err := startDetached(path, viewer[1:]...); err != nil {
				return err
			}
			return errDetached
		}
	}
	for _, name := range []string{"xfreerdp3", "xfreerdp"} { // fragt Benutzer und Kennwort im Terminal ab
		if path, err := exec.LookPath(name); err == nil {
			return runInTerminal(ctx, []string{path, "/v:" + addr.String(), "/dynamic-resolution", "+clipboard"})
		}
	}
	return errors.New("Auf diesem PC fehlt ein Programm für Remotedesktop. Installiere zum Beispiel Remmina: sudo apt install remmina remmina-plugin-rdp")
}

func startDetached(path string, args ...string) error {
	cmd := exec.Command(path, args...)
	cmd.SysProcAttr = &syscall.SysProcAttr{Setsid: true}
	if err := cmd.Start(); err != nil {
		return err
	}
	go func() { _ = cmd.Wait() }()
	return nil
}

func openTerminal(_ string, args []string) error {
	for _, t := range [][]string{{"xdg-terminal-exec"}, {"x-terminal-emulator", "-e"}, {"gnome-terminal", "--"}, {"ptyxis", "--"}, {"kgx", "--"},
		{"konsole", "-e"}, {"xfce4-terminal", "-x"}, {"mate-terminal", "-x"}, {"xterm", "-e"}} {
		if path, err := exec.LookPath(t[0]); err == nil {
			return startDetached(path, append(t[1:], args...)...)
		}
	}
	return errors.New("Auf diesem PC wurde kein Terminal gefunden.")
}
