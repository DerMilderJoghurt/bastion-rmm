//go:build unix

package bmc

import (
	"bytes"
	"encoding/hex"
	"encoding/json"
	"maps"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// Dieselben Dateien und Ergebnisse wie in HardwareSensorTests.cs, siehe tests/hardware/README.md.
func file(t *testing.T, path ...string) []byte {
	t.Helper()
	data, err := os.ReadFile(filepath.Join(append([]string{"..", "..", "..", ".."}, path...)...))
	if err != nil {
		t.Fatal(err)
	}
	return bytes.ReplaceAll(data, []byte("\r\n"), []byte("\n"))
}

func sample(t *testing.T, source string) *machine {
	t.Helper()
	data := file(t, "tests", "hardware", source)
	var m *machine
	var err error
	switch source[:4] {
	case "snmp":
		m, err = (&snmpReader{column: func(id string) (list []cell, err error) {
			for line := range strings.Lines(string(data)) {
				p := strings.SplitN(strings.TrimSuffix(line, "\n"), " ", 3)
				if row, inside := strings.CutPrefix(p[0], id+"."); inside {
					list = append(list, cell{row, p[2]})
				}
			}
			return list, nil
		}}).read()
	case "ipmi":
		known := map[string]string{}
		for line := range strings.Lines(string(data)) {
			ask, answer, _ := strings.Cut(strings.TrimSpace(line), " = ")
			known[ask] = answer
		}
		m, err = readIpmi(func(function, command, _ byte, data ...byte) (byte, []byte, error) {
			hexed := func(b ...byte) string { return either(hex.EncodeToString(b), "-") }
			code, answer, _ := strings.Cut(either(known[hexed(function)+" "+hexed(command)+" "+hexed(data...)], "c1 -"), " ")
			c, _ := hex.DecodeString(code)
			a, _ := hex.DecodeString(answer)
			return c[0], a, nil
		})
	case "ribc":
		parts := strings.Split(string(data), "=====\n")
		m = aboutIlo(documents(parts[0]))
		err = fillIlo(m, documents(parts[1]))
	default:
		var pages map[string]any
		reader := json.NewDecoder(bytes.NewReader(data))
		reader.UseNumber()
		if err := reader.Decode(&pages); err != nil {
			t.Fatal(err)
		}
		m, err = (&redfish{get: func(path string) (int, page, error) {
			path, _, _ = strings.Cut(path, "?")
			if v, found := pages[strings.TrimRight(path, "/")]; found {
				return 200, page{v}, nil
			}
			return 404, page{}, nil
		}}).read(page{pages["/redfish/v1"]})
		if m != nil {
			m.way = "Redfish"
		}
	}
	if err != nil {
		t.Fatal(source, err)
	}
	return m
}

func TestSameAsDotnet(t *testing.T) {
	var cases []struct {
		Name, Source string
		Settings     map[string]string
		Result       struct {
			Status, Message, Detail string
			Values                  map[string]float64
		}
	}
	if err := json.Unmarshal(file(t, "tests", "hardware", "expected.json"), &cases); err != nil || len(cases) == 0 {
		t.Fatal(err, len(cases))
	}
	now := time.Date(2026, 12, 26, 9, 40, 0, 0, time.UTC)
	for _, c := range cases {
		r := judge(sample(t, c.Source), c.Settings, now, time.UTC)
		if status := []string{"Ok", "Warning", "Error", "Unknown"}[r.Status]; status != c.Result.Status || r.Message != c.Result.Message || !maps.Equal(r.Values, c.Result.Values) {
			t.Errorf("%s:\n%s %s %v\nsoll\n%s %s %v", c.Name, status, r.Message, r.Values, c.Result.Status, c.Result.Message, c.Result.Values)
		}
		if r.Detail != c.Result.Detail {
			t.Errorf("%s:\n%s\nsoll\n%s", c.Name, r.Detail, c.Result.Detail)
		}
	}
}

// Beide Seiten bringen dieselbe Liste der Hersteller mit.
func TestSameVendors(t *testing.T) {
	if !bytes.Equal(snmpFile, file(t, "src", "Bastion.Sensors.Hardware", "snmp.json")) {
		t.Error("snmp.json weicht von der in src/Bastion.Sensors.Hardware ab")
	}
}
