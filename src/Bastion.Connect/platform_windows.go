package main

import (
	"context"
	"crypto/sha256"
	_ "embed"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"path/filepath"
	"syscall"

	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/svc"
	"golang.zx2c4.com/wireguard/tun"
	"golang.zx2c4.com/wireguard/windows/tunnel/winipcfg"
)

// Der Treiber von WireGuard LLC, unverändert und von dort signiert. Der Bau des Images lädt ihn und prüft die Prüfsumme.
//
//go:embed assets/wintun.dll
var wintunDLL []byte

//go:embed assets/wintun-LICENSE.txt
var wintunLicense []byte

func installDir() string {
	dir, err := windows.KnownFolderPath(windows.FOLDERID_ProgramFiles, 0)
	if err != nil {
		dir = `C:\Program Files`
	}
	return filepath.Join(dir, appName)
}

func settingsPath() string { return filepath.Join(installDir(), "config.json") }

func platformMain(ctx context.Context, args []string) int {
	if isService, _ := svc.IsWindowsService(); isService && len(args) == 1 && args[0] == "service" {
		runService()
		return 0
	}
	var err error
	switch {
	case len(args) == 0:
		err = setup()
	case args[0] == "install" && len(args) == 1:
		err = install()
	case args[0] == "uninstall" && len(args) == 1:
		err = uninstall()
	case args[0] == "agent" && len(args) == 1:
		// Kein Fenster: Der Agent läuft ohne Bildschirm. Fehler stehen auf der Webseite.
		if runForAgent(ctx, os.Stdin) != nil {
			return 1
		}
		return 0
	case args[0] == "direct" && len(args) == 2:
		var o Order
		if o, err = orderFromArg(args[1]); err == nil {
			err = o.run(ctx)
		}
	case args[0] == "open" && len(args) == 2:
		err = open(ctx, args[1])
	default:
		err = errors.New("Unbekannter Aufruf.")
	}
	if err != nil {
		message(err.Error(), windows.MB_ICONERROR)
		return 1
	}
	return 0
}

func open(ctx context.Context, link string) error {
	r, err := parseLink(link)
	if err != nil {
		return err
	}
	if r.isVPN() {
		return askService(r) // die Netzwerkkarte darf nur der Dienst anlegen
	}
	return r.run(ctx)
}

func message(text string, flags uint32) int32 {
	t, _ := windows.UTF16PtrFromString(text)
	c, _ := windows.UTF16PtrFromString(appName)
	ret, _ := windows.MessageBox(0, t, c, flags|windows.MB_SETFOREGROUND)
	return ret
}

// ensureWintun legt den Treiber neben das Programm, nur dort und in System32 sucht Windows ihn.
func ensureWintun() error {
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	path := filepath.Join(filepath.Dir(exe), "wintun.dll")
	if have, err := os.ReadFile(path); err == nil && sha256.Sum256(have) == sha256.Sum256(wintunDLL) {
		return nil
	}
	return os.WriteFile(path, wintunDLL, 0o644)
}

func openTun(plan Plan) (tun.Device, error) {
	if err := ensureWintun(); err != nil {
		return nil, err
	}
	sum := sha256.Sum256([]byte(appName))
	guid := windows.GUID{Data1: 0x7b1f3c52, Data2: 0x4e0a, Data3: 0x4d7e}
	copy(guid.Data4[:], sum[:8])
	dev, err := tun.CreateTUNWithRequestedGUID(adapterName, &guid, mtu)
	if err != nil {
		return nil, err
	}
	luid := winipcfg.LUID(dev.(*tun.NativeTun).LUID())
	if err := configure(luid, plan); err != nil {
		dev.Close()
		return nil, err
	}
	return dev, nil
}

func configure(luid winipcfg.LUID, plan Plan) error {
	v4 := winipcfg.AddressFamily(windows.AF_INET)
	if err := luid.SetIPAddressesForFamily(v4, []netip.Prefix{netip.PrefixFrom(ownAddress, 32)}); err != nil {
		return fmt.Errorf("Adresse: %w", err)
	}
	var routes []*winipcfg.RouteData
	for _, p := range plan.Prefixes() {
		routes = append(routes, &winipcfg.RouteData{Destination: p, NextHop: netip.IPv4Unspecified(), Metric: 0})
	}
	if err := luid.SetRoutesForFamily(v4, routes); err != nil {
		return fmt.Errorf("Routen: %w", err)
	}
	row, err := luid.IPInterface(v4)
	if err != nil {
		return err
	}
	row.RouterDiscoveryBehavior = winipcfg.RouterDiscoveryDisabled
	row.DadTransmits = 0
	row.NLMTU = mtu
	row.UseAutomaticMetric = false
	row.Metric = 5
	return row.Set()
}

// launch startet das passende Programm von Windows und wartet, bis es geschlossen wird.
func launch(ctx context.Context, c Config, addr *net.TCPAddr) error {
	system, err := windows.GetSystemDirectory()
	if err != nil {
		return err
	}
	var cmd *exec.Cmd
	if c.Mode == "rdp" {
		cmd = exec.CommandContext(ctx, filepath.Join(system, "mstsc.exe"), "/v:"+addr.String())
	} else {
		ssh := filepath.Join(system, "OpenSSH", "ssh.exe")
		if _, err := os.Stat(ssh); err != nil {
			return errors.New("Auf diesem PC fehlt der SSH-Client von Windows (Einstellungen, Optionale Features, OpenSSH-Client).")
		}
		cmd = exec.CommandContext(ctx, ssh, sshArgs(c, addr)...)
		cmd.SysProcAttr = &syscall.SysProcAttr{CreationFlags: windows.CREATE_NEW_CONSOLE}
	}
	if err := cmd.Start(); err != nil {
		return err
	}
	_ = cmd.Wait()
	return nil
}
