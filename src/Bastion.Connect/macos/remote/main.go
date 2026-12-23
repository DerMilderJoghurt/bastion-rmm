//go:build darwin

// „Bastion Fernwartung“ startet den Bildschirm-Helfer des Bastion-Agents in der Sitzung des Benutzers. macOS bindet die
// Freigaben für Bildschirmaufnahme und Bedienungshilfen an dieses Programm. Es ist deshalb so klein, dass es sich fast nie
// ändert: Jede Änderung hier kostet alle Macs ihre Freigaben. Dann auch die Version in Info.plist anheben.
package main

import (
	"os"
	"os/exec"
	"os/signal"
	"regexp"
	"syscall"
)

const folder, agent = "/usr/local/bastion-agent", "/usr/local/bastion-agent/bastion-agent"

var pipe = regexp.MustCompile(`^bastion-rd-[0-9a-f]{32}$`)

func main() { os.Exit(run()) }

func run() int {
	if len(os.Args) != 3 || os.Args[1] != "--pipe" || !pipe.MatchString(os.Args[2]) || !trusted(folder) || !trusted(agent) {
		return 2
	}
	cmd := exec.Command(agent, "remote-helper", "--pipe", os.Args[2])
	cmd.Dir = "/"
	// Nichts aus der Umgebung übernehmen: Darüber ließe sich dem Helfer fremder Code unterschieben, der dann die Freigaben hätte.
	cmd.Env = []string{"PATH=/usr/bin:/bin:/usr/sbin:/sbin", "HOME=" + os.Getenv("HOME"), "TMPDIR=/private/tmp", "LANG=de_DE.UTF-8",
		"DOTNET_EnableDiagnostics=0", "DOTNET_BUNDLE_EXTRACT_BASE_DIR=" + folder + "/native"}
	if cmd.Start() != nil {
		return 1
	}
	ending := make(chan os.Signal, 1)
	signal.Notify(ending, syscall.SIGTERM, syscall.SIGINT, syscall.SIGHUP)
	go func() {
		<-ending
		_ = cmd.Process.Signal(syscall.SIGTERM)
	}()
	_ = cmd.Wait()
	return cmd.ProcessState.ExitCode()
}

// trusted: Der Agent gehört root, und niemand sonst darf ihn austauschen.
func trusted(path string) bool {
	info, err := os.Lstat(path)
	if err != nil {
		return false
	}
	owner, ok := info.Sys().(*syscall.Stat_t)
	return ok && owner.Uid == 0 && info.Mode()&os.ModeSymlink == 0 && info.Mode().Perm()&0o022 == 0
}
