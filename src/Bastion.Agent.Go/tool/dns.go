package tool

import (
	"encoding/binary"
	"net"
	"net/netip"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"time"
)

// UpstreamDNS ersetzt einen Zwischenspeicher auf dem Gerät selbst durch die Server, bei denen er nachfragt (ab 0.86.1). QNAP trägt dafür
// 127.0.1.1 ein, Ubuntu 127.0.0.53. Lässt sich nichts ermitteln, bleibt die Adresse stehen.
func UpstreamDNS(servers []string) []string {
	return upstreamDNS(servers, "/", askDnsmasq)
}

func upstreamDNS(servers []string, root string, ask func(netip.Addr) []string) []string {
	out := []string{}
	add := func(list ...string) {
		for _, s := range list {
			if !slices.Contains(out, s) {
				out = append(out, s)
			}
		}
	}
	for _, s := range servers {
		ip, err := netip.ParseAddr(s)
		if err != nil || !ip.IsLoopback() {
			add(s)
			continue
		}
		var found []string
		if s == "127.0.0.53" {
			found = external(nameserversIn(ReadLines(filepath.Join(root, "run/systemd/resolve/resolv.conf"))))
		}
		if len(found) == 0 {
			found = external(ask(ip))
		}
		for _, look := range []func() []string{func() []string { return dnsmasqServers(root, s) }, func() []string { return knownServers(root) }} {
			if len(found) == 0 {
				found = external(look())
			}
		}
		if len(found) == 0 {
			found = []string{s}
		}
		add(found...)
	}
	return out
}

// external lässt nur Adressen übrig, die nicht wieder auf das Gerät selbst zeigen.
func external(list []string) (out []string) {
	for _, s := range list {
		if ip, err := netip.ParseAddr(s); err == nil && !ip.IsLoopback() && !ip.IsUnspecified() {
			out = append(out, s)
		}
	}
	return
}

func nameserversIn(lines []string) (list []string) {
	for _, line := range lines {
		if f := strings.Fields(line); len(f) >= 2 && f[0] == "nameserver" {
			list = append(list, f[1])
		}
	}
	return
}

// knownServers sind Dateien, in denen Systeme mit eigenem Zwischenspeicher die Server vom Router ablegen.
func knownServers(root string) []string {
	for _, name := range []string{"run/NetworkManager/no-stub-resolv.conf", "run/dnsmasq/resolv.conf", "etc/resolv.dnsmasq", "etc/resolv.dnsmasq.conf", "etc/resolv.conf.dnsmasq"} {
		if list := external(nameserversIn(ReadLines(filepath.Join(root, name)))); len(list) > 0 {
			return list
		}
	}
	// QNAP: von Hand eingetragene Server, „Domain Name Server 1 = 192.0.2.53“.
	var list []string
	for _, line := range ReadLines(filepath.Join(root, "etc/config/uLinux.conf")) {
		if key, value, ok := strings.Cut(line, "="); ok && strings.HasPrefix(strings.TrimSpace(key), "Domain Name Server ") {
			list = append(list, strings.TrimSpace(value))
		}
	}
	return list
}

