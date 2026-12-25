//go:build unix

package sys

import (
	"bytes"
	"encoding/json"
	"maps"
	"slices"
	"strconv"
)

// Node ist ein Stück JSON, dessen Aufbau je nach Fassung des anderen Programms schwankt. Was fehlt oder eine andere Form
// hat, ist leer statt ein Fehler.
type Node struct{ v any }

// Parse liest JSON, etwa von pvesh oder Docker.
func Parse(data string) (Node, error) {
	decoder := json.NewDecoder(bytes.NewReader(dropNull([]byte(data))))
	decoder.UseNumber()
	var v any
	if err := decoder.Decode(&v); err != nil {
		return Node{}, err
	}
	return Node{v}, nil
}

func (n Node) Get(keys ...string) Node {
	for _, key := range keys {
		m, _ := n.v.(map[string]any)
		n = Node{m[key]}
	}
	return n
}

func (n Node) Has(key string) bool { m, _ := n.v.(map[string]any); _, ok := m[key]; return ok }
func (n Node) IsObject() bool      { _, ok := n.v.(map[string]any); return ok }
func (n Node) IsList() bool        { _, ok := n.v.([]any); return ok }

// Text ist der Wert als Text, auch bei Zahlen. Wahr und falsch sind „1“ und „0“.
func (n Node) Text() string {
	switch v := n.v.(type) {
	case string:
		return v
	case json.Number:
		return v.String()
	case bool:
		if v {
			return "1"
		}
		return "0"
	}
	return ""
}

// Str ist nur ein echter Text.
func (n Node) Str() string { s, _ := n.v.(string); return s }
func (n Node) Bool() bool  { b, _ := n.v.(bool); return b }

// Real liest eine Zahl, auch wenn sie als Text geschrieben ist.
func (n Node) Real() *float64 {
	if _, ok := n.v.(bool); ok {
		return nil
	}
	f, err := strconv.ParseFloat(n.Text(), 64)
	if err != nil {
		return nil
	}
	return &f
}

func (n Node) Int() *int64 {
	if i, err := strconv.ParseInt(n.Text(), 10, 64); err == nil && n.v != nil {
		return &i
	}
	if f := n.Real(); f != nil {
		return Ptr(int64(*f))
	}
	return nil
}

func (n Node) Items() []Node {
	list, _ := n.v.([]any)
	items := make([]Node, len(list))
	for i, v := range list {
		items[i] = Node{v}
	}
	return items
}

// Keys sind die Namen eines Objekts, sortiert.
func (n Node) Keys() []string {
	m, _ := n.v.(map[string]any)
	return slices.Sorted(maps.Keys(m))
}
