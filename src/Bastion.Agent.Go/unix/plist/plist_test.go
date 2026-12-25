package plist

import (
	"encoding/base64"
	"fmt"
	"testing"
)

const sample = "YnBsaXN0MDDZAQIDBAUGBwgJCgsMDxAREhUWVERhdGFVR3Jvc3NZS2VlcEFsaXZlVUxhYmVsVE5hbWVUUG9ydF8QEFByb2dyYW1Bcmd1bWVudHNZUnVuQXRMb2FkVFdlcnRCAQIT//////////vRDQ5eU3VjY2Vzc2Z1bEV4aXQIXxASZGUuYmVpc3BpZWwuZGllbnN0ZgBQAHIA/ABmAGUAchEfkKITFF8QFy91c3IvbG9jYWwvYmluL2JlaXNwaWVsWC0tZGFlbW9uCSM/+AAAAAAAAAgbICYwNjtAU11iZW5xgIGWo6apw8zNAAAAAAAAAQEAAAAAAAAAFwAAAAAAAAAAAAAAAAAAANY="

func TestBinaer(t *testing.T) {
	data, _ := base64.StdEncoding.DecodeString(sample)
	d, _ := Parse(data).(Dict)
	got := fmt.Sprint(d["Label"], d["Name"], d["Port"], d["Gross"], d["Wert"], d["RunAtLoad"], d["Data"], d["ProgramArguments"], d.Dict("KeepAlive")["SuccessfulExit"])
	if want := "de.beispiel.dienst Prüfer 8080 -5 1.5 true [1 2] [/usr/local/bin/beispiel --daemon] false"; got != fmt.Sprint("de.beispiel.dienst", "Prüfer", int64(8080), int64(-5), 1.5, true, []byte{1, 2}, []any{"/usr/local/bin/beispiel", "--daemon"}, false) {
		t.Errorf("%s\n%s", got, want)
	}
	// Kein beschädigtes Byte darf den Agent beenden oder endlos beschäftigen.
	for i := 8; i < len(data); i++ {
		broken := append([]byte(nil), data...)
		broken[i] = 0xFF
		Parse(broken)
	}
	for _, b := range [][]byte{nil, []byte("kein plist"), data[:60]} {
		if Parse(b) != nil {
			t.Errorf("%q gelesen", b)
		}
	}
}

func TestXml(t *testing.T) {
	d, _ := Parse([]byte(`<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict><key>A</key><string>x &amp; y</string><key>B</key><true/><key>C</key><array><integer>3</integer></array></dict></plist>`)).(Dict)
	if fmt.Sprint(d["A"], d["B"], d["C"]) != fmt.Sprint("x & y", true, []any{int64(3)}) {
		t.Errorf("%v", d)
	}
}
