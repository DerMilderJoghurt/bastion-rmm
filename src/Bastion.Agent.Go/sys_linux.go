package main

import (
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"net"
	"net/netip"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"golang.org/x/sys/unix"

	"bastion-agent/tool"
)

const osPlatform = "linux"

var kernelVersion = sync.OnceValue(func() string { return tool.ReadText("/proc/sys/kernel/osrelease") })

func bootTime() time.Time {
	for _, line := range tool.ReadLines("/proc/stat") {
		if v, ok := strings.CutPrefix(line, "btime "); ok {
			return time.Unix(tool.Number(v), 0)
		}
	}
	return time.Time{}
}

var cpuModel = sync.OnceValue(func() string {
	found := map[string]string{}
	for _, line := range tool.ReadLines("/proc/cpuinfo") {
		key, v, ok := strings.Cut(line, ":")
		if key = strings.ToLower(strings.TrimSpace(key)); ok && found[key] == "" {
			found[key] = strings.TrimSpace(v)
		}
	}
	// x86 nennt „model name“, ARM oft nur „Hardware“ oder „Model“ (Raspberry Pi; bei x86 steht dort eine Zahl), MIPS „cpu model“ und „system type“.
	return tool.FirstOf(found["model name"], found["cpu model"], found["hardware"], found["system type"], strings.TrimLeft(found["model"], "0123456789"), strings.TrimLeft(found["processor"], "0123456789"), tool.FirstOf(found["uarch"], found["isa"]), "Unbekannt")
})

func memoryState() (total, used int64) {
	m := map[string]int64{}
	for _, line := range tool.ReadLines("/proc/meminfo") {
		if key, v, ok := strings.Cut(line, ":"); ok {
			m[key] = tool.Number(v) * 1024
		}
	}
	free, ok := m["MemAvailable"]
	if !ok { // Kerne vor 3.14
		free = m["MemFree"] + m["Buffers"] + m["Cached"]
	}
	return m["MemTotal"], m["MemTotal"] - free
}

// dmi liest eine Angabe des BIOS. In einem Container ist das die Hardware des Hosts, sie zählt dort nicht.
func dmi(name string) string {
	if isContainer(virtualKind()) {
		return ""
	}
	return rawDmi(name)
}

func rawDmi(name string) string {
	v := tool.ReadText("/sys/class/dmi/id/" + name)
	switch strings.ToLower(v) {
	case "to be filled by o.e.m.", "default string", "system manufacturer", "system product name", "system serial number", "not specified", "none", "o.e.m.", "0", "not applicable":
		return ""
	}
	return v
}

