//go:build unix

package areas

import (
	"cmp"
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/binary"
	"fmt"
	"io/fs"
	"math"
	"math/bits"
	"net"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

// ---- Angeschlossene Geräte ----

func attached(ctx context.Context) []Row {
	if sys.Mac {
		return parseMacDevices(tool(ctx, "/usr/sbin/system_profiler", "SPUSBDataType", "SPUSBHostDataType", "SPCameraDataType", "SPBluetoothDataType", "-json"))
	}
	const usb = "/sys/bus/usb/devices"
	if !sys.IsDir(usb) {
		return nil
	}
	return usbDevices(usb)
}

func usbDevices(usb string) []Row {
	kinds := map[string]string{"01": "Audio", "03": "Eingabegerät", "06": "Kamera", "0e": "Kamera", "07": "Drucker", "08": "Speicher", "0b": "Kartenleser", "e0": "Bluetooth, Funk", "02": "Netzwerk", "0a": "Netzwerk"}
	list := []Row{}
	for _, dir := range folders(usb) {
		name, vendor, class := filepath.Base(dir), value(dir, "idVendor"), value(dir, "bDeviceClass")
		// „1-2:1.0“ ist ein Teil von „1-2“, Klasse 09 sind Hubs.
		if strings.Contains(name, ":") || vendor == "" || class == "09" {
			continue
		}
		interfaces, kind, drivers := inside(usb, name+":*", true), "", []string{}
		for _, part := range interfaces {
			if c := value(part, "bInterfaceClass"); kind == "" && len(c) == 2 && c != "ff" {
				kind = c
			}
			if link, err := os.Readlink(part + "/driver"); err == nil && !slices.Contains(drivers, filepath.Base(link)) {
				drivers = append(drivers, filepath.Base(link))
			}
		}
		state, tone, ident := "In Ordnung", "ok", vendor+":"+value(dir, "idProduct")
		if len(interfaces) > 0 && len(drivers) == 0 {
			state, tone = "Kein Treiber", "warn"
		}
		list = append(list, row("title", cmp.Or(value(dir, "product"), "USB-Gerät "+ident), "kind", cmp.Or(kinds[cmp.Or(kind, class)], "USB"), "state", state, "tone", tone, "maker", value(dir, "manufacturer"),
			"driver", strings.Join(drivers, ", "), "ident", ident))
	}
	return list
}

// ---- RAM ----

type stick struct {
	slot                     string
	size                     int64
	kind, speed, maker, part string
}

func memory(ctx context.Context) []Row {
	if sys.Mac {
		return parseMacMemory(tool(ctx, "/usr/sbin/system_profiler", "SPMemoryDataType", "-json"))
	}
	dmi := sys.First("/usr/sbin/dmidecode", "/sbin/dmidecode", "/usr/bin/dmidecode")
	if dmi == "" {
		return nil
	}
	return parseDmi(tool(ctx, dmi, "-t", "16,17"))
}

var (
	dmiBlocks = regexp.MustCompile(`\n\s*\n`)
	dmiFacts  = regexp.MustCompile(`(?m)^\s+([^:\n]+): (.+)$`)
)

func parseDmi(text string) []Row {
	size := func(s string) int64 {
		n, unit, _ := strings.Cut(s, " ")
		v, _ := sys.Int(n)
		return v << map[string]int{"TB": 40, "GB": 30, "MB": 20, "kB": 10, "KB": 10}[unit]
	}
	var sticks []stick
	var names []string
	slots, most := 0, int64(0)
	for _, block := range dmiBlocks.Split(text, -1) {
		facts := map[string]string{}
		for _, m := range dmiFacts.FindAllStringSubmatch(block, -1) {
			v := strings.TrimSpace(m[2])
			if key := strings.TrimSpace(m[1]); facts[key] == "" && !slices.Contains([]string{"Unknown", "Not Specified", "None", "NO DIMM"}, v) {
				facts[key] = v
			}
		}
		if strings.Contains(block, "Physical Memory Array\n") {
			n, _ := sys.Int(facts["Number Of Devices"])
			slots, most = slots+int(n), most+size(facts["Maximum Capacity"])
		} else if strings.Contains(block, "Memory Device\n") {
			slot := cmp.Or(facts["Locator"], "Steckplatz "+strconv.Itoa(len(names)+1))
			names = append(names, slot)
			if bytes := size(facts["Size"]); bytes > 0 {
				sticks = append(sticks, stick{slot, bytes, facts["Type"], strings.ReplaceAll(cmp.Or(facts["Configured Memory Speed"], facts["Speed"]), "MT/s", "MHz"), facts["Manufacturer"], facts["Part Number"]})
			}
		}
	}
	return memoryRows(sticks, slots, most, names)
}

// memoryRows: names sind die Namen aller Steckplätze, soweit bekannt.
func memoryRows(sticks []stick, slots int, most int64, names []string) []Row {
	if len(sticks) == 0 && slots == 0 {
		return nil
	}
	// Manche Mainboards melden weniger Plätze, als belegt sind.
	slots = max(slots, len(sticks))
	free, sum := slots-len(sticks), int64(0)
	for _, s := range sticks {
		sum += s.size
		names = slices.DeleteFunc(names, func(n string) bool { return n == s.slot })
	}
	total := row("title", "Insgesamt", "state", "Alle belegt", "size", sum)
	if free > 0 {
		total.put("state", fmt.Sprintf("%d von %d frei", free, slots)).put("tone", "info")
	}
	if most >= sum && most > 0 {
		total.put("max", most)
	}
	list := []Row{total}
	slices.SortStableFunc(sticks, func(a, b stick) int { return cmp.Compare(strings.ToLower(a.slot), strings.ToLower(b.slot)) })
	for _, s := range sticks {
		if s.maker == "Unknown" || s.maker == "Undefined" {
			s.maker = ""
		}
		list = append(list, row("title", s.slot, "state", "Belegt", "tone", "ok", "size", s.size, "kind", s.kind, "speed", s.speed, "maker", s.maker, "part", s.part))
	}
	for i := range free {
		name := "Freier Steckplatz " + strconv.Itoa(i+1)
		if i < len(names) {
			name = names[i]
		}
		list = append(list, row("title", name, "state", "Frei", "tone", "info"))
	}
	return list
}

// ---- Mobilfunk ----

var modemPath = regexp.MustCompile(`/Modem/(\d+)`)

func mobile(ctx context.Context) []Row {
	const mmcli = "/usr/bin/mmcli"
	if !sys.Exists(mmcli) {
		return nil
	}
	list := []Row{}
	for _, m := range modemPath.FindAllStringSubmatch(tool(ctx, mmcli, "-L"), -1) {
		all, err := sys.Parse(tool(ctx, mmcli, "-m", m[1], "-J"))
		if err != nil {
			continue
		}
		modem, sim := all.Get("modem"), sys.Node{}
		if path := modem.Get("generic", "sim").Str(); strings.Contains(path, "/SIM/") {
			card, _ := sys.Parse(tool(ctx, mmcli, "-i", path, "-J"))
			sim = card.Get("sim", "properties")
		}
		list = append(list, modemRow(modem, sim))
	}
	return list
}

func modemRow(modem, sim sys.Node) Row {
	given := func(n sys.Node, path ...string) string {
		if s := n.Get(path...).Str(); s != "--" {
			return s
		}
		return ""
	}
	state, tone := "Keine SIM", ""
	if sim.IsObject() {
		if state, tone = "SIM eingelegt", "ok"; modem.Get("generic", "state").Str() == "connected" {
			state = "Verbunden"
		}
	}
	return row("title", cmp.Or(strings.TrimSpace(given(modem, "generic", "manufacturer")+" "+given(modem, "generic", "model")), "Mobilfunkmodem"), "imei", cmp.Or(given(modem, "3gpp", "imei"), given(modem, "generic", "equipment-identifier")),
		"sim", given(sim, "iccid"), "phone", strings.Join(texts(modem.Get("generic", "own-numbers")), ", "), "provider", cmp.Or(given(modem, "3gpp", "operator-name"), given(sim, "operator-name")),
		"state", state, "tone", tone, "firmware", given(modem, "generic", "revision"))
}

// ---- Zeitabgleich ----

var ntpServer = regexp.MustCompile(`(?m)^\s*(?:server|pool)\s+(\S+)`)

func clock(ctx context.Context) []Row {
	source, kind, note := "", "", ""
	if sys.Mac {
		if kind = "Kein Abgleich eingerichtet"; strings.Contains(tool(ctx, "/usr/sbin/systemsetup", "-getusingnetworktime"), "On") {
			kind = "Fester Zeitserver"
		}
		out := strings.Split(tool(ctx, "/usr/sbin/systemsetup", "-getnetworktimeserver"), ":")
		source = strings.TrimSpace(out[len(out)-1])
	} else {
		source, kind, note = linuxTime(ctx)
	}
	offset, ok := time.Duration(0), false
	if source != "" {
		offset, ok = askTime(ctx, source)
	}
	state, tone := deviation(offset, ok, source)
	return []Row{row("title", cmp.Or(source, "Kein Zeitserver"), "state", state, "tone", tone, "kind", kind, "note", note)}
}

func linuxTime(ctx context.Context) (source, kind, note string) {
	if p := strings.Split(tool(ctx, "/usr/bin/chronyc", "-c", "-n", "tracking"), ","); len(p) > 3 && p[1] != "" {
		return p[1], "chrony", ""
	}
	facts, sync := settings(tool(ctx, "/usr/bin/timedatectl", "show")), settings(tool(ctx, "/usr/bin/timedatectl", "show-timesync"))
	if facts["NTP"] == "no" {
		return "", "Kein Abgleich eingerichtet", ""
	}
	if facts["NTPSynchronized"] == "no" {
		note = "Seit dem Start noch nicht abgeglichen."
	}
	if source = cmp.Or(sync["ServerName"], sync["ServerAddress"]); source != "" {
		return source, "systemd-timesyncd", note
	}
	switch source = sys.Find(ntpServer, sys.File("/etc/ntpsec/ntp.conf")+"\n"+sys.File("/etc/ntp.conf")); {
	case source != "":
		kind = "ntpd"
	case len(facts) == 0:
		kind = "Unbekannt"
	default:
		kind = "systemd-timesyncd"
	}
	return source, kind, note
}

// settings liest Zeilen „Name=Wert“, die erste gilt.
func settings(text string) map[string]string {
	all := map[string]string{}
	for _, line := range sys.Lines(text) {
		if key, v, ok := strings.Cut(line, "="); ok && all[key] == "" {
			all[key] = strings.TrimSpace(v)
		}
	}
	return all
}

func deviation(offset time.Duration, known bool, source string) (text, tone string) {
	if source == "" {
		return "Kein Abgleich", "warn"
	}
	if !known {
		return "Zeitserver antwortet nicht", "warn"
	}
	seconds := math.Abs(offset.Seconds())
	switch {
	case seconds < 1:
		text = fmt.Sprintf("%.0f ms", seconds*1000)
	case seconds < 120:
		text = strings.Replace(fmt.Sprintf("%.1f s", seconds), ".", ",", 1)
	default:
		text = fmt.Sprintf("%.0f min", seconds/60)
	}
	if seconds >= 0.05 {
		if text += " vor"; offset > 0 {
			text = strings.TrimSuffix(text, "vor") + "nach"
		}
	}
	// Ab fünf Minuten scheitert die Anmeldung an der Domäne.
	switch {
	case seconds < 2:
		return text, "ok"
	case seconds < 60:
		return text, "warn"
	}
	return text, "bad"
}

// askTime fragt den eingerichteten Zeitserver einmal selbst (SNTP). Positiv = die Uhr des Geräts geht nach.
func askTime(ctx context.Context, server string) (time.Duration, bool) {
	dialer := net.Dialer{Timeout: 5 * time.Second}
	conn, err := dialer.DialContext(ctx, "udp", net.JoinHostPort(strings.Trim(server, "[]"), "123"))
	if err != nil {
		return 0, false
	}
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(3 * time.Second))
	packet, answer := make([]byte, 48), make([]byte, 48)
	packet[0] = 0x23
	sent := time.Now()
	if _, err := conn.Write(packet); err != nil {
		return 0, false
	}
	n, err := conn.Read(answer)
	if err != nil || n < 48 || answer[0]&7 != 4 {
		return 0, false
	}
	return ntpOffset(answer, sent, time.Now())
}

