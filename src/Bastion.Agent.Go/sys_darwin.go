package main

import (
	"context"
	"errors"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"
	"unsafe"

	"github.com/ebitengine/purego"
	"golang.org/x/sys/unix"

	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/device"
	"bastion-agent/unix/sessions"
)

const osPlatform = "macos"

func sysctlText(name string) string {
	v, _ := unix.Sysctl(name)
	return strings.TrimSpace(tool.Clean(v))
}

func softwareVersion(what string) string {
	text, _ := tool.Output(20*time.Second, "/usr/bin/sw_vers", what)
	return strings.TrimSpace(text)
}

// kernelVersion ist hier die Version von macOS, so meldet sie auch der .NET-Agent.
var kernelVersion = sync.OnceValue(func() string {
	return tool.FirstOf(softwareVersion("-productVersion"), sysctlText("kern.osproductversion"), sysctlText("kern.osrelease"))
})

func bootTime() time.Time {
	v, err := unix.SysctlTimeval("kern.boottime")
	if err != nil {
		return time.Time{}
	}
	return time.Unix(v.Unix())
}

var cpuModel = sync.OnceValue(func() string { return tool.FirstOf(sysctlText("machdep.cpu.brand_string"), "Unbekannt") })

// ---- Angaben des Kerns, die es nur über Mach gibt ----

const (
	hostCpuLoad = 3 // HOST_CPU_LOAD_INFO
	hostMemory  = 4 // HOST_VM_INFO64
)

type machHost struct {
	port         uint32
	statistics   func(host uint32, flavor int32, info unsafe.Pointer, count *uint32) int32
	statistics64 func(host uint32, flavor int32, info unsafe.Pointer, count *uint32) int32
}

var mach = sync.OnceValue(func() *machHost {
	library, err := purego.Dlopen("/usr/lib/libSystem.B.dylib", purego.RTLD_LAZY|purego.RTLD_GLOBAL)
	if err != nil {
		logs.Warn("Auslastung", "Nicht messbar: %v", err)
		return nil
	}
	h := &machHost{}
	var self func() uint32
	for name, target := range map[string]any{"mach_host_self": &self, "host_statistics": &h.statistics, "host_statistics64": &h.statistics64} {
		at, err := purego.Dlsym(library, name)
		if err != nil {
			logs.Warn("Auslastung", "Nicht messbar: %v", err)
			return nil
		}
		purego.RegisterFunc(target, at)
	}
	h.port = self() // Jeder Aufruf gäbe eine neue Referenz aus, deshalb nur einmal.
	return h
})

func memoryState() (total, used int64) {
	size, _ := unix.SysctlUint64("hw.memsize")
	total, used = int64(size), -1
	h := mach()
	if h == nil {
		return
	}
	// struct vm_statistics64 aus mach/vm_statistics.h, 38 Zahlen zu 32 Bit.
	var v [38]uint32
	count := uint32(len(v))
	if h.statistics64(h.port, hostMemory, unsafe.Pointer(&v), &count) == 0 && count >= 36 {
		used = min(macPages{wired: v[3], purgeable: v[22], compressed: v[32], internal: v[35]}.used(int64(unix.Getpagesize())), total)
	}
	return
}

func processorTicks() (busy, total int64) {
	h := mach()
	if h == nil {
		return
	}
	var v [4]uint32 // Programme, System, Leerlauf, niedrige Priorität
	count := uint32(len(v))
	if h.statistics(h.port, hostCpuLoad, unsafe.Pointer(&v), &count) != 0 || count < 4 {
		return
	}
	busy = int64(v[0]) + int64(v[1]) + int64(v[3])
	return busy, busy + int64(v[2])
}

// ---- Gerät. Einzelheiten zu Hardware und Karten liefert das Paket unix/device. ----

var virtualKind = func() string { return "" }

func platformDetails() systemDetails {
	return systemDetails{Manufacturer: tool.Ptr("Apple"), Model: tool.Optional(sysctlText("hw.model")), OsDisplayVersion: tool.Optional(kernelVersion())}
}

func platformFirmware() firmware {
	return firmware{CPU: tool.Optional(cpuModel()), Architecture: tool.Ptr(architecture()), BiosVendor: tool.Ptr("Apple"), Sockets: 1}
}

func collectDrives() []drive {
	list := []drive{}
	for _, d := range device.Drives() {
		list = append(list, drive{Name: d.Name, Format: d.Format, TotalBytes: d.TotalBytes, FreeBytes: d.FreeBytes, IsSystem: d.IsSystem})
	}
	return list
}

func interfaceNames() map[string]string { return nil }
func linkSpeed(string) int64            { return 0 }

func routes() []route {
	text, err := tool.Output(15*time.Second, "/usr/sbin/netstat", "-rn", "-f", "inet")
	if err != nil {
		logs.Debug("Inventar", "Routen nicht lesbar: %v", err)
	}
	return parseMacRoutes(text)
}

func collectPorts() (any, error) {
	// lsof endet auch dann mit einem Fehler, wenn es nur nichts gefunden hat.
	tcp, failed := tool.Output(30*time.Second, "/usr/sbin/lsof", "-nP", "-iTCP", "-sTCP:LISTEN", "-F", "cn")
	udp, _ := tool.Output(30*time.Second, "/usr/sbin/lsof", "-nP", "-iUDP", "-F", "cn")
	if failed != nil && tcp == "" && udp == "" {
		return nil, errors.New("lsof antwortet nicht: " + failed.Error())
	}
	return sortPorts(append(parseLsof(tcp, "TCP"), parseLsof(udp, "UDP")...)), nil
}

// ---- Auslastung und Prozesse ----

type counters struct {
	at                 time.Time
	busy, total        int64
	read, write        int64
	receive, send      int64
	processes          map[int]int64
	ticks              float64
	diskKnown, netKnow bool
}

func readCounters() counters {
	c := counters{at: time.Now(), processes: map[int]int64{}, ticks: 100}
	c.busy, c.total = processorTicks()
	if text, err := tool.Output(5*time.Second, "/usr/sbin/netstat", "-ibn"); err == nil {
		c.receive, c.send, c.netKnow = parseMacBytes(text)
	}
	if text, err := tool.Output(5*time.Second, "/usr/sbin/ioreg", "-r", "-c", "IOBlockStorageDriver", "-w0"); err == nil {
		c.read, c.write, c.diskKnown = parseMacDisks(text)
	}
	return c
}

func readProcesses(c *counters) []process {
	text, _ := tool.Output(10*time.Second, "/bin/ps", "-axww", "-o", "pid=", "-o", "user=", "-o", "rss=", "-o", "time=", "-o", "comm=")
	return parseMacProcesses(text, c.processes)
}

func shutdownKind() string { return sessions.MacShutdown(context.Background()) }

func isAgentProcess(pid int) bool {
	text, err := tool.Output(5*time.Second, "/bin/ps", "-o", "comm=", "-p", strconv.Itoa(pid))
	return err == nil && strings.HasPrefix(filepath.Base(strings.TrimSpace(text)), "bastion-agent")
}

// leaveGroup: launchd beendet mit dem Dienst nur dessen Prozessgruppe, die eigene Sitzung aus „detach“ gehört nicht dazu.
func leaveGroup() {}

func accessTime(s *syscall.Stat_t) time.Time {
	return time.Unix(s.Atimespec.Sec, s.Atimespec.Nsec)
}
func changeTime(s *syscall.Stat_t) time.Time {
	return time.Unix(s.Ctimespec.Sec, s.Ctimespec.Nsec)
}
