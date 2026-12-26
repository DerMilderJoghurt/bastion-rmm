//go:build unix

package main

import (
	"bufio"
	"context"
	"encoding/binary"
	"hash/fnv"
	"io"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/tool"
)

// Wer im eigenen Netz wie viel mit dem Internet austauscht. Firewall und Router zählen das je Verbindung ohnehin mit, hier wird es nur gelesen und je Gerät
// zusammengezählt. Verbindungen, die zwischen zwei Abfragen beginnen und enden, fehlen. Für „wer belegt die Leitung“ reicht das.

type talker struct {
	Ip       string
	Down, Up int64 // Bit pro Sekunde
}

type flow struct {
	key      string
	local    netip.Addr
	down, up uint64
}

const (
	maxFlows   = 100_000
	maxTalkers = 100
)

var flows struct {
	sync.Mutex
	last map[uint64][2]uint64
	at   time.Time
}

// readTalkers liefert nil, wenn das Gerät keine Verbindungen führt, und eine leere Liste beim ersten Mal.
func readTalkers() []talker {
	read := openFlows()
	if read == nil {
		return nil
	}
	flows.Lock()
	defer flows.Unlock()
	now, locals := time.Now(), ownNetworks()
	seen, sums := make(map[uint64][2]uint64, len(flows.last)), map[netip.Addr][2]uint64{}
	read(locals, func(f flow) bool {
		h := fnv.New64a()
		h.Write([]byte(f.key))
		id := binary.BigEndian.Uint64(h.Sum(nil))
		before := flows.last[id]
		seen[id] = [2]uint64{f.down, f.up}
		// Zählt eine Verbindung weniger als vorher, ist es eine neue mit denselben Ports.
		if f.down < before[0] || f.up < before[1] {
			before = [2]uint64{}
		}
		s := sums[f.local]
		sums[f.local] = [2]uint64{s[0] + f.down - before[0], s[1] + f.up - before[1]}
		return len(seen) < maxFlows
	})
	first, seconds := flows.last == nil, now.Sub(flows.at).Seconds()
	flows.last, flows.at = seen, now
	if first || seconds < 1 {
		return []talker{}
	}
	return rankTalkers(sums, seconds)
}

func rankTalkers(sums map[netip.Addr][2]uint64, seconds float64) []talker {
	list := []talker{}
	for ip, s := range sums {
		t := talker{ip.String(), int64(float64(s[0]) * 8 / seconds), int64(float64(s[1]) * 8 / seconds)}
		if t.Down+t.Up >= 1000 {
			list = append(list, t)
		}
	}
	slices.SortFunc(list, func(a, b talker) int {
		if d := (b.Down + b.Up) - (a.Down + a.Up); d != 0 {
			return int(max(-1, min(1, d)))
		}
		return strings.Compare(a.Ip, b.Ip)
	})
	return list[:min(len(list), maxTalkers)]
}

// networks sagt, welche Adressen zum eigenen Netz gehören.
type networks struct {
	own   map[netip.Addr]bool
	wide6 []netip.Prefix
}

func ownNetworks() networks {
	n := networks{own: map[netip.Addr]bool{}}
	addrs, _ := net.InterfaceAddrs()
	for _, a := range addrs {
		p, err := netip.ParsePrefix(a.String())
		if err != nil {
			continue
		}
		n.own[p.Addr().Unmap()] = true
		if p.Addr().Is6() && p.Addr().IsGlobalUnicast() && !p.Addr().IsPrivate() && p.Bits() <= 64 {
			n.wide6 = append(n.wide6, p.Masked())
		}
	}
	return n
}

func (n networks) has(ip netip.Addr) bool {
	return !n.own[ip] && (ip.IsPrivate() || slices.ContainsFunc(n.wide6, func(p netip.Prefix) bool { return p.Contains(ip) }))
}

func (n networks) inside(ip netip.Addr) bool {
	return n.own[ip] || ip.IsPrivate() || ip.IsLoopback() || ip.IsLinkLocalUnicast() || ip.IsMulticast() || n.has(ip)
}

