package screen

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"net"
	"os"
	"path/filepath"
	"regexp"
	"sync"
	"syscall"
	"time"

	"github.com/ebitengine/purego"

	"bastion-agent/logs"
	"bastion-agent/unix/desk"
	"bastion-agent/unix/sys"
	"bastion-agent/unix/tools"
	"bastion-agent/unix/window"
)

// Auf dem Mac läuft der Helfer bei dem Benutzer, der daran arbeitet. macOS merkt sich Freigaben für das Programm, das die Aufnahme verantwortet.
// Das ist „Bastion Fernwartung.app“, ein kleines Startprogramm, das sich mit Updates nicht ändert. Es ruft an einem festen Platz den Agent auf,
// und der macht hier dem Bildschirmteil Platz.

const (
	folder  = "/usr/local/bastion-agent"
	appName = "Bastion Fernwartung.app"
	app     = folder + "/" + appName
	natives = folder + "/native"
)

func init() {
	if len(os.Args) > 1 && os.Args[1] == "remote-helper" {
		os.Exit(become())
	}
}

// become macht aus diesem Prozess den Bildschirmteil. Die Nummer des Prozesses bleibt dabei, und mit ihr die Freigaben.
func become() int {
	program := Program()
	if program == "" {
		fmt.Fprintln(os.Stderr, "Der Bildschirmteil fehlt auf diesem Gerät.")
		return 1
	}
	fmt.Fprintln(os.Stderr, syscall.Exec(program, append([]string{program}, os.Args[1:]...), os.Environ()))
	return 1
}

func somebody(ctx context.Context) bool { _, ok := desk.MacUser(ctx); return ok }

// guest ist der Helfer. Er hängt am Startprogramm, nicht am Agent, deshalb gibt es hier nur seine Nummer.
type guest struct {
	net.Conn
	pid     int
	program string
}

func (g *guest) running() bool { return pathOf(g.pid) == g.program }
func (g *guest) restart() bool { return false } // sagt er selbst
func (g *guest) kill() {
	if g.running() {
		_ = syscall.Kill(g.pid, syscall.SIGKILL)
	}
}
func (g *guest) wait(limit time.Duration) bool {
	for end := time.Now().Add(limit); g.running(); time.Sleep(100 * time.Millisecond) {
		if time.Now().After(end) {
			return false
		}
	}
	return true
}

func launchHelper(ctx context.Context) (helper, error) {
	uid, ok := desk.MacUser(ctx)
	if !ok {
		return nil, errNobody
	}
	program := Program()
	if program == "" {
		return nil, errMissing
	}
	if err := prepare(ctx, program); err != nil {
		return nil, err
	}
	// Den Socket kann nur dieser Benutzer öffnen.
	name := pipeName()
	door, err := window.Listen(name+".sock", 0o600)
	if err != nil {
		return nil, err
	}
	defer door.Close()
	if err := os.Chown(door.Addr().String(), int(uid), 0); err != nil {
		return nil, errors.New("Der Socket für den Helfer ließ sich nicht übergeben.")
	}
	if code, out := desk.Run(ctx, desk.User{Key: uid}, 15*time.Second, "/usr/bin/open", "-n", "-g", app, "--args", "--pipe", name); code > 0 {
		return nil, errors.New("„Bastion Fernwartung“ startet nicht: " + sys.Short(sys.LastLine(out), 200))
	}
	defer context.AfterFunc(ctx, func() { door.Close() })()
	_ = door.SetDeadline(time.Now().Add(40 * time.Second)) // der erste Start prüft die Signatur
	for {
		conn, err := door.AcceptUnix()
		if err != nil {
			return nil, errSilent
		}
		// Auch der Benutzer selbst soll sich nicht als Helfer ausgeben können: Am anderen Ende muss der Bildschirmteil sitzen.
		if peer, pid, err := window.PeerOf(conn); err == nil && peer == uid && pathOf(pid) == program {
			return &guest{conn, pid, program}, nil
		}
		conn.Close()
	}
}

var pidPath = sync.OnceValue(func() (call func(int32, *byte, uint32) int32) {
	library, err := purego.Dlopen("/usr/lib/libSystem.B.dylib", purego.RTLD_NOW|purego.RTLD_GLOBAL)
	if err != nil {
		return func(int32, *byte, uint32) int32 { return 0 }
	}
	purego.RegisterLibFunc(&call, library, "proc_pidpath")
	return call
})

// pathOf ist die Programmdatei eines Prozesses, leer, wenn er nicht mehr läuft.
func pathOf(pid int) string {
	var buffer [4096]byte
	if n := pidPath()(int32(pid), &buffer[0], uint32(len(buffer))); n > 0 {
		return string(bytes.TrimRight(buffer[:n], "\x00"))
	}
	return ""
}

// ---- Startprogramm ----

var ready struct {
	sync.Mutex
	unpacked string
}

var bundleVersion = regexp.MustCompile(`<key>CFBundleShortVersionString</key>\s*<string>([\d.]+)</string>`)

func versionOf(app string) string {
	if m := bundleVersion.FindStringSubmatch(sys.File(app + "/Contents/Info.plist")); m != nil {
		return m[1]
	}
	return ""
}

// prepare legt das Startprogramm an seinen festen Platz. Ersetzt wird es nur, wenn es selbst eine neue Version hat.
func prepare(ctx context.Context, program string) error {
	ready.Lock()
	defer ready.Unlock()
	run := func(file string, args ...string) {
		if code, out := sys.Run(ctx, time.Minute, file, args...); code != 0 {
			logs.Warn(source, "%s: %s", filepath.Base(file), sys.Short(sys.LastLine(out), 200))
		}
	}
	source := ""
	if connect := tools.Folder(tools.Connect); connect != "" {
		source = filepath.Join(connect, appName)
	}
	have, wanted := versionOf(app), ""
	if source != "" {
		wanted = versionOf(source)
	}
	if have == "" && wanted == "" {
		return errors.New("Der Mac lädt gerade noch „Bastion Connect“, das gehört zur Fernwartung. Bitte in ein paar Minuten noch einmal versuchen.")
	}
	if wanted != "" && wanted != have {
		_ = os.RemoveAll(app)
		run("/bin/cp", "-R", source, app)
		run("/usr/sbin/chown", "-R", "root:wheel", app)
		run("/usr/bin/xattr", "-cr", app)
		// Kostenlose Signatur ohne Zertifikat: An ihr erkennt macOS das Programm wieder. „runtime“ hält fremden Code draußen.
		run("/usr/bin/codesign", "--force", "--options", "runtime", "--sign", "-", app)
		logs.Info("Fernwartung", "Startprogramm der Fernwartung %s eingerichtet", wanted)
	}
	if ready.unpacked == program {
		return nil
	}
	ready.unpacked = program
	// Die mitgelieferten Bibliotheken packt der Agent selbst aus, in einen Ordner, in den der Benutzer nicht schreiben kann.
	_ = os.RemoveAll(natives)
	sys.Command{File: program, Args: []string{"remote-helper", "--check"}, Env: map[string]string{"DOTNET_BUNDLE_EXTRACT_BASE_DIR": natives}, Timeout: 30 * time.Second}.Run(ctx)
	if sys.IsDir(natives) {
		run("/bin/chmod", "-R", "go=rX", natives)
	}
	return nil
}
