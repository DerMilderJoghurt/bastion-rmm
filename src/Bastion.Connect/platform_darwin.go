package main

import (
	"context"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"strings"
	"syscall"

	"golang.org/x/net/route"
	"golang.org/x/sys/unix"
	"golang.zx2c4.com/wireguard/tun"
)

const (
	runDir      = "/var/run/bastion-connect"
	firstUser   = 500
	agentSocket = "/var/run/bastion-agent/link.sock"
	appBundle   = "/Applications/Bastion Connect.app"
)

func settingsPath() string { return "/Library/Application Support/Bastion Connect/config.json" }

func peerUID(conn *net.UnixConn) (int, error) {
	raw, err := conn.SyscallConn()
	if err != nil {
		return 0, err
	}
	var cred *unix.Xucred
	var credErr error
	if err := raw.Control(func(fd uintptr) {
		cred, credErr = unix.GetsockoptXucred(int(fd), unix.SOL_LOCAL, unix.LOCAL_PEERCRED)
	}); err != nil {
		return 0, err
	}
	if credErr != nil {
		return 0, credErr
	}
	return int(cred.Uid), nil
}

// ourInterfaces sind die Karten der offenen VPNs. macOS vergibt die Namen (utun4 …), kenntlich sind sie an ihrer Adresse.
func ourInterfaces() map[int]int {
	out := map[int]int{}
	ifaces, _ := net.Interfaces()
	for _, i := range ifaces {
		addrs, _ := i.Addrs()
		for _, a := range addrs {
			p, err := netip.ParsePrefix(a.String())
			if err != nil {
				continue
			}
			for slot := range maxVPNs {
				if p.Addr() == ownAddress(slot) {
					out[i.Index] = slot
				}
			}
		}
	}
	return out
}

func slotTaken(_ []net.Interface, slot int) bool {
	for _, s := range ourInterfaces() {
		if s == slot {
			return true
		}
	}
	return false
}

// tunnelRoutes sind die Adressen, die andere offene VPNs schon benutzen.
func tunnelRoutes() (out []netip.Prefix) {
	ours := ourInterfaces()
	data, err := route.FetchRIB(syscall.AF_INET, route.RIBTypeRoute, 0)
	if err != nil {
		return nil
	}
	messages, err := route.ParseRIB(route.RIBTypeRoute, data)
	if err != nil {
		return nil
	}
	for _, m := range messages {
		r, ok := m.(*route.RouteMessage)
		if !ok || len(r.Addrs) == 0 {
			continue
		}
		if _, ok := ours[r.Index]; !ok {
			continue
		}
		dst, ok := r.Addrs[syscall.RTAX_DST].(*route.Inet4Addr)
		if !ok {
			continue
		}
		bits := 32
		if len(r.Addrs) > syscall.RTAX_NETMASK && r.Flags&syscall.RTF_HOST == 0 {
			if mask, ok := r.Addrs[syscall.RTAX_NETMASK].(*route.Inet4Addr); ok {
				bits, _ = net.IPMask(mask.IP[:]).Size()
			}
		}
		if p := netip.PrefixFrom(netip.AddrFrom4(dst.IP), bits); bits > 0 && !p.Addr().IsMulticast() {
			out = append(out, p.Masked())
		}
	}
	return out
}

func openTun(plan Plan, slot int) (tun.Device, error) {
	dev, err := tun.CreateTUN("utun", mtu)
	if err != nil {
		return nil, err
	}
	name, err := dev.Name()
	if err != nil {
		dev.Close()
		return nil, err
	}
	own := ownAddress(slot).String()
	cmds := [][]string{{"/sbin/ifconfig", name, "inet", own, own, "netmask", "255.255.255.255", "up"}}
	for _, p := range append(plan.Prefixes(), netip.PrefixFrom(dnsAddress(slot), 32)) {
		cmds = append(cmds, []string{"/sbin/route", "-q", "-n", "add", "-inet", p.String(), "-interface", name})
	}
	for _, c := range cmds {
		if out, err := exec.Command(c[0], c[1:]...).CombinedOutput(); err != nil {
			dev.Close()
			return nil, fmt.Errorf("%s: %s", strings.Join(c, " "), out)
		}
	}
	return dev, nil
}