type flowReader func(networks, func(flow) bool)

func openFlows() flowReader {
	if isFirewall() && tool.Has("pfctl") {
		return func(n networks, add func(flow) bool) {
			ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, "pfctl", "-ss", "-v")
			out, err := cmd.StdoutPipe()
			if err != nil || cmd.Start() != nil {
				return
			}
			parseStates(out, n, add)
			cancel()
			cmd.Wait()
		}
	}
	const table = "/proc/net/nf_conntrack"
	if tool.ReadText("/proc/sys/net/netfilter/nf_conntrack_acct") != "1" || tool.ReadText("/proc/sys/net/ipv4/ip_forward") != "1" {
		return nil
	}
	file, err := os.Open(table)
	if err != nil {
		return nil
	}
	return func(n networks, add func(flow) bool) {
		defer file.Close()
		parseConntrack(file, n, add)
	}
}

var pfBytes = regexp.MustCompile(` (\d+):(\d+) bytes`)

// parseStates liest „pfctl -ss -v“. Jede Verbindung durch die Firewall steht zweimal da, einmal je Schnittstelle. Es zählt nur die eingehende („<-“), dort steht das Gerät
// im eigenen Netz mit seiner echten Adresse. Der erste Wert zählt die Bytes dessen, der die Verbindung begonnen hat.
func parseStates(r io.Reader, n networks, add func(flow) bool) {
	s := bufio.NewScanner(r)
	s.Buffer(nil, 1<<20)
	var open flow
	var starts bool // Das Gerät im eigenen Netz hat begonnen.
	for s.Scan() {
		line := s.Text()
		if line != "" && line[0] != ' ' && line[0] != '\t' {
			open = flow{}
			to, from, ok := strings.Cut(line, " <- ")
			left, right := strings.Fields(to), strings.Fields(from)
			if !ok || len(left) < 3 || len(right) == 0 {
				continue
			}
			// Bei einer Portweiterleitung steht das Ziel im eigenen Netz vorne, die Adresse von außen in Klammern dahinter.
			src, dst := addressOf(right[0]), addressOf(left[2])
			switch {
			case n.has(src) && !n.inside(dst):
				open, starts = flow{key: strings.Join(left, " ") + "<-" + right[0], local: src}, true
			case n.has(dst) && src.IsValid() && !n.inside(src):
				open, starts = flow{key: strings.Join(left, " ") + "<-" + right[0], local: dst}, false
			}
			continue
		}
		if open.key == "" {
			continue
		}
		if m := pfBytes.FindStringSubmatch(line); m != nil {
			open.up, _ = strconv.ParseUint(m[1], 10, 64)
			open.down, _ = strconv.ParseUint(m[2], 10, 64)
			if !starts {
				open.up, open.down = open.down, open.up
			}
			f := open
			open = flow{}
			if !add(f) {
				return
			}
		}
	}
}

// addressOf liest „192.0.2.1:443“, „2001:db8::1[443]“ und Adressen ohne Port.
func addressOf(text string) netip.Addr {
	if host, _, ok := strings.Cut(text, "["); ok {
		text = host
	} else if strings.Count(text, ":") == 1 {
		text, _, _ = strings.Cut(text, ":")
	}
	ip, _ := netip.ParseAddr(text)
	return ip.Unmap()
}

