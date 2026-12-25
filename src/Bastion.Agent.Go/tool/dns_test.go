package tool

import (
	"net/netip"
	"os"
	"path/filepath"
	"slices"
	"testing"
)

func TestUpstreamDNS(t *testing.T) {
	silent := func(netip.Addr) []string { return nil }
	for name, c := range map[string]struct {
		files map[string]string
		ask   func(netip.Addr) []string
		in    []string
		want  []string
	}{
		"echte Server bleiben":       {nil, func(netip.Addr) []string { t.Fatal("nicht fragen"); return nil }, []string{"10.0.10.1", "10.0.10.1"}, []string{"10.0.10.1"}},
		"dnsmasq antwortet":          {nil, func(netip.Addr) []string { return []string{"10.0.10.1", "10.0.10.2"} }, []string{"127.0.1.1"}, []string{"10.0.10.1", "10.0.10.2"}},
		"systemd-resolved":           {map[string]string{"run/systemd/resolve/resolv.conf": "nameserver 10.0.10.3\nsearch firma.example"}, silent, []string{"127.0.0.53"}, []string{"10.0.10.3"}},
		"Datei aus der Befehlszeile": {map[string]string{"proc/7/cmdline": "/usr/sbin/dnsmasq\x00-a\x00127.0.1.1\x00-r\x00/etc/oben\x00", "etc/oben": "nameserver 10.0.10.4"}, silent, []string{"127.0.1.1"}, []string{"10.0.10.4"}},
		"Einstellungsdatei":          {map[string]string{"proc/7/cmdline": "dnsmasq\x00--conf-file=/etc/x.conf\x00", "etc/x.conf": "# Test\nserver=/firma.example/10.0.10.9\nserver = 10.0.10.5#53\n"}, silent, []string{"127.0.1.1"}, []string{"10.0.10.5"}},
		"der einer VM zählt nicht":   {map[string]string{"proc/7/cmdline": "dnsmasq\x00--listen-address=10.0.3.1\x00--server=10.0.10.6\x00"}, silent, []string{"127.0.1.1"}, []string{"127.0.1.1"}},
		"QNAP von Hand":              {map[string]string{"etc/config/uLinux.conf": "[Network]\nDomain Name Server 1 = 10.0.10.7\nDomain Name Server 2 = 0.0.0.0\n"}, silent, []string{"127.0.1.1"}, []string{"10.0.10.7"}},
		"nichts bekannt":             {nil, func(netip.Addr) []string { return []string{"127.0.0.1"} }, []string{"127.0.0.1", "10.0.10.8"}, []string{"127.0.0.1", "10.0.10.8"}},
	} {
		root := t.TempDir()
		for path, text := range c.files {
			path = filepath.Join(root, path)
			_ = os.MkdirAll(filepath.Dir(path), 0o755)
			_ = os.WriteFile(path, []byte(text), 0o644)
		}
		if got := upstreamDNS(c.in, root, c.ask); !slices.Equal(got, c.want) {
			t.Errorf("%s: %v statt %v", name, got, c.want)
		}
	}
}

func TestServersBind(t *testing.T) {
	head := "\x42\x53\x85\x80\x00\x01\x00\x01\x00\x00\x00\x00\x07servers\x04bind\x00\x00\x10\x00\x03"
	answer := head + "\xc0\x0c\x00\x10\x00\x03\x00\x00\x00\x00\x00\x27" + "\x1110.0.10.1#53 12 0\x1410.0.10.2#5353 100 2"
	if got := parseServersBind([]byte(answer)); !slices.Equal(got, []string{"10.0.10.1", "10.0.10.2"}) {
		t.Error(got)
	}
	// Kaputte Antworten dürfen nur leer sein.
	for i := range len(answer) {
		parseServersBind([]byte(answer[:i]))
	}
	if parseServersBind([]byte("\x42\x53\x81\x85"+answer[4:])) != nil {
		t.Error("abgelehnt ist keine Antwort")
	}
}
