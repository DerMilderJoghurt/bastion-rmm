// Package logs schreibt das Log des Agents. Aufbau und Namen der Dateien sind wie beim .NET-Agent, denn der Server liest beide gleich.
package logs

import (
	"bytes"
	"compress/gzip"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"sort"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"bastion-agent/tool"
)

const (
	logFileBytes = 1 << 20
	logDays      = 30
	PartBytes    = 256 * 1024
	hiddenText   = "•••"
)

type logger struct {
	mu       sync.Mutex
	dir      string
	max      int64
	file     *os.File
	name     string
	size     int64
	echo     bool
	readOnly bool // der Wächter schreibt ans Ende der Datei des Agents, räumt aber nicht auf
	verbose  atomic.Int64
	urgent   atomic.Bool
	problems map[string]*problem
}

var log = &logger{echo: true, problems: map[string]*problem{}}

// Open legt fest, wohin das Log geht. Ein Wächter schreibt ans Ende derselben Datei, räumt aber nicht auf.
func Open(dir string, megabytes int, guard bool) {
	log.mu.Lock()
	defer log.mu.Unlock()
	log.dir = dir
	log.max = int64(megabytes) << 20
	if log.max <= 0 {
		log.max = 20 << 20
	}
	log.readOnly = guard
	info, err := os.Stderr.Stat()
	log.echo = err == nil && info.Mode()&os.ModeCharDevice != 0 && !isDevNull(info) || Visible()
	if os.MkdirAll(log.dir, 0o700) != nil {
		log.dir = ""
	}
	tool.Trace = func(format string, args ...any) { Debug("Befehl", format, args...) }
}

// Visible: Unter Home Assistant steht das Log der App dort, was sie auf die Fehlerausgabe schreibt.
func Visible() bool { return os.Getenv("BASTION_LOG_STDERR") == "1" }

func isDevNull(info os.FileInfo) bool {
	null, err := os.Stat(os.DevNull)
	return err == nil && os.SameFile(info, null)
}

func Close() {
	log.mu.Lock()
	defer log.mu.Unlock()
	if log.file != nil {
		log.file.Close()
		log.file = nil
	}
}

func Debug(source, format string, args ...any) {
	if time.Now().Unix() < log.verbose.Load() {
		log.write("DEBUG", source, fmt.Sprintf(format, args...))
	}
}
func Info(source, format string, args ...any) {
	log.write("INFO ", source, fmt.Sprintf(format, args...))
}
func Warn(source, format string, args ...any) {
	log.write("WARN ", source, fmt.Sprintf(format, args...))
}
func Error(source, format string, args ...any) {
	log.write("ERROR", source, fmt.Sprintf(format, args...))
}

func (l *logger) write(level, source, text string) {
	text = Mask(tool.Clean(strings.TrimSpace(text)))
	line := time.Now().Format("2006-01-02 15:04:05") + " " + level + " " + source + ": " + strings.ReplaceAll(text, "\n", "\n    ") + "\n"
	l.mu.Lock()
	defer l.mu.Unlock()
	if level == "WARN " || level == "ERROR" {
		l.urgent.Store(true)
		l.note(strings.TrimSpace(level), source, text, time.Now().Round(0))
	}
	if l.echo {
		os.Stderr.WriteString(line)
	}
	if l.dir == "" {
		return
	}
	today := time.Now().Format("2006-01-02")
	if l.file == nil || l.size >= logFileBytes || !strings.HasPrefix(l.name, "agent-"+today) {
		l.next(today)
	}
	if l.file != nil {
		n, _ := l.file.WriteString(line)
		l.size += int64(n)
	}
}

// next öffnet die jüngste Datei von heute oder beginnt eine neue und räumt alte weg.
func (l *logger) next(today string) {
	if l.file != nil {
		l.file.Close()
		l.file = nil
	}
	count := 0
	files := l.files()
	for _, f := range files {
		if strings.HasPrefix(f.name, "agent-"+today) {
			count, _ = strconv.Atoi(f.name[17:20])
			if f.size >= logFileBytes {
				count++
			}
		}
	}
	l.name = fmt.Sprintf("agent-%s-%03d.log", today, count)
	file, err := os.OpenFile(filepath.Join(l.dir, l.name), os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o600)
	if err != nil {
		return
	}
	l.file, l.size = file, 0
	if info, err := file.Stat(); err == nil {
		l.size = info.Size()
	}
	if l.readOnly {
		return
	}
	var sum int64
	oldest := "agent-" + time.Now().AddDate(0, 0, -logDays).Format("2006-01-02")
	for i := len(files) - 1; i >= 0; i-- {
		sum += files[i].size
		if files[i].name != l.name && (sum > l.max-logFileBytes || files[i].name < oldest) {
			os.Remove(filepath.Join(l.dir, files[i].name))
		}
	}
}

type logFile struct {
	name string
	size int64
}

var logName = regexp.MustCompile(`^agent-\d{4}-\d{2}-\d{2}-\d{3}\.log$`)

