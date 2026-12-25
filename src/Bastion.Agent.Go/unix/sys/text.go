//go:build unix

package sys

import (
	"bytes"
	"encoding/json"
	"regexp"
	"strconv"
	"strings"
	"time"
	"unicode"
	"unicode/utf8"
)

// Clean entfernt Nullzeichen und macht aus ungültigen Bytes Ersatzzeichen. PostgreSQL lehnt sonst den ganzen Datensatz ab.
func Clean(s string) string {
	if strings.IndexByte(s, 0) >= 0 {
		s = strings.ReplaceAll(s, "\x00", "")
	}
	return strings.ToValidUTF8(s, "\uFFFD")
}

// Lines teilt in Zeilen ohne Wagenrücklauf und ohne leere Zeilen.
func Lines(s string) []string {
	var list []string
	for line := range strings.SplitSeq(s, "\n") {
		if line = strings.TrimRight(line, "\r"); strings.TrimSpace(line) != "" {
			list = append(list, line)
		}
	}
	return list
}

// LastLine ist die letzte Zeile mit Inhalt.
func LastLine(s string) string {
	lines := Lines(s)
	if len(lines) == 0 {
		return ""
	}
	return strings.TrimSpace(lines[len(lines)-1])
}

// Str macht aus einem Text eine wahlweise Angabe: leer wird zu null.
func Str(s string) *string {
	if s = strings.TrimSpace(s); s == "" {
		return nil
	}
	return &s
}

func Ptr[T any](v T) *T { return &v }

// Val liest eine wahlweise Angabe, fehlt sie, ist es der Nullwert.
func Val[T any](p *T) T {
	if p == nil {
		var none T
		return none
	}
	return *p
}

// JSON schreibt wie der Server es erwartet. Sonderzeichen bleiben lesbar.
func JSON(v any) string {
	var b strings.Builder
	enc := json.NewEncoder(&b)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(v); err != nil {
		return "null"
	}
	return strings.TrimSuffix(b.String(), "\n")
}

// Unmarshal liest JSON eines anderen Programms. Nullzeichen stehen darin als \u0000 und fallen hier gleich weg.
func Unmarshal(data []byte, v any) error { return json.Unmarshal(dropNull(data), v) }

func dropNull(data []byte) []byte {
	const null = `\u0000`
	if !bytes.Contains(data, []byte(null)) {
		return data
	}
	out := make([]byte, 0, len(data))
	for i := 0; i < len(data); i++ {
		switch {
		case data[i] != '\\':
			out = append(out, data[i])
		case bytes.HasPrefix(data[i:], []byte(null)):
			i += len(null) - 1
		case i+1 < len(data): // Ein doppelter Rückstrich vor u0000 ist kein Nullzeichen
			out = append(out, data[i], data[i+1])
			i++
		}
	}
	return out
}

// List macht aus einer leeren Liste [] statt null.
func List[T any](v []T) []T {
	if v == nil {
		return []T{}
	}
	return v
}

// Short kürzt auf max Zeichen.
func Short(s string, max int) string {
	if utf8.RuneCountInString(s) <= max {
		return s
	}
	return string([]rune(s)[:max]) + " …"
}

// Single macht aus Steuerzeichen Leerzeichen.
func Single(s string) string {
	return strings.TrimSpace(strings.Map(func(r rune) rune {
		if unicode.IsControl(r) {
			return ' '
		}
		return r
	}, s))
}

// UserText säubert Text aus der Weboberfläche: keine Steuerzeichen außer dem Zeilenumbruch, höchstens max Zeichen.
func UserText(s string, max int) string {
	var b strings.Builder
	n := 0
	for _, r := range s {
		if n == max {
			break
		}
		if r == '\n' || !unicode.IsControl(r) {
			b.WriteRune(r)
			n++
		}
	}
	return strings.TrimSpace(b.String())
}

func HasControl(s string) bool { return strings.IndexFunc(s, unicode.IsControl) >= 0 }

func Int(s string) (int64, bool) {
	n, err := strconv.ParseInt(strings.TrimSpace(s), 10, 64)
	return n, err == nil
}

func Millis(t time.Time) int64 { return t.UnixMilli() }

// Find ist die erste Gruppe des Musters oder leer.
func Find(re *regexp.Regexp, s string) string {
	if m := re.FindStringSubmatch(s); m != nil {
		return m[len(m)-1]
	}
	return ""
}
