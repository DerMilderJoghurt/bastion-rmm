package sys

import (
	"os"
	"syscall"
	"time"
)

// Created ist, wann eine Datei oder ein Ordner angelegt wurde.
func Created(path string) (time.Time, bool) {
	info, err := os.Stat(path)
	if err != nil {
		return time.Time{}, false
	}
	if s, ok := info.Sys().(*syscall.Stat_t); ok && s.Birthtimespec.Sec > 0 {
		return time.Unix(int64(s.Birthtimespec.Sec), int64(s.Birthtimespec.Nsec)), true
	}
	return info.ModTime(), true
}
