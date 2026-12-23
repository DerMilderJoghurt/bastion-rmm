package main

import (
	"os"
	"os/exec"
	"path/filepath"
	"strings"

	"golang.org/x/sys/unix"
)

// searchRoots: zuerst der eigene Ordner, dann das Startlaufwerk und angeschlossene Laufwerke, ohne Netzlaufwerke.
func searchRoots() (roots []string, skip func(path string) bool) {
	if home, err := os.UserHomeDir(); err == nil {
		roots = append(roots, home)
	}
	roots = append(roots, "/")
	volumes, _ := os.ReadDir("/Volumes")
	for _, v := range volumes {
		var fs unix.Statfs_t
		at := filepath.Join("/Volumes", v.Name())
		if v.IsDir() && unix.Statfs(at, &fs) == nil && fs.Flags&unix.MNT_LOCAL != 0 {
			roots = append(roots, at)
		}
	}
	return roots, skipFolder
}

// skipFolder: /System/Volumes enthält dieselben Dateien noch einmal, /Volumes kommt einzeln dran.
func skipFolder(path string) bool {
	return path == "/dev" || path == "/Volumes" || path == "/System/Volumes" || strings.HasSuffix(path, "/.Trash") || strings.HasSuffix(path, "/.Trashes")
}

// reveal zeigt die Datei im Finder.
func (m *macPanel) reveal(path string) error {
	return exec.Command("/usr/bin/open", "-R", path).Run()
}
