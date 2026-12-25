// Package plist liest die Einstellungsdateien von macOS in beiden Formaten, XML und binär. Hunderte Dateien über plutil
// zu lesen wäre viel zu langsam. Werte: string, int64, float64, bool, time.Time, []byte, []any und Dict.
package plist

import (
	"bytes"
	"encoding/base64"
	"encoding/binary"
	"encoding/xml"
	"errors"
	"io"
	"math"
	"os"
	"strconv"
	"strings"
	"time"
	"unicode/utf16"
)

type Dict map[string]any

const maxBytes, maxDepth, maxNodes = 4 << 20, 64, 100_000

var errFormat = errors.New("Ungültiger Aufbau.")

// ReadFile gibt die Einträge einer Datei zurück; nil, wenn sie fehlt, unlesbar ist oder keine Einträge mit Namen enthält.
func ReadFile(path string) Dict {
	info, err := os.Stat(path)
	if err != nil || info.Size() > maxBytes {
		return nil
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return nil
	}
	d, _ := Parse(data).(Dict)
	return d
}

// Parse liest beide Formate; nil bei einem Fehler.
func Parse(data []byte) (value any) {
	if bytes.HasPrefix(data, []byte("bplist00")) {
		// Kaputte Dateien können auf Stellen außerhalb zeigen.
		defer func() {
			if recover() != nil {
				value = nil
			}
		}()
		return readBinary(data)
	}
	dec := xml.NewDecoder(bytes.NewReader(data))
	dec.CharsetReader = func(_ string, in io.Reader) (io.Reader, error) { return in, nil }
	inside := false
	for {
		token, err := dec.Token()
		if err != nil {
			return nil
		}
		if start, ok := token.(xml.StartElement); ok {
			if !inside {
				inside = true
				if start.Name.Local == "plist" {
					continue
				}
			}
			v, err := readXML(dec, start, 0)
			if err != nil {
				return nil
			}
			return v
		}
	}
}

func readXML(dec *xml.Decoder, start xml.StartElement, depth int) (any, error) {
	if depth > maxDepth {
		return nil, errFormat
	}
	switch start.Name.Local {
	case "dict", "array":
		dict, list := Dict{}, []any{}
		key, named := "", false
		for {
			token, err := dec.Token()
			if err != nil {
				return nil, err
			}
			switch t := token.(type) {
			case xml.EndElement:
				if start.Name.Local == "dict" {
					return dict, nil
				}
				return list, nil
			case xml.StartElement:
				if t.Name.Local == "key" {
					if key, err = text(dec); err != nil {
						return nil, err
					}
					named = true
					continue
				}
				v, err := readXML(dec, t, depth+1)
				if err != nil {
					return nil, err
				}
				if list = append(list, v); named {
					dict[key], named = v, false
				}
			}
		}
	}
	s, err := text(dec)
	if err != nil {
		return nil, err
	}
	trimmed := strings.TrimSpace(s)
	switch start.Name.Local {
	case "true":
		return true, nil
	case "false":
		return false, nil
	case "integer":
		if n, err := strconv.ParseInt(trimmed, 0, 64); err == nil {
			return n, nil
		}
		return nil, nil
	case "real":
		if n, err := strconv.ParseFloat(trimmed, 64); err == nil {
			return n, nil
		}
		return nil, nil
	case "date":
		if t, err := time.Parse(time.RFC3339, trimmed); err == nil {
			return t, nil
		}
		return nil, nil
	case "data":
		data, err := base64.StdEncoding.DecodeString(strings.Join(strings.Fields(s), ""))
		return data, err
	}
	return strings.ReplaceAll(s, "\x00", ""), nil
}

func text(dec *xml.Decoder) (string, error) {
	var b strings.Builder
	for depth := 0; ; {
		token, err := dec.Token()
		if err != nil {
			return "", err
		}
		switch t := token.(type) {
		case xml.CharData:
			b.Write(t)
		case xml.StartElement:
			depth++
		case xml.EndElement:
			if depth--; depth < 0 {
				return b.String(), nil
			}
		}
	}
}

