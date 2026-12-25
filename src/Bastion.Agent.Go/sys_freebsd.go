package main

import (
	"encoding/binary"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"golang.org/x/sys/unix"

	"bastion-agent/logs"
	"bastion-agent/tool"
)

const osPlatform = "freebsd"

func sysctlText(name string) string {
	v, _ := unix.Sysctl(name)
	return strings.TrimSpace(tool.Clean(v))
}

// sysctlNumber liest eine Zahl, egal ob das System sie mit 32 oder 64 Bit führt.
func sysctlNumber(name string) int64 {
	raw, err := unix.SysctlRaw(name)
	if err != nil {
		return 0
	}
	switch len(raw) {
	case 4:
		return int64(binary.NativeEndian.Uint32(raw))
	case 8:
		return int64(binary.NativeEndian.Uint64(raw))
	}
	return 0
}

var kernelVersion = sync.OnceValue(func() string { return sysctlText("kern.osrelease") })

func bootTime() time.Time {
	raw, err := unix.SysctlRaw("kern.boottime")
	switch {
	case err != nil:
	case len(raw) >= 16:
		return time.Unix(int64(binary.NativeEndian.Uint64(raw)), 0)
	case len(raw) >= 8:
		return time.Unix(int64(binary.NativeEndian.Uint32(raw)), 0)
	}
	return time.Time{}
}

var cpuModel = sync.OnceValue(func() string { return tool.FirstOf(sysctlText("hw.model"), "Unbekannt") })

func memoryState() (total, used int64) {
	total = sysctlNumber("hw.physmem")
	page := sysctlNumber("hw.pagesize")
	free := (sysctlNumber("vm.stats.vm.v_free_count") + sysctlNumber("vm.stats.vm.v_inactive_count") + sysctlNumber("vm.stats.vm.v_laundry_count")) * page
	// Den Zwischenspeicher von ZFS gibt der Kern bei Bedarf wieder her.
	free += sysctlNumber("kstat.zfs.misc.arcstats.size")
	return total, max(total-free, 0)
}

var kenv = sync.OnceValue(func() map[string]string {
	values := map[string]string{}
	for _, line := range tool.OutputLines(10*time.Second, "kenv", "-q") {
		if key, v, ok := strings.Cut(line, "="); ok && strings.HasPrefix(key, "smbios.") {
			v = strings.TrimSpace(strings.Trim(v, `"`))
			switch strings.ToLower(v) {
			case "to be filled by o.e.m.", "default string", "system manufacturer", "system product name", "system serial number", "not specified", "none", "o.e.m.", "not applicable":
				v = ""
			}
			values[strings.TrimPrefix(key, "smbios.")] = v
		}
	}
	return values
})

func platformDetails() systemDetails {
	host, _ := os.Hostname()
	display, build := osVersions()
	k := kenv()
	return systemDetails{Manufacturer: tool.Optional(k["system.maker"]), Model: tool.Optional(k["system.product"]), SerialNumber: tool.Optional(k["system.serial"]), Domain: domainOf(host), OsDisplayVersion: tool.Optional(display), OsBuild: tool.Optional(build)}
}

var virtualKind = sync.OnceValue(func() string {
	k := kenv()
	return bsdVirtualKind(sysctlNumber("security.jail.jailed") == 1, sysctlText("kern.vm_guest"), k["system.maker"], k["system.product"])
})

func platformFirmware() firmware {
	k := kenv()
	f := firmware{CPU: tool.Optional(cpuModel()), Architecture: tool.Ptr(architecture()), BiosVendor: tool.Optional(k["bios.vendor"]), BiosVersion: tool.Optional(k["bios.version"]), BiosDate: tool.Optional(k["bios.reldate"]),
		BoardVendor: tool.Optional(k["planar.maker"]), BoardModel: tool.Optional(k["planar.product"]), BoardSerial: tool.Optional(k["planar.serial"]), MachineID: tool.Optional(k["system.uuid"])}
	f.LogicalCores = max(int(sysctlNumber("hw.ncpu")), 1)
	f.PhysicalCores = max(int(sysctlNumber("kern.smp.cores")), 1)
	f.Sockets = 1 // mehr nennt FreeBSD nicht ohne Weiteres
	return f
}

// ---- Laufwerke ----