// files nennt alle Dateien, die älteste zuerst.
func (l *logger) files() []logFile {
	entries, _ := os.ReadDir(l.dir)
	var list []logFile
	for _, e := range entries {
		if !logName.MatchString(e.Name()) {
			continue
		}
		if info, err := e.Info(); err == nil {
			list = append(list, logFile{e.Name(), info.Size()})
		}
	}
	sort.Slice(list, func(a, b int) bool { return list[a].name < list[b].name })
	return list
}

// ---- Auffälligkeiten für den Agent-Status am Gerät ----

// Problem ist eine Auffälligkeit, die sich wiederholt.
type Problem struct {
	Level   string    `json:"level"`
	Source  string    `json:"source"`
	Message string    `json:"message"`
	Count   int       `json:"count"`
	LastUtc time.Time `json:"lastUtc"`
}

// problem merkt sich, wann eine Meldung im Beobachtungsfenster vorkam.
type problem struct {
	level, source, message string
	times                  []time.Time
}

const (
	// problemWindow: So lange zählt ein Vorkommen. Wie beim Agent für Windows, der Server schreibt „/ 60 min“ dazu.
	problemWindow = time.Hour
	maxProblems   = 200
)

// threshold nennt, ab wie vielen Vorkommen eine Meldung gilt. Das Inventar läuft nur in großen Abständen und fängt jedes Mal neu an: Hier zählt schon ein Fehler.
func threshold(source string) int {
	if source == "Inventar" || source == "Dienste" {
		return 1
	}
	return 3
}

var digits = regexp.MustCompile(`\d+`)

func (l *logger) note(level, source, text string, now time.Time) {
	key := source + "|" + digits.ReplaceAllString(text, "#")
	p := l.problems[key]
	if p == nil {
		if len(l.problems) >= maxProblems {
			l.prune(now)
		}
		if len(l.problems) >= maxProblems {
			return
		}
		p = &problem{source: source}
		l.problems[key] = p
	}
	p.level, p.message = strings.ToLower(level), tool.Clip(text, 400)
	p.times = append(p.times, now)
	if extra := len(p.times) - 1000; extra > 0 {
		p.times = slices.Delete(p.times, 0, extra)
	}
}

// prune vergisst, was älter ist als das Beobachtungsfenster.
func (l *logger) prune(now time.Time) {
	for key, p := range l.problems {
		p.times = slices.DeleteFunc(p.times, func(t time.Time) bool { return now.Sub(t) > problemWindow })
		if len(p.times) == 0 {
			delete(l.problems, key)
		}
	}
}

func (l *logger) repeated(now time.Time) []Problem {
	l.prune(now)
	list := []Problem{}
	for _, p := range l.problems {
		if len(p.times) >= threshold(p.source) {
			list = append(list, Problem{p.level, p.source, p.message, len(p.times), p.times[len(p.times)-1].UTC()})
		}
	}
	sort.Slice(list, func(a, b int) bool { return list[a].LastUtc.After(list[b].LastUtc) })
	return list[:min(len(list), 10)]
}

// Repeated nennt, was in der letzten Stunde mehrfach vorkam und noch nicht erledigt ist.
func Repeated() []Problem {
	log.mu.Lock()
	defer log.mu.Unlock()
	return log.repeated(time.Now().Round(0))
}

// Resolve: Der Vorgang hat geklappt, seine früheren Fehler sind erledigt. Im Log bleiben sie stehen.
func Resolve(sources ...string) {
	log.mu.Lock()
	defer log.mu.Unlock()
	for key, p := range log.problems {
		if slices.Contains(sources, p.source) {
			delete(log.problems, key)
		}
	}
}

// Settle: Jemand hat ein Inventar angefordert. Vorbei ist damit alles, was dabei nicht wieder auftritt. Ein Update, das bis jetzt
// nicht geklappt hat, bleibt stehen: Danach liefe ein neuer Agent mit leerem Gedächtnis.
func Settle() {
	log.mu.Lock()
	defer log.mu.Unlock()
	for key, p := range log.problems {
		if p.source != "Update" {
			delete(log.problems, key)
		}
	}
}

// ---- Lesen ----

// After liefert das nächste Stück ab einer Stelle „Datei:Byte“, immer ganze Zeilen. Ohne Stelle beginnt es mit der ältesten Datei.
func After(position string, limit int) (text []byte, to string) {
	l := log
	l.mu.Lock()
	defer l.mu.Unlock()
	name, offset := "", int64(0)
	if n, o, ok := strings.Cut(position, ":"); ok && logName.MatchString(n) {
		name = n
		offset, _ = strconv.ParseInt(o, 10, 64)
	}
	for _, f := range l.files() {
		if f.name < name {
			continue
		}
		start := int64(0)
		if f.name == name && offset <= f.size {
			start = offset
		}
		if start >= f.size {
			continue
		}
		data, err := readAt(filepath.Join(l.dir, f.name), start, limit)
		if err != nil {
			continue
		}
		if end := bytes.LastIndexByte(data, '\n'); end >= 0 {
			data = data[:end+1]
		} else if len(data) < limit {
			continue // die letzte Zeile entsteht gerade
		}
		return data, fmt.Sprintf("%s:%d", f.name, start+int64(len(data)))
	}
	return nil, position
}

