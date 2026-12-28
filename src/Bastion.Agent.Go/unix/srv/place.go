//go:build linux

package srv

import (
	"context"
	"io"
	"os"
	"os/user"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"syscall"
	"time"

	"bastion-agent/unix/sys"
	"bastion-agent/unix/virt"
)

const (
	toolLimit = 20 * time.Second
	systemctl = "systemctl"
)

// place ist der Ort, an dem ein Dienst läuft: das Gerät selbst oder ein Container.
type place struct {
	id, title, source string
	// container ist die Id bei Docker, sonst leer.
	container string
	// unit ist der Dienst bei systemd, wenn es einen gibt.
	unit string
	// account ist das Konto, unter dem Befehle auf dem Gerät laufen. Leer = root.
	account string
	running bool
	started time.Time
	image   string
	ports   []string
	// env nennt, welche Umgebungsvariablen der Container hat. Ihre Werte bleiben ungelesen.
	env []string
}

var dockerTool = func() string {
	return sys.First("/usr/bin/docker", "/usr/local/bin/docker", "/snap/bin/docker", "/opt/bin/docker", "/share/CACHEDEV1_DATA/.qpkg/container-station/bin/docker")
}

// command baut einen Aufruf für diesen Ort. Nichts davon läuft über eine Shell.
func (p *place) command(args ...string) sys.Command {
	if p.container != "" {
		return sys.Command{File: dockerTool(), Args: append([]string{"exec", "-i", p.container}, args...), Timeout: toolLimit}
	}
	return sys.Command{File: args[0], Args: args[1:], Timeout: toolLimit, As: p.account}
}

// inside führt im Container einen festen Text aus. Angaben dazu stehen als "$1", "$2" … darin.
func (p *place) inside(script string, args ...string) sys.Command {
	return p.command(append([]string{"sh", "-c", script, "sh"}, args...)...)
}

// ---- Container ----

// containers sind alle Container, laufende und gestoppte. Ohne Docker oder ohne das Programm docker ist die Liste leer.
func containers(ctx context.Context) []place {
	if !virt.HasDocker() || dockerTool() == "" {
		return nil
	}
	answer, err := virt.Raw(ctx, "containers/json?all=1")
	if err != nil {
		sys.Note(ctx)
		return nil
	}
	var list []place
	for _, item := range answer.Items() {
		c := virt.Describe(item)
		p := place{id: "docker:" + c.Name, title: "Container " + c.Name, source: "Container aus " + c.Image, container: c.Id, running: c.State == "running", image: c.Image, ports: c.Ports}
		detail, err := virt.Raw(ctx, "containers/"+item.Get("Id").Str()+"/json")
		if err != nil {
			continue // gerade gelöscht
		}
		for _, v := range detail.Get("Config", "Env").Items() {
			name, _, _ := strings.Cut(v.Str(), "=")
			p.env = append(p.env, name)
		}
		if at := virt.Moment(detail.Get("State", "StartedAt")); at != nil && p.running {
			p.started = *at
		}
		list = append(list, p)
	}
	return list
}

func (p *place) has(names ...string) bool {
	return slices.ContainsFunc(names, func(n string) bool { return slices.Contains(p.env, n) })
}

var tagged = regexp.MustCompile(`(@sha256:[0-9a-f]+|:[^/:]+)$`)

// imageName ist der Name ohne Quelle und Fassung: „ghcr.io/firma/nginx:1.27“ wird zu „nginx“.
func (p *place) imageName() string {
	name := tagged.ReplaceAllString(p.image, "")
	return strings.ToLower(name[strings.LastIndexByte(name, '/')+1:])
}

// ---- Dienste ----

// unitOfPid nennt den Dienst von systemd, zu dem ein Prozess gehört.
func unitOfPid(pid string) string {
	for _, line := range strings.Split(sys.File("/proc/"+pid+"/cgroup"), "\n") {
		if i := strings.LastIndexByte(line, '/'); i >= 0 && strings.HasSuffix(line, ".service") && !strings.Contains(line, "docker") {
			return line[i+1:]
		}
	}
	return ""
}

// foreign sagt, ob ein Prozess in einem Container läuft.
func foreign(pid string) bool {
	own, errOwn := os.Readlink("/proc/self/ns/pid")
	other, errOther := os.Readlink("/proc/" + pid + "/ns/pid")
	return errOwn == nil && errOther == nil && own != other
}

// processes sind die Nummern aller Prozesse mit diesen Namen auf dem Gerät selbst.
func processes(names ...string) []string {
	entries, _ := os.ReadDir("/proc")
	var list []string
	for _, e := range entries {
		if _, err := strconv.Atoi(e.Name()); err == nil && slices.Contains(names, strings.TrimSpace(sys.File("/proc/"+e.Name()+"/comm"))) && !foreign(e.Name()) {
			list = append(list, e.Name())
		}
	}
	return list
}

