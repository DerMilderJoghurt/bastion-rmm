package sys

import (
	"os"
	"time"

	"golang.org/x/sys/unix"
)

// Created ist, wann eine Datei oder ein Ordner angelegt wurde; kennt das Dateisystem das nicht, die letzte Änderung.
func Created(path string) (time.Time, bool) {
	var s unix.Statx_t
	if unix.Statx(unix.AT_FDCWD, path, 0, unix.STATX_BTIME, &s) == nil && s.Mask&unix.STATX_BTIME != 0 && s.Btime.Sec > 0 {
		return time.Unix(s.Btime.Sec, int64(s.Btime.Nsec)), true
	}
	info, err := os.Stat(path)
	if err != nil {
		return time.Time{}, false
	}
	return info.ModTime(), true
}
