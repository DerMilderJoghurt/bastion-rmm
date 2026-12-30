package screen

import (
	"encoding/binary"
	"errors"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"unsafe"

	"golang.org/x/sys/unix"
)

// Aus linux/input.h und linux/input-event-codes.h.
const (
	evKey    = 0x01
	keyMax   = 0x2ff
	keyA     = 30
	keyZ     = 44
	btnLeft  = 0x110
	btnPen   = 0x140
	btnTouch = 0x14a

	keyLeftCtrl, keyRightCtrl = 29, 97
	keyLeftAlt, keyRightAlt   = 56, 100
	keyDelete, keyPadDelete   = 111, 83
)

const inputFolder = "/dev/input"

type keyBits [keyMax/8 + 1]byte

func (k *keyBits) has(key int) bool { return k[key/8]&(1<<(key%8)) != 0 }

// usable: Tastatur, Maus, Touchpad, Touchscreen oder Stift. Der Ein/Aus-Knopf und Lautstärketasten bleiben frei.
func (k *keyBits) usable() bool {
	return k.has(keyA) && k.has(keyZ) || k.has(btnLeft) || k.has(btnTouch) || k.has(btnPen)
}

func (k *keyBits) any() bool {
	for _, b := range k {
		if b != 0 {
			return true
		}
	}
	return false
}

// request baut die Nummer eines ioctl: Richtung, Größe, Art 'E', Nummer. Auf MIPS und PowerPC sähe sie anders aus, dafür gibt es keinen Agent.
func request(read bool, nr, size uintptr) uintptr {
	dir := uintptr(1)
	if read {
		dir = 2
	}
	return dir<<30 | size<<16 | 'E'<<8 | nr
}

// evdev hält die Eingabegeräte über EVIOCGRAB. Eingaben der Fernwartung laufen nicht über diese Geräte und kommen weiter an.
type evdev struct {
	sync.Mutex
	exit  func()
	held  map[string]*os.File
	combo combo
}

func newInputs(exit func()) inputs { return &evdev{exit: exit, held: map[string]*os.File{}} }

func inputPaths() []string {
	paths, _ := filepath.Glob(filepath.Join(inputFolder, "event*"))
	real := paths[:0]
	for _, path := range paths {
		// Von Programmen erzeugte Geräte, zum Beispiel für eine andere Fernwartung, bleiben frei.
		target, _ := filepath.EvalSymlinks(filepath.Join("/sys/class/input", filepath.Base(path)))
		if !strings.Contains(target, "/devices/virtual/input/") {
			real = append(real, path)
		}
	}
	return real
}

func hasInputs() bool {
	for _, path := range inputPaths() {
		if file, err := os.OpenFile(path, os.O_RDONLY|unix.O_NONBLOCK, 0); err == nil {
			var can keyBits
			err = control(file, request(true, 0x20+evKey, unsafe.Sizeof(can)), uintptr(unsafe.Pointer(&can)))
			file.Close()
			if err == nil && can.usable() {
				return true
			}
		}
	}
	return false
}

func control(file *os.File, nr, arg uintptr) error {
	raw, err := file.SyscallConn()
	if err != nil {
		return err
	}
	var no unix.Errno
	if err := raw.Control(func(fd uintptr) { _, _, no = unix.Syscall(unix.SYS_IOCTL, fd, nr, arg) }); err != nil {
		return err
	}
	if no != 0 {
		return no
	}
	return nil
}

func (e *evdev) grab() error {
	e.Lock()
	defer e.Unlock()
	var last error
	busy := false
	for _, path := range inputPaths() {
		if e.held[path] != nil {
			continue
		}
		file, err := os.OpenFile(path, os.O_RDONLY|unix.O_NONBLOCK, 0)
		if err != nil {
			last = err
			continue
		}
		var can, down keyBits
		if control(file, request(true, 0x20+evKey, unsafe.Sizeof(can)), uintptr(unsafe.Pointer(&can))) != nil || !can.usable() {
			file.Close()
			continue
		}
		// Hält der Benutzer gerade eine Taste, käme ihr Loslassen nie an. Dann erst in der nächsten Runde.
		if control(file, request(true, 0x18, unsafe.Sizeof(down)), uintptr(unsafe.Pointer(&down))) == nil && down.any() {
			file.Close()
			busy = true
			continue
		}
		if err := control(file, request(false, 0x90, 4), 1); err != nil {
			file.Close()
			last = err
			continue
		}
		e.held[path] = file
		go e.listen(path, file)
	}
	switch {
	case len(e.held) > 0 || busy:
		return nil
	case errors.Is(last, unix.EBUSY):
		return errors.New("Eine andere Fernwartung oder ein anderes Programm hat die Eingabe schon gesperrt.")
	case last != nil:
		return errors.New("Die Eingabegeräte ließen sich nicht sperren: " + last.Error())
	}
	return errors.New("Am Gerät ist weder Maus noch Tastatur angeschlossen.")
}

func (e *evdev) free() {
	e.Lock()
	defer e.Unlock()
	for path, file := range e.held {
		_ = control(file, request(false, 0x90, 4), 0)
		file.Close()
		delete(e.held, path)
	}
}

// listen liest die gesperrten Eingaben mit, aber nur für Strg+Alt+Entf: Damit kommt der Benutzer immer wieder heran.
func (e *evdev) listen(path string, file *os.File) {
	size := int(unsafe.Sizeof(unix.Timeval{})) + 8
	buffer := make([]byte, size*64)
	for {
		n, err := file.Read(buffer)
		if err != nil {
			e.Lock()
			if e.held[path] == file { // abgesteckt
				delete(e.held, path)
				file.Close()
			}
			e.Unlock()
			return
		}
		for at := 0; at+size <= n; at += size {
			event := buffer[at+size-8:]
			if binary.NativeEndian.Uint16(event) != evKey {
				continue
			}
			e.Lock()
			hit := e.combo.key(int(binary.NativeEndian.Uint16(event[2:])), binary.NativeEndian.Uint32(event[4:]) != 0)
			e.Unlock()
			if hit {
				e.exit()
			}
		}
	}
}

// combo erkennt Strg+Alt+Entf über alle Tastaturen hinweg.
type combo struct{ down map[int]bool }

func (c *combo) key(code int, down bool) bool {
	if c.down == nil {
		c.down = map[int]bool{}
	}
	switch code {
	case keyLeftCtrl, keyRightCtrl, keyLeftAlt, keyRightAlt:
		c.down[code] = down
	case keyDelete, keyPadDelete:
		return down && (c.down[keyLeftCtrl] || c.down[keyRightCtrl]) && (c.down[keyLeftAlt] || c.down[keyRightAlt])
	}
	return false
}