func parent(pid string) string {
	stat := sys.File("/proc/" + pid + "/stat")
	if f := strings.Fields(stat[strings.LastIndexByte(stat, ')')+1:]); len(f) > 1 {
		return f[1]
	}
	return ""
}

func startOf(pid string) time.Time {
	info, err := os.Stat("/proc/" + pid)
	if err != nil {
		return time.Time{}
	}
	return info.ModTime()
}

// knownUnit ist der erste dieser Dienste, den systemd kennt.
func knownUnit(ctx context.Context, names ...string) string {
	if !sys.IsDir("/run/systemd/system") {
		return ""
	}
	for _, n := range names {
		if code, out := sys.Stdout(ctx, toolLimit, systemctl, "show", n, "-p", "LoadState", "--value"); code == 0 && strings.TrimSpace(out) == "loaded" {
			return n
		}
	}
	return ""
}

func (p *place) canRestart() bool { return p.container != "" || p.unit != "" }

func (p *place) restart(ctx context.Context) error {
	c := sys.Command{File: systemctl, Args: []string{"restart", p.unit}, Timeout: 2 * time.Minute}
	if p.container != "" {
		c = sys.Command{File: dockerTool(), Args: []string{"restart", p.container}, Timeout: 2 * time.Minute}
	}
	if code, out := c.Run(ctx); code != 0 {
		return failure("Der Neustart ist gescheitert", out)
	}
	return nil
}

// raw liest eine Datei mit Nullzeichen darin, wie sie /proc zwischen Angaben setzt.
func raw(path string) string { data, _ := os.ReadFile(path); return string(data) }

func ownerOf(path string) string {
	info, err := os.Stat(path)
	if err != nil {
		return ""
	}
	if s, ok := info.Sys().(*syscall.Stat_t); ok {
		if u, err := user.LookupId(strconv.Itoa(int(s.Uid))); err == nil {
			return u.Username
		}
	}
	return ""
}

func freeOn(path string) any {
	var s syscall.Statfs_t
	if path == "" || syscall.Statfs(path, &s) != nil {
		return nil
	}
	return int64(s.Bavail) * int64(s.Bsize)
}

// ---- Dateien schreiben ----

// failure hängt an einen einfachen Satz an, was das Programm dazu sagte.
func failure(text, output string) error {
	if output = sys.LastLine(output); output != "" {
		text += ": " + sys.Short(output, 300)
	} else {
		text += "."
	}
	return &problem{text}
}

type problem struct{ text string }

func (p *problem) Error() string { return p.text }

func fail(text string) error { return &problem{text} }

var pathRule = regexp.MustCompile(`^/[^\x00-\x1f"'<>|?*;$` + "`" + `\\]{1,300}$`)

// folder prüft einen Zielordner und legt ihn an, nur für root lesbar: In Sicherungen steht alles.
func folder(path string) (string, error) {
	path = strings.TrimRight(path, "/")
	if !pathRule.MatchString(path) || slices.Contains(strings.Split(path, "/"), "..") {
		return "", fail("Der Zielordner ist ungültig. Bitte den ganzen Pfad angeben, zum Beispiel /var/backups/bastion.")
	}
	for _, no := range []string{"/proc", "/sys", "/dev", "/run", "/boot", "/etc", "/bin", "/sbin", "/lib", "/usr"} {
		if path == no || strings.HasPrefix(path, no+"/") {
			return "", fail("In diesem Ordner liegen Teile des Systems. Bitte einen anderen wählen.")
		}
	}
	if err := os.MkdirAll(path, 0o700); err != nil {
		return "", fail("Der Zielordner ließ sich nicht anlegen: " + err.Error())
	}
	return path, nil
}

var unsafeName = regexp.MustCompile(`[^\pL\pN._-]+`)

func fileName(parts ...string) string {
	name := strings.Trim(unsafeName.ReplaceAllString(strings.Join(parts, "_"), "-"), ".-")
	return name + "_" + time.Now().Format("2006-01-02_150405")
}

// write lässt fill in eine neue Datei schreiben und gibt ihr erst danach den richtigen Namen. Bei einem Fehler bleibt nichts liegen.
func write(path string, fill func(io.Writer) error) (int64, error) {
	part := path + ".unfertig"
	f, err := os.OpenFile(part, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return 0, fail("Die Datei ließ sich nicht anlegen: " + err.Error())
	}
	err = fill(f)
	if syncErr := f.Sync(); err == nil {
		err = syncErr
	}
	if closeErr := f.Close(); err == nil {
		err = closeErr
	}
	if err == nil {
		err = os.Rename(part, path)
	}
	if err != nil {
		_ = os.Remove(part)
		if strings.Contains(err.Error(), "no space left") {
			err = fail("Der Datenträger ist voll. Schaff Platz oder wähle einen anderen Ordner.")
		}
		return 0, err
	}
	info, err := os.Stat(path)
	if err != nil {
		return 0, err
	}
	return info.Size(), nil
}
