package rustdesk

import (
	"context"
	"errors"
	"fmt"
	"os"
	"strconv"
	"time"

	"bastion-agent/logs"
	"bastion-agent/unix/desk"
	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
)

// Der eigene Weg von RustDesk zum Dienst fragt am Bildschirm nach dem Administrator, deshalb legt der Agent dieselben launchd-Dateien an.
// Bildschirmaufnahme und Bedienungshilfen muss der Benutzer in den Systemeinstellungen selbst erlauben, das gibt macOS so vor.

const (
	app         = "/Applications/RustDesk.app"
	executable  = app + "/Contents/MacOS/RustDesk"
	daemonLabel = "com.carriez.RustDesk_service"
	agentLabel  = "com.carriez.RustDesk_server"
	daemonFile  = "/Library/LaunchDaemons/" + daemonLabel + ".plist"
	agentFile   = "/Library/LaunchAgents/" + agentLabel + ".plist"
	short       = time.Minute
)

func (native) unsupported() string { return "" }
func (native) kind() string        { return "dmg" }

func (native) install(ctx context.Context, file string) (err error) {
	mount, err := os.MkdirTemp("", "bastion-rustdesk-")
	if err != nil {
		return err
	}
	defer os.Remove(mount)
	if err := checked(ctx, 5*time.Minute, "/usr/bin/hdiutil", "attach", "-nobrowse", "-readonly", "-mountpoint", mount, file); err != nil {
		return err
	}
	stop(ctx)
	err = pkgs.SwapApp(app, func() error { return checked(ctx, 5*time.Minute, "/usr/bin/ditto", mount+"/RustDesk.app", app) }, func(text string) { logs.Info(source, "%s", text) })
	sys.Run(context.WithoutCancel(ctx), short, "/usr/bin/hdiutil", "detach", mount, "-force")
	if err != nil {
		if sys.IsFile(daemonFile) { // Die alte Fassung ist wieder da und soll weiterlaufen.
			_ = begin(context.WithoutCancel(ctx))
		}
		return err
	}
	// Der Dienst läuft als root: Niemand sonst darf sein Programm ändern können.
	if err := checked(ctx, short, "/usr/sbin/chown", "-R", "root:wheel", app); err != nil {
		return err
	}
	if err := checked(ctx, short, "/bin/chmod", "-R", "go-w", app); err != nil {
		return err
	}
	for path, content := range map[string]string{daemonFile: daemonPlist, agentFile: agentPlist} {
		if err := os.WriteFile(path, []byte(content), 0o644); err != nil {
			return err
		}
		if err := checked(ctx, short, "/usr/sbin/chown", "root:wheel", path); err != nil {
			return err
		}
	}
	if err := begin(ctx); err != nil {
		return err
	}
	sleep(ctx, 5*time.Second)
	return nil
}

// begin startet beide Teile.
func begin(ctx context.Context) error {
	code, out := sys.Run(ctx, short, "/bin/launchctl", "bootstrap", "system", daemonFile)
	if uid, ok := desk.MacUser(ctx); ok {
		sys.Run(ctx, short, "/bin/launchctl", "bootstrap", "gui/"+strconv.FormatUint(uint64(uid), 10), agentFile)
	}
	if code != 0 {
		line := sys.LastLine(out)
		if line == "" {
			line = "keine Ausgabe"
		}
		return fmt.Errorf("launchctl meldet %d: %s", code, line)
	}
	return nil
}

// stop beendet beide Teile. Laufen sie nicht, meldet launchctl nur einen Fehler.
func stop(ctx context.Context) {
	sys.Run(ctx, short, "/bin/launchctl", "bootout", "system/"+daemonLabel)
	if uid, ok := desk.MacUser(ctx); ok {
		sys.Run(ctx, short, "/bin/launchctl", "bootout", "gui/"+strconv.FormatUint(uint64(uid), 10)+"/"+agentLabel)
	}
}

func (native) uninstall(ctx context.Context) error {
	stop(ctx)
	var problems []error
	for _, path := range []string{daemonFile, agentFile, app, "/var/root/Library/Preferences/com.carriez.RustDesk"} {
		problems = append(problems, os.RemoveAll(path))
	}
	return errors.Join(problems...)
}

// Inhalt wie in src/platform/privileges_scripts von RustDesk.
const (
	plistHead = `<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>AssociatedBundleIdentifiers</key><string>com.carriez.rustdesk</string>
    <key>ThrottleInterval</key><integer>1</integer>
    <key>RunAtLoad</key><true/>
    <key>WorkingDirectory</key><string>` + app + `/Contents/MacOS/</string>
`
	daemonPlist = plistHead + `    <key>Label</key><string>` + daemonLabel + `</string>
    <key>KeepAlive</key><true/>
    <key>ProgramArguments</key><array><string>` + app + `/Contents/MacOS/service</string></array>
    <key>StandardErrorPath</key><string>/var/log/rustdesk_service.err</string>
    <key>StandardOutPath</key><string>/var/log/rustdesk_service.out</string>
</dict>
</plist>
`
	agentPlist = plistHead + `    <key>Label</key><string>` + agentLabel + `</string>
    <key>LimitLoadToSessionType</key><array><string>LoginWindow</string><string>Aqua</string></array>
    <key>KeepAlive</key><dict><key>SuccessfulExit</key><false/><key>AfterInitialDemand</key><false/></dict>
    <key>ProgramArguments</key><array><string>` + executable + `</string><string>--server</string></array>
    <key>ProcessType</key><string>Interactive</string>
</dict>
</plist>
`
)
