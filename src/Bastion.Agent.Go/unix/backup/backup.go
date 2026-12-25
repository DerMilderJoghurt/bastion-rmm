//go:build unix

// Package backup hebt auf, was Bastion am Gerät löscht oder überschreibt, damit es sich zurückholen lässt: je Art ein Ordner im Datenordner des
// Agents, den nur root lesen darf. Aufbau und Ort sind dieselben wie beim .NET-Agent, seine Sicherungen bleiben also nutzbar.
package backup

import (
	"cmp"
	"crypto/rand"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"sync"
	"time"

	"bastion-agent/unix/sys"
)

// Saved ist eine Sicherung.
type Saved[T any] struct {
	Id   string    `json:"id"`
	Utc  time.Time `json:"utc"`
	By   string    `json:"by"`
	Data T         `json:"data"`
}

const keep = 100

var (
	lock    sync.Mutex
	last    int64
	validId = regexp.MustCompile(`^[0-9a-f]{32}$`)
)

func folderOf(kind string) string { return filepath.Join(sys.DataDir(), "backup", kind) }

// Add meldet einen Fehler beim Schreiben: Ohne Sicherung wird nichts gelöscht.
func Add(kind, by string, data any) error {
	lock.Lock()
	defer lock.Unlock()
	folder := folderOf(kind)
	if err := os.MkdirAll(folder, 0o700); err != nil {
		return err
	}
	if err := os.Chmod(folder, 0o700); err != nil {
		return err
	}
	last = max(last+1, time.Now().UnixMilli())
	entry := Saved[any]{newId(last), time.Now().UTC(), by, data}
	if err := sys.Save(filepath.Join(folder, entry.Id+".json"), entry); err != nil {
		return err
	}
	all := files(folder)
	for _, old := range all[:max(0, len(all)-keep)] {
		_ = os.Remove(old)
	}
	return nil
}

// newId ist eine UUID der Version 7: vorne die Zeit, deshalb zugleich die Reihenfolge.
func newId(millis int64) string {
	var b [16]byte
	_, _ = rand.Read(b[:])
	binary.BigEndian.PutUint64(b[:8], uint64(millis)<<16|0x7000|uint64(b[6]&0x0f)<<8|uint64(b[7]))
	b[8] = b[8]&0x3f | 0x80
	return hex.EncodeToString(b[:])
}

// List sind alle Sicherungen einer Art, die neuesten zuerst. Eine beschädigte Datei fehlt einfach.
func List[T any](kind string) []Saved[T] {
	list := []Saved[T]{}
	for _, file := range files(folderOf(kind)) {
		var entry Saved[T]
		if data, err := os.ReadFile(file); err == nil && json.Unmarshal(data, &entry) == nil {
			list = append(list, entry)
		}
	}
	slices.SortStableFunc(list, func(a, b Saved[T]) int { return cmp.Compare(b.Id, a.Id) })
	return list
}

// Remove löscht eine Sicherung, die zurückgeholt ist.
func Remove(kind, id string) {
	if validId.MatchString(id) {
		_ = os.Remove(filepath.Join(folderOf(kind), id+".json"))
	}
}

// Find ist eine Sicherung nach ihrer Kennung.
func Find[T any](kind, id string) *Saved[T] {
	all := List[T](kind)
	if i := slices.IndexFunc(all, func(s Saved[T]) bool { return s.Id == id }); i >= 0 {
		return &all[i]
	}
	return nil
}

func files(folder string) []string {
	list, _ := filepath.Glob(filepath.Join(folder, "*.json"))
	return list
}
