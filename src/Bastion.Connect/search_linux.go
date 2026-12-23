package main

import (
	"context"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"time"

	"github.com/godbus/dbus/v5"
)

// searchRoots: zuerst der eigene Ordner, dann alles ab „/“. Netzlaufwerke, /proc und Ähnliches bleiben außen vor.
func searchRoots() (roots []string, skip func(path string) bool) {
	if home, err := os.UserHomeDir(); err == nil {
		roots = append(roots, home)
	}
	info, _ := os.ReadFile("/proc/self/mountinfo")
	foreign := foreignMounts(string(info))
	return append(roots, "/"), func(path string) bool {
		return foreign[path] || strings.HasSuffix(path, "/.local/share/Trash")
	}
}

// foreignMounts liest aus mountinfo, wo etwas eingehängt ist, das nicht auf einem Laufwerk im Gerät liegt.
func foreignMounts(info string) map[string]bool {
	out := map[string]bool{}
	for _, line := range strings.Split(info, "\n") {
		left, right, ok := strings.Cut(line, " - ")
		fields, kind := strings.Fields(left), strings.Fields(right)
		if !ok || len(fields) < 5 || len(kind) < 1 {
			continue
		}
		// Leerzeichen und Ähnliches stehen dort als Oktalzahl.
		at := strings.NewReplacer(`\040`, " ", `\011`, "\t", `\012`, "\n", `\134`, `\`).Replace(fields[4])
		switch kind[0] {
		case "ext2", "ext3", "ext4", "xfs", "btrfs", "zfs", "f2fs", "jfs", "reiserfs", "bcachefs", "vfat", "exfat", "ntfs", "ntfs3", "fuseblk":
			delete(out, at) // darüber eingehängt, das zuletzt Eingehängte gilt
		default:
			if at != "/" && at != "/tmp" {
				out[at] = true
			}
		}
	}
	return out
}

// reveal zeigt die Datei im Dateimanager. Kennt der Desktop das nicht, öffnet sich nur der Ordner.
func (m *linuxPanel) reveal(path string) error {
	if showInFileManager(path) == nil {
		return nil
	}
	return startForUser([]string{"xdg-open", filepath.Dir(path)})
}

func showInFileManager(path string) error {
	conn, err := dbus.ConnectSessionBus()
	if err != nil {
		return err
	}
	defer conn.Close()
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	uri := (&url.URL{Scheme: "file", Path: path}).String()
	return conn.Object("org.freedesktop.FileManager1", "/org/freedesktop/FileManager1").CallWithContext(ctx, "org.freedesktop.FileManager1.ShowItems", 0, []string{uri}, "").Err
}