func ntpOffset(answer []byte, sent, received time.Time) (time.Duration, bool) {
	at := func(i int) time.Time {
		seconds, part := binary.BigEndian.Uint32(answer[i:]), binary.BigEndian.Uint32(answer[i+4:])
		return time.Date(1900, 1, 1, 0, 0, 0, 0, time.UTC).Add(time.Duration(seconds) * time.Second).Add(time.Duration(uint64(part) * uint64(time.Second) >> 32))
	}
	// Stufe 0 heißt: Der Server hat selbst keine Zeit.
	if answer[1] == 0 {
		return 0, false
	}
	return (at(32).Sub(sent) + at(40).Sub(received)) / 2, true
}

// ---- Akku ----

func battery(ctx context.Context) []Row {
	if sys.Mac {
		return parseMacBattery(tool(ctx, "/usr/sbin/system_profiler", "SPPowerDataType", "-json"))
	}
	list := []Row{}
	for _, dir := range folders("/sys/class/power_supply") {
		if value(dir, "type") == "Battery" && value(dir, "scope") != "Device" {
			if r := batteryFolder(func(name string) string { return value(dir, name) }); r != nil {
				list = append(list, r)
			}
		}
	}
	return list
}

// batteryFolder: Der Kernel nennt Mikrowattstunden oder Mikroamperestunden, letztere mal Spannung.
func batteryFolder(read func(string) string) Row {
	number := func(name string) int64 { n, _ := sys.Int(read(name)); return n }
	capacity := func(energy, charge string) int64 {
		if e := number(energy); e > 0 {
			return e / 1000
		}
		return int64(float64(number(charge)) / 1000 * float64(number("voltage_min_design")) / 1e6)
	}
	design, full, health := capacity("energy_full_design", "charge_full_design"), capacity("energy_full", "charge_full"), int64(-1)
	if d := number("charge_full_design"); design == 0 && d > 0 {
		health = percent(number("charge_full"), d)
	}
	kind := read("technology")
	switch strings.ToUpper(kind) {
	case "LION", "LI-I", "LI-ION", "LIO":
		kind = "Lithium-Ionen"
	case "LIP", "LIPO", "LI-P", "LI-POLY":
		kind = "Lithium-Polymer"
	case "NIMH":
		kind = "Nickel-Metallhydrid"
	case "PBAC":
		kind = "Blei"
	}
	return batteryRow(read("model_name"), design, full, number("cycle_count"), read("manufacturer"), kind, read("serial_number"), health)
}

