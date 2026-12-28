package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/registry"
	"golang.org/x/sys/windows/svc"
	"golang.org/x/sys/windows/svc/mgr"
)

const (
	exeName      = "bastion-connect.exe"
	protocolKey  = `SOFTWARE\Classes\` + urlScheme
	uninstallKey = `SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\` + serviceName
)

// setup läuft beim Doppelklick auf die heruntergeladene Datei.
func setup() error {
	server, _, err := ownServer()
	if err != nil {
		return err
	}
	showWindow(startView(server, installedVersion()), false, func(w *Window) {
		for {
			if <-w.clicks == 0 {
				return
			}
			heading := appName + " wird installiert"
			w.Show(progressView(heading, .02, "Warte auf deine Zustimmung in Windows"))
			err := installElevated(current.hwnd, func(done float64, step string) { w.Show(progressView(heading, done, step)) })
			w.Front()
			if err == nil {
				w.Show(progressView(heading, 1, "Fertig"))
				time.Sleep(450 * time.Millisecond) // den vollen Balken zeigen
				w.Show(installedView(server))
				<-w.clicks
				return
			}
			v := errorView("Installation fehlgeschlagen", err)
			if errors.Is(err, errDeclined) {
				v.Heading = tr("Nicht installiert")
			}
			v.Buttons, v.Focus = append(v.Buttons, Button{tr("Noch einmal"), true}), 1
			w.Show(v)
		}
	})
	return nil
}

func installedVersion() string {
	key, err := registry.OpenKey(registry.LOCAL_MACHINE, uninstallKey, registry.QUERY_VALUE)
	if err != nil {
		return ""
	}
	defer key.Close()
	v, _, _ := key.GetStringValue("DisplayVersion")
	return v
}

func ownServer() (Server, []byte, error) {
	exe, err := os.Executable()
	if err != nil {
		return Server{}, nil, err
	}
	data, err := os.ReadFile(exe)
	if err != nil {
		return Server{}, nil, err
	}
	server, err := setupServer(data)
	return server, data, err
}

// install ersetzt auch eine ältere Version. Eingetragene Server bleiben, offene Verbindungen enden.
func install(progress progressFunc) error {
	server, data, err := ownServer()
	if err != nil {
		return err
	}
	settings := loadSettings().with(server)
	dir := installDir()
	progress(.1, "Frühere Version wird beendet")
	removeService() // sonst ist das Programm beim Aktualisieren in Benutzung
	stopRunning(filepath.Join(dir, exeName))
	progress(.35, "Dateien werden kopiert")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return err
	}
	config, _ := json.MarshalIndent(settings, "", "  ")
	target := filepath.Join(dir, exeName)
	for _, f := range []struct {
		path string
		data []byte
	}{
		{target, data},
		{filepath.Join(dir, "wintun.dll"), wintunDLL},
		{filepath.Join(dir, "wintun-LICENSE.txt"), wintunLicense},
		{filepath.Join(dir, "inter-LICENSE.txt"), interLicense},
		{settingsPath(), config},
	} {
		if err := writeRetry(f.path, f.data); err != nil {
			return fmt.Errorf("Installation fehlgeschlagen. %w", err)
		}
	}
	progress(.65, "Links werden eingerichtet")
	if err := register(target); err != nil {
		return fmt.Errorf("Installation fehlgeschlagen: %w", err)
	}
	progress(.8, "Dienst wird gestartet")
	if err := createService(target); err != nil {
		return fmt.Errorf("Der Dienst ließ sich nicht einrichten: %w", err)
	}
	if server.Claim != "" {
		progress(.92, "Computer wird in Bastion eingetragen")
		_ = claimComputer(settings.Servers[0], server.Claim) // sonst lässt er sich in Bastion von Hand hinzufügen
	}
	return nil
}

// stopRunning beendet SSH- und RDP-Verbindungen, die noch über die alte Datei laufen.
func stopRunning(exe string) {
	snapshot, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPPROCESS, 0)
	if err != nil {
		return
	}
	defer windows.CloseHandle(snapshot)
	entry := windows.ProcessEntry32{}
	entry.Size = uint32(unsafe.Sizeof(entry))
	for err = windows.Process32First(snapshot, &entry); err == nil; err = windows.Process32Next(snapshot, &entry) {
		if entry.ProcessID == uint32(os.Getpid()) || !strings.EqualFold(windows.UTF16ToString(entry.ExeFile[:]), exeName) {
			continue
		}
		h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION|windows.PROCESS_TERMINATE|windows.SYNCHRONIZE, false, entry.ProcessID)
		if err != nil {
			continue
		}
		path := make([]uint16, windows.MAX_LONG_PATH)
		size := uint32(len(path))
		if windows.QueryFullProcessImageName(h, 0, &path[0], &size) == nil && strings.EqualFold(windows.UTF16ToString(path[:size]), exe) {
			_ = windows.TerminateProcess(h, 0)
			_, _ = windows.WaitForSingleObject(h, 5000)
		}
		_ = windows.CloseHandle(h)
	}
}

func writeRetry(path string, data []byte) (err error) {
	for range 20 {
		if err = os.WriteFile(path, data, 0o644); err == nil {
			return nil
		}
		time.Sleep(250 * time.Millisecond)
	}
	return err
}

func setValues(path string, values map[string]string) error {
	key, _, err := registry.CreateKey(registry.LOCAL_MACHINE, path, registry.SET_VALUE)
	if err != nil {
		return err
	}
	defer key.Close()
	for name, value := range values {
		if err := key.SetStringValue(name, value); err != nil {
			return err
		}
	}
	return nil
}

func register(exe string) error {
	quoted := `"` + exe + `"`
	if !agentHasLinks() {
		if err := setValues(protocolKey, map[string]string{"": "URL:" + appName, "URL Protocol": ""}); err != nil {
			return err
		}
		if err := setValues(protocolKey+`\shell\open\command`, map[string]string{"": quoted + ` open "%1"`}); err != nil {
			return err
		}
	}
	return setValues(uninstallKey, map[string]string{
		"DisplayName": appName, "DisplayVersion": version, "Publisher": "Bastion RMM", "DisplayIcon": exe,
		"InstallLocation": filepath.Dir(exe), "UninstallString": quoted + " uninstall",
	})
}

// agentHasLinks: Der Bastion-Agent auf diesem PC nimmt die Links an und baut die Verbindungen selbst auf.
func agentHasLinks() bool {
	key, err := registry.OpenKey(registry.LOCAL_MACHINE, protocolKey+`\shell\open\command`, registry.QUERY_VALUE)
	if err != nil {
		return false
	}
	defer key.Close()
	command, _, err := key.GetStringValue("")
	return err == nil && strings.Contains(strings.ToLower(command), `\bastion-agent.exe`)
}

func createService(exe string) error {
	m, err := mgr.Connect()
	if err != nil {
		return err
	}
	defer m.Disconnect()
	var s *mgr.Service
	for range 20 { // ein gerade gelöschter Dienst verschwindet erst nach kurzer Zeit
		s, err = m.CreateService(serviceName, exe, mgr.Config{
			DisplayName: appName, Description: "Baut VPN-Verbindungen zu Geräten in Bastion auf.", StartType: mgr.StartAutomatic,
		}, "service")
		if err == nil {
			break
		}
		time.Sleep(250 * time.Millisecond)
	}
	if err != nil {
		return err
	}
	defer s.Close()
	return s.Start()
}

func removeService() {
	m, err := mgr.Connect()
	if err != nil {
		return
	}
	defer m.Disconnect()
	s, err := m.OpenService(serviceName)
	if err != nil {
		return
	}
	defer s.Close()
	_, _ = s.Control(svc.Stop)
	for range 40 {
		if st, err := s.Query(); err != nil || st.State == svc.Stopped {
			break
		}
		time.Sleep(250 * time.Millisecond)
	}
	_ = s.Delete()
}

func uninstall() error {
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	if !windows.GetCurrentProcessToken().IsElevated() {
		verb, _ := windows.UTF16PtrFromString("runas")
		file, _ := windows.UTF16PtrFromString(exe)
		args, _ := windows.UTF16PtrFromString("uninstall")
		return windows.ShellExecute(0, verb, file, args, nil, windows.SW_SHOWNORMAL)
	}
	dir := installDir()
	if !strings.EqualFold(filepath.Dir(exe), dir) {
		return errors.New(appName + " ist hier nicht installiert.")
	}
	removed := false
	showWindow(removeView(), false, func(w *Window) {
		if <-w.clicks == 0 {
			return
		}
		heading := appName + " wird entfernt"
		w.Show(progressView(heading, .2, "Dienst wird beendet"))
		removeService()
		stopRunning(exe)
		w.Show(progressView(heading, .7, "Dateien werden entfernt"))
		if !agentHasLinks() {
			for _, sub := range []string{`\shell\open\command`, `\shell\open`, `\shell`, ""} {
				_ = registry.DeleteKey(registry.LOCAL_MACHINE, protocolKey+sub)
			}
		}
		_ = registry.DeleteKey(registry.LOCAL_MACHINE, uninstallKey)
		for _, name := range []string{"wintun.dll", "wintun-LICENSE.txt", "inter-LICENSE.txt", "config.json"} {
			_ = os.Remove(filepath.Join(dir, name))
		}
		removed = true
		w.Show(removedView())
		<-w.clicks
	})
	if !removed {
		return nil
	}

	// Das laufende Programm kann sich nicht selbst löschen: cmd wartet kurz und räumt nur diese Datei und den leeren Ordner weg.
	system, err := windows.GetSystemDirectory()
	if err != nil {
		return err
	}
	cmd := exec.Command(filepath.Join(system, "cmd.exe"))
	cmd.Dir = system
	cmd.SysProcAttr = &syscall.SysProcAttr{
		CreationFlags: windows.CREATE_NO_WINDOW,
		CmdLine:       fmt.Sprintf(`cmd.exe /d /c "ping -n 3 127.0.0.1 >nul & del /f /q "%s" & rmdir "%s""`, exe, dir),
	}
	return cmd.Start()
}