// dnsmasqServers liest aus den laufenden dnsmasq, wohin sie fragen. Virtuelle Maschinen und Container haben oft ihren eigenen, der lauscht woanders.
func dnsmasqServers(root, address string) []string {
	dirs, _ := filepath.Glob(filepath.Join(root, "proc/[0-9]*/cmdline"))
	for _, path := range dirs {
		data, _ := os.ReadFile(path)
		args := strings.Split(strings.TrimRight(string(data), "\x00"), "\x00")
		if filepath.Base(args[0]) != "dnsmasq" {
			continue
		}
		options, config := dnsmasqOptions(args[1:]), "/etc/dnsmasq.conf"
		if c := options["conf-file"]; len(c) > 0 {
			config = c[0]
		}
		for _, line := range ReadLines(filepath.Join(root, config)) {
			if line, _, _ = strings.Cut(line, "#"); strings.TrimSpace(line) != "" {
				key, value, _ := strings.Cut(line, "=")
				options[strings.TrimSpace(key)] = append(options[strings.TrimSpace(key)], strings.TrimSpace(value))
			}
		}
		if listen := options["listen-address"]; len(listen) > 0 && !strings.Contains(strings.Join(listen, ","), address) {
			continue
		}
		var list []string
		for _, s := range options["server"] { // „/firma.example/192.0.2.1“ gilt nur für diese Domäne
			s, _, _ = strings.Cut(s, "#")
			list = append(list, s)
		}
		for _, file := range options["resolv-file"] {
			list = append(list, nameserversIn(ReadLines(filepath.Join(root, file)))...)
		}
		if list = external(list); len(list) > 0 {
			return list
		}
	}
	return nil
}

func dnsmasqOptions(args []string) map[string][]string {
	short := map[string]string{"-C": "conf-file", "-r": "resolv-file", "-S": "server", "-a": "listen-address"}
	out := map[string][]string{}
	for i := 0; i < len(args); i++ {
		a := args[i]
		if long, ok := strings.CutPrefix(a, "--"); ok {
			key, value, _ := strings.Cut(long, "=")
			out[key] = append(out[key], value)
		} else if len(a) >= 2 && short[a[:2]] != "" {
			value := a[2:]
			if value == "" && i+1 < len(args) {
				i++
				value = args[i]
			}
			out[short[a[:2]]] = append(out[short[a[:2]]], value)
		}
	}
	return out
}

// askDnsmasq fragt den Zwischenspeicher selbst: dnsmasq nennt unter „servers.bind“ (Klasse CHAOS) seine Server.
func askDnsmasq(ip netip.Addr) []string {
	conn, err := net.DialTimeout("udp", netip.AddrPortFrom(ip, 53).String(), time.Second)
	if err != nil {
		return nil
	}
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(time.Second))
	if _, err = conn.Write([]byte("\x42\x53\x01\x00\x00\x01\x00\x00\x00\x00\x00\x00\x07servers\x04bind\x00\x00\x10\x00\x03")); err != nil {
		return nil
	}
	b := make([]byte, 4096)
	n, err := conn.Read(b)
	if err != nil {
		return nil
	}
	return parseServersBind(b[:n])
}

// parseServersBind liest aus der Antwort Texte wie „192.0.2.53#53 1204 3“: Server, Anfragen und davon gescheiterte.
func parseServersBind(b []byte) (list []string) {
	const question = 12 + 14 + 4 // Kopf, „servers.bind“, Art und Klasse
	if len(b) < question || b[0] != 0x42 || b[1] != 0x53 || b[3]&15 != 0 {
		return nil
	}
	answers, b := binary.BigEndian.Uint16(b[6:]), b[question:]
	for range answers {
		// Der Name ist ein Verweis auf die Frage oder steht noch einmal da.
		for len(b) > 0 && b[0] != 0 && b[0] < 0xc0 {
			b = b[min(len(b), int(b[0])+1):]
		}
		if len(b) == 0 {
			return
		}
		if b[0] == 0 {
			b = b[1:]
		} else {
			b = b[min(len(b), 2):]
		}
		if len(b) < 10 {
			return
		}
		kind, size := binary.BigEndian.Uint16(b), int(binary.BigEndian.Uint16(b[8:]))
		if b = b[10:]; len(b) < size {
			return
		}
		data := b[:size]
		b = b[size:]
		for kind == 16 && len(data) > 0 && len(data) > int(data[0]) {
			text := string(data[1 : 1+int(data[0])])
			data = data[1+int(data[0]):]
			server, _, _ := strings.Cut(text, " ")
			server, _, _ = strings.Cut(server, "#")
			list = append(list, server)
		}
	}
	return
}