func readAt(path string, offset int64, limit int) ([]byte, error) {
	f, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	data := make([]byte, limit)
	n, err := f.ReadAt(data, offset)
	if err != nil && err != io.EOF {
		return nil, err
	}
	return data[:n], nil
}

func logLevelOf(line string) int {
	if len(line) < 25 || line[0] < '0' || line[0] > '9' || line[4] != '-' || line[13] != ':' {
		return -1
	}
	switch strings.TrimSpace(line[20:25]) {
	case "TRACE", "DEBUG":
		return 0
	case "INFO":
		return 1
	case "WARN":
		return 2
	case "ERROR":
		return 3
	case "CRIT":
		return 4
	}
	return -1
}

func logLevelWanted(level string) int {
	switch level {
	case "debug", "":
		return 0
	case "warn":
		return 2
	case "error":
		return 3
	}
	return 1
}

// logEntry ist ein Eintrag samt seinen eingerückten Folgezeilen.
type logEntry struct {
	place string
	text  string
}

// Before liefert die jüngsten Einträge vor einer Stelle, der jüngste zuletzt, und die Stelle für die Seite davor.
func Before(cursor string, count int, level, search string) (lines []string, next *string) {
	l := log
	l.mu.Lock()
	files := l.files()
	l.mu.Unlock()
	name, offset := "", int64(-1)
	if n, o, ok := strings.Cut(cursor, ":"); ok && logName.MatchString(n) {
		name = n
		offset, _ = strconv.ParseInt(o, 10, 64)
	}
	wanted, search := logLevelWanted(level), strings.ToLower(search)
	var found []logEntry
	for i := len(files) - 1; i >= 0; i-- {
		f := files[i]
		if name != "" && f.name > name {
			continue
		}
		data, err := os.ReadFile(filepath.Join(l.dir, f.name))
		if err != nil {
			continue
		}
		if f.name == name && offset >= 0 && offset < int64(len(data)) {
			data = data[:offset]
		}
		entries := splitEntries(f.name, data)
		for j := len(entries) - 1; j >= 0; j-- {
			e := entries[j]
			if logLevelOf(e.text) < wanted && logLevelOf(e.text) >= 0 || search != "" && !strings.Contains(strings.ToLower(e.text), search) {
				continue
			}
			if len(found) == count {
				last := found[count-1].place
				next = &last
				return reversed(found), next
			}
			found = append(found, e)
		}
	}
	return reversed(found), nil
}

func splitEntries(name string, data []byte) []logEntry {
	var list []logEntry
	at := 0
	for _, line := range strings.SplitAfter(string(data), "\n") {
		text := strings.TrimRight(line, "\r\n")
		if text != "" {
			if logLevelOf(text) < 0 && len(list) > 0 {
				list[len(list)-1].text += "\n" + text
			} else {
				list = append(list, logEntry{fmt.Sprintf("%s:%d", name, at), text})
			}
		}
		at += len(line)
	}
	return list
}

func reversed(entries []logEntry) []string {
	lines := make([]string, len(entries))
	for i, e := range entries {
		lines[len(entries)-1-i] = e.text
	}
	return lines
}

func Gzip(data []byte) []byte {
	var b bytes.Buffer
	z := gzip.NewWriter(&b)
	_, _ = z.Write(data)
	_ = z.Close()
	return b.Bytes()
}

// ---- Geheimnisse ----

var (
	namedSecret  = regexp.MustCompile(`(?i)((?:password|passwort|kennwort|passwd|pwd|secret|token|api[-_]?key|access[-_]?key|client[-_]?secret)"?\s*(?:=|":)\s*"?)[^\s"'&;,|]+`)
	urlSecret    = regexp.MustCompile(`(?i)(\b[a-z][a-z0-9+.\-]*://[^\s/:@]*:)[^\s/@]+@`)
	headerSecret = regexp.MustCompile(`(?i)(\b(?:Bearer|Basic)\s+)[A-Za-z0-9+/=._~\-]{12,}`)
)

func Mask(line string) string {
	line = namedSecret.ReplaceAllString(line, "${1}"+hiddenText)
	line = urlSecret.ReplaceAllString(line, "${1}"+hiddenText+"@")
	return headerSecret.ReplaceAllString(line, "${1}"+hiddenText)
}

// Urgent sagt, ob seit dem letzten TakeUrgent eine Warnung oder ein Fehler dazukam.
func Urgent() bool { return log.urgent.Load() }

func TakeUrgent() bool { return log.urgent.Swap(false) }

// SetVerbose schaltet Einzelheiten bis zu diesem Zeitpunkt ein, der Nullwert schaltet sie aus.
func SetVerbose(until time.Time) {
	if until.IsZero() {
		log.verbose.Store(0)
	} else {
		log.verbose.Store(until.Unix())
	}
}

// Verbose nennt, bis wann Einzelheiten ins Log kommen, sonst den Nullwert.
func Verbose() time.Time {
	if until := log.verbose.Load(); until > time.Now().Unix() {
		return time.Unix(until, 0)
	}
	return time.Time{}
}
