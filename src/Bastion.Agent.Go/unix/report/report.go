//go:build unix

// Package report meldet, wie Installationen, Aktualisierungen und Deinstallationen ausgingen, die Bastion gestartet hat.
// Bei einem Fehler geht das Protokoll mit, ein Erfolg erledigt frühere Fehler. Ohne Verbindung warten die Meldungen.
package report

import (
	"bytes"
	"compress/gzip"
	"context"
	"fmt"
	"regexp"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/sys"
)

const (
	Install, Upgrade, Uninstall = "install", "upgrade", "uninstall"
	Reinstall, CleanReinstall   = "reinstall", "cleanreinstall"

	maxWaiting = 500
	maxLog     = 200_000
	around     = 60
)

// Entry ist InstallReportDto.
type Entry struct {
	Action  string    `json:"action"`
	Key     string    `json:"key"`
	Title   string    `json:"title"`
	Source  string    `json:"source"`
	Ok      bool      `json:"ok"`
	AtUtc   time.Time `json:"atUtc"`
	Version *string   `json:"version"`
	Code    *int      `json:"code"`
	Inner   *int      `json:"inner"`
	Message *string   `json:"message"`
	JobId   *string   `json:"jobId"`
	AsUser  bool      `json:"asUser"`
	Custom  bool      `json:"custom"`
	Log     []byte    `json:"log"`
}

// Run beschreibt einen Lauf, aus dem eine Meldung wird. Error leer heißt: hat geklappt.
type Run struct {
	Action, Key, Title, Source, Error string
	Code                              *int
	Output, Version, JobId            string
	Custom                            bool
}

type Queue struct {
	mu      sync.Mutex
	waiting []*Entry
	wake    chan struct{}
}

// Reports ist die eine Warteschlange des Agents.
var Reports = NewQueue()

func NewQueue() *Queue { return &Queue{wake: make(chan struct{}, 1)} }

func (q *Queue) Add(r Run) {
	entry := Create(r)
	q.mu.Lock()
	if q.waiting = append(q.waiting, entry); len(q.waiting) > maxWaiting {
		q.waiting = q.waiting[1:]
	}
	q.mu.Unlock()
	select {
	case q.wake <- struct{}{}:
	default:
	}
}

func Create(r Run) *Entry {
	e := &Entry{Action: r.Action, Key: r.Key, Title: r.Title, Source: r.Source, Ok: r.Error == "", AtUtc: time.Now().UTC(), Version: sys.Str(r.Version), Code: r.Code, JobId: sys.Str(r.JobId), Custom: r.Custom}
	if e.Ok {
		return e
	}
	e.Message = sys.Ptr(Mask(sys.Short(r.Error, 1000)))
	if text := strings.TrimRight(r.Output, " \t\r\n"); text != "" {
		e.Log = Pack(text)
	}
	return e
}

// Send schickt die Meldungen, solange ctx gilt. Scheitert send mit gone = true, ist die Verbindung weg und die Meldung
// wartet auf die nächste. Lehnt der Server sie ab, wäre ein zweiter Versuch vergeblich.
func (q *Queue) Send(ctx context.Context, send func(context.Context, *Entry) (gone bool)) {
	for {
		q.mu.Lock()
		var first *Entry
		if len(q.waiting) > 0 {
			first = q.waiting[0]
		}
		q.mu.Unlock()
		if first == nil {
			select {
			case <-ctx.Done():
				return
			case <-q.wake:
			}
			continue
		}
		if ctx.Err() != nil || send(ctx, first) {
			return
		}
		q.mu.Lock()
		if len(q.waiting) > 0 && q.waiting[0] == first {
			q.waiting = q.waiting[1:]
		}
		q.mu.Unlock()
	}
}

const hidden = "•••"

var (
	named   = regexp.MustCompile(`(?i)((?:password|passwort|kennwort|passwd|pwd|secret|token|api[-_]?key|access[-_]?key|client[-_]?secret)"?\s*(?:=|":)\s*"?)[^\s"'&;,|]+`)
	address = regexp.MustCompile(`(?i)(\b[a-z][a-z0-9+.\-]*://[^\s/:@]*:)[^\s/@]+@`)
	header  = regexp.MustCompile(`(?i)(\b(?:Bearer|Basic)\s+)[A-Za-z0-9+/=._~\-]{12,}`)
	keys    = regexp.MustCompile(`(?i)(\b[\w.\-]*(?:pidkey|serial(?:number|nr|key)?|licen[sc]e(?:key|code)?|lizenz(?:schl[uü]ssel|code)?|productkey|activation(?:key|code)|passphrase|password|kennwort)\s*(?:=|:)\s*"?)[^\s"';,|]{4,}`)
	stop    = regexp.MustCompile(`(?i)\b(?:Return value|Rückgabewert) 3\b`)
)

// Secrets blendet Kennwörter und Tokens in einer Zeile aus, auch für das Agent-Log.
func Secrets(line string) string {
	line = named.ReplaceAllString(line, "${1}"+hidden)
	line = address.ReplaceAllString(line, "${1}"+hidden+"@")
	return header.ReplaceAllString(line, "${1}"+hidden)
}

// Mask blendet zusätzlich Lizenzschlüssel aus. Installationsprogramme schreiben ihre Parameter gern ins Protokoll.
func Mask(text string) string {
	lines := strings.Split(text, "\n")
	for i, l := range lines {
		lines[i] = keys.ReplaceAllString(Secrets(l), "${1}"+hidden)
	}
	return strings.Join(lines, "\n")
}

// Shorten behält den Anfang der Fehlerstelle und das Ende. Dazwischen steht, wie viele Zeilen fehlen.
func Shorten(text string, max int) string {
	if len(text) <= max {
		return text
	}
	lines := strings.Split(text, "\n")
	spot := -1
	for i, l := range lines {
		if stop.MatchString(l) {
			spot = i
			break
		}
	}
	from := len(lines)
	for room := max * 2 / 3; from > 0 && room-len(lines[from-1])-1 > 0; from-- {
		room -= len(lines[from-1]) + 1
	}
	var parts []string
	next := 0
	gap := func(until int) {
		if until > next {
			parts = append(parts, fmt.Sprintf("[… %d Zeilen ausgelassen …]", until-next))
		}
	}
	if spot >= 0 && spot < from {
		start, end := max0(spot-around), min(from, spot+10)
		gap(start)
		for _, l := range lines[start:end] {
			parts = append(parts, sys.Short(l, 2000))
		}
		next = end
	}
	gap(from)
	parts = append(parts, lines[from:]...)
	result := strings.Join(parts, "\n")
	if len(result) > max {
		result = strings.ToValidUTF8(result[len(result)-max:], "")
	}
	return result
}

func max0(n int) int { return max(n, 0) }

func Pack(text string) []byte {
	text = strings.Trim(strings.ReplaceAll(strings.ReplaceAll(sys.Clean(text), "\r\n", "\n"), "\r", "\n"), "\n")
	var b bytes.Buffer
	zip, _ := gzip.NewWriterLevel(&b, gzip.BestCompression)
	zip.Write([]byte(Mask(Shorten(text, maxLog))))
	zip.Close()
	return b.Bytes()
}