func launch(ctx context.Context, c Config, addr *net.TCPAddr) error {
	if c.Mode == "ssh" {
		return runInTerminal(ctx, append([]string{"/usr/bin/ssh"}, sshArgs(c, addr)...))
	}
	if path := findFreeRDP(); path != "" && c.hasLogin() {
		return runFreeRDP(ctx, path, c, addr)
	}
	// Das Format versteht die „Windows App“ von Microsoft, früher „Microsoft Remote Desktop“.
	if exec.Command("/usr/bin/open", "rdp://full%20address=s%3A"+addr.IP.String()+"%3A"+fmt.Sprint(addr.Port)).Run() != nil {
		return errors.New("Auf diesem Mac fehlt ein Programm für Remotedesktop. Installiere die kostenlose „Windows App“ von Microsoft aus dem App Store.")
	}
	return errDetached
}

// openTerminal gibt dem Programm „Terminal“ ein kleines Skript, Befehle nimmt es anders nur mit einer zusätzlichen Freigabe an.
func openTerminal(dir string, args []string) error {
	quoted := make([]string, len(args))
	for i, a := range args {
		quoted[i] = "'" + strings.ReplaceAll(a, "'", `'\''`) + "'"
	}
	path := filepath.Join(dir, "Bastion.command")
	if err := os.WriteFile(path, []byte("#!/bin/sh\nclear\nexec "+strings.Join(quoted, " ")+"\n"), 0o700); err != nil {
		return err
	}
	return exec.Command("/usr/bin/open", "-a", "Terminal", path).Run()
}

// startTray öffnet das Programm in der Menüleiste oder lässt es offen.
func startTray() { _ = exec.Command("/usr/bin/open", "-g", appBundle).Run() }

// runPanel: Auf dem Mac öffnet das Programm selbst sein Fenster.
func runPanel() int { return runTray() }

func runTray() int {
	startTray()
	return 0
}

func showList(*Watcher, func(string)) { runApp() }

// hasOwnService: Bastion Connect ist hier selbst installiert. Sonst hat der Agent das Programm hingelegt.
func hasOwnService() bool {
	_, err := os.Stat(settingsPath())
	return err == nil
}

// showWindow zeigt die Rückfrage und Fehler als Dialog von macOS. Alle Texte gehen als Argumente an das Skript.
func showWindow(v View, _ bool, flow func(w *Window)) {
	w := startWindow(v)
	go func() {
		button := max(0, v.Cancel)
		text := v.Text
		for _, r := range v.Rows {
			text += "\n" + r.Label + ": " + r.Value
		}
		if v.Note != "" {
			text += "\n\n" + v.Note
		}
		args := []string{"-e", dialogScript, v.Heading, text, fmt.Sprint(v.Focus + 1), fmt.Sprint(int(askTime.Seconds()))}
		for _, b := range v.Buttons {
			args = append(args, b.Label)
		}
		out, err := exec.Command("/usr/bin/osascript", args...).Output()
		if i := slices.IndexFunc(v.Buttons, func(b Button) bool { return b.Label == strings.TrimSpace(string(out)) }); err == nil && i >= 0 {
			button = i
		}
		w.clicks <- button
	}()
	flow(w)
}

const dialogScript = `on run argv
	set labels to items 5 thru -1 of argv
	activate
	set answer to display alert (item 1 of argv) message (item 2 of argv) buttons labels default button ((item 3 of argv) as integer) giving up after ((item 4 of argv) as integer)
	if gave up of answer then return ""
	return button returned of answer
end run`
