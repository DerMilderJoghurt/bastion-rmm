//go:build unix

package tools

import (
	"archive/zip"
	"errors"
	"io"
	"os"
	"path/filepath"
)

const maxUnpacked = 2 << 30

// extract entpackt ein Paket samt den Rechten seiner Dateien. Pfade außerhalb des Ziels und Verweise gibt es darin nicht.
func extract(file, target string) error {
	archive, err := zip.OpenReader(file)
	if err != nil {
		return err
	}
	defer archive.Close()
	if err := os.MkdirAll(target, 0o755); err != nil {
		return err
	}
	left := int64(maxUnpacked)
	for _, entry := range archive.File {
		mode := entry.Mode()
		if !filepath.IsLocal(entry.Name) || !mode.IsDir() && !mode.IsRegular() {
			return errors.New("Das Paket enthält einen unerlaubten Eintrag.")
		}
		path := filepath.Join(target, entry.Name)
		if mode.IsDir() {
			if err := os.MkdirAll(path, 0o755); err != nil {
				return err
			}
			continue
		}
		if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
			return err
		}
		n, err := write(entry, path, left)
		if err != nil {
			return err
		}
		left -= n
	}
	return nil
}

func write(entry *zip.File, path string, left int64) (int64, error) {
	in, err := entry.Open()
	if err != nil {
		return 0, err
	}
	defer in.Close()
	// Ausführbar bleibt ausführbar, schreiben darf nur root.
	mode := os.FileMode(0o644)
	if entry.Mode()&0o111 != 0 {
		mode = 0o755
	}
	out, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, mode)
	if err != nil {
		return 0, err
	}
	n, err := io.Copy(out, io.LimitReader(in, left+1))
	if err == nil && n > left {
		err = errors.New("Das Paket ist zu groß.")
	}
	if err == nil {
		err = os.Chmod(path, mode) // ohne umask
	}
	if e := out.Close(); err == nil {
		err = e
	}
	return n, err
}