func parseConntrack(r io.Reader, n networks, add func(flow) bool) {
	s := bufio.NewScanner(r)
	s.Buffer(nil, 1<<20)
	for s.Scan() {
		var ips [4]netip.Addr // Quelle und Ziel hin, Quelle und Ziel zurück
		var count [2]uint64
		var key strings.Builder
		i, b := 0, 0
		for _, f := range strings.Fields(s.Text()) {
			name, value, ok := strings.Cut(f, "=")
			switch {
			case !ok:
			case (name == "src" || name == "dst") && i < 4:
				ips[i], _ = netip.ParseAddr(value)
				i++
				key.WriteString(value + " ")
			case name == "bytes" && b < 2:
				count[b], _ = strconv.ParseUint(value, 10, 64)
				b++
			case name == "sport" || name == "dport":
				key.WriteString(value + " ")
			}
		}
		if i < 4 || b < 2 {
			continue
		}
		f := flow{key: key.String()}
		switch {
		case n.has(ips[0]) && !n.inside(ips[1]):
			f.local, f.up, f.down = ips[0], count[0], count[1]
		case n.has(ips[2]) && !n.inside(ips[0]):
			f.local, f.up, f.down = ips[2], count[1], count[0]
		default:
			continue
		}
		if !add(f) {
			return
		}
	}
}

// ---- Fehlgeschlagene Anmeldungen ----

var (
	failedLogin = regexp.MustCompile(`(?i)failed (?:password|keyboard-interactive\S*|publickey) for|authentication error|could not authenticate|authentication failed for|bad password attempt|failed login`)
	syslogIso   = regexp.MustCompile(`\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?(?:Z|[+-]\d\d:?\d\d)`)
	syslogOld   = regexp.MustCompile(`^(?:<\d+>)?([A-Z][a-z]{2} [ \d]\d \d\d:\d\d:\d\d) `)
)

// failedLogins zählt die der letzten Stunde, nil = das Gerät führt kein lesbares Protokoll darüber.
func failedLogins() *int {
	since := time.Now().Add(-time.Hour)
	for _, file := range []string{"/var/log/audit/latest.log", "/var/log/auth.log", "/var/log/secure"} {
		if lines, ok := tail(file, 4<<20); ok {
			return tool.Ptr(countFailed(lines, since, time.Now()))
		}
	}
	if !tool.Has("journalctl") {
		return nil
	}
	text, err := tool.Output(10*time.Second, "journalctl", "-q", "--no-pager", "-o", "cat", "--since", "-1h", "-t", "sshd", "-t", "sshd-session", "-t", "dropbear", "-t", "login", "-n", "20000")
	if err != nil {
		return nil
	}
	count := 0
	for _, line := range strings.Split(text, "\n") {
		if failedLogin.MatchString(line) {
			count++
		}
	}
	return &count
}

func countFailed(lines []string, since, now time.Time) (count int) {
	for _, line := range lines {
		if failedLogin.MatchString(line) && logTime(line, now).After(since) {
			count++
		}
	}
	return count
}

// logTime liest beide üblichen Schreibweisen. In der alten fehlt das Jahr.
func logTime(line string, now time.Time) time.Time {
	if m := syslogIso.FindString(line); m != "" {
		for _, layout := range []string{time.RFC3339, "2006-01-02T15:04:05.999999999-0700"} {
			if t, err := time.Parse(layout, m); err == nil {
				return t
			}
		}
	}
	if m := syslogOld.FindStringSubmatch(line); m != nil {
		if t, err := time.ParseInLocation(time.Stamp, m[1], now.Location()); err == nil {
			t = t.AddDate(now.Year(), 0, 0)
			if t.After(now.Add(24 * time.Hour)) {
				t = t.AddDate(-1, 0, 0)
			}
			return t
		}
	}
	return time.Time{}
}

// tail liest das Ende einer Datei. Die erste Zeile fehlt dann meist zur Hälfte und fällt weg.
func tail(path string, size int64) ([]string, bool) {
	f, err := os.Open(path)
	if err != nil {
		return nil, false
	}
	defer f.Close()
	info, err := f.Stat()
	if err != nil || !info.Mode().IsRegular() {
		return nil, false
	}
	from := max(info.Size()-size, 0)
	data := make([]byte, info.Size()-from)
	read, _ := f.ReadAt(data, from)
	lines := strings.Split(tool.Clean(string(data[:read])), "\n")
	if from > 0 {
		lines = lines[1:]
	}
	return lines, true
}