func percent(part, whole int64) int64 {
	return min(100, int64(math.RoundToEven(float64(part)*100/float64(whole))))
}

// batteryRow: health ist die Restkapazität in Prozent, falls das Gerät sie selbst nennt, sonst -1.
func batteryRow(name string, design, full, cycles int64, maker, kind, serial string, health int64) Row {
	if health < 0 && design > 0 && full > 0 {
		health = percent(full, design)
	}
	if health < 0 && cycles <= 0 {
		return nil
	}
	state, tone := "Verbraucht", "bad"
	switch {
	case health < 0:
		state, tone = "Unbekannt", ""
	case health >= 80:
		state, tone = "Gut", "ok"
	case health >= 60:
		state, tone = "Nachgelassen", "warn"
	}
	r := row("title", cmp.Or(name, "Akku"), "state", state, "tone", tone, "maker", maker, "kind", kind, "serial", serial)
	if health >= 0 {
		r.put("health", health)
	}
	for key, v := range map[string]int64{"cycles": cycles, "full": full, "design": design} {
		if v > 0 {
			r.put(key, v)
		}
	}
	return r
}

// ---- SSH-Schlüssel ----

func sshKeys(ctx context.Context) []Row {
	var list []Row
	for _, p := range people() {
		for _, name := range []string{"authorized_keys", "authorized_keys2"} {
			file := filepath.Join(p.home, ".ssh", name)
			for _, line := range sys.Lines(sys.File(file)) {
				if r := sshKey(line, p.name, file); r != nil {
					list = append(list, r)
				}
			}
		}
	}
	// Ohne SSH-Server gibt es den Bereich nicht, außer jemand hat Schlüssel hinterlegt.
	if list == nil && sys.Exists("/etc/ssh/sshd_config") {
		return []Row{}
	}
	return list
}

