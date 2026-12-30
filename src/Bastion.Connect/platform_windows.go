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
	"runtime"
	"slices"
	"strings"
	"sync"
	"unsafe"

	"golang.org/x/sys/windows"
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
	if len(args) == 1 && args[0] == "service" { // von Hand gestartet beendet sich das gleich wieder
		runService()
		return 0
	}
	var err error
	switch {
	case len(args) == 0:
		err = setup()
	case args[0] == "install" && len(args) == 2 && args[1] == "--quiet":
		return installQuiet()
	case args[0] == "install" && len(args) == 2:
		err = installFor(args[1])
	case args[0] == "uninstall" && len(args) == 1:
		err = uninstall()
	case args[0] == "agent" && len(args) == 1:
		// Kein Fenster: Der Agent läuft ohne Bildschirm. Fehler stehen auf der Webseite.
		if runForAgent(ctx, os.Stdin) != nil {
			return 1
		}
		return 0
	case args[0] == "ask" && len(args) == 2:
		return ask(args[1])
	case args[0] == "confirm-uninstall" && len(args) == 1:
		return confirmUninstall()
	case args[0] == "tray" && len(args) == 1:
		return runTray()
	case args[0] == "remote" && len(args) == 1:
		return runRemote()
	case args[0] == "restart" && len(args) == 1:
		return runRestart()
	case args[0] == "message" && len(args) == 1:
		return runMessage()
	case args[0] == "chat" && len(args) == 1:
		return runChatNotice(false)
	case args[0] == "chatlock" && len(args) == 1: // vom Dienst auf dem Sperrbildschirm
		return runChatNotice(true)
	case args[0] == "chat-window" && len(args) == 1:
		return runChatWindow()
	case args[0] == "panel" && len(args) == 1:
		return runPanel()
	case args[0] == "window" && len(args) == 1:
		return openPanel()
	case args[0] == "keys" && len(args) == 2:
		if runKeys(args[1]) != nil { // im Hintergrund, die Webseite merkt es selbst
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
		heading := "Verbindung nicht möglich"
		if len(args) == 0 || args[0] == "install" || args[0] == "uninstall" {
			heading = "Das hat nicht geklappt"
		}
		showError(heading, err)
		return 1
	}
	return 0
}

