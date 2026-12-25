//go:build unix

package device

import (
	"cmp"
	"context"
	"encoding/binary"
	"encoding/hex"
	"math"
	"net/netip"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/unix/sys"
)

func isContainer() bool {
	return slices.Contains([]string{"lxc", "docker", "podman", "openvz", "nspawn", "container"}, VirtualKind())
}

// dmi liest eine Angabe des BIOS. In einem Container ist das die Hardware des Hosts, sie zählt dort nicht.
func dmi(name string) *string {
	if isContainer() {
		return nil
	}
	return clean(line("/sys/class/dmi/id/" + name))
}

func linuxDetails(ctx context.Context) details {
	host, _ := os.Hostname()
	release := osRelease(sys.File("/etc/os-release"))
	// Linux-Geräte gelten in Bastion immer als Server.
	d := details{Manufacturer: dmi("sys_vendor"), Model: dmi("product_name"), SerialNumber: dmi("product_serial"), Domain: domain(host, sys.File("/etc/resolv.conf")), DeviceType: "Server",
		BootTimeUtc: boot(linuxBoot()), OsBuild: sys.Str(release["VERSION_ID"]), OsDisplayVersion: sys.Str(release["VERSION_CODENAME"]), TimeZone: sys.Ptr(zoneLabel(ZoneName(), time.Now())), Virtualization: sys.Str(VirtualKind())}
	// Raspberry Pi und andere ohne BIOS stellen sich im Gerätebaum vor.
	if d.Model == nil && !isContainer() {
		d.Model = clean(strings.TrimRight(sys.File("/proc/device-tree/model"), "\x00"))
	}
	if chassis := dmi("chassis_type"); chassis != nil {
		d.IsLaptop = laptop(*chassis)
	}
	if sys.Which("who") {
		_, out := sys.Stdout(ctx, 3*time.Second, "who")
		if f := strings.Fields(out); len(f) > 0 {
			d.LastUser = &f[0]
		}
	}
	return d
}

// laptop kennt die Bauformen aus dem SMBIOS: Portable, Laptop, Notebook, Sub Notebook, Tablet, Convertible, Detachable.
func laptop(chassis string) *bool {
	n := number(chassis)
	if n == nil {
		return nil
	}
	return sys.Ptr(slices.Contains([]int{8, 9, 10, 14, 30, 31, 32}, *n))
}

func osRelease(text string) map[string]string {
	out := map[string]string{}
	for _, line := range sys.Lines(text) {
		if key, value, ok := strings.Cut(line, "="); ok && key != "" && !strings.HasPrefix(line, "#") {
			out[key] = strings.Trim(strings.TrimSpace(value), `"`)
		}
	}
	return out
}

// domain ist die Domäne aus dem Rechnernamen, sonst aus der Namensauflösung.
func domain(host, resolv string) *string {
	if _, after, ok := strings.Cut(host, "."); ok && after != "" && !strings.HasPrefix(host, ".") {
		return &after
	}
	found := ""
	for _, line := range sys.Lines(resolv) {
		// Gibt es mehrere Angaben, gilt die letzte. „search .“ heißt: keine.
		if f := strings.Fields(line); len(f) >= 2 && (f[0] == "domain" || f[0] == "search") {
			found = strings.Trim(f[1], ".")
		}
	}
	return sys.Str(found)
}

func linuxBoot() time.Time {
	for _, line := range sys.Lines(sys.File("/proc/stat")) {
		if v, ok := strings.CutPrefix(line, "btime "); ok {
			if n, ok := sys.Int(v); ok {
				return time.Unix(n, 0)
			}
		}
	}
	return time.Time{}
}

func linuxHardware(ctx context.Context) hardware {
	h := hardware{Firmware: linuxFirmware(), Adapters: linuxCards(), Memory: []module{}, Monitors: []monitor{}, Gpus: []graphics{}}
	// Speicherriegel, Bildschirme und Grafikkarten sieht ein Container auch, sie gehören aber dem Host.
	if !isContainer() {
		h.Memory, h.Monitors, h.Gpus = answered(ctx, linuxMemory), sys.List(linuxMonitors("/sys/class/drm")), answered(ctx, linuxGpus)
	}
	return h
}

func linuxFirmware() *firmware {
	f := parseCpu(sys.File("/proc/cpuinfo"))
	f.Architecture = architecture()
	f.BiosVendor, f.BiosVersion, f.BiosDate = dmi("bios_vendor"), dmi("bios_version"), dmi("bios_date")
	f.BoardVendor, f.BoardModel, f.BoardSerial, f.MachineId = dmi("board_vendor"), dmi("board_name"), dmi("board_serial"), dmi("product_uuid")
	if f.BiosDate != nil {
		if at, err := time.Parse("01/02/2006", *f.BiosDate); err == nil {
			f.BiosDate = sys.Ptr(at.Format("2006-01-02"))
		}
	}
	f.ChassisType = number(sys.Val(dmi("chassis_type")))
	return f
}

