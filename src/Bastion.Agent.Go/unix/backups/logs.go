//go:build unix

package backups

import (
	"math"
	"os"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

var (
	upidText   = regexp.MustCompile(`^UPID:[A-Za-z0-9.\-]+:[0-9A-Fa-f]{8,}:[^/\s]*$`)
	sizeText   = regexp.MustCompile(`(?i)^([\d.]+)\s*(b|bytes|kib|mib|gib|tib|kb|mb|gb|tb|k|m|g|t)?$`)
	percentAt  = regexp.MustCompile(`(\d{1,3})(?:\.\d+)?\s?%`)
	startGuest = regexp.MustCompile(`^INFO: Starting Backup of VM (\d+) \((\w+)\)`)
	endGuest   = regexp.MustCompile(`^INFO: Finished Backup of VM (\d+) \((?:(\d+)d )?(\d+):(\d+):(\d+)\)`)
	failGuest  = regexp.MustCompile(`^ERROR: Backup of VM (\d+) failed - (.*)$`)
	nameGuest  = regexp.MustCompile(`^INFO: (?:VM|CT) Name: (.+)$`)
	sentGuest  = regexp.MustCompile(`^INFO: transferred ([\d.]+ \w+) in`)
	fileGuest  = regexp.MustCompile(`^INFO: (?:archive file size|vzdump archive size): ([\d.]+\s?\w+)`)
	pxarGuest  = regexp.MustCompile(`had to (?:backup|upload) ([\d.]+ \w+) of ([\d.]+ \w+)`)
	diskGuest  = regexp.MustCompile(`^INFO:\s+\d+% \([\d.]+ \w+ of ([\d.]+ \w+)\)`)
	jobLine    = regexp.MustCompile(`starting new backup job: vzdump\s*(.*)$`)
)

// size liest „4.42 GiB“ und „1.23GB“. Proxmox rechnet überall mit 1024.
func size(text string) int64 {
	m := sizeText.FindStringSubmatch(strings.TrimSpace(text))
	if m == nil {
		return 0
	}
	n, err := strconv.ParseFloat(m[1], 64)
	if err != nil {
		return 0
	}
	power := 0
	if m[2] != "" {
		power = strings.Index("bkmgt", strings.ToLower(m[2][:1]))
	}
	return int64(n * math.Pow(1024, float64(power)))
}

func lastPercent(lines []string) *int {
	for i := len(lines) - 1; i >= 0 && i >= len(lines)-40; i-- {
		if m := percentAt.FindAllStringSubmatch(lines[i], -1); m != nil {
			if n, _ := strconv.Atoi(m[0][1]); n <= 100 {
				return &n
			}
		}
	}
	return nil
}

// taskLog liest das Protokoll einer Aufgabe. Beide Programme legen es unter /var/log ab, der Unterordner richtet sich nach der Kennung.
func taskLog(root, upid string) []string {
	if !upidText.MatchString(upid) {
		return nil
	}
	found, _ := filepath.Glob(filepath.Join(root, "*", strings.NewReplacer(`\`, `\\`, `*`, `\*`, `?`, `\?`, `[`, `\[`).Replace(upid)))
	if len(found) == 0 {
		return nil
	}
	info, err := os.Stat(found[0])
	if err != nil {
		return nil
	}
	f, err := os.Open(found[0])
	if err != nil {
		return nil
	}
	defer f.Close()
	// Fortschritt füllt das meiste. Bei riesigen Protokollen reichen Anfang und Ende.
	const limit = 4 << 20
	data := make([]byte, min(info.Size(), limit))
	if info.Size() <= limit {
		n, _ := f.ReadAt(data, 0)
		data = data[:n]
	} else {
		a, _ := f.ReadAt(data[:limit/4], 0)
		b, _ := f.ReadAt(data[limit/4:], info.Size()-limit*3/4)
		data = append(data[:a:a], data[limit/4:limit/4+b]...)
	}
	return sys.Lines(sys.Clean(string(data)))
}

// guest ist ein Gast in einem Lauf von vzdump.
type guest struct {
	id, name, kind, result, note string
	size, sent, seconds          int64
}

type veLog struct {
	args     map[string]string
	vmids    []string
	guests   []guest
	problem  string
	percent  *int
	finished bool
}

// arguments liest „100 101 --mode snapshot --storage nas“. Eckige Klammern und Anführungszeichen setzt Proxmox nur bei Sonderzeichen.
func arguments(line string) (map[string]string, []string) {
	args, ids := map[string]string{}, []string{}
	words := strings.Fields(line)
	for i := 0; i < len(words); i++ {
		w := words[i]
		if name, ok := strings.CutPrefix(w, "--"); ok {
			value := "1"
			if i+1 < len(words) && !strings.HasPrefix(words[i+1], "--") {
				i++
				value = strings.Trim(words[i], `'"`)
			}
			args[name] = value
		} else if _, err := strconv.Atoi(w); err == nil {
			ids = append(ids, w)
		}
	}
	return args, ids
}

func parseVe(lines []string) veLog {
	log := veLog{args: map[string]string{}}
	var now *guest
	from := 0
	for i, line := range lines {
		switch {
		case jobLine.MatchString(line):
			log.args, log.vmids = arguments(jobLine.FindStringSubmatch(line)[1])
		case startGuest.MatchString(line):
			m := startGuest.FindStringSubmatch(line)
			log.guests = append(log.guests, guest{id: m[1], kind: m[2]})
			now, from = &log.guests[len(log.guests)-1], i
		case strings.HasPrefix(line, "TASK ERROR: "):
			log.problem, log.finished = strings.TrimPrefix(line, "TASK ERROR: "), true
		case strings.HasPrefix(line, "TASK OK"), strings.HasPrefix(line, "TASK WARNINGS"):
			log.finished = true
		case now == nil:
		case nameGuest.MatchString(line):
			now.name = nameGuest.FindStringSubmatch(line)[1]
		case failGuest.MatchString(line):
			m := failGuest.FindStringSubmatch(line)
			if m[1] == now.id {
				now.result, now.note = "bad", m[2]
			}
		case endGuest.MatchString(line):
			m := endGuest.FindStringSubmatch(line)
			n := func(i int) int64 { v, _ := strconv.ParseInt(m[i], 10, 64); return v }
			now.seconds = n(2)*86400 + n(3)*3600 + n(4)*60 + n(5)
			if now.result == "" {
				now.result = "ok"
			}
		case sentGuest.MatchString(line):
			now.sent = size(sentGuest.FindStringSubmatch(line)[1])
		case fileGuest.MatchString(line):
			now.sent = size(fileGuest.FindStringSubmatch(line)[1])
		case pxarGuest.MatchString(line):
			m := pxarGuest.FindStringSubmatch(line)
			now.sent += size(m[1])
			now.size += size(m[2])
		case diskGuest.MatchString(line):
			now.size = size(diskGuest.FindStringSubmatch(line)[1])
		case strings.HasPrefix(line, "WARN: "), strings.HasPrefix(line, "WARNING: "):
			if now.result != "bad" {
				now.result = "warn"
				if now.note == "" {
					_, now.note, _ = strings.Cut(line, ": ")
				}
			}
		}
	}
	if now != nil && now.seconds == 0 && now.result == "" {
		log.percent = lastPercent(lines[from:])
	}
	return log
}

func unix(n sys.Node) time.Time {
	if v := n.Int(); v != nil && *v > 0 {
		return time.Unix(*v, 0)
	}
	return time.Time{}
}

// outcome übersetzt den Stand einer Aufgabe von Proxmox.
func outcome(status string, ended bool) string {
	switch {
	case !ended && status == "" || strings.EqualFold(status, "running"):
		return ""
	case status == "OK":
		return "ok"
	case strings.HasPrefix(status, "WARNINGS"):
		return "warn"
	case status == "" || status == "unknown":
		return "unknown"
	}
	return "bad"
}

func clean(log []string) []string {
	var out []string
	for _, line := range log {
		// Der Fortschritt steht schon in den Zahlen und verdrängt sonst alles andere.
		if diskGuest.MatchString(line) || strings.Contains(line, "percentage done:") || strings.HasPrefix(line, "INFO: status:") {
			continue
		}
		out = append(out, line)
	}
	return out
}
