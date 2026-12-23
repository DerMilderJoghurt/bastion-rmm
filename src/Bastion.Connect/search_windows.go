package main

import (
	"os"
	"path/filepath"
	"strings"

	"golang.org/x/sys/windows"
)

// searchRoots: zuerst der eigene Ordner, dort liegt das meiste, dann alle Laufwerke im Gerät. Netzlaufwerke bleiben außen vor.
func searchRoots() (roots []string, skip func(path string) bool) {
	if home, err := os.UserHomeDir(); err == nil {
		roots = append(roots, home)
	}
	mask, _ := windows.GetLogicalDrives()
	for i := range 26 {
		if mask&(1<<i) == 0 {
			continue
		}
		root := string(rune('A'+i)) + `:\`
		name, _ := windows.UTF16PtrFromString(root)
		if kind := windows.GetDriveType(name); kind == windows.DRIVE_FIXED || kind == windows.DRIVE_REMOVABLE {
			roots = append(roots, root)
		}
	}
	return roots, skipFolder
}

func skipFolder(path string) bool {
	return strings.EqualFold(filepath.Base(path), "$Recycle.Bin")
}

// reveal zeigt die Datei im Explorer.
func (w *panelWindow) reveal(path string) error {
	windir, err := windows.GetWindowsDirectory()
	if err != nil {
		return err
	}
	file, _ := windows.UTF16PtrFromString(filepath.Join(windir, "explorer.exe"))
	args, err := windows.UTF16PtrFromString(`/select,"` + path + `"`)
	if err != nil {
		return err
	}
	return windows.ShellExecute(windows.Handle(w.hwnd), nil, file, args, nil, windows.SW_SHOWNORMAL)
}