type reader struct {
	data                              []byte
	offset, ref, count, table, visits int
}

func readBinary(data []byte) any {
	if len(data) < 40 {
		return nil
	}
	t := data[len(data)-32:]
	r := &reader{data: data, offset: int(t[6]), ref: int(t[7]), count: int(binary.BigEndian.Uint64(t[8:])), table: int(binary.BigEndian.Uint64(t[24:]))}
	if r.offset < 1 || r.offset > 8 || r.ref < 1 || r.ref > 8 {
		return nil
	}
	return r.read(int(binary.BigEndian.Uint64(t[16:])), 0)
}

func (r *reader) number(at, size int) int64 {
	var n int64
	for _, b := range r.data[at : at+size] {
		n = n<<8 | int64(b)
	}
	return n
}

func (r *reader) read(index, depth int) any {
	// Verweise dürfen im Kreis zeigen, deshalb Tiefe und Anzahl begrenzen.
	if r.visits++; index < 0 || index >= r.count || depth > maxDepth || r.visits > maxNodes {
		panic(errFormat)
	}
	at := int(r.number(r.table+index*r.offset, r.offset))
	kind, low := r.data[at]>>4, int(r.data[at]&15)
	at++
	switch kind {
	case 0:
		switch low {
		case 8:
			return false
		case 9:
			return true
		}
		return nil
	case 1:
		size := 1 << low
		return r.number(at+max(0, size-8), min(8, size))
	case 2:
		if low == 2 {
			return float64(math.Float32frombits(binary.BigEndian.Uint32(r.data[at:])))
		}
		return math.Float64frombits(binary.BigEndian.Uint64(r.data[at:]))
	case 3:
		seconds := math.Float64frombits(binary.BigEndian.Uint64(r.data[at:]))
		return time.Unix(978307200+int64(seconds), 0).UTC()
	case 8:
		return r.number(at, low+1)
	}
	length := low
	if low == 15 {
		size := 1 << (r.data[at] & 15)
		length = int(r.number(at+1, size))
		at += 1 + size
	}
	if length < 0 || length > len(r.data) {
		panic(errFormat)
	}
	switch kind {
	case 4:
		return bytes.Clone(r.data[at : at+length])
	case 5:
		return strings.ReplaceAll(string(r.data[at:at+length]), "\x00", "")
	case 6:
		units := make([]uint16, length)
		for i := range units {
			units[i] = binary.BigEndian.Uint16(r.data[at+2*i:])
		}
		return strings.ReplaceAll(string(utf16.Decode(units)), "\x00", "")
	case 10, 12:
		list := make([]any, 0, length)
		for i := range length {
			list = append(list, r.read(int(r.number(at+i*r.ref, r.ref)), depth+1))
		}
		return list
	case 13:
		dict := Dict{}
		for i := range length {
			if key, ok := r.read(int(r.number(at+i*r.ref, r.ref)), depth+1).(string); ok {
				dict[key] = r.read(int(r.number(at+(length+i)*r.ref, r.ref)), depth+1)
			}
		}
		return dict
	}
	panic(errFormat)
}

// Text liest einen Eintrag als Text, sonst leer.
func (d Dict) Text(key string) string { s, _ := d[key].(string); return strings.TrimSpace(s) }

// Dict liest einen verschachtelten Eintrag.
func (d Dict) Dict(key string) Dict { v, _ := d[key].(Dict); return v }

// List liest eine Liste.
func (d Dict) List(key string) []any { v, _ := d[key].([]any); return v }

// Bool gilt auch für 1 und 0.
func (d Dict) Bool(key string) (value, ok bool) {
	switch v := d[key].(type) {
	case bool:
		return v, true
	case int64:
		return v != 0, true
	}
	return false, false
}

// Int liest eine ganze Zahl.
func (d Dict) Int(key string) (int64, bool) {
	switch v := d[key].(type) {
	case int64:
		return v, true
	case float64:
		return int64(v), true
	}
	return 0, false
}

// On sagt, ob ein Schalter ausdrücklich an ist.
func (d Dict) On(key string) bool { on, _ := d[key].(bool); return on }
