//go:build unix

package basics

import (
	"bytes"
	"crypto/rand"
	_ "embed"
	"encoding/base64"
	"encoding/hex"
	"regexp"
	"slices"
	"strings"
	"unicode/utf8"

	"bastion-agent/unix/sys"
)

// Variablen eines Skripts (ab 0.108.0): Nach dem Lauf stehen sie zwischen zwei Marken in der Ausgabe, eine je Zeile: Art, Name und Wert, die letzten beiden als Base64.

var (
	//go:embed library_return.ps1
	returnPowerShell string
	//go:embed library_return.sh
	returnShell string
	// Der Name verrät, dass hier vermutlich ein Geheimnis steht. Das zeigt auch der Test nicht.
	secretName = regexp.MustCompile(`(?i)pass(w|$|_)|pwd|kennw|secret|geheim|token|api_?key|credential|private_?key`)
)

const (
	// Damit das Skript auch nach sehr viel Ausgabe noch seine Variablen melden kann.
	tailBytes = 4 << 20 // 4 MB
	valueMost = 16_000
	valueTest = 500
	listMost  = 200
)

type scriptVariable struct {
	Name  string   `json:"name"`
	Type  string   `json:"type"`
	Value string   `json:"value"`
	Items []string `json:"items,omitempty"`
}

// wants sagt, ob Bastion nach dem Lauf Variablen lesen soll.
func (s *scriptSetup) wants() bool { return s != nil && (s.All || len(s.Return) > 0) }

func startPowerShell(back bool) string {
	text := strings.ReplaceAll(startScript, "\r\n", "\n")
	if back {
		text = strings.Replace(text, ". $bastionS @bastionP\n", strings.ReplaceAll(returnPowerShell, "\r\n", "\n")+". $bastionS @bastionP\n& $bastionR.run $bastionR\n", 1)
	}
	return encodedCommand(text)
}

// catcher merkt sich neben dem Anfang der Ausgabe auch das Ende, dort stehen die Variablen.
type catcher struct {
	*head
	tail []byte
	size int
}

func (c *catcher) Write(b []byte) (int, error) {
	c.size += len(b)
	c.tail = append(c.tail, b...)
	if over := len(c.tail) - tailBytes; over > tailBytes {
		c.tail = append([]byte(nil), c.tail[over:]...)
	}
	return c.head.Write(b)
}

// take nimmt den Abschnitt zwischen den Marken aus der Ausgabe. Gibt es keinen, kam das Skript nicht dazu.
func (c *catcher) take(s *scriptSetup, mark string) []scriptVariable {
	sign := []byte(mark)
	last := bytes.LastIndex(c.tail, sign)
	if last < 0 {
		return nil
	}
	first, before := bytes.LastIndex(c.tail[:last], sign), c.size-len(c.tail)
	if first < 0 {
		return nil
	}
	list := s.readVariables(string(c.tail[first+len(sign) : last]))
	// Der Umbruch vor der Marke gehört nicht zur Ausgabe.
	from, rest := before+first, bytes.TrimPrefix(c.tail[last+len(sign):], []byte("\n"))
	if from > 0 && first > 0 && c.tail[first-1] == '\n' {
		from--
	}
	if from <= len(c.text) {
		c.text, c.lost = c.text[:from:from], false
		_, _ = c.head.Write(rest)
	}
	return list
}

func (s *scriptSetup) readVariables(text string) []scriptVariable {
	list := []scriptVariable{}
	for _, line := range strings.Split(text, "\n") {
		parts := strings.Fields(line)
		if len(parts) == 0 {
			continue
		}
		values := []string{}
		for _, part := range parts[1:] {
			data, _ := base64.StdEncoding.DecodeString(part)
			values = append(values, sys.Clean(strings.ToValidUTF8(string(data), "")))
		}
		if len(values) == 0 {
			continue
		}
		v := scriptVariable{Name: values[0], Type: parts[0]}
		wanted, longest := slices.ContainsFunc(s.Return, func(n string) bool { return strings.EqualFold(n, v.Name) }), valueMost
		if !wanted {
			longest = valueTest
			if !s.All || slices.ContainsFunc(s.Values, func(i scriptValue) bool { return strings.EqualFold(i.Name, v.Name) }) {
				continue
			}
		}
		if input := slices.IndexFunc(s.Values, func(i scriptValue) bool { return strings.EqualFold(i.Name, v.Name) }); v.Type == "secret" || !wanted && secretName.MatchString(v.Name) || input >= 0 && s.Values[input].Type == "password" {
			list = append(list, scriptVariable{Name: v.Name, Type: "secret"})
			continue
		}
		if v.Type == "list" {
			for _, item := range values[1:min(len(values), listMost+1)] {
				v.Items = append(v.Items, shorten(s.mask(item), longest))
			}
		} else if len(values) > 1 {
			v.Value = shorten(s.mask(values[1]), longest)
		}
		list = append(list, v)
	}
	return list
}

func shorten(text string, longest int) string {
	if utf8.RuneCountInString(text) <= longest {
		return text
	}
	return string([]rune(text)[:longest])
}

// names sind die gewünschten Variablen, soweit ihr Name in einer Shell geht.
func (s *scriptSetup) names() []string {
	return slices.DeleteFunc(slices.Clone(s.Return), func(n string) bool { return !inputName.MatchString(n) })
}

func newMark() string {
	random := make([]byte, 16)
	_, _ = rand.Read(random)
	return "#bastion-" + hex.EncodeToString(random) + "#"
}
