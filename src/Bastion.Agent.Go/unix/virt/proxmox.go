//go:build unix

package virt

import (
	"cmp"
	"context"
	"fmt"
	"maps"
	"math"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode"

	"bastion-agent/unix/sys"
)

const (
	pvesh     = "/usr/bin/pvesh"
	noProxmox = "Dieses Gerät ist kein Proxmox-VE-Host."
)

var (
	guestId     = regexp.MustCompile(`^(qemu|lxc)/(\d{1,9})$`)
	nodeName    = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9.\-]{0,62}$`)
	snapName    = regexp.MustCompile(`^[A-Za-z][A-Za-z0-9_\-]{1,39}$`) // so erlaubt es Proxmox
	diskKey     = regexp.MustCompile(`^(ide|sata|scsi|virtio|efidisk|tpmstate|unused|rootfs|mp)\d*$`)
	netKey      = regexp.MustCompile(`^net\d+$`)
	pciKey      = regexp.MustCompile(`^hostpci\d+$`)
	pciAddress  = regexp.MustCompile(`^(?:[0-9a-f]{4}:)?[0-9a-f]{2}:[0-9a-f]{2}(?:\.[0-7])?$`)
	mappingName = regexp.MustCompile(`^[A-Za-z][A-Za-z0-9_-]+$`)
	storageName = regexp.MustCompile(`^[A-Za-z][A-Za-z0-9_.\-]{0,99}$`)
	pveVersion  = regexp.MustCompile(`^\d+(\.\d+){1,3}$`)
)

func IsProxmox() bool { return sys.Linux && sys.IsFile(pvesh) && sys.IsDir("/etc/pve") }

// ProxmoxVersion steht in „pve-manager/8.4.1/… (running kernel: …)“.
func ProxmoxVersion(ctx context.Context) string {
	if !IsProxmox() {
		return ""
	}
	return parseVersion(sys.Read(ctx, 15*time.Second, "/usr/bin/pveversion"))
}

func parseVersion(output string) string {
	parts := strings.Split(output, "/")
	if len(parts) < 2 || parts[0] != "pve-manager" {
		return ""
	}
	if number, _, _ := strings.Cut(parts[1], "-"); !pveVersion.MatchString(number) {
		return ""
	}
	return parts[1]
}

func pve(ctx context.Context, timeout time.Duration, args ...string) (string, string) {
	code, output, problem := sys.Command{File: pvesh, Args: args, Timeout: timeout}.Split(ctx)
	switch {
	case code == 0:
		return output, ""
	case problem == sys.Timeout:
		return "", "pvesh hat nicht rechtzeitig geantwortet."
	}
	return "", cmp.Or(strings.TrimSpace(problem), "pvesh meldet einen Fehler.")
}

const pveLimit = 38 * time.Second

func pveGet(ctx context.Context, timeout time.Duration, path string, more ...string) (sys.Node, string) {
	output, problem := pve(ctx, timeout, append(append([]string{"get", path}, more...), "--output-format", "json")...)
	if problem != "" {
		return sys.Node{}, problem
	}
	n, err := sys.Parse(output)
	if err != nil {
		return n, "pvesh antwortet nicht verständlich: " + err.Error()
	}
	return n, ""
}

// Guest ist PveGuestDto.
type Guest struct {
	Id        string  `json:"id"`
	VmId      int64   `json:"vmId"`
	Type      string  `json:"type"`
	Name      string  `json:"name"`
	Node      string  `json:"node"`
	Status    string  `json:"status"`
	Cpu       float64 `json:"cpu"`
	Cpus      int64   `json:"cpus"`
	Mem       int64   `json:"mem"`
	MaxMem    int64   `json:"maxMem"`
	MaxDisk   int64   `json:"maxDisk"`
	Uptime    int64   `json:"uptime"`
	Template  bool    `json:"template"`
	Lock      *string `json:"lock"`
	Tags      *string `json:"tags"`
	Snapshots *int    `json:"snapshots"`
}

func percent(n sys.Node) float64 { return math.Round(sys.Val(n.Real())*1000) / 10 }

func parseGuests(all sys.Node) []Guest {
	list := []Guest{}
	for _, r := range all.Items() {
		kind, num := r.Get("type").Str(), func(key string) int64 { return sys.Val(r.Get(key).Int()) }
		if kind != "qemu" && kind != "lxc" || r.Get("node").Str() == "" {
			continue
		}
		id := num("vmid")
		list = append(list, Guest{Id: fmt.Sprintf("%s/%d", kind, id), VmId: id, Type: kind, Name: cmp.Or(r.Get("name").Str(), fmt.Sprintf("%s %d", kind, id)), Node: r.Get("node").Str(),
			Status: cmp.Or(r.Get("status").Str(), "unknown"), Cpu: percent(r.Get("cpu")), Cpus: num("maxcpu"), Mem: num("mem"), MaxMem: num("maxmem"), MaxDisk: num("maxdisk"), Uptime: num("uptime"),
			Template: num("template") == 1, Lock: sys.Str(r.Get("lock").Str()), Tags: sys.Str(r.Get("tags").Str())})
	}
	slices.SortStableFunc(list, func(a, b Guest) int { return cmp.Compare(a.VmId, b.VmId) })
	return list
}

func Guests(ctx context.Context) ([]Guest, string) {
	n, problem := pveGet(ctx, pveLimit, "/cluster/resources", "--type", "vm")
	return parseGuests(n), problem
}

func listGuests(ctx context.Context, _ sys.Request) sys.Result {
	if !sys.IsFile(pvesh) {
		return sys.Fail(noProxmox)
	}
	list, problem := Guests(ctx)
	if problem != "" {
		return sys.Fail(problem)
	}
	result := sys.Data(fmt.Sprintf("%d Gäste", len(list)), withSnapshots(list, config))
	if len(*result.Output) > maxOutput {
		return sys.Fail(fmt.Sprintf("Zu viele Gäste (%d) für eine Antwort.", len(list)))
	}
	return result
}

func checkGuest(args sys.Args) string {
	if !guestId.MatchString(args["id"]) {
		return "Ungültiger Gast."
	}
	if !nodeName.MatchString(args["node"]) {
		return "Ungültiger Knoten."
	}
	return ""
}

func guestPath(args sys.Args) string { return "/nodes/" + args["node"] + "/" + args["id"] }

// Snapshot ist PveSnapshotDto.
type Snapshot struct {
	Name        string     `json:"name"`
	Description *string    `json:"description"`
	Time        *time.Time `json:"time"`
	Parent      *string    `json:"parent"`
	VmState     bool       `json:"vmState"`
	Current     bool       `json:"current"` // Der Gast läuft auf diesem Snapshot weiter.
}

func parseSnapshots(all sys.Node) []Snapshot {
	list := []Snapshot{}
	// „current“ ist kein Snapshot, sondern der laufende Stand. Sein Vorgänger sagt, wo man gerade ist.
	here := ""
	for _, s := range all.Items() {
		if s.Get("name").Str() == "current" {
			here = s.Get("parent").Str()
		}
	}
	for _, s := range all.Items() {
		name := s.Get("name").Str()
		if name == "" || name == "current" {
			continue
		}
		one := Snapshot{Name: name, Description: sys.Str(strings.TrimSpace(s.Get("description").Str())), Parent: sys.Str(s.Get("parent").Str()), VmState: s.Get("vmstate").Text() == "1", Current: name == here}
		if at := sys.Val(s.Get("snaptime").Int()); at > 0 {
			one.Time = sys.Ptr(time.Unix(at, 0).UTC())
		}
		list = append(list, one)
	}
	slices.SortStableFunc(list, func(a, b Snapshot) int { return sys.Val(b.Time).Compare(sys.Val(a.Time)) })
	return list
}

func guestSnapshots(ctx context.Context, r sys.Request) sys.Result {
	if problem := checkGuest(r.Args); problem != "" {
		return sys.Fail(problem)
	}
	if !sys.IsFile(pvesh) {
		return sys.Fail(noProxmox)
	}
	n, problem := pveGet(ctx, pveLimit, guestPath(r.Args)+"/snapshot")
	if problem != "" {
		return sys.Fail(problem)
	}
	return sys.Data("Snapshots", parseSnapshots(n))
}

var guestOps = map[string]string{"start": "Gast wird gestartet.", "shutdown": "Gast wird heruntergefahren.", "stop": "Gast wird ausgeschaltet.", "reboot": "Gast wird neu gestartet.", "suspend": "Gast wird angehalten.", "resume": "Gast wird fortgesetzt."}

// buildGuestAction prüft die Werte und baut den Aufruf für pvesh.
func buildGuestAction(args sys.Args, now time.Time) (call []string, done, problem string) {
	if problem = checkGuest(args); problem != "" {
		return nil, "", problem
	}
	base, name, op := guestPath(args), strings.TrimSpace(args["name"]), args["op"]
	switch op {
	case "snapshot":
		if name == "" {
			name = "bastion_" + now.Format("20060102_1504")
		}
		if !snapName.MatchString(name) {
			return nil, "", "Ungültiger Name. Erlaubt sind Buchstaben, Ziffern, _ und -, am Anfang ein Buchstabe (2 bis 40 Zeichen)."
		}
		description := strings.TrimSpace(args["description"])
		if len([]rune(description)) > 200 || strings.ContainsFunc(description, unicode.IsControl) {
			return nil, "", "Ungültige Beschreibung."
		}
		call = []string{"create", base + "/snapshot", "--snapname", name}
		if description != "" {
			call = append(call, "--description", description)
		}
		return call, "Snapshot „" + name + "“ wird angelegt.", ""
	case "rollback", "delsnapshot":
		if !snapName.MatchString(name) {
			return nil, "", "Ungültiger Snapshot."
		}
		if op == "rollback" {
			return []string{"create", base + "/snapshot/" + name + "/rollback"}, "Auf Snapshot „" + name + "“ zurückgesetzt.", ""
		}
		return []string{"delete", base + "/snapshot/" + name}, "Snapshot „" + name + "“ wird gelöscht.", ""
	}
	if guestOps[op] == "" {
		return nil, "", "Unbekannte Aktion."
	}
	return []string{"create", base + "/status/" + op}, guestOps[op], ""
}

func guestAction(ctx context.Context, r sys.Request) sys.Result {
	args, done, problem := buildGuestAction(r.Args, time.Now())
	if problem != "" {
		return sys.Fail(problem)
	}
	if !sys.IsFile(pvesh) {
		return sys.Fail(noProxmox)
	}
	if _, problem = pve(ctx, pveLimit, args...); problem != "" {
		return sys.Fail(problem)
	}
	return sys.Ok(done)
}

// ---------- Einzelheiten ----------
// Aus der Konfiguration gehen nur die benannten Felder an den Server, also weder Beschreibung noch Cloud-init-Zugangsdaten.

type (
	// GuestDetail ist PveDetailDto.
	GuestDetail struct {
		Status       string     `json:"status"`
		Os           *string    `json:"os"`
		HostName     *string    `json:"hostName"`
		Uptime       int64      `json:"uptime"`
		AutoStart    bool       `json:"autoStart"`
		GuestAgent   *string    `json:"guestAgent"`
		Machine      *string    `json:"machine"`
		Bios         *string    `json:"bios"`
		Unprivileged *bool      `json:"unprivileged"`
		Cpus         int64      `json:"cpus"`
		CpuLayout    *string    `json:"cpuLayout"`
		CpuType      *string    `json:"cpuType"`
		Cpu          float64    `json:"cpu"`
		Mem          int64      `json:"mem"`
		MaxMem       int64      `json:"maxMem"`
		MemoryMin    *int64     `json:"memoryMin"`
		Swap         *int64     `json:"swap"`
		Network      []guestNet `json:"network"`
		Disks        []disk     `json:"disks"`
		Uuid         *string    `json:"uuid"`
		Passed       []passed   `json:"passthrough"`
	}
	// passed ist ein Gerät des Hosts, das der Gast für sich allein hat (PvePassthroughDto).
	passed struct {
		Slot    string  `json:"slot"`
		Address string  `json:"address"`
		Name    *string `json:"name"`
		// Kind ist die Geräteklasse von PCI: network, display, storage, usb, audio oder nichts davon.
		Kind *string `json:"kind"`
	}
	guestNet struct {
		Name      string   `json:"name"`
		Switch    *string  `json:"switch"`
		Addresses []string `json:"addresses"`
		Mac       *string  `json:"mac"`
		Vlan      *int64   `json:"vlan"`
	}
	disk struct {
		Path       string  `json:"path"`
		Controller string  `json:"controller"`
		Type       *string `json:"type"`
		Format     *string `json:"format"`
		Size       int64   `json:"size"`
		Used       int64   `json:"used"`
	}
)

func guestDetail(ctx context.Context, r sys.Request) sys.Result {
	if problem := checkGuest(r.Args); problem != "" {
		return sys.Fail(problem)
	}
	if !sys.IsFile(pvesh) {
		return sys.Fail(noProxmox)
	}
	id, path := r.Args["id"], guestPath(r.Args)
	var config, status sys.Node
	var problems [2]string
	var all sync.WaitGroup
	all.Go(func() { config, problems[0] = pveGet(ctx, pveLimit, path+"/config") })
	all.Go(func() { status, problems[1] = pveGet(ctx, pveLimit, path+"/status/current") })
	all.Wait()
	if problem := cmp.Or(problems[0], problems[1]); problem != "" {
		return sys.Fail(problem)
	}
	d := parseGuest(id, config, status)
	// Was der Gast selbst sagt und was die Speicher belegen, ist eine Zugabe: Fehlt es, steht der Rest trotzdem da.
	kind, number, _ := strings.Cut(id, "/")
	vm := kind == "qemu"
	try := func(to *sys.Node, path string, more ...string) {
		all.Go(func() { *to, _ = pveGet(ctx, 15*time.Second, path, more...) })
	}
	var os, host, net, guests, cards sys.Node
	mappings := map[string]*sys.Node{}
	if vm {
		for _, value := range passedValues(config) {
			if name := option(value, "mapping"); mappingName.MatchString(name) && mappings[name] == nil && len(mappings) < 8 {
				mappings[name] = &sys.Node{}
				try(mappings[name], "/cluster/mapping/pci/"+name)
			}
		}
		if len(passedValues(config)) > 0 {
			try(&cards, "/nodes/"+r.Args["node"]+"/hardware/pci")
		}
	}
	if d.Status == "running" {
		// Die Auslastung ist ein Vergleich mit der vorigen Messung. Ein einzelner Aufruf von pvesh hat keine und nennt immer 0, der Verbund kennt sie.
		try(&guests, "/cluster/resources", "--type", "vm")
		if !vm {
			try(&net, path+"/interfaces")
		} else if sys.Val(d.GuestAgent) == "on" {
			try(&os, path+"/agent/get-osinfo")
			try(&host, path+"/agent/get-host-name")
			try(&net, path+"/agent/network-get-interfaces")
		}
	}
	var storages []string
	for _, x := range d.Disks {
		if s, _, _ := strings.Cut(x.Path, ":"); storageName.MatchString(s) && !slices.Contains(storages, s) && len(storages) < 4 {
			storages = append(storages, s)
		}
	}
	volumes := make([]sys.Node, len(storages))
	for i, s := range storages {
		try(&volumes[i], "/nodes/"+r.Args["node"]+"/storage/"+s+"/content", "--vmid", number)
	}
	all.Wait()
	d.addGuest(vm, os, host, net)
	for _, g := range parseGuests(guests) {
		if g.Id == id && g.Cpu > 0 {
			d.Cpu = g.Cpu
		}
	}
	d.Passed = parsePassed(config, r.Args["node"], mappings, cards)
	for _, v := range volumes {
		d.addUsage(v)
	}
	return sys.Data(cmp.Or(sys.Val(d.HostName), id), d)
}

// option liest einen Wert aus „virtio=…,bridge=vmbr0,tag=20“.
// passedValues sind die Einträge hostpci0, hostpci1 … nach Anschluss.
func passedValues(config sys.Node) map[string]string {
	found := map[string]string{}
	for _, key := range config.Keys() {
		if value := config.Get(key).Str(); pciKey.MatchString(key) && value != "" {
			found[key] = value
		}
	}
	return found
}

// parsePassed liest „0000:01:00.0;0000:01:00.1,pcie=1“, „01:00“ (alle Funktionen der Karte) und „mapping=name“. Fehlt die Liste der Karten, bleibt die Adresse.
func parsePassed(config sys.Node, node string, mappings map[string]*sys.Node, cards sys.Node) []passed {
	list := []passed{}
	values := passedValues(config)
	for _, slot := range slices.SortedFunc(maps.Keys(values), func(a, b string) int { return cmp.Or(cmp.Compare(len(a), len(b)), cmp.Compare(a, b)) }) {
		first, _, _ := strings.Cut(values[slot], ",")
		addresses := cmp.Or(option(values[slot], "host"), first)
		if name := option(values[slot], "mapping"); name != "" {
			addresses = ""
			if m := mappings[name]; m != nil {
				for _, entry := range m.Get("map").Items() {
					if option(entry.Text(), "node") == node {
						addresses = option(entry.Text(), "path")
						break
					}
				}
			}
			if addresses == "" {
				list = append(list, passed{Slot: slot, Address: name})
				continue
			}
		}
		for _, address := range strings.Split(strings.ToLower(addresses), ";") {
			if address = strings.TrimSpace(address); !pciAddress.MatchString(address) || len(list) >= 64 {
				continue
			}
			if strings.Count(address, ":") == 1 {
				address = "0000:" + address
			}
			known := false
			for _, card := range cards.Items() {
				if id := strings.ToLower(card.Get("id").Text()); id == address || strings.HasPrefix(id, address+".") {
					known = true
					list = append(list, passed{slot, id, sys.Str(cardName(card)), sys.Str(cardKind(card.Get("class").Text()))})
				}
			}
			if !known {
				list = append(list, passed{Slot: slot, Address: address})
			}
		}
	}
	return list
}

// cardName macht aus „Intel Corporation“ und „Ethernet Controller I226-V“ einen Namen.
func cardName(card sys.Node) string {
	vendor := card.Get("vendor_name").Text()
	for _, tail := range []string{" Corporation", " Co., Ltd.", ", Inc.", " Inc.", " Limited"} {
		vendor = strings.TrimSuffix(vendor, tail)
	}
	return strings.TrimSpace(sys.Clean(vendor + " " + card.Get("device_name").Text()))
}

func cardKind(class string) string {
	class = strings.TrimPrefix(strings.ToLower(class), "0x")
	switch {
	case strings.HasPrefix(class, "02"):
		return "network"
	case strings.HasPrefix(class, "03"):
		return "display"
	case strings.HasPrefix(class, "01"):
		return "storage"
	case strings.HasPrefix(class, "0c03"):
		return "usb"
	case strings.HasPrefix(class, "04"):
		return "audio"
	}
	return ""
}

func option(text, key string) string {
	for _, part := range strings.Split(text, ",") {
		if k, v, ok := strings.Cut(part, "="); ok && k == key {
			return v
		}
	}
	return ""
}

func parseGuest(id string, config, status sys.Node) *GuestDetail {
	vm := strings.HasPrefix(id, "qemu/")
	text := func(key string) string { return config.Get(key).Text() }
	num := func(n sys.Node, key string) int64 { return sys.Val(n.Get(key).Int()) }
	d := &GuestDetail{Status: cmp.Or(status.Get("status").Text(), "unknown"), Os: osName(text("ostype"), vm), Uptime: num(status, "uptime"), AutoStart: text("onboot") == "1", Cpu: percent(status.Get("cpu")),
		Mem: num(status, "mem"), MaxMem: num(status, "maxmem"), Network: []guestNet{}, Disks: []disk{}, Passed: []passed{}}
	if status.Get("qmpstatus").Text() == "paused" {
		d.Status = "paused"
	}
	// memory: seit PVE 8.1 auch „current=4096“. Angabe in MiB.
	memory := text("memory")
	if strings.Contains(memory, "=") {
		memory = option(memory, "current")
	}
	if mib, err := strconv.ParseInt(memory, 10, 64); err == nil {
		d.MaxMem = mib << 20
	} else if vm && text("memory") == "" {
		d.MaxMem = 512 << 20
	}
	mebibytes := func(key string) *int64 {
		if n := config.Get(key).Int(); n != nil {
			return sys.Ptr(*n << 20)
		}
		return nil
	}
	cores := num(config, "cores")
	if vm {
		agent := text("agent")
		first, _, _ := strings.Cut(agent, ",")
		d.GuestAgent = sys.Ptr("off")
		if first == "1" || option(agent, "enabled") == "1" {
			d.GuestAgent = sys.Ptr("on")
		}
		d.Machine, d.Bios = sys.Ptr(cmp.Or(text("machine"), "i440fx")), sys.Ptr("SeaBIOS")
		if text("bios") == "ovmf" {
			d.Bios = sys.Ptr("UEFI")
		}
		sockets, name := cmp.Or(num(config, "sockets"), 1), "Kerne"
		if cores = cmp.Or(cores, 1); cores == 1 {
			name = "Kern"
		}
		d.Cpus, d.CpuLayout = cmp.Or(num(config, "vcpus"), sockets*cores), sys.Ptr(fmt.Sprintf("%d Sockel, %d %s", sockets, cores, name))
		cpu, _, _ := strings.Cut(text("cpu"), ",")
		d.CpuType, d.MemoryMin, d.Uuid = sys.Str(cpu), mebibytes("balloon"), sys.Str(option(text("smbios1"), "uuid"))
	} else {
		d.HostName, d.Unprivileged, d.Cpus, d.Swap = sys.Str(text("hostname")), sys.Ptr(text("unprivileged") == "1"), cmp.Or(cores, num(status, "cpus")), mebibytes("swap")
	}
	for _, key := range config.Keys() {
		value := config.Get(key).Str()
		if value == "" {
			continue
		}
		if netKey.MatchString(key) {
			d.Network = append(d.Network, parseNet(key, value, vm))
		} else if diskKey.MatchString(key) {
			if x := parseDisk(key, value); x != nil {
				// Ein Container belegt sein Wurzelverzeichnis, das nennt der Zustand direkt.
				if key == "rootfs" {
					x.Used = max(num(status, "disk"), 0)
				}
				d.Disks = append(d.Disks, *x)
			}
		}
	}
	return d
}

// parseNet liest „virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=20“ oder „name=eth0,bridge=vmbr0,hwaddr=…,ip=dhcp“.
func parseNet(key, text string, vm bool) guestNet {
	n := guestNet{Name: cmp.Or(option(text, "name"), key), Switch: sys.Str(option(text, "bridge")), Addresses: []string{}}
	mac := option(text, "hwaddr")
	if vm {
		first, _, _ := strings.Cut(text, ",")
		var model string
		model, mac, _ = strings.Cut(first, "=")
		n.Name = key + " (" + model + ")"
	} else {
		for _, a := range []string{option(text, "ip"), option(text, "ip6")} {
			if a != "" && a != "dhcp" && a != "auto" && a != "manual" {
				n.Addresses = append(n.Addresses, a)
			}
		}
	}
	n.Mac = sys.Str(strings.ToUpper(mac))
	if tag, err := strconv.ParseInt(option(text, "tag"), 10, 32); err == nil {
		n.Vlan = &tag
	}
	return n
}

func parseDisk(key, text string) *disk {
	path, _, _ := strings.Cut(text, ",")
	path = strings.TrimPrefix(strings.TrimPrefix(path, "file="), "volume=")
	if path == "none" {
		return nil
	}
	d := &disk{Path: path, Controller: key, Format: sys.Str(option(text, "format")), Size: size(option(text, "size"))}
	if mount := option(text, "mp"); mount != "" {
		d.Controller += " → " + mount
	}
	switch {
	case option(text, "media") == "cdrom":
		d.Type = sys.Ptr("CD/DVD")
	case strings.HasPrefix(key, "efidisk"):
		d.Type = sys.Ptr("EFI")
	case strings.HasPrefix(key, "tpmstate"):
		d.Type = sys.Ptr("TPM")
	case strings.HasPrefix(key, "unused"):
		d.Type = sys.Ptr("nicht eingebunden")
	}
	return d
}

func size(text string) int64 {
	if text == "" {
		return 0
	}
	factor := 1.0
	if i := strings.IndexByte("KMGT", byte(unicode.ToUpper(rune(text[len(text)-1])))); i >= 0 {
		factor, text = float64(int64(1)<<(10*(i+1))), text[:len(text)-1]
	}
	n, err := strconv.ParseFloat(text, 64)
	if err != nil {
		return 0
	}
	return int64(n * factor)
}

var osNames = map[string]string{"l26": "Linux", "l24": "Linux 2.4", "win11": "Windows 11 / Server 2022 oder neuer", "win10": "Windows 10 / Server 2016 oder 2019", "win8": "Windows 8 / Server 2012",
	"win7": "Windows 7 / Server 2008 R2", "solaris": "Solaris", "other": "Anderes", "unmanaged": "Anderes"}

func osName(kind string, vm bool) *string {
	if name := osNames[kind]; name != "" {
		return &name
	}
	if kind != "" && !vm {
		kind = strings.ToUpper(kind[:1]) + kind[1:]
	}
	return sys.Str(kind)
}

// Antworten des Gast-Agents stecken in „result“.
func result(n sys.Node) sys.Node {
	if n.Has("result") {
		return n.Get("result")
	}
	return n
}

// addGuest ergänzt, was der Gast meldet. Antwortet sein Agent nicht, steht das dabei.
func (d *GuestDetail) addGuest(vm bool, os, host, net sys.Node) {
	os, host, net = result(os), result(host), result(net)
	if vm && d.Status == "running" && sys.Val(d.GuestAgent) == "on" {
		if !os.IsObject() && !host.IsObject() && !net.IsList() {
			d.GuestAgent = sys.Ptr("silent")
			return
		}
		if name := os.Get("pretty-name").Text(); name != "" {
			d.Os = &name
		}
		if name := host.Get("host-name").Text(); name != "" {
			d.HostName = &name
		}
	}
	byMac := map[string][]string{}
	for _, i := range net.Items() {
		mac := strings.ToUpper(cmp.Or(i.Get("hardware-address").Text(), i.Get("hwaddr").Text()))
		found := []string{i.Get("inet").Text(), i.Get("inet6").Text()}
		if list := i.Get("ip-addresses"); list.IsList() {
			found = nil
			for _, a := range list.Items() {
				found = append(found, a.Get("ip-address").Text())
			}
		}
		for _, a := range found {
			if a, _, _ = strings.Cut(a, "/"); a != "" && !slices.Contains(byMac[mac], a) && len(byMac[mac]) < 12 {
				byMac[mac] = append(byMac[mac], a)
			}
		}
	}
	for i := range d.Network {
		if ips := byMac[sys.Val(d.Network[i].Mac)]; d.Network[i].Mac != nil && len(ips) > 0 {
			d.Network[i].Addresses = ips
		}
	}
}

// addUsage trägt belegten Platz und Format aus der Liste des Speichers ein. Nicht jeder Speicher kennt den belegten Platz.
func (d *GuestDetail) addUsage(content sys.Node) {
	for _, v := range result(content).Items() {
		for i := range d.Disks {
			if x := &d.Disks[i]; x.Path == v.Get("volid").Text() {
				if x.Format == nil {
					x.Format = sys.Str(v.Get("format").Text())
				}
				if x.Size == 0 {
					x.Size = sys.Val(v.Get("size").Int())
				}
				if x.Used == 0 {
					x.Used = sys.Val(v.Get("used").Int())
				}
			}
		}
	}
}