func parseCpu(text string) *firmware {
	f, socket, cores := &firmware{}, "0", map[string]int{}
	sockets := map[string]bool{}
	for _, line := range sys.Lines(text) {
		key, value, ok := strings.Cut(line, ":")
		if value = strings.TrimSpace(value); !ok {
			continue
		}
		switch strings.TrimSpace(key) {
		case "processor":
			f.LogicalCores++
		case "model name":
			if f.Cpu == nil {
				f.Cpu = &value
			}
		case "physical id":
			socket, sockets[value] = value, true
		case "cpu cores":
			if n := number(value); n != nil {
				cores[socket] = *n
			}
		}
	}
	for _, n := range cores {
		f.PhysicalCores += n
	}
	if len(cores) == 0 {
		f.PhysicalCores = f.LogicalCores
	}
	f.Sockets = max(1, len(sockets))
	return f
}

// ---- Speicher, Bildschirme, Grafik ----

func linuxMemory(ctx context.Context) []module {
	if !sys.Which("dmidecode") {
		return nil
	}
	code, out := sys.Stdout(ctx, limit, "dmidecode", "-t", "17")
	if code != 0 {
		sys.Note(ctx)
		return nil
	}
	return parseModules(out)
}

func parseModules(text string) (list []module) {
	for block := range strings.SplitSeq(text, "\n\n") {
		if !strings.Contains(block, "Memory Device") {
			continue
		}
		f := map[string]string{}
		for _, line := range sys.Lines(block) {
			if key, value, ok := strings.Cut(line, ":"); ok && f[strings.TrimSpace(key)] == "" {
				f[strings.TrimSpace(key)] = strings.TrimSpace(value)
			}
		}
		size := bytesOf(f["Size"])
		if size == 0 {
			continue
		}
		speed, _, _ := strings.Cut(cmp.Or(f["Configured Memory Speed"], f["Configured Clock Speed"], f["Speed"]), " ")
		slot := clean(f["Locator"])
		if slot == nil {
			slot = sys.Ptr("Slot " + strconv.Itoa(len(list)+1))
		}
		list = append(list, module{Slot: *slot, CapacityBytes: size, Type: clean(f["Type"]), SpeedMhz: number(speed), Manufacturer: clean(f["Manufacturer"]), PartNumber: clean(f["Part Number"])})
	}
	return list
}

// bytesOf liest „16 GB“. 0 = keine Größe.
func bytesOf(text string) int64 {
	f := strings.Fields(text)
	if len(f) != 2 {
		return 0
	}
	n, err := strconv.ParseInt(f[0], 10, 64)
	if err != nil || n < 0 {
		return 0
	}
	switch strings.ToUpper(f[1]) {
	case "TB":
		return n << 40
	case "GB":
		return n << 30
	case "MB":
		return n << 20
	case "KB":
		return n << 10
	}
	return 0
}

func linuxMonitors(root string) (list []monitor) {
	folders, _ := filepath.Glob(root + "/*-*")
	for _, dir := range folders {
		if line(dir+"/status") != "connected" {
			continue
		}
		data, err := os.ReadFile(dir + "/edid")
		if err != nil {
			continue
		}
		m := parseEdid(data)
		if m == nil {
			m = &monitor{}
		}
		_, connector, _ := strings.Cut(filepath.Base(dir), "-")
		if m.Name == "" {
			m.Name = connector
		}
		m.Connection = &connector
		for _, kind := range [][2]string{{"HDMI", "HDMI"}, {"DP", "DisplayPort"}, {"eDP", "intern (eDP)"}, {"VGA", "VGA"}, {"DVI", "DVI"}, {"LVDS", "intern"}} {
			if strings.HasPrefix(connector, kind[0]) {
				m.Connection = &kind[1]
			}
		}
		mode, _, _ := strings.Cut(line(dir+"/modes"), "\n")
		if w, h, ok := strings.Cut(mode, "x"); ok {
			width, height := number(w), number(strings.TrimRight(h, "ip"))
			if width != nil && height != nil {
				m.Width, m.Height = width, height
			}
		}
		list = append(list, *m)
	}
	return list
}

var quoted = regexp.MustCompile(`"([^"]*)"`)

func linuxGpus(ctx context.Context) []graphics {
	if !sys.Which("lspci") {
		return nil
	}
	code, out := sys.Stdout(ctx, limit, "lspci", "-mm")
	if sys.Killed(code) {
		sys.Note(ctx)
	}
	return parseGpus(out)
}

func parseGpus(text string) (list []graphics) {
	for _, line := range sys.Lines(text) {
		q := quoted.FindAllStringSubmatch(line, -1)
		if len(q) >= 3 && (strings.Contains(q[0][1], "VGA") || strings.Contains(q[0][1], "3D") || strings.Contains(q[0][1], "Display")) {
			list = append(list, graphics{Name: strings.TrimSpace(sys.Clean(q[1][1] + " " + q[2][1]))})
		}
	}
	return list
}

