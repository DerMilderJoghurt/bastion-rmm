//go:build unix

package desk

import (
	"os"
	"path/filepath"
	"strconv"
	"strings"

	"bastion-agent/unix/sys"
)

// Alles hier liest /proc. Auf dem Mac gibt es das nicht, dann ist jede Antwort leer.

func processes() (list []int) {
	entries, _ := os.ReadDir("/proc")
	for _, e := range entries {
		if pid, err := strconv.Atoi(e.Name()); err == nil && pid > 0 {
			list = append(list, pid)
		}
	}
	return list
}

func fields(pid int, file string) (list []string) {
	data, err := os.ReadFile("/proc/" + strconv.Itoa(pid) + "/" + file)
	if err != nil {
		return nil // Prozesse können jederzeit enden.
	}
	for _, text := range strings.Split(string(data), "\x00") {
		if text != "" {
			list = append(list, text)
		}
	}
	return list
}

func environment(pid int) map[string]string {
	env := map[string]string{}
	for _, line := range fields(pid, "environ") {
		if key, value, ok := strings.Cut(line, "="); ok {
			if _, twice := env[key]; !twice {
				env[key] = value
			}
		}
	}
	return env
}

func owner(pid int) uint32 {
	data, _ := os.ReadFile("/proc/" + strconv.Itoa(pid) + "/status")
	_, rest, _ := strings.Cut(string(data), "\nUid:")
	line, _, _ := strings.Cut(rest, "\n")
	if ids := strings.Fields(line); len(ids) > 1 {
		uid, _ := strconv.ParseUint(ids[1], 10, 32)
		return uint32(uid)
	}
	return 0
}

// waylandUser: Ohne systemd-logind zählt der erste Wayland-Desktop, der läuft.
func waylandUser() uint32 {
	for _, pid := range processes() {
		uid := owner(pid)
		if uid < 1000 || uid >= 60000 {
			continue
		}
		if env := environment(pid); env["DBUS_SESSION_BUS_ADDRESS"] != "" && env["WAYLAND_DISPLAY"] != "" {
			return uid
		}
	}
	return 0
}

// xServer ist ein laufender X-Server.
type xServer struct {
	display, auth, program string
	vt                     int
	user                   uint32
}

// parseX liest Anzeige, Schlüsseldatei und Konsole aus dem Aufruf des X-Servers. GDM nennt die Anzeige dort nicht, dann ist sie leer.
func parseX(args []string, user uint32) *xServer {
	if len(args) == 0 {
		return nil
	}
	x := xServer{program: filepath.Base(args[0]), user: user}
	switch x.program {
	case "Xorg", "X", "Xorg.bin", "Xvnc", "Xtigervnc", "Xvfb":
	default:
		// „Xorg.wrap“ ist nur ein Umweg zu Xorg, und Xwayland zeigt nur einzelne Fenster.
		return nil
	}
	for i := 1; i < len(args); i++ {
		if arg := args[i]; len(arg) > 1 && arg[0] == ':' && strings.Trim(arg[1:], "0123456789") == "" {
			x.display = arg
		} else if arg == "-auth" && i+1 < len(args) {
			i++
			x.auth = args[i]
		} else if number, ok := strings.CutPrefix(arg, "vt"); ok {
			if n, err := strconv.Atoi(number); err == nil {
				x.vt = n
			}
		}
	}
	return &x
}

// chooseX nimmt den Server auf der sichtbaren Konsole, sonst einen ohne Konsole (VNC, xrdp), zuletzt einen unsichtbaren.
func chooseX(servers []xServer, vt int) *xServer {
	rank := func(x xServer) int {
		switch {
		case x.vt > 0 && x.vt == vt:
			return 0
		case x.program == "Xvfb":
			return 3
		case x.vt == 0:
			return 1
		}
		return 2
	}
	var best *xServer
	for _, x := range servers {
		if x.display != "" && (best == nil || rank(x) < rank(*best) || rank(x) == rank(*best) && x.display < best.display) {
			best = &x
		}
	}
	return best
}

func xServers() (list []xServer) {
	for _, pid := range processes() {
		x := parseX(fields(pid, "cmdline"), owner(pid))
		if x == nil {
			continue
		}
		if x.display == "" && x.auth != "" {
			// GDM verrät die Anzeige nur den Programmen der Sitzung: eines mit derselben Schlüsseldatei suchen.
			for _, other := range processes() {
				if env := environment(other); env["XAUTHORITY"] == x.auth && env["DISPLAY"] != "" {
					x.display = env["DISPLAY"]
					break
				}
			}
		}
		list = append(list, *x)
	}
	return list
}

// activeVt ist die Nummer der sichtbaren Konsole, 0 = unbekannt.
func activeVt() int {
	number, ok := strings.CutPrefix(strings.TrimSpace(sys.File("/sys/class/tty/tty0/active")), "tty")
	if n, err := strconv.Atoi(number); ok && err == nil {
		return n
	}
	return 0
}
