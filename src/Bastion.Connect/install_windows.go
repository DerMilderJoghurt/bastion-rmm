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
	text := fmt.Sprintf("%s %s auf diesem PC installieren?\n\nServer: %s\n\nWindows fragt danach einmal nach Administratorrechten.", appName, version, server.URL)
	if message(text, windows.MB_ICONQUESTION|windows.MB_OKCANCEL) != 1 {
		return nil
	}
	if windows.GetCurrentProcessToken().IsElevated() {
		return install()
	}
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	verb, _ := windows.UTF16PtrFromString("runas")
	file, _ := windows.UTF16PtrFromString(exe)
	args, _ := windows.UTF16PtrFromString("install")
	if err := windows.ShellExecute(0, verb, file, args, nil, windows.SW_SHOWNORMAL); err != nil {
		return errors.New("Ohne Administratorrechte lässt sich " + appName + " nicht installieren.")
	}
	return nil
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

func install() error {
	server, data, err := ownServer()
	if err != nil {
		return err
	}
	settings := loadSettings().with(server)
	removeService() // sonst ist das Programm beim Aktualisieren in Benutzung

	dir := installDir()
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
		{settingsPath(), config},
	} {
		if err := writeRetry(f.path, f.data); err != nil {
			return fmt.Errorf("Installation fehlgeschlagen. Läuft noch eine Verbindung? %w", err)
		}
	}
	if err := register(target); err != nil {
		return fmt.Errorf("Installation fehlgeschlagen: %w", err)
	}
	if err := createService(target); err != nil {
		return fmt.Errorf("Der Dienst ließ sich nicht einrichten: %w", err)
	}
	message(appName+" ist installiert. Klicke in Bastion noch einmal auf den gewünschten Punkt im Menü „VPN“.", windows.MB_ICONINFORMATION)
	return nil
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
	if err := setValues(protocolKey, map[string]string{"": "URL:" + appName, "URL Protocol": ""}); err != nil {
		return err
	}
	if err := setValues(protocolKey+`\shell\open\command`, map[string]string{"": quoted + ` open "%1"`}); err != nil {
		return err
	}
	return setValues(uninstallKey, map[string]string{
		"DisplayName": appName, "DisplayVersion": version, "Publisher": "Bastion RMM", "DisplayIcon": exe,
		"InstallLocation": filepath.Dir(exe), "UninstallString": quoted + " uninstall",
	})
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
	if message(appName+" entfernen?", windows.MB_ICONQUESTION|windows.MB_OKCANCEL) != 1 {
		return nil
	}
	removeService()
	for _, sub := range []string{`\shell\open\command`, `\shell\open`, `\shell`, ""} {
		_ = registry.DeleteKey(registry.LOCAL_MACHINE, protocolKey+sub)
	}
	_ = registry.DeleteKey(registry.LOCAL_MACHINE, uninstallKey)
	for _, name := range []string{"wintun.dll", "wintun-LICENSE.txt", "config.json"} {
		_ = os.Remove(filepath.Join(dir, name))
	}
	message(appName+" wurde entfernt.", windows.MB_ICONINFORMATION)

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