var sshLine = regexp.MustCompile(`(?:^|\s)((?:sk-)?(?:ssh|ecdsa)-[A-Za-z0-9@.\-]+)\s+(AAAA[A-Za-z0-9+/=]+)(?:\s+(.*))?$`)

func sshKey(line, account, file string) Row {
	line = strings.TrimSpace(line)
	at := sshLine.FindStringSubmatchIndex(line)
	if line == "" || line[0] == '#' || at == nil {
		return nil
	}
	kind, name, limits := line[at[2]:at[3]], "", strings.TrimSpace(line[:at[2]])
	if at[6] >= 0 {
		name = line[at[6]:at[7]]
	}
	blob, err := base64.StdEncoding.DecodeString(line[at[4]:at[5]])
	if err != nil {
		return nil
	}
	size, title := 0, "ECDSA"
	switch {
	case kind == "ssh-rsa":
		size = rsaBits(blob)
		title = "RSA " + strconv.Itoa(size)
	case kind == "ssh-ed25519":
		title = "Ed25519"
	case kind == "ssh-dss":
		title = "DSA"
	case strings.HasPrefix(kind, "sk-"):
		title = "Sicherheitsschlüssel"
	}
	state, tone := "In Ordnung", "ok"
	switch {
	case kind == "ssh-dss":
		state, tone = "Unsicher: DSA", "bad"
	case size > 0 && size < 2048:
		state, tone = fmt.Sprintf("Unsicher: nur %d Bit", size), "bad"
	case account == "root" && limits == "":
		state, tone = "Voller Zugriff als root", "warn"
	}
	sum := sha256.Sum256(blob)
	return row("title", cmp.Or(name, "Ohne Namen"), "account", account, "kind", title, "state", state, "tone", tone, "finger", "SHA256:"+base64.RawStdEncoding.EncodeToString(sum[:]), "limits", limits, "path", file)
}

