//go:build unix

package pkgs

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/fetch"
	"bastion-agent/unix/sys"
)

// Der Agent läuft als root. Homebrew verweigert root, deshalb laufen brew-Befehle als Besitzer der Brew-Installation.

var (
	account   = regexp.MustCompile(`^[A-Za-z0-9._-]+$`)
	errNoBrew = errors.New("Homebrew ist nicht installiert.")
)

func brewCall(ctx context.Context, args ...string) (string, []string, error) {
	brew := BrewPath()
	if brew == "" {
		return "", nil, errNoBrew
	}
	code, out := sys.Run(ctx, 5*time.Second, "/usr/bin/stat", "-f", "%Su", brew)
	user := strings.TrimSpace(out)
	if code != 0 || user == "root" || !account.MatchString(user) {
		return "", nil, errors.New("Der Besitzer der Homebrew-Installation ließ sich nicht ermitteln.")
	}
	return "/usr/bin/sudo", append([]string{"-u", user, "-H", "/usr/bin/env", "HOMEBREW_NO_AUTO_UPDATE=1", "HOMEBREW_NO_ENV_HINTS=1", "HOMEBREW_NO_INSTALL_CLEANUP=1", "NONINTERACTIVE=1", brew}, args...), nil
}

func runBrew(ctx context.Context, timeout time.Duration, stdoutOnly bool, args ...string) (int, string) {
	file, all, err := brewCall(ctx, args...)
	if err != nil {
		return -1, err.Error()
	}
	return sys.Command{File: file, Args: all, Timeout: timeout, StdoutOnly: stdoutOnly}.Run(ctx)
}

func streamBrew(ctx context.Context, log *sys.Output, args ...string) (int, string, error) {
	file, all, err := brewCall(ctx, args...)
	if err != nil {
		return -1, "", err
	}
	code, out := sys.Command{File: file, Args: all, Timeout: time.Hour}.Stream(ctx, log.Add)
	return code, out, nil
}

// ConsoleUser ist der am Mac angemeldete Benutzer, leer = niemand.
func ConsoleUser(ctx context.Context) string {
	_, out := sys.Run(ctx, 5*time.Second, "/usr/bin/stat", "-f", "%Su", "/dev/console")
	if user := strings.TrimSpace(out); user != "root" && user != "loginwindow" && account.MatchString(user) {
		return user
	}
	return ""
}