func open(ctx context.Context, link string) error {
	if k, ok := parseKeysLink(link); ok {
		if _, err := findServer(k.Server); err != nil {
			return err
		}
		return runKeys(k.Code)
	}
	r, err := parseLink(link)
	if err != nil {
		return err
	}
	if r.Add {
		return addThisComputer(ctx, r)
	}
	if r.isVPN() {
		startTray()
		return askService(r) // die Netzwerkkarte darf nur der Dienst anlegen
	}
	return r.run(ctx)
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

func slotTaken(ifaces []net.Interface, slot int) bool {
	return slices.ContainsFunc(ifaces, func(i net.Interface) bool { return i.Name == interfaceName(slot) })
}

func interfaceName(slot int) string { return adapterLabel(slot) }

// lockPC gilt für Dienst und Agent zugleich. Eine Mutex gehört unter Windows dem Thread, der sie hält.
func lockPC() (func(), error) {
	name, _ := windows.UTF16PtrFromString(`Global\BastionVPN`)
	runtime.LockOSThread()
	h, err := windows.CreateMutex(nil, false, name)
	if h == 0 {
		runtime.UnlockOSThread()
		return nil, err
	}
	if s, err := windows.WaitForSingleObject(h, 60_000); s != windows.WAIT_OBJECT_0 && s != windows.WAIT_ABANDONED {
		_ = windows.CloseHandle(h)
		runtime.UnlockOSThread()
		return nil, errors.Join(errors.New("Ein anderes VPN wird gerade noch aufgebaut."), err)
	}
	return func() {
		_ = windows.ReleaseMutex(h)
		_ = windows.CloseHandle(h)
		runtime.UnlockOSThread()
	}, nil
}

// tunnelRoutes sind die Adressen, die andere offene VPNs schon benutzen.
func tunnelRoutes() (out []netip.Prefix) {
	rows, err := winipcfg.GetIPForwardTable2(winipcfg.AddressFamily(windows.AF_INET))
	if err != nil {
		return nil
	}
	ours := map[winipcfg.LUID]bool{}
	for i := range rows {
		luid := rows[i].InterfaceLUID
		if _, seen := ours[luid]; !seen {
			row, err := luid.Interface()
			ours[luid] = err == nil && strings.HasPrefix(row.Alias(), adapterName)
		}
		// Rundruf und Mehrfachverteilung stehen an jeder Karte.
		if p := rows[i].DestinationPrefix.Prefix(); ours[luid] && !p.Addr().IsMulticast() && p.Addr().As4()[0] != 255 {
			out = append(out, p.Masked())
		}
	}
	return out
}

func openTun(plan Plan, slot int) (tun.Device, error) {
	if err := ensureWintun(); err != nil {
		return nil, err
	}
	sum := sha256.Sum256([]byte(appName))
	guid := windows.GUID{Data1: 0x7b1f3c52, Data2: 0x4e0a, Data3: 0x4d7e + uint16(slot)}
	copy(guid.Data4[:], sum[:8])
	dev, err := tun.CreateTUNWithRequestedGUID(adapterLabel(slot), &guid, mtu)
	if err != nil {
		return nil, err
	}
	luid := winipcfg.LUID(dev.(*tun.NativeTun).LUID())
	if err := configure(luid, plan, slot); err != nil {
		dev.Close()
		return nil, err
	}
	return dev, nil
}

func configure(luid winipcfg.LUID, plan Plan, slot int) error {
	own := ownAddress(slot)
	v4 := winipcfg.AddressFamily(windows.AF_INET)
	if err := luid.SetIPAddressesForFamily(v4, []netip.Prefix{netip.PrefixFrom(own, 32)}); err != nil {
		return fmt.Errorf("Adresse: %w", err)
	}
	var routes []*winipcfg.RouteData
	for _, p := range append(plan.Prefixes(), netip.PrefixFrom(dnsAddress(slot), 32)) {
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
	row.ForwardingEnabled = false // dieser PC verbindet keine Kundennetze untereinander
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
	if c.Mode == "rdp" {
		if c.hasLogin() {
			back, err := lendLogin(c, addr)
			if err != nil {
				return err
			}
			defer back()
		}
		cmd := exec.CommandContext(ctx, filepath.Join(system, "mstsc.exe"), "/v:"+addr.String())
		if err := cmd.Start(); err != nil {
			return err
		}
		_ = cmd.Wait()
		return nil
	}
	ssh := filepath.Join(system, "OpenSSH", "ssh.exe")
	if _, err := os.Stat(ssh); err != nil {
		return errors.New("Auf diesem PC fehlt der SSH-Client von Windows (Einstellungen, Optionale Features, OpenSSH-Client).")
	}
	return runInConsole(ctx, filepath.Join(system, "cmd.exe"), consoleLine(append([]string{ssh}, sshArgs(c, addr)...)))
}

// consoleLine: Bei einem Fehler von ssh (255) bleibt das Fenster offen, damit er sich lesen lässt.
// Die Werte in args enthalten keine Sonderzeichen von cmd: Der Benutzer ist geprüft, der Rest kommt von diesem Programm.
func consoleLine(args []string) string {
	return `cmd.exe /d /s /c "` + windows.ComposeCommandLine(args) + ` & if errorlevel 255 (echo. & echo ` + tr(sshHint) + ` & pause)"`
}

// runInConsole startet ein Konsolenprogramm im eigenen Fenster und wartet auf sein Ende. exec.Cmd geht dafür nicht: Es gibt
// immer Ein- und Ausgabe vor, ohne Angabe NUL. ssh fragt dann zwar das Kennwort ab, beendet sich nach der Anmeldung aber sofort.
func runInConsole(ctx context.Context, program, line string) error {
	job, err := windows.CreateJobObject(nil, nil)
	if err != nil {
		return err
	}
	closeJob := sync.OnceFunc(func() { _ = windows.CloseHandle(job) })
	defer closeJob()
	limit := windows.JOBOBJECT_EXTENDED_LIMIT_INFORMATION{BasicLimitInformation: windows.JOBOBJECT_BASIC_LIMIT_INFORMATION{LimitFlags: windows.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE}}
	if _, err := windows.SetInformationJobObject(job, windows.JobObjectExtendedLimitInformation, uintptr(unsafe.Pointer(&limit)), uint32(unsafe.Sizeof(limit))); err != nil {
		return err
	}
	name, err := windows.UTF16PtrFromString(program)
	if err != nil {
		return err
	}
	command, err := windows.UTF16PtrFromString(line)
	if err != nil {
		return err
	}
	start := windows.StartupInfo{Cb: uint32(unsafe.Sizeof(windows.StartupInfo{}))}
	var p windows.ProcessInformation
	if err := windows.CreateProcess(name, command, nil, nil, false, windows.CREATE_NEW_CONSOLE|windows.CREATE_SUSPENDED, nil, nil, &start, &p); err != nil {
		return err
	}
	defer windows.CloseHandle(p.Process)
	defer windows.CloseHandle(p.Thread)
	if err := windows.AssignProcessToJobObject(job, p.Process); err != nil {
		_ = windows.TerminateProcess(p.Process, 1)
		return err
	}
	if _, err := windows.ResumeThread(p.Thread); err != nil {
		return err
	}
	defer context.AfterFunc(ctx, closeJob)() // In Bastion getrennt: Fenster samt ssh schließen
	_, err = windows.WaitForSingleObject(p.Process, windows.INFINITE)
	return err
}