// rsaBits: Der Schlüssel besteht aus dreimal Länge (4 Byte) und Wert, der dritte ist der Modul.
func rsaBits(blob []byte) int {
	for i := range 3 {
		if len(blob) < 4 {
			return 0
		}
		size := int64(binary.BigEndian.Uint32(blob))
		if blob = blob[4:]; size > int64(len(blob)) {
			return 0
		}
		if i == 2 {
			for size > 0 && blob[0] == 0 {
				blob, size = blob[1:], size-1
			}
			if size == 0 {
				return 0
			}
			return int(size-1)*8 + bits.Len8(blob[0])
		}
		blob = blob[size:]
	}
	return 0
}

// ---- Profile ----

type folderSize struct {
	bytes int64
	at    time.Time
}

// counting zählt Ordner nebenher: Bei vielen Dateien dauert das Minuten. Was bis zum Ende der Wartezeit fehlt, kommt mit dem nächsten Inventar.
var counting struct {
	sync.Mutex
	sizes map[string]folderSize
	done  chan struct{} // nil = zählt gerade nicht
}

// count meldet, ob alle Größen da sind.
func count(ctx context.Context, homes []string, wait time.Duration) bool {
	missing := func() []string {
		return slices.DeleteFunc(slices.Clone(homes), func(h string) bool { return time.Since(counting.sizes[h].at) < 20*time.Hour })
	}
	counting.Lock()
	open := missing()
	if len(open) == 0 {
		counting.Unlock()
		return true
	}
	if counting.done == nil {
		done := make(chan struct{})
		counting.done = done
		go func() {
			defer func() { counting.Lock(); counting.done = nil; counting.Unlock(); close(done) }()
			end := time.Now().Add(3 * time.Hour)
			for _, h := range open {
				size, ok := sizeOf(h, end)
				if !ok {
					return
				}
				counting.Lock()
				if counting.sizes == nil {
					counting.sizes = map[string]folderSize{}
				}
				counting.sizes[h] = folderSize{size, time.Now()}
				counting.Unlock()
			}
		}()
	}
	done := counting.done
	counting.Unlock()
	select {
	case <-done:
	case <-time.After(wait):
	case <-ctx.Done():
	}
	counting.Lock()
	defer counting.Unlock()
	return len(missing()) == 0
}

