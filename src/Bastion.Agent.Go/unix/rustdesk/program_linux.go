package rustdesk

import (
	"context"
	"errors"
	"path/filepath"
	"time"

	"bastion-agent/unix/device"
	"bastion-agent/unix/sys"
)

const (
	executable   = "/usr/bin/rustdesk"
	packageLimit = 20 * time.Minute
)

// packager ist die Paketverwaltung, die auch die Abhängigkeiten holt.
func packager() string {
	for _, file := range []string{"/usr/bin/apt-get", "/usr/bin/zypper", "/usr/bin/dnf", "/usr/bin/yum"} {
		if sys.IsFile(file) {
			return file
		}
	}
	return ""
}

func (native) unsupported() string {
	switch {
	case !device.HasDesktop():
		return "Auf diesem Gerät gibt es keine grafische Oberfläche, RustDesk hätte dort nichts zu zeigen."
	case packager() == "":
		return "Diese Linux-Distribution wird nicht unterstützt (nur apt, dnf, yum und zypper)."
	}
	return ""
}

func (native) kind() string {
	switch filepath.Base(packager()) {
	case "apt-get":
		return "deb"
	case "zypper":
		return "suse"
	}
	return "rpm"
}

func (n native) install(ctx context.Context, file string) error {
	args := []string{"install", "-y", file}
	if n.kind() == "suse" {
		args = []string{"--non-interactive", "install", "--allow-unsigned-rpm", file}
	}
	if err := checked(ctx, packageLimit, packager(), args...); err != nil {
		return err
	}
	if !n.installed() {
		return errors.New("Das Paket ist installiert, das Programm fehlt aber.")
	}
	sleep(ctx, 3*time.Second) // der Dienst nimmt Befehle erst kurz nach dem Start an
	return nil
}

func (n native) uninstall(ctx context.Context) error {
	args := []string{"remove", "-y", "rustdesk"}
	switch n.kind() {
	case "deb":
		args[0] = "purge" // nimmt auch die Einstellungen mit
	case "suse":
		args = []string{"--non-interactive", "remove", "rustdesk"}
	}
	return checked(ctx, packageLimit, packager(), args...)
}
