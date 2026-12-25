//go:build unix

package window

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"net/url"
	"path/filepath"
	"regexp"
	"strings"
	"time"
	"unicode"

	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

const (
	filePath    = "/api/agent/chat/file"
	maxFileName = 120
)

var idPattern = regexp.MustCompile(`^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$`)

func isId(id string) bool {
	return idPattern.MatchString(id) && strings.Trim(id, "0-") != ""
}

// fileProblem: Darf dieser Benutzer eine Datei dieser Größe schicken? Leer = ja.
func (c *chatRooms) fileProblem(who caller, id string, size int64, window bool) string {
	c.Lock()
	defer c.Unlock()
	if !isId(id) || !c.canWrite(who.account, window) || c.config.FileMb <= 0 {
		return "denied"
	}
	if size <= 0 || size > int64(c.config.FileMb)<<20 {
		return "size"
	}
	if !online().Connected() {
		return "offline"
	}
	return ""
}

func fileClient(client *http.Client) *http.Client {
	long := *client
	long.Timeout = 30 * time.Minute
	return &long
}

// upload reicht die Datei des Benutzers an den Server weiter. Auf der Festplatte landet sie dabei nicht.
func (c *chatRooms) upload(ctx context.Context, who caller, id, file string, content io.Reader, size int64) result {
	failed := func(err error) result {
		logs.Debug("Chat", "Datei nicht gesendet: %v", err)
		return no("offline")
	}
	client, base, login, err := access()
	if err != nil {
		return failed(err)
	}
	full := name(ctx, who.account)
	if problem, err := c.startReply(online(), who, full); err != nil {
		return failed(err)
	} else if problem != "" {
		return no(problem)
	}
	query := url.Values{"account": {who.account}, "name": {full}, "id": {id}, "file": {cleanName(file)}}
	// Den Rest liest der Aufrufer weg, darum darf der Client die Datei nicht schließen.
	r, err := http.NewRequestWithContext(ctx, http.MethodPost, base+filePath+"?"+query.Encode(), io.NopCloser(content))
	if err != nil {
		return failed(err)
	}
	r.Header, r.ContentLength = login.Clone(), size
	r.Header.Set("Content-Type", "application/octet-stream")
	answer, err := fileClient(client).Do(r)
	if err != nil {
		return failed(err)
	}
	defer answer.Body.Close()
	if answer.StatusCode == http.StatusRequestEntityTooLarge {
		return no("size")
	}
	var written chatWritten
	if answer.StatusCode != http.StatusOK {
		return failed(errors.New(answer.Status))
	}
	if err := json.NewDecoder(io.LimitReader(answer.Body, 16<<20)).Decode(&written); err != nil {
		return failed(err)
	}
	return c.written(who, written)
}

// download öffnet eine Datei aus der Unterhaltung dieses Benutzers. Ob sie dazugehört, prüft der Server.
func (c *chatRooms) download(ctx context.Context, who caller, id string) (io.ReadCloser, int64, error) {
	c.Lock()
	known := c.on() && c.rooms[key(who.account)] != nil
	c.Unlock()
	if !known || !isId(id) {
		return nil, 0, errors.New("nicht erlaubt")
	}
	client, base, login, err := access()
	if err != nil {
		return nil, 0, err
	}
	r, err := http.NewRequestWithContext(ctx, http.MethodGet, base+filePath+"/"+id+"?account="+url.QueryEscape(who.account), nil)
	if err != nil {
		return nil, 0, err
	}
	r.Header = login.Clone()
	answer, err := fileClient(client).Do(r)
	if err != nil {
		return nil, 0, err
	}
	if answer.StatusCode != http.StatusOK || answer.ContentLength < 0 {
		answer.Body.Close()
		return nil, 0, errors.New(answer.Status)
	}
	return answer.Body, answer.ContentLength, nil
}

var reserved = regexp.MustCompile(`(?i)^(con|prn|aux|nul|com[1-9]|lpt[1-9])$`)

// cleanName ist ein Name, der auf jedem System nur eine Datei in dem Ordner bezeichnet, in dem sie landet. Zeichen, die die Leserichtung ändern,
// fallen weg: Mit ihnen sähe „gpj.exe“ aus wie ein Bild. Der Server prüft den Namen noch einmal.
func cleanName(name string) string {
	name = name[strings.LastIndexAny(name, `/\`)+1:]
	name = strings.Trim(strings.Map(func(r rune) rune {
		switch {
		case unicode.IsControl(r), r == 0xFFFD, unicode.In(r, unicode.Cf, unicode.Zl, unicode.Zp, unicode.Co), !assigned(r):
			return -1
		case strings.ContainsRune(`<>:"|?*`, r):
			return '_'
		}
		return r
	}, sys.Clean(name)), " .")
	if utf16Len(name) > maxFileName {
		ending := filepath.Ext(name)
		if utf16Len(ending) > 20 {
			ending = ""
		}
		var short strings.Builder
		n := utf16Len(ending)
		for _, r := range name {
			if n += utf16Len(string(r)); n > maxFileName {
				break
			}
			short.WriteRune(r)
		}
		name = strings.TrimRight(short.String(), " .") + ending
	}
	if name == "" {
		return "Datei"
	}
	if first, _, _ := strings.Cut(name, "."); reserved.MatchString(strings.TrimRight(first, " ")) {
		return "_" + name
	}
	return name
}

func assigned(r rune) bool {
	return unicode.In(r, unicode.L, unicode.M, unicode.N, unicode.P, unicode.S, unicode.Zs, unicode.Cs)
}
