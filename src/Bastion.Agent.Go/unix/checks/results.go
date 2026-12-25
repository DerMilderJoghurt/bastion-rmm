//go:build unix

package checks

import (
	"bufio"
	"encoding/json"
	"os"
	"sync"
)

const (
	capacity = 5000 // bei einem Check je Minute gut drei Tage, danach fallen die ältesten weg
	batch    = 200
)

// store hält Ergebnisse, die der Server noch nicht hat. Sie stehen auch in einer Datei: Ist der Server nicht erreichbar, gehen sie bei einem
// Neustart nicht verloren.
type store struct {
	mu      sync.Mutex
	file    string
	waiting []*Result
	lines   int // Zeilen in der Datei, auch schon abgeschickte
}

func (s *store) load() {
	s.mu.Lock()
	defer s.mu.Unlock()
	f, err := os.Open(s.file)
	if err != nil {
		return
	}
	defer f.Close()
	lines := bufio.NewScanner(f)
	lines.Buffer(nil, 1<<20)
	for lines.Scan() {
		s.lines++
		var r Result
		// Beim Ausschalten kann eine Zeile abgebrochen sein.
		if json.Unmarshal(lines.Bytes(), &r) == nil && r.Values != nil {
			s.waiting = append(s.waiting, &r)
		}
	}
	s.trim()
}

func (s *store) trim() {
	if over := len(s.waiting) - capacity; over > 0 {
		s.waiting = append([]*Result(nil), s.waiting[over:]...)
	}
}

func (s *store) add(r Result) {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.waiting = append(s.waiting, &r)
	s.trim()
	if s.lines >= capacity*2 {
		s.write()
		return
	}
	f, err := os.OpenFile(s.file, os.O_APPEND|os.O_CREATE|os.O_WRONLY, 0o600)
	if err != nil {
		return
	}
	if _, err := f.Write(lines([]Result{r})); err == nil {
		s.lines++
	}
	_ = f.Close()
}

func (s *store) next() []*Result {
	s.mu.Lock()
	defer s.mu.Unlock()
	return append([]*Result(nil), s.waiting[:min(batch, len(s.waiting))]...)
}

func (s *store) count() int {
	s.mu.Lock()
	defer s.mu.Unlock()
	return len(s.waiting)
}

// done: Der Server hat sie.
func (s *store) done(sent []*Result) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for _, r := range sent { // inzwischen kann vorne etwas weggefallen sein
		if len(s.waiting) > 0 && s.waiting[0] == r {
			s.waiting = s.waiting[1:]
		}
	}
	if len(s.waiting) == 0 || s.lines >= capacity*2 {
		s.write()
	}
}

func (s *store) write() {
	if len(s.waiting) == 0 {
		if err := os.Remove(s.file); err == nil || os.IsNotExist(err) {
			s.lines = 0
		}
		return
	}
	list := make([]Result, len(s.waiting))
	for i, r := range s.waiting {
		list[i] = *r
	}
	if os.WriteFile(s.file+".tmp", lines(list), 0o600) == nil && os.Rename(s.file+".tmp", s.file) == nil {
		s.lines = len(list)
	}
}
