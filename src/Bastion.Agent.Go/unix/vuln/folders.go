//go:build unix

package vuln

import (
	"regexp"
	"strings"
	"unicode"
)

// Der Server prüft die Ordner schon beim Speichern, ein Eintrag aus einer älteren Fassung kommt hier trotzdem nicht ungeprüft an.

const maxPattern = 300

// cleanPattern bringt einen Eintrag in seine feste Form. Leer: So einen Ordner gibt es nicht, oder er träfe alles.
func cleanPattern(text string) string {
	text = strings.TrimSpace(strings.Trim(strings.TrimSpace(text), `"„“`))
	if text == "" || len([]rune(text)) > maxPattern || strings.ContainsFunc(text, unicode.IsControl) || strings.ContainsAny(text, `<>|"%`) ||
		strings.HasPrefix(text, `\\`) || strings.HasPrefix(text, "//") || text[0] == '~' || text[0] == '$' {
		return ""
	}
	if text[0] != '/' {
		// Nur ein Name, gilt überall. Alles andere, auch ein Laufwerk von Windows, trifft hier nichts.
		if text = strings.TrimRight(text, `\/`); strings.ContainsAny(text, `\/:`) || strings.Trim(text, "*?") == "" {
			return ""
		}
	} else {
		text = "/" + strings.Join(strings.FieldsFunc(text, func(r rune) bool { return r == '/' }), "/")
	}
	for part := range strings.SplitSeq(text, "/") {
		if part == "." || part == ".." {
			return ""
		}
	}
	return text
}

// pattern trifft genau den gemeinten Ordner: die Suche geht von oben nach unten und lässt damit auch alles darunter aus.
func pattern(text string, ignoreCase bool) *regexp.Regexp {
	var body strings.Builder
	for _, r := range text {
		switch r {
		case '*':
			body.WriteString(`[^\\/]*`)
		case '?':
			body.WriteString(`[^\\/]`)
		case '/', '\\':
			body.WriteString(`[\\/]`)
		default:
			body.WriteString(regexp.QuoteMeta(string(r)))
		}
	}
	start := `(?s)\A`
	if ignoreCase {
		start = `(?si)\A`
	}
	if text[0] != '/' {
		start += `(?:.*[\\/])?`
	}
	return regexp.MustCompile(start + body.String() + `\z`)
}
