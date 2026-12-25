//go:build unix

package discovery

import (
	"encoding/xml"
	"io"
	"strings"
	"unicode/utf8"

	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// element ist ein Teil eines XML-Dokuments ohne seinen Namensraum.
type element struct {
	name  string
	space string
	text  strings.Builder
	nodes []*element
}

// parseXML liest ein Dokument oder liefert nil. Ein eigener Dokumenttyp ist verboten, darüber ließen sich fremde Dateien einbinden.
func parseXML(text string) *element {
	d := xml.NewDecoder(strings.NewReader(sys.Clean(text)))
	d.CharsetReader = func(charset string, input io.Reader) (io.Reader, error) {
		data, err := io.ReadAll(input)
		if err == nil && !strings.EqualFold(charset, "utf-8") && !utf8.Valid(data) {
			return strings.NewReader(latin1(data)), nil
		}
		return strings.NewReader(string(data)), err
	}
	var root *element
	var open []*element
	for {
		token, err := d.Token()
		if err == io.EOF && len(open) == 0 {
			return root
		}
		if err != nil || len(open) > 100 {
			return nil
		}
		switch t := token.(type) {
		case xml.Directive:
			return nil
		case xml.StartElement:
			e := &element{name: t.Name.Local, space: t.Name.Space}
			if len(open) > 0 {
				parent := open[len(open)-1]
				parent.nodes = append(parent.nodes, e)
			} else if root != nil {
				return nil
			} else {
				root = e
			}
			open = append(open, e)
		case xml.EndElement:
			open = open[:len(open)-1]
		case xml.CharData:
			// Wie in .NET gehört zum Wert eines Elements auch der Text der darin liegenden.
			for _, e := range open {
				e.text.Write(t)
			}
		}
	}
}

func (e *element) value() string {
	if e == nil {
		return ""
	}
	return strings.TrimSpace(e.text.String())
}

// all sind alle Teile mit diesem Namen in der Reihenfolge des Dokuments, auch das Element selbst nicht.
func (e *element) all(name string) []*element {
	if e == nil {
		return nil
	}
	var list []*element
	for _, n := range e.nodes {
		if n.name == name {
			list = append(list, n)
		}
		list = append(list, n.all(name)...)
	}
	return list
}

func (e *element) find(name string) *element {
	if list := e.all(name); len(list) > 0 {
		return list[0]
	}
	return nil
}

func (e *element) child(name string) *element {
	if e != nil {
		for _, n := range e.nodes {
			if n.name == name {
				return n
			}
		}
	}
	return nil
}

func clipped(text string) *string { return sys.Str(tool.Clip(strings.TrimSpace(text), 200)) }

func escaped(text string) string {
	var b strings.Builder
	_ = xml.EscapeText(&b, []byte(text))
	return b.String()
}
