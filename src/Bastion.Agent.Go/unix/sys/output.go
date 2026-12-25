//go:build unix

package sys

import (
	"regexp"
	"strings"
	"sync"
	"unicode/utf8"
)

// Output ist die mitlaufende Konsolenausgabe eines Auftrags: behält das Ende, höchstens max Zeichen. Wie in einer Konsole
// überschreibt ein Wagenrücklauf die Zeile, Fortschrittsanzeigen stehen also nur einmal da.
type Output struct {
	// Watch bekommt jedes neue Stück Ausgabe, um den laufenden Schritt daraus abzulesen.
	watch func(string)
	mu    sync.Mutex
	max   int
	text  []byte
	ret   bool
}

func NewOutput(max int) *Output { return &Output{max: max} }

func (o *Output) SetWatch(f func(string)) { o.mu.Lock(); o.watch = f; o.mu.Unlock() }

func (o *Output) Clear() { o.mu.Lock(); o.text, o.ret = nil, false; o.mu.Unlock() }

func (o *Output) Add(text string) {
	o.mu.Lock()
	o.append(text)
	watch := o.watch
	o.mu.Unlock()
	// Außerhalb der Sperre: Wer mitliest, nimmt eigene Sperren.
	if watch != nil {
		watch(text)
	}
}

// Line hängt eine eigene Zeile an, auch wenn die Ausgabe davor nicht mit einem Zeilenende aufhört.
func (o *Output) Line(line string) {
	o.mu.Lock()
	if len(o.text) > 0 && o.text[len(o.text)-1] != '\n' {
		o.append("\n")
	}
	o.append(line + "\n")
	watch := o.watch
	o.mu.Unlock()
	if watch != nil {
		watch("\n" + line + "\n")
	}
}

func (o *Output) append(text string) {
	text = StripControl(text)
	for i := 0; i < len(text); i++ {
		c := text[i]
		if c == '\r' {
			o.ret = true
			continue
		}
		if o.ret && c != '\n' {
			o.text = o.text[:strings.LastIndexByte(string(o.text), '\n')+1]
		}
		o.ret = false
		o.text = append(o.text, c)
	}
	if len(o.text) > o.max {
		cut := len(o.text) - o.max
		for cut < len(o.text) && !utf8.RuneStart(o.text[cut]) {
			cut++
		}
		o.text = append([]byte(nil), o.text[cut:]...)
	}
}

func (o *Output) String() string {
	o.mu.Lock()
	defer o.mu.Unlock()
	lines := strings.Split(string(o.text), "\n")
	kept := lines[:0]
	for _, l := range lines {
		if !isSpinner(l) {
			kept = append(kept, l)
		}
	}
	return strings.Join(kept, "\n")
}

var control = regexp.MustCompile(`\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07]*\x07|\x1B[()][A-Z0-9]|[\x00-\x08\x0B\x0C\x0E-\x1F]`)

// StripControl entfernt Farben, Cursorbewegungen und andere Steuerzeichen; Zeilenende und Wagenrücklauf bleiben.
func StripControl(text string) string { return control.ReplaceAllString(text, "") }

func isSpinner(line string) bool {
	t := strings.TrimSpace(line)
	return len(t) > 0 && len(t) <= 2 && strings.Trim(t, `-\|/`) == ""
}