// serialPattern lässt nur durch, was eine Seriennummer sein kann, keine Fehlermeldung eines Programms.
var serialPattern = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9\-]{3,63}$`)

func platformDetails() systemDetails {
	host := hostName()
	display, build := osVersions()
	d := systemDetails{Manufacturer: tool.Optional(dmi("sys_vendor")), Model: tool.Optional(dmi("product_name")), SerialNumber: tool.Optional(dmi("product_serial")), Domain: domainOf(host), OsDisplayVersion: tool.Optional(display), OsBuild: tool.Optional(build)}
	switch system() {
	case "homeassistant":
		haDetails(&d)
	case "synology":
		d.Manufacturer = tool.Ptr("Synology")
		d.Model = tool.Optional(readPairs("/etc/synoinfo.conf")["upnpmodelname"])
		d.SerialNumber = tool.Optional(strings.Split(tool.ReadText("/proc/sys/kernel/syno_serial"), "\n")[0])
	case "qnap":
		d.Manufacturer = tool.Ptr("QNAP")
		if text, err := tool.Output(5*time.Second, "getsysinfo", "model"); err == nil {
			d.Model = tool.Optional(text)
		}
		// Auf ARM gibt es kein BIOS, dort kennt nur dieses Programm die Seriennummer.
		if text, err := tool.Output(5*time.Second, "get_hwsn"); err == nil {
			if text = strings.TrimSpace(text); serialPattern.MatchString(text) {
				d.SerialNumber = &text
			}
		}
	}
	// Raspberry Pi, Router und andere ohne BIOS stellen sich im Gerätebaum vor.
	if d.Model == nil {
		d.Model = tool.Optional(tool.FirstOf(tool.ReadText("/tmp/sysinfo/model"), tool.ReadText("/proc/device-tree/model")))
	}
	if d.SerialNumber == nil {
		d.SerialNumber = tool.Optional(tool.ReadText("/proc/device-tree/serial-number"))
	}
	return d
}

var virtualKind = sync.OnceValue(func() string {
	read := func(path string) string { data, _ := os.ReadFile(path); return string(data) }
	// Home Assistant OS ist mit seinem Container ein Gerät, es zählt die Maschine darunter.
	return linuxVirtualKind(read, func(path string) bool { return !onHomeAssistant() && tool.Exists(path) })
})

func platformFirmware() firmware {
	f := firmware{CPU: tool.Optional(cpuModel()), Architecture: tool.Ptr(architecture()), BiosVendor: tool.Optional(dmi("bios_vendor")), BiosVersion: tool.Optional(dmi("bios_version")), BiosDate: tool.Optional(dmi("bios_date")),
		BoardVendor: tool.Optional(dmi("board_vendor")), BoardModel: tool.Optional(dmi("board_name")), BoardSerial: tool.Optional(dmi("board_serial"))}
	uuid := dmi("product_uuid")
	// Bei Home Assistant läuft der Agent in einem Container, dessen Kennung mit jedem Update wechselt.
	if !onHomeAssistant() {
		uuid = tool.MachineID(uuid, virtualKind())
	}
	f.MachineID = tool.Optional(uuid)
	if t := tool.Int(dmi("chassis_type")); t > 0 {
		f.ChassisType = tool.Ptr(t)
	}
	cores, sockets := map[string]bool{}, map[string]bool{}
	dirs, _ := filepath.Glob("/sys/devices/system/cpu/cpu[0-9]*/topology")
	for _, dir := range dirs {
		socket := tool.ReadText(dir + "/physical_package_id")
		sockets[socket] = true
		cores[socket+"/"+tool.ReadText(dir+"/core_id")] = true
	}
	f.LogicalCores = max(len(dirs), 1)
	f.PhysicalCores, f.Sockets = max(len(cores), 1), max(len(sockets), 1)
	return f
}

// ---- Laufwerke ----

var diskFormats = map[string]bool{"ext2": true, "ext3": true, "ext4": true, "xfs": true, "btrfs": true, "zfs": true, "f2fs": true, "jfs": true, "reiserfs": true, "ntfs": true, "ntfs3": true,
	"exfat": true, "vfat": true, "fuseblk": true, "ubifs": true, "jffs2": true}

func collectDrives() []drive {
	if system() == "homeassistant" {
		return haDrives()
	}
	list := []drive{}
	seen := map[string]bool{}
	for _, line := range tool.ReadLines("/proc/mounts") {
		f := strings.Fields(line)
		if len(f) < 3 {
			continue
		}
		device, path, format := f[0], unescapeMount(f[1]), f[2]
		root := path == "/"
		// Router legen ihre beschreibbare Ebene über das feste System. Als „/“ zeigt sie den Platz, den es wirklich gibt.
		if !diskFormats[format] && !(root && (format == "overlay" || format == "overlayfs")) {
			continue
		}
		if !root && (strings.HasPrefix(path, "/snap") || strings.HasPrefix(path, "/etc/") || strings.HasPrefix(path, "/var/lib/docker/") || path == "/overlay" && system() == "openwrt") {
			continue
		}
		var s unix.Statfs_t
		if unix.Statfs(path, &s) != nil || s.Blocks == 0 {
			continue
		}
		size := int64(s.Frsize)
		if size == 0 {
			size = int64(s.Bsize)
		}
		total := int64(s.Blocks) * size
		// Kleine Startpartitionen interessieren nicht, der ganze Flash eines Routers schon.
		if !root && (total < 256<<20 || strings.HasPrefix(path, "/boot/") || path == "/boot" && system() != "unraid") {
			continue
		}
		key := device
		if format == "zfs" {
			key, _, _ = strings.Cut(device, "/")
		}
		if seen[key] {
			continue
		}
		seen[key] = true
		list = append(list, drive{Name: path, Format: tool.Ptr(format), TotalBytes: total, FreeBytes: int64(s.Bavail) * size, IsSystem: root, Ssd: isFlash(device)})
	}
	sort.SliceStable(list, func(a, b int) bool { return list[a].IsSystem && !list[b].IsSystem })
	return list
}

// unescapeMount übersetzt \040 und Ähnliches, womit der Kern Leerzeichen in Pfaden schreibt.
func unescapeMount(s string) string {
	var b strings.Builder
	for i := 0; i < len(s); i++ {
		if s[i] == '\\' && i+3 < len(s) {
			if n, err := strconv.ParseUint(s[i+1:i+4], 8, 8); err == nil {
				b.WriteByte(byte(n))
				i += 3
				continue
			}
		}
		b.WriteByte(s[i])
	}
	return b.String()
}

func isFlash(device string) bool {
	name := filepath.Base(device)
	if real, err := filepath.EvalSymlinks(device); err == nil {
		name = filepath.Base(real)
	}
	if strings.HasPrefix(name, "mmcblk") || strings.HasPrefix(name, "mtd") || strings.HasPrefix(name, "ubi") {
		return true
	}
	// Bei Partitionen steht die Angabe eine Ebene höher.
	dir, err := filepath.EvalSymlinks("/sys/class/block/" + name)
	if err != nil {
		return false
	}
	return tool.FirstOf(tool.ReadText(dir+"/queue/rotational"), tool.ReadText(filepath.Dir(dir)+"/queue/rotational")) == "0"
}

// ---- Netzwerk ----

func interfaceNames() map[string]string { return nil }

func linkSpeed(name string) int64 {
	if v := tool.Number(tool.ReadText("/sys/class/net/" + name + "/speed")); v > 0 {
		return v * 1_000_000
	}
	return 0
}

func routes() []route {
	return append(parseRoutes(tool.ReadLines("/proc/net/route")), parseRoutes6(tool.ReadLines("/proc/net/ipv6_route"))...)
}

func parseRoutes(lines []string) []route {
	ip := func(s string) netip.Addr {
		v, _ := strconv.ParseUint(s, 16, 32)
		var b [4]byte
		binary.NativeEndian.PutUint32(b[:], uint32(v)) // der Kern schreibt in der Reihenfolge der Maschine
		return netip.AddrFrom4(b)
	}
	var list []route
	for _, line := range lines[min(1, len(lines)):] {
		f := strings.Fields(line)
		if len(f) < 8 || len(f[1]) != 8 {
			continue
		}
		mask := ip(f[7]).As4()
		ones, _ := net.IPMask(mask[:]).Size()
		r := route{Target: fmt.Sprintf("%s/%d", ip(f[1]), ones), Interface: tool.Optional(f[0]), Metric: tool.Ptr(tool.Int(f[6]))}
		if f[2] != "00000000" {
			r.Gateway = tool.Ptr(ip(f[2]).String())
		}
		list = append(list, r)
	}
	return list
}

func parseRoutes6(lines []string) []route {
	ip := func(s string) netip.Addr {
		b, _ := hex.DecodeString(s)
		a, _ := netip.AddrFromSlice(b)
		return a
	}
	var list []route
	for _, line := range lines {
		f := strings.Fields(line)
		if len(f) < 10 || len(f[0]) != 32 || len(f[4]) != 32 {
			continue
		}
		bits, _ := strconv.ParseInt(f[1], 16, 32)
		// Ohne die Einträge für eigene Adressen, Multicast und verworfene Netze.
		if f[9] == "lo" || bits == 128 || strings.HasPrefix(f[0], "ff") || strings.HasPrefix(f[0], "fe80") {
			continue
		}
		r := route{Target: fmt.Sprintf("%s/%d", ip(f[0]), bits), Interface: tool.Optional(f[9])}
		if next := ip(f[4]); !next.IsUnspecified() {
			r.Gateway = tool.Ptr(next.String())
		}
		if m, err := strconv.ParseInt(f[5], 16, 64); err == nil && m < 1<<31 {
			r.Metric = tool.Ptr(int(m))
		}
		list = append(list, r)
	}
	return list
}

type listener struct {
	openPort
	inode string
}

func collectPorts() (any, error) {
	var found []listener
	for _, t := range [][2]string{{"tcp", "TCP"}, {"tcp6", "TCP"}, {"udp", "UDP"}, {"udp6", "UDP"}} {
		found = append(found, parseSockets(tool.ReadLines("/proc/net/"+t[0]), t[1])...)
	}
	owners := socketOwners(found)
	list := []openPort{}
	for _, l := range found {
		l.Process = tool.Optional(owners[l.inode])
		list = append(list, l.openPort)
	}
	return sortPorts(list), nil
}

func parseSockets(lines []string, protocol string) []listener {
	var list []listener
	for _, line := range lines[min(1, len(lines)):] {
		f := strings.Fields(line)
		if len(f) < 10 {
			continue
		}
		// 0A = lauscht. Bei UDP: 07 = nicht mit einer Gegenstelle verbunden.
		if f[3] != map[string]string{"TCP": "0A", "UDP": "07"}[protocol] {
			continue
		}
		address, port, ok := strings.Cut(f[1], ":")
		raw, err := hex.DecodeString(address)
		if !ok || err != nil || len(raw)%4 != 0 {
			continue
		}
		for i := 0; i < len(raw); i += 4 {
			binary.NativeEndian.PutUint32(raw[i:], binary.BigEndian.Uint32(raw[i:]))
		}
		ip := net.IP(raw)
		n, _ := strconv.ParseUint(port, 16, 16)
		text := ip.String()
		if len(raw) == 16 && ip.To4() == nil {
			text = "[" + text + "]"
		}
		if ip.IsUnspecified() {
			text = map[bool]string{true: "[::]", false: "0.0.0.0"}[len(raw) == 16]
		}
		list = append(list, listener{openPort{Protocol: protocol, Port: int(n), Address: text, Local: ip.IsLoopback()}, f[9]})
	}
	return list
}

func socketOwners(wanted []listener) map[string]string {
	owners := map[string]string{}
	for _, l := range wanted {
		owners[l.inode] = ""
	}
	dirs, _ := filepath.Glob("/proc/[0-9]*")
	for _, dir := range dirs {
		handles, _ := os.ReadDir(dir + "/fd")
		for _, fd := range handles {
			link, _ := os.Readlink(dir + "/fd/" + fd.Name())
			if inode, ok := strings.CutPrefix(link, "socket:["); ok {
				inode = strings.TrimSuffix(inode, "]")
				if name, ours := owners[inode]; ours && name == "" {
					owners[inode] = tool.ReadText(dir + "/comm")
				}
			}
		}
	}
	return owners
}

// ---- Auslastung und Prozesse ----

type counters struct {
	at                 time.Time
	busy, total        int64
	read, write        int64
	receive, send      int64
	processes          map[int]int64 // verbrauchte Rechenzeit in Takten
	ticks              float64       // Takte je Sekunde
	diskKnown, netKnow bool
}

func readCounters() counters {
	c := counters{at: time.Now(), processes: map[int]int64{}, ticks: 100}
	for _, line := range tool.ReadLines("/proc/stat") {
		if f := strings.Fields(line); len(f) > 5 && f[0] == "cpu" {
			for i, v := range f[1:min(len(f), 9)] { // danach folgt die Zeit von Gästen, die schon mitgezählt ist
				c.total += tool.Number(v)
				if i != 3 && i != 4 {
					c.busy += tool.Number(v)
				}
			}
		}
	}
	for _, line := range tool.ReadLines("/proc/diskstats") {
		f := strings.Fields(line)
		if len(f) < 10 || !isDisk(f[2]) {
			continue
		}
		c.diskKnown = true
		c.read += tool.Number(f[5]) * 512
		c.write += tool.Number(f[9]) * 512
	}
	for _, line := range tool.ReadLines("/proc/net/dev") {
		name, v, ok := strings.Cut(line, ":")
		f := strings.Fields(v)
		if name = strings.TrimSpace(name); !ok || len(f) < 9 || !isPhysical(name) {
			continue
		}
		c.netKnow = true
		c.receive += tool.Number(f[0])
		c.send += tool.Number(f[8])
	}
	return c
}

// isDisk zählt ganze Laufwerke, keine Partitionen und keine Schichten darüber.
func isDisk(name string) bool {
	for _, p := range []string{"loop", "ram", "zram", "dm-", "md", "sr", "fd", "nbd", "mtdblock"} {
		if strings.HasPrefix(name, p) {
			return false
		}
	}
	return tool.IsDir("/sys/block/" + name)
}

// isPhysical lässt Brücken, VLANs und Tunnel weg, sonst zählte derselbe Verkehr mehrfach.
func isPhysical(name string) bool {
	return tool.Exists("/sys/class/net/"+name+"/device") || strings.HasPrefix(name, "eth") && !strings.Contains(name, ".") || strings.HasPrefix(name, "ppp")
}

func readProcesses(c *counters) []process {
	users := userNames()
	var list []process
	dirs, _ := os.ReadDir("/proc")
	page := int64(os.Getpagesize())
	for _, d := range dirs {
		pid, err := strconv.Atoi(d.Name())
		if err != nil {
			continue
		}
		stat := tool.ReadText("/proc/" + d.Name() + "/stat")
		open, end := strings.IndexByte(stat, '('), strings.LastIndexByte(stat, ')')
		if open < 0 || end < open {
			continue
		}
		f := strings.Fields(stat[end+1:])
		if len(f) < 22 {
			continue
		}
		c.processes[pid] = tool.Number(f[11]) + tool.Number(f[12])
		p := process{Pid: pid, Name: stat[open+1 : end], Memory: tool.Number(f[21]) * page}
		var s unix.Stat_t
		if unix.Stat("/proc/"+d.Name(), &s) == nil {
			id := strconv.Itoa(int(s.Uid))
			p.User = tool.Ptr(tool.FirstOf(users[id], id))
		}
		list = append(list, p)
	}
	return list
}

// shutdownKind sagt, ob gerade das ganze Gerät neu startet oder herunterfährt, sonst leer. Geraten wird nicht.
func shutdownKind() string {
	if system() == "homeassistant" {
		return haShutdown()
	}
	if serviceManager() == "systemd" {
		state, _ := tool.Output(2*time.Second, "systemctl", "is-system-running")
		if strings.TrimSpace(state) != "stopping" {
			return ""
		}
		jobs, _ := tool.Output(2*time.Second, "systemctl", "list-jobs", "--no-legend", "--no-pager")
		switch {
		case strings.Contains(jobs, "reboot.target"), strings.Contains(jobs, "kexec.target"):
			return "restart"
		case strings.Contains(jobs, "poweroff.target"), strings.Contains(jobs, "halt.target"):
			return "shutdown"
		}
		return ""
	}
	dirs, _ := filepath.Glob("/proc/[0-9]*/cmdline")
	var commands []string
	for _, file := range dirs {
		if data, err := os.ReadFile(file); err == nil {
			commands = append(commands, strings.ReplaceAll(strings.TrimRight(string(data), "\x00"), "\x00", " "))
		}
	}
	return shutdownFrom(commands)
}

func isAgentProcess(pid int) bool {
	link, err := os.Readlink(fmt.Sprintf("/proc/%d/exe", pid))
	return err == nil && strings.HasPrefix(filepath.Base(link), "bastion-agent")
}

// leaveGroup holt den Wächter eines Updates aus der cgroup des Dienstes, sonst beendet ihn die Dienstverwaltung gleich mit.
// Im Container (LXC) nimmt die oberste Gruppe keine Prozesse auf, dort geht init.scope.
func leaveGroup() {
	for _, file := range []string{"/sys/fs/cgroup/init.scope/cgroup.procs", "/sys/fs/cgroup/cgroup.procs", "/sys/fs/cgroup/systemd/cgroup.procs", "/sys/fs/cgroup/unified/cgroup.procs", "/sys/fs/cgroup/openrc/cgroup.procs"} {
		if f, err := os.OpenFile(file, os.O_WRONLY, 0); err == nil {
			_, _ = f.WriteString(strconv.Itoa(os.Getpid()))
			f.Close()
		}
	}
}

func accessTime(s *syscall.Stat_t) time.Time { return time.Unix(int64(s.Atim.Sec), int64(s.Atim.Nsec)) }
func changeTime(s *syscall.Stat_t) time.Time { return time.Unix(int64(s.Ctim.Sec), int64(s.Ctim.Nsec)) }