// installBrew richtet Homebrew über das offizielle Installationspaket ein. Besitzer wird der gerade am Mac angemeldete
// Benutzer (HOMEBREW_PKG_USER).
func installBrew(ctx context.Context) error {
	if !sys.Mac {
		return errors.New("Homebrew gibt es nur auf dem Mac.")
	}
	if BrewPath() != "" {
		return errors.New("Homebrew ist schon installiert.")
	}
	user := ConsoleUser(ctx)
	if user == "" {
		return errors.New("Es ist niemand am Mac angemeldet. Homebrew braucht einen angemeldeten Benutzer als Besitzer.")
	}
	dir, err := os.MkdirTemp("", "bastion-brew-")
	if err != nil {
		return err
	}
	defer os.RemoveAll(dir)
	data, err := fetch.API(ctx, "https://api.github.com/repos/Homebrew/brew/releases/latest", 4<<20, 2*time.Minute)
	if err != nil {
		return fmt.Errorf("Homebrew ließ sich nicht herunterladen: %w", err)
	}
	var release struct {
		Assets []struct {
			Url string `json:"browser_download_url"`
		} `json:"assets"`
	}
	if err := sys.Unmarshal(data, &release); err != nil {
		return fmt.Errorf("Homebrew ließ sich nicht herunterladen: %w", err)
	}
	i := slices.IndexFunc(release.Assets, func(a struct {
		Url string `json:"browser_download_url"`
	}) bool {
		return strings.HasSuffix(strings.ToLower(a.Url), ".pkg") && strings.HasPrefix(a.Url, "https://github.com/Homebrew/brew/releases/")
	})
	if i < 0 {
		return errors.New("Im Homebrew-Release fehlt das Installationspaket.")
	}
	pkg := filepath.Join(dir, "Homebrew.pkg")
	if err := fetch.Save(ctx, release.Assets[i].Url, pkg, 1<<30, 30*time.Minute); err != nil {
		return fmt.Errorf("Homebrew ließ sich nicht herunterladen: %w", err)
	}
	// Signatur des Pakets prüfen (Apple-Notarisierung), bevor installer es als root ausführt.
	if code, out := sys.Run(ctx, time.Minute, "/usr/sbin/pkgutil", "--check-signature", pkg); code != 0 {
		return errors.New("Die Signatur des Homebrew-Pakets ist ungültig: " + sys.LastLine(out))
	}
	// Den Namen der Datei gibt Homebrew vor. Ein vorhandener Verweis an dieser Stelle darf nicht umgelenkt werden.
	owner := "/var/tmp/.homebrew_pkg_user.plist"
	os.Remove(owner)
	text := `<?xml version="1.0" encoding="UTF-8"?>` + "\n" + `<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">` + "\n" +
		`<plist version="1.0"><dict><key>HOMEBREW_PKG_USER</key><string>` + user + "</string></dict></plist>\n"
	f, err := os.OpenFile(owner, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	_, err = f.WriteString(text)
	if err = errors.Join(err, f.Close()); err != nil {
		return err
	}
	if code, out := sys.Run(ctx, 20*time.Minute, "/usr/sbin/installer", "-pkg", pkg, "-target", "/"); code != 0 || BrewPath() == "" {
		return fmt.Errorf("Homebrew ließ sich nicht installieren (%d): %s", code, sys.LastLine(out))
	}
	return nil
}

// ---------- Apps im Ganzen ersetzen ----------

// Seit macOS 13 dürfen fremde Programme eine App nicht mehr ändern, auch nicht als root („App-Verwaltung“). Deshalb fasst
// der Agent nichts im Inneren der App an, auch nicht den Besitzer: Die alte wird beiseitegelegt und kommt zurück, wenn die
// neue nicht ankommt. Verbietet macOS schon das Beiseitelegen, ist noch nichts geändert.

// Auf demselben Laufwerk wie /Applications, damit das Beiseitelegen ein einziger Schritt ist. Nicht daneben, sonst fände
// das Inventar die App doppelt.
func holding() string { return filepath.Join(sys.DataDir(), "app-swap") }

var swapGate sync.Mutex

// SwapApp ersetzt die App bundle durch das, was install an derselben Stelle ablegt.
func SwapApp(bundle string, install func() error, log func(string)) error {
	return swapApp(bundle, holding(), install, log)
}

func swapApp(bundle, holding string, install func() error, log func(string)) error {
	swapGate.Lock()
	defer swapGate.Unlock()
	if !sys.IsDir(bundle) {
		return install()
	}
	if err := os.MkdirAll(holding, 0o700); err != nil {
		return fmt.Errorf("Die App lässt sich nicht ersetzen: %w", err)
	}
	folder, err := os.MkdirTemp(holding, "app-")
	if err != nil {
		return fmt.Errorf("Die App lässt sich nicht ersetzen: %w", err)
	}
	old := filepath.Join(folder, filepath.Base(bundle))
	if err := os.Rename(bundle, old); err != nil {
		os.RemoveAll(folder)
		if errors.Is(err, os.ErrPermission) {
			return fmt.Errorf("macOS verbietet dem Agent, %s zu ersetzen. Es wurde nichts geändert. %s", strings.TrimSuffix(filepath.Base(bundle), ".app"), allow())
		}
		return fmt.Errorf("Die App lässt sich nicht ersetzen: %w", err)
	}
	done := false
	defer func() {
		if done {
			os.RemoveAll(folder)
		} else if err := restoreApp(old, bundle); err != nil {
			log(fmt.Sprintf("[hinweis] Die bisherige App liegt noch in %s: %v", old, err))
		} else {
			log("Die bisherige App ist wieder an ihrem Platz.")
		}
	}()
	if err := install(); err != nil {
		return err
	}
	if !sys.IsDir(bundle) {
		return errors.New("Die neue App ist nicht angekommen.")
	}
	done = true
	return nil
}

func restoreApp(old, bundle string) error {
	// Eine halb angekommene neue App muss erst aus dem Weg.
	if sys.IsDir(bundle) {
		if err := os.Rename(bundle, filepath.Join(filepath.Dir(old), "unfertig")); err != nil {
			return err
		}
	}
	if err := os.Rename(old, bundle); err != nil {
		return err
	}
	return os.RemoveAll(filepath.Dir(old))
}

// recoverApps: Wurde der Agent mittendrin beendet, liegt eine App noch beiseite. Fehlt sie an ihrem Platz, kommt sie
// zurück, sonst ist die alte überflüssig.
func recoverApps(holding, applications string) {
	if !sys.IsDir(holding) || !swapGate.TryLock() {
		return
	}
	defer swapGate.Unlock()
	folders, _ := os.ReadDir(holding)
	for _, f := range folders {
		folder := filepath.Join(holding, f.Name())
		apps, _ := filepath.Glob(filepath.Join(folder, "*.app"))
		if len(apps) == 0 || sys.IsDir(filepath.Join(applications, filepath.Base(apps[0]))) {
			os.RemoveAll(folder)
		} else {
			_ = restoreApp(apps[0], filepath.Join(applications, filepath.Base(apps[0])))
		}
	}
}

func allow() string {
	exe, err := os.Executable()
	if err != nil {
		exe = "bastion-agent"
	}
	return "Bitte am Mac unter Systemeinstellungen, Datenschutz & Sicherheit, Festplattenvollzugriff das Programm " + exe + " hinzufügen und einschalten, dann noch einmal versuchen."
}

// explainMac: Homebrew scheitert am selben Schutz und nennt dann das Terminal, das es hier nicht gibt. Leer = daran lag es nicht.
func explainMac(output string) string {
	blocked := strings.Contains(output, "App Management permissions") || slices.ContainsFunc(sys.Lines(output), func(l string) bool {
		return strings.Contains(l, ".app") && strings.HasSuffix(strings.TrimSpace(l), "Operation not permitted")
	})
	if !blocked {
		return ""
	}
	return "macOS verbietet dem Agent, diese App zu ändern. " + allow()
}