// sizeOf zählt ohne Verknüpfungen und macht Pausen, damit das Gerät nichts davon merkt. false = die Zeit war um.
func sizeOf(folder string, end time.Time) (sum int64, ok bool) {
	seen := 0
	err := filepath.WalkDir(folder, func(path string, d fs.DirEntry, err error) error {
		if seen++; seen%4000 == 0 {
			if time.Now().After(end) {
				return os.ErrDeadlineExceeded
			}
			time.Sleep(15 * time.Millisecond)
		}
		if err == nil && d.Type().IsRegular() {
			if info, err := d.Info(); err == nil {
				sum += info.Size()
			}
		}
		return nil
	})
	return sum, err == nil
}

func profiles(ctx context.Context) (any, error) {
	all := slices.DeleteFunc(people(), func(p person) bool { return !sys.IsDir(p.home) })
	homes := make([]string, len(all))
	for i, p := range all {
		homes[i] = p.home
	}
	ready := count(ctx, homes, 45*time.Second)
	ids := map[string]int64{}
	for _, line := range sys.Lines(sys.File("/etc/passwd")) {
		if p := strings.Split(line, ":"); len(p) > 2 && !sys.Mac {
			if id, ok := sys.Int(p[2]); ok {
				ids[p[0]] = id
			}
		}
	}
	list := []Row{}
	for _, p := range all {
		var used time.Time
		if sys.Mac {
			if info, err := os.Stat(p.home + "/Library/Preferences"); err == nil {
				used = info.ModTime()
			}
		} else if id, ok := ids[p.name]; ok {
			used = lastLogin("/var/log/lastlog", id)
		}
		list = append(list, profileRow(p, used, time.Now()))
	}
	counting.Lock()
	for i, p := range all {
		if s, ok := counting.sizes[p.home]; ok {
			list[i].put("size", s.bytes)
		}
	}
	counting.Unlock()
	slices.SortStableFunc(list, func(a, b Row) int { return cmp.Compare(b.number("size"), a.number("size")) })
	if !ready {
		return parts.Unfinished{Value: list}, nil
	}
	return list, nil
}

const profileLocked = "Benutzerprofile löscht Bastion nur unter Windows."

