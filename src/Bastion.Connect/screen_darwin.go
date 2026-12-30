package main

import (
	"os"
	"os/exec"
	"path/filepath"
)

func openURL(url string) error { return exec.Command("/usr/bin/open", url).Run() }

// screenPhoto nimmt den Hauptbildschirm auf. Ohne die Erlaubnis „Bildschirmaufnahme“ zeigt macOS darauf nur den Hintergrund.
func screenPhoto() ([]byte, error) {
	dir, err := os.MkdirTemp("", "bastion")
	if err != nil {
		return nil, err
	}
	defer os.RemoveAll(dir)
	path := filepath.Join(dir, "foto.jpg")
	if err := exec.Command("/usr/sbin/screencapture", "-x", "-t", "jpg", path).Run(); err != nil {
		return nil, err
	}
	return os.ReadFile(path)
}
