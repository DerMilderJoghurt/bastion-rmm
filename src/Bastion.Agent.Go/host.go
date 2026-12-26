package main

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"time"
	"unicode/utf8"
)

// Was der Kern den angemeldeten Funktionen bietet.

var errOffline = errors.New("keine Verbindung zum Server")

func (a *agent) Send(method string, args ...any) error {
	if h := a.current(); h != nil {
		return h.send(method, args...)
	}
	return errOffline
}

func (a *agent) Invoke(result any, method string, args ...any) error {
	if h := a.current(); h != nil {
		return h.invoke(result, method, args...)
	}
	return errOffline
}

func (a *agent) Connected() bool { return a.current() != nil }
func (a *agent) WantInventory()  { a.wantInventory(reasonUpdates) }
func (a *agent) Version() string { return version }
func (a *agent) Rid() string     { return ownRid() }
func (a *agent) DataDir() string { return a.cfg.dir }

const maxDownload = 1 << 30

func (a *agent) Download(ctx context.Context, path, target, sum string) error {
	return download(ctx, a.cfg, path, target, sum)
}

// download lädt neben das Ziel und benennt erst um, wenn die Prüfsumme stimmt.
func download(ctx context.Context, c *config, path, target, sum string) (err error) {
	state := c.loadState()
	if state == nil {
		return errors.New("das Gerät ist nicht angemeldet")
	}
	base, err := c.server(state.ServerURL)
	if err != nil {
		return err
	}
	ctx, stop := context.WithTimeout(ctx, 20*time.Minute)
	defer stop()
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, base.String()+path, nil)
	if err != nil {
		return err
	}
	request.Header = state.headers()
	response, err := c.client().Do(request)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		// Bei Programmen von Sensoren nennt der Server den Grund.
		if response.StatusCode == http.StatusServiceUnavailable && strings.HasPrefix(path, "/api/agent/sensors/") && strings.HasPrefix(response.Header.Get("Content-Type"), "text/plain") {
			if text, _ := io.ReadAll(io.LimitReader(response.Body, 300)); len(text) > 0 && utf8.Valid(text) {
				return errors.New(string(text))
			}
		}
		return fmt.Errorf("der Server antwortet mit %s", response.Status)
	}
	if err = os.MkdirAll(filepath.Dir(target), 0o700); err != nil {
		return err
	}
	part := target + ".part"
	file, err := os.OpenFile(part, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o600)
	if err != nil {
		return err
	}
	defer func() {
		if err != nil {
			os.Remove(part)
		}
	}()
	hash := sha256.New()
	n, err := io.Copy(io.MultiWriter(file, hash), io.LimitReader(response.Body, maxDownload+1))
	if closing := file.Close(); err == nil {
		err = closing
	}
	if err != nil {
		return err
	}
	if n > maxDownload {
		return errors.New("die Datei ist zu groß")
	}
	if !strings.EqualFold(hex.EncodeToString(hash.Sum(nil)), sum) {
		return errChecksum
	}
	return os.Rename(part, target)
}

var errChecksum = errors.New("die Prüfsumme stimmt nicht")