func profileRow(p person, used, now time.Time) Row {
	old := !used.IsZero() && now.Sub(used) > 180*24*time.Hour
	state := "Benutzt"
	switch {
	case p.name == "root":
		state = "Systemverwalter"
	case used.IsZero():
		state = "Nie angemeldet"
	case old:
		state = "Lange unbenutzt"
	}
	r := row("title", p.name, "used", used, "state", state, "path", p.home, "id", p.name, "locked", profileLocked)
	if old {
		r.put("tone", "warn")
	}
	return r
}

// lastLogin: je Benutzernummer 292 Byte, vorne die Zeit.
func lastLogin(file string, id int64) time.Time {
	f, err := os.Open(file)
	if err != nil {
		return time.Time{}
	}
	defer f.Close()
	b := make([]byte, 4)
	if _, err := f.ReadAt(b, id*292); err != nil || binary.LittleEndian.Uint32(b) == 0 {
		return time.Time{}
	}
	return time.Unix(int64(binary.LittleEndian.Uint32(b)), 0)
}

func changeProfile(context.Context, string, []byte, string) sys.Result {
	return sys.Fail(profileLocked)
}

// ---- Netzlaufwerke ----

var (
	macMount   = regexp.MustCompile(`^(.+?) on (.+?) \((\w+)`)
	linuxMount = regexp.MustCompile(`^(\S+) (\S+) (\S+)`)
	mountUser  = regexp.MustCompile(`^//[^/@]*@`)
	remoteFs   = []string{"cifs", "smb3", "nfs", "nfs4", "smbfs", "afpfs", "webdav", "davfs", "fuse.sshfs", "fuse.davfs2", "ceph", "glusterfs"}
)

func drives(ctx context.Context) []Row {
	if sys.Mac {
		return parseMounts(tool(ctx, "/sbin/mount"), macMount)
	}
	return parseMounts(sys.File("/proc/mounts"), linuxMount)
}

func parseMounts(text string, line *regexp.Regexp) []Row {
	list := []Row{}
	for _, l := range sys.Lines(text) {
		m := line.FindStringSubmatch(l)
		if m == nil || !slices.Contains(remoteFs, m[3]) {
			continue
		}
		// „//anna@nas/projekte“: Der Name gehört zu den Zugangsdaten.
		plain := func(s string) string { return strings.ReplaceAll(s, `\040`, " ") }
		list = append(list, row("title", plain(m[2]), "path", plain(mountUser.ReplaceAllString(m[1], "//")), "account", "Ganzes Gerät", "state", "Verbunden", "tone", "ok"))
	}
	return list
}

// ---- WLAN ----

const nmcli = "/usr/bin/nmcli"

// nmRows trennt an „:“, nmcli schreibt Doppelpunkte im Text als „\:“.
func nmRows(text string, least int) [][]string {
	var list [][]string
	for _, line := range sys.Lines(text) {
		r, field, escaped := []string{}, strings.Builder{}, false
		for _, c := range line {
			switch {
			case escaped:
				field.WriteRune(c)
				escaped = false
			case c == '\\':
				escaped = true
			case c == ':':
				r = append(r, field.String())
				field.Reset()
			default:
				field.WriteRune(c)
			}
		}
		if r = append(r, field.String()); len(r) >= least {
			list = append(list, r)
		}
	}
	return list
}