func collectDrives() []drive {
	n, err := unix.Getfsstat(nil, unix.MNT_NOWAIT)
	if err != nil || n == 0 {
		return []drive{}
	}
	mounts := make([]unix.Statfs_t, n)
	if n, err = unix.Getfsstat(mounts, unix.MNT_NOWAIT); err != nil {
		return []drive{}
	}
	list := []drive{}
	pools := zpools()
	seen := map[string]bool{}
	for _, m := range mounts[:n] {
		device, path, format := unix.ByteSliceToString(m.Mntfromname[:]), unix.ByteSliceToString(m.Mntonname[:]), unix.ByteSliceToString(m.Fstypename[:])
		root := path == "/"
		if format != "ufs" && format != "zfs" && format != "msdosfs" && format != "ext2fs" || strings.HasPrefix(path, "/boot/") {
			continue
		}
		total, free := int64(m.Blocks)*int64(m.Bsize), max(int64(m.Bavail), 0)*int64(m.Bsize)
		key := device
		if format == "zfs" {
			// Alle Dateisysteme eines Pools teilen sich dessen Platz, deshalb zählt der Pool einmal.
			key, _, _ = strings.Cut(device, "/")
			if p, ok := pools[key]; ok {
				total, free = p[0], p[1]
			}
		}
		if total == 0 || !root && total < 256<<20 {
			continue
		}
		if seen[key] {
			continue
		}
		seen[key] = true
		d := drive{Name: path, Format: tool.Ptr(format), TotalBytes: total, FreeBytes: free, IsSystem: root}
		if format == "zfs" {
			d.Label = tool.Ptr(key)
		}
		list = append(list, d)
	}
	sort.SliceStable(list, func(a, b int) bool { return list[a].IsSystem && !list[b].IsSystem })
	return list
}

func zpools() map[string][2]int64 {
	pools := map[string][2]int64{}
	if !tool.Has("zpool") || sysctlNumber("kstat.zfs.misc.arcstats.size") == 0 {
		return pools
	}
	for _, line := range tool.OutputLines(10*time.Second, "zpool", "list", "-Hp", "-o", "name,size,free") {
		if f := strings.Fields(line); len(f) == 3 {
			pools[f[0]] = [2]int64{tool.Number(f[1]), tool.Number(f[2])}
		}
	}
	return pools
}

// ---- Netzwerk ----

func interfaceNames() map[string]string {
	names := map[string]string{}
	for _, i := range firewallInterfaces() {
		names[i.device] = i.label
	}
	return names
}

func linkSpeed(name string) int64 {
	text, err := tool.Output(5*time.Second, "ifconfig", name)
	if err != nil {
		return 0
	}
	return mediaSpeed(text)
}

func routes() []route {
	text, err := tool.Output(10*time.Second, "netstat", "-rnW", "--libxo", "json")
	if err != nil {
		logs.Debug("Inventar", "Routen nicht lesbar: %v", err)
		return nil
	}
	return parseNetstatRoutes([]byte(text))
}

func collectPorts() (any, error) {
	text, err := tool.Output(15*time.Second, "sockstat", "-46lw")
	if err != nil {
		text, err = tool.Output(15*time.Second, "sockstat", "-46l")
	}
	if err != nil {
		return nil, err
	}
	return sortPorts(parseSockstat(text)), nil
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
	if raw, err := unix.SysctlRaw("kern.cp_time"); err == nil {
		// Fünf Zähler vom Typ long: Programme, niedrige Priorität, System, Unterbrechungen, Leerlauf.
		width := len(raw) / 5
		for i := 0; i < 5 && width > 0; i++ {
			var v int64
			if width == 8 {
				v = int64(binary.NativeEndian.Uint64(raw[i*8:]))
			} else {
				v = int64(binary.NativeEndian.Uint32(raw[i*4:]))
			}
			c.total += v
			if i != 4 {
				c.busy += v
			}
		}
	}
	if text, err := tool.Output(5*time.Second, "netstat", "-ibn", "--libxo", "json"); err == nil {
		c.receive, c.send, c.netKnow = parseNetstatBytes([]byte(text))
	}
	if text, err := tool.Output(5*time.Second, "iostat", "-Ix"); err == nil {
		c.read, c.write, c.diskKnown = parseIostat(text)
	}
	return c
}

func readProcesses(c *counters) []process {
	users := userNames()
	var list []process
	// Jede Spalte mit eigenem -o: Hinter „pid=“ gälte der ganze Rest als Überschrift.
	for _, line := range tool.OutputLines(10*time.Second, "ps", "-axww", "-o", "pid=", "-o", "uid=", "-o", "rss=", "-o", "time=", "-o", "comm=") {
		f := strings.Fields(line)
		if len(f) < 5 {
			continue
		}
		pid := int(tool.Number(f[0]))
		// Leerlauf des Kerns zählt nicht als Arbeit.
		if f[4] == "idle" {
			continue
		}
		c.processes[pid] = cpuTicks(f[3])
		list = append(list, process{Pid: pid, Name: strings.Join(f[4:], " "), Memory: tool.Number(f[2]) * 1024, User: tool.Ptr(tool.FirstOf(users[f[1]], f[1]))})
	}
	return list
}

func shutdownKind() string {
	return shutdownFrom(tool.OutputLines(2*time.Second, "ps", "-axww", "-o", "command="))
}

func isAgentProcess(pid int) bool {
	text, err := tool.Output(5*time.Second, "ps", "-o", "comm=", "-p", strconv.Itoa(pid))
	return err == nil && strings.HasPrefix(filepath.Base(strings.TrimSpace(text)), "bastion-agent")
}

func leaveGroup() {}

func accessTime(s *syscall.Stat_t) time.Time {
	return time.Unix(int64(s.Atimespec.Sec), int64(s.Atimespec.Nsec))
}
func changeTime(s *syscall.Stat_t) time.Time {
	return time.Unix(int64(s.Ctimespec.Sec), int64(s.Ctimespec.Nsec))
}
