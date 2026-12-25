//go:build unix

package device

import (
	"cmp"
	"context"
	"math"
	"net/netip"
	"regexp"
	"runtime"
	"slices"
	"strconv"
	"strings"
	"time"

	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// Das Auslesen der Ausgaben ist überall testbar, die Abfragen selbst nur auf dem Mac.

// ask ist die Ausgabe eines Programms von macOS, leer mit einer Lücke, wenn es nicht antwortet.
func ask(ctx context.Context, file string, args ...string) string {
	code, out := sys.Stdout(ctx, 20*time.Second, file, args...)
	if out = strings.TrimSpace(out); code != 0 || out == "" {
		sys.Note(ctx)
		return ""
	}
	return out
}

func sysctl(ctx context.Context, name string) string { return ask(ctx, "/usr/sbin/sysctl", "-n", name) }

var quotedEnd = regexp.MustCompile(`"IOPlatformSerialNumber"\s*=\s*"([^"]*)"`)

func macDetails(ctx context.Context) details {
	model, battery := sysctl(ctx, "hw.model"), ask(ctx, "/usr/bin/pmset", "-g", "batt")
	d := details{Manufacturer: sys.Ptr("Apple"), Model: sys.Str(model), DeviceType: "Workstation", BootTimeUtc: boot(MacBoot(ctx)), OsBuild: sys.Str(ask(ctx, "/usr/bin/sw_vers", "-buildVersion")),
		OsDisplayVersion: sys.Str(ask(ctx, "/usr/bin/sw_vers", "-productVersion")), TimeZone: sys.Ptr(tool.ZoneName()), IsLaptop: macLaptop(model, battery)}
	if m := quotedEnd.FindStringSubmatch(ask(ctx, "/usr/sbin/ioreg", "-rd1", "-c", "IOPlatformExpertDevice")); m != nil {
		d.SerialNumber = clean(m[1])
	}
	if user := ask(ctx, "/usr/bin/stat", "-f%Su", "/dev/console"); user != "root" {
		d.LastUser = sys.Str(user)
	}
	return d
}

// macLaptop: Neue Modelle heißen nur noch „Mac17,2“, dort verrät der eingebaute Akku das MacBook.
func macLaptop(model, battery string) *bool {
	if model == "" && battery == "" {
		return nil
	}
	return sys.Ptr(strings.Contains(strings.ToLower(model), "book") || strings.Contains(battery, "InternalBattery"))
}

var bootSeconds = regexp.MustCompile(`\bsec = (\d{9,11})\b`)

// MacBoot ist die Startzeit des Macs.
func MacBoot(ctx context.Context) time.Time { return parseBoot(sysctl(ctx, "kern.boottime")) }

func parseBoot(text string) time.Time {
	if m := bootSeconds.FindStringSubmatch(text); m != nil {
		n, _ := strconv.ParseInt(m[1], 10, 64)
		return time.Unix(n, 0)
	}
	return time.Time{}
}

func macHardware(ctx context.Context) hardware {
	profile := ask(ctx, "/usr/sbin/system_profiler", "-json", "SPHardwareDataType", "SPDisplaysDataType", "SPMemoryDataType")
	count := func(name string) int { return sys.Val(number(sysctl(ctx, name))) }
	h := hardware{Firmware: &firmware{Cpu: sys.Str(sysctl(ctx, "machdep.cpu.brand_string")), LogicalCores: cmp.Or(count("hw.logicalcpu"), runtime.NumCPU()), PhysicalCores: count("hw.physicalcpu"), Sockets: max(1, count("hw.packages")),
		Architecture: architecture(), BiosVendor: sys.Ptr("Apple")}}
	if ports := ask(ctx, "/usr/sbin/networksetup", "-listallhardwareports"); ports != "" {
		// Ohne Netz gibt es keine Standardroute, das ist keine Lücke.
		_, route := sys.Stdout(ctx, limit, "/sbin/route", "-n", "get", "default")
		_, dns := sys.Stdout(ctx, limit, "/usr/sbin/scutil", "--dns")
		h.Adapters = macCards(sorted(cards()), ports, route, dns)
	}
	if profile != "" {
		h.Firmware.BiosVersion = macFirmware(profile)
		h.Memory, h.Monitors, h.Gpus = sys.List(macMemory(profile)), sys.List(macMonitors(profile)), sys.List(macGpus(profile))
	}
	return h
}

// ---- Netzwerk ----

// Interne Schnittstellen von macOS (AirDrop, Hotspot, Anschlüsse des Chips), die niemand als Netzwerkkarte erwartet.
var internalCard = regexp.MustCompile(`^(awdl|llw|anpi|ap|gif|stf|bridge|XHC)\d`)

var hardwarePort = regexp.MustCompile(`(?m)^Hardware Port: (.+)\r?\nDevice: (\S+)`)

func macCards(list []Card, ports, route, dns string) []Card {
	names := map[string]string{}
	for _, m := range hardwarePort.FindAllStringSubmatch(ports, -1) {
		names[m[2]] = strings.TrimSpace(m[1])
	}
	gateway, device, servers := lineValue(route, "gateway"), lineValue(route, "interface"), macServers(dns)
	for i := range list {
		c := &list[i]
		if port := names[c.Name]; port != "" {
			c.Description = &port
			if lower := strings.ToLower(port); strings.Contains(lower, "wi-fi") || strings.Contains(lower, "airport") {
				c.Type = "wireless"
			}
		}
		if device == "" {
			continue
		}
		if c.Primary = c.Name == device; !c.Primary {
			continue
		}
		// Über ein VPN steht hier statt einer Adresse zum Beispiel „link#22“.
		if _, err := netip.ParseAddr(gateway); err == nil && len(c.Gateways) == 0 {
			c.Gateways = []string{gateway}
		}
		if len(c.Dns) == 0 {
			c.Dns = sys.List(servers)
		}
	}
	slices.SortStableFunc(list, func(a, b Card) int { return first(a.Primary, b.Primary) })
	return list
}

func lineValue(text, key string) string {
	for _, line := range sys.Lines(text) {
		if v, ok := strings.CutPrefix(strings.TrimSpace(line), key+": "); ok {
			return strings.TrimSpace(v)
		}
	}
	return ""
}

// macServers: Einträge mit „domain“ gehören zu mDNS oder einzelnen Suchbereichen, die allgemeinen Server stehen in „resolver #1“.
func macServers(text string) (list []string) {
	inside := false
	for line := range strings.SplitSeq(text, "\n") {
		switch line = strings.TrimSpace(line); {
		case line == "resolver #1":
			inside = true
		case line == "":
			if inside {
				return list
			}
		case inside && strings.HasPrefix(line, "nameserver["):
			if _, ip, ok := strings.Cut(line, " : "); ok && !slices.Contains(list, ip) && len(list) < 6 {
				list = append(list, ip)
			}
		}
	}
	return list
}

// ---- system_profiler -json ----

func profileList(profile, section string) []sys.Node {
	all, _ := sys.Parse(profile)
	return all.Get(section).Items()
}

func textOf(n sys.Node, name string) string { return sys.Val(clean(n.Get(name).Text())) }

func macFirmware(profile string) *string {
	for _, n := range profileList(profile, "SPHardwareDataType") {
		return sys.Str(textOf(n, "boot_rom_version"))
	}
	return nil
}

func macGpus(profile string) (list []graphics) {
	for _, n := range profileList(profile, "SPDisplaysDataType") {
		name := cmp.Or(textOf(n, "sppci_model"), textOf(n, "_name"))
		if name == "" {
			continue
		}
		if cores := textOf(n, "sppci_cores"); cores != "" {
			name += " (" + cores + " Kerne)"
		}
		g := graphics{Name: name}
		if size := bytesOf(textOf(n, "spdisplays_vram")); size > 0 {
			g.MemoryBytes = &size
		}
		list = append(list, g)
	}
	return list
}

var (
	pixels = regexp.MustCompile(`(\d+)\s*x\s*(\d+)`)
	rate   = regexp.MustCompile(`@\s*(\d+(?:\.\d+)?)\s*Hz`)
)

func macMonitors(profile string) (list []monitor) {
	for _, card := range profileList(profile, "SPDisplaysDataType") {
		for _, n := range card.Get("spdisplays_ndrvs").Items() {
			m := monitor{Name: cmp.Or(textOf(n, "_name"), "Bildschirm")}
			if textOf(n, "spdisplays_connection_type") == "spdisplays_internal" {
				m.Name, m.Connection = "Integriertes Display", sys.Ptr("intern")
			}
			if size := pixels.FindStringSubmatch(textOf(n, "_spdisplays_pixels")); size != nil {
				m.Width, m.Height = number(size[1]), number(size[2])
			}
			if hz := rate.FindStringSubmatch(textOf(n, "_spdisplays_resolution")); hz != nil {
				v, _ := strconv.ParseFloat(hz[1], 64)
				m.RefreshHz = sys.Ptr(int(math.RoundToEven(v)))
			}
			list = append(list, m)
		}
	}
	return list
}

// macMemory: bei Apple-Chips ein Eintrag für den ganzen Speicher, bei Intel die Riegel in „_items“.
func macMemory(profile string) (list []module) {
	for _, n := range profileList(profile, "SPMemoryDataType") {
		items := n.Get("_items").Items()
		for _, i := range items {
			if size := bytesOf(textOf(i, "dimm_size")); size > 0 {
				speed, _, _ := strings.Cut(textOf(i, "dimm_speed"), " ")
				list = append(list, module{cmp.Or(textOf(i, "_name"), "Speicher"), size, sys.Str(textOf(i, "dimm_type")), number(speed), sys.Str(textOf(i, "dimm_manufacturer")), sys.Str(textOf(i, "dimm_part_number"))})
			}
		}
		if size := bytesOf(textOf(n, "SPMemoryDataType")); len(items) == 0 && size > 0 {
			list = append(list, module{Slot: "Gemeinsamer Speicher", CapacityBytes: size, Type: sys.Str(textOf(n, "dimm_type")), Manufacturer: sys.Str(textOf(n, "dimm_manufacturer"))})
		}
	}
	return list
}