func wifi(ctx context.Context) []Row {
	list := []Row{}
	if sys.Mac {
		const setup = "/usr/sbin/networksetup"
		card := sys.Find(macWifi, tool(ctx, setup, "-listallhardwareports"))
		if card == "" {
			return nil
		}
		for i, name := range strings.Split(tool(ctx, setup, "-listpreferredwirelessnetworks", card), "\n") {
			if name = strings.TrimSpace(name); i > 0 && name != "" {
				list = append(list, row("title", name, "state", "Unbekannt", "adapter", "Wi-Fi ("+card+")"))
			}
		}
		return list
	}
	if !sys.Exists(nmcli) {
		return nil
	}
	for _, r := range nmRows(tool(ctx, nmcli, "-t", "-f", "NAME,TYPE,AUTOCONNECT,DEVICE,UUID", "connection", "show"), 5) {
		if r[1] != "802-11-wireless" {
			continue
		}
		// Ohne „--show-secrets“ gibt nmcli keine Schlüssel aus.
		state, tone := encryption(cmp.Or(strings.TrimSpace(tool(ctx, nmcli, "-g", "802-11-wireless-security.key-mgmt", "connection", "show", "uuid", r[4])), "open"))
		auto := "Nein"
		if r[2] == "yes" {
			auto = "Ja"
		}
		list = append(list, row("title", r[0], "state", state, "tone", tone, "auto", auto, "adapter", r[3]))
	}
	return list
}

var macWifi = regexp.MustCompile(`Hardware Port: (?:Wi-Fi|AirPort)\s*\nDevice: (\S+)`)

func encryption(kind string) (text, tone string) {
	switch strings.ToLower(kind) {
	case "none":
		return "WEP, unsicher", "bad"
	case "open":
		return "Offen", "bad"
	case "owe":
		return "Offen, verschlüsselt (OWE)", "warn"
	case "wpa-psk":
		return "WPA2", "ok"
	case "sae":
		return "WPA3", "ok"
	case "wpa-eap":
		return "WPA2 oder WPA3 Enterprise", "ok"
	case "wpa-eap-suite-b-192":
		return "WPA3 Enterprise", "ok"
	case "":
		return "Unbekannt", ""
	}
	return kind, ""
}

// ---- VPN ----

var (
	nmHost    = regexp.MustCompile(`(?:remote|gateway|address)\s*=\s*([^,\s]+)`)
	nmService = regexp.MustCompile(`NetworkManager\\?\.(\w+)`)
	wgHost    = regexp.MustCompile(`(?m)^\s*Endpoint\s*=\s*(\S+)`)
	ovpnHost  = regexp.MustCompile(`(?m)^\s*remote\s+(\S+)`)
)

const allUsers = "Alle Benutzer"

func vpn(ctx context.Context) []Row {
	if sys.Mac {
		return parseScutil(tool(ctx, "/usr/sbin/scutil", "--nc", "list"))
	}
	list := []Row{}
	for _, r := range nmRows(tool(ctx, nmcli, "-t", "-f", "NAME,TYPE,UUID", "connection", "show"), 3) {
		if r[1] != "vpn" && r[1] != "wireguard" {
			continue
		}
		kind, host := "WireGuard", ""
		if r[1] == "vpn" {
			data := tool(ctx, nmcli, "-g", "vpn.service-type,vpn.data", "connection", "show", "uuid", r[2])
			host = sys.Find(nmHost, data)
			switch kind = sys.Find(nmService, data); kind {
			case "openvpn":
				kind = "OpenVPN"
			case "strongswan":
				kind = "IPsec"
			case "":
				kind = "VPN"
			}
		}
		list = append(list, row("title", r[0], "host", host, "kind", kind, "account", allUsers))
	}
	// Aus den Dateien nur die Adresse der Gegenstelle, nie den Schlüssel.
	for _, f := range []struct {
		folder, kind string
		host         *regexp.Regexp
	}{{"/etc/wireguard", "WireGuard", wgHost}, {"/etc/openvpn", "OpenVPN", ovpnHost}, {"/etc/openvpn/client", "OpenVPN", ovpnHost}} {
		for _, file := range inside(f.folder, "*.conf", false) {
			list = append(list, row("title", strings.TrimSuffix(filepath.Base(file), ".conf"), "host", sys.Find(f.host, sys.File(file)), "kind", f.kind, "account", allUsers))
		}
	}
	return list
}