// ---- Netzwerk ----

func cardType(name string, hardware int) string {
	if sys.Mac {
		if strings.HasPrefix(name, "utun") || strings.HasPrefix(name, "ppp") || strings.HasPrefix(name, "ipsec") {
			return "tunnel"
		}
		if hardware == 6 {
			return "ethernet"
		}
		return "other"
	}
	dir := "/sys/class/net/" + name
	if sys.IsDir(dir+"/wireless") || sys.IsDir(dir+"/phy80211") {
		return "wireless"
	}
	// Die Nummern stehen in linux/if_arp.h.
	switch line(dir + "/type") {
	case "1":
		return "ethernet"
	case "512", "768", "769", "776", "778", "823", "65534":
		return "tunnel"
	}
	return "other"
}

type route struct {
	device, gateway string
	metric          int
}

// defaultRoutes sind die Standardrouten aus /proc/net/route und ipv6_route.
func defaultRoutes(v4, v6 string) (list []route) {
	for _, line := range sys.Lines(v4) {
		f := strings.Fields(line)
		if len(f) < 8 || f[1] != "00000000" || f[7] != "00000000" {
			continue
		}
		raw, err := hex.DecodeString(f[2])
		metric, bad := strconv.Atoi(f[6])
		if err != nil || bad != nil || len(raw) != 4 {
			continue
		}
		// Der Kern schreibt die Adresse in der Reihenfolge des Prozessors.
		var ip [4]byte
		binary.NativeEndian.PutUint32(ip[:], binary.BigEndian.Uint32(raw))
		r := route{device: f[0], metric: metric}
		if a := netip.AddrFrom4(ip); !a.IsUnspecified() {
			r.gateway = a.String()
		}
		list = append(list, r)
	}
	for _, line := range sys.Lines(v6) {
		f := strings.Fields(line)
		if len(f) < 10 || f[1] != "00" || strings.Trim(f[0], "0") != "" || f[9] == "lo" {
			continue
		}
		if raw, err := hex.DecodeString(f[4]); err == nil && len(raw) == 16 {
			if a := netip.AddrFrom16([16]byte(raw)); !a.IsUnspecified() {
				list = append(list, route{f[9], a.String(), math.MaxInt})
			}
		}
	}
	return list
}

func nameservers(text string) (list []string) {
	for _, line := range sys.Lines(text) {
		if f := strings.Fields(line); len(f) >= 2 && f[0] == "nameserver" && !slices.Contains(list, f[1]) && len(list) < 6 {
			list = append(list, f[1])
		}
	}
	return list
}

func linuxCards() []Card {
	list := cards()
	resolv := sys.File("/etc/resolv.conf")
	// systemd-resolved trägt sich selbst ein, die echten Server stehen daneben.
	if real := sys.File("/run/systemd/resolve/resolv.conf"); real != "" && strings.Contains(resolv, "nameserver 127.0.0.53") {
		resolv = real
	}
	dns, routes := nameservers(resolv), defaultRoutes(sys.File("/proc/net/route"), sys.File("/proc/net/ipv6_route"))
	for i := range list {
		c := &list[i]
		for _, r := range routes {
			if r.device != c.Name {
				continue
			}
			if r.gateway != "" && !slices.Contains(c.Gateways, r.gateway) && len(c.Gateways) < 4 {
				c.Gateways = append(c.Gateways, r.gateway)
			}
			if r.metric != math.MaxInt && (c.Metric == nil || r.metric < *c.Metric) {
				c.Metric = &r.metric
			}
		}
		if len(c.Gateways)+len(c.Addresses) > 0 {
			c.Dns = sys.List(dns)
		}
		// „unbekannt“ meldet der Kern als -1 oder 4294967295.
		if n, ok := sys.Int(line("/sys/class/net/" + c.Name + "/speed")); ok && n > 0 && n < 1_000_000 {
			c.SpeedBps = n * 1_000_000
		}
		c.Dhcp = dhcp(c.Name)
	}
	return sorted(list)
}

// dhcp erkennt an einer Lease, dass die Adresse vom Router kommt. nil = unbekannt.
func dhcp(name string) *bool {
	index := line("/sys/class/net/" + name + "/ifindex")
	for _, pattern := range []string{"/run/systemd/netif/leases/" + index, "/var/lib/NetworkManager/*" + name + "*.lease", "/var/lib/dhcp/*" + name + "*", "/var/lib/dhcpcd/" + name + "*.lease"} {
		if found, _ := filepath.Glob(pattern); len(found) > 0 && !strings.HasSuffix(pattern, "/") {
			return sys.Ptr(true)
		}
	}
	return nil
}
