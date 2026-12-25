//go:build unix

package virt

import (
	"strings"
	"testing"
	"time"

	"bastion-agent/unix/sys"
)

func eq(t *testing.T, got, want any) {
	t.Helper()
	if a, b := sys.JSON(got), sys.JSON(want); a != b {
		t.Errorf("\nerhalten: %s\nerwartet: %s", a, b)
	}
}

func node(t *testing.T, text string) sys.Node {
	t.Helper()
	n, err := sys.Parse(text)
	if err != nil {
		t.Fatal(err)
	}
	return n
}

func TestContainerListe(t *testing.T) {
	c := container(node(t, `{"Id":"0123456789abcdef0123","Names":["/web"],"Image":"nginx","State":"running","Status":"Up 2 hours (healthy)","Created":1766300000,"Labels":{"com.docker.compose.project":"muster"},
		"Ports":[{"IP":"0.0.0.0","PrivatePort":80,"PublicPort":8080,"Type":"tcp"},{"IP":"::","PrivatePort":80,"PublicPort":8080,"Type":"tcp"},{"IP":"127.0.0.1","PrivatePort":53,"PublicPort":5353,"Type":"udp"},{"PrivatePort":9000,"Type":"tcp"}]}`))
	eq(t, []any{c.Id, c.Name, c.Ports, c.Health, c.Project}, []any{"0123456789ab", "web", []string{"8080→80/tcp", "127.0.0.1:5353→53/udp"}, "healthy", "muster"})
	eq(t, []*string{healthOf("Up 2 hours"), healthOf("Up 1s (health: starting)"), healthOf("Up (unhealthy)")}, []any{nil, "starting", "unhealthy"})
	cpu, memory, limit := usage(node(t, `{"cpu_stats":{"cpu_usage":{"total_usage":300},"system_cpu_usage":2000,"online_cpus":4},"precpu_stats":{"cpu_usage":{"total_usage":100},"system_cpu_usage":1000},"memory_stats":{"usage":1000,"limit":5000,"stats":{"inactive_file":300}}}`))
	eq(t, []any{cpu, memory, limit}, []any{80, 700, 5000})
	cpu, memory, _ = usage(node(t, `{}`))
	eq(t, []any{cpu, memory}, []any{nil, nil})
}

func TestContainerProtokoll(t *testing.T) {
	frame := func(stream byte, text string) string {
		return string([]byte{stream, 0, 0, 0, 0, 0, 0, byte(len(text))}) + text
	}
	eq(t, []string{demux([]byte(frame(1, "eins\n") + frame(2, "zwei\n"))), demux([]byte("nur text")), demux([]byte(frame(1, "eins\n") + "\x01\x00\x00\x00\x00\x00\x00\x99ab"))}, []string{"eins\nzwei\n", "nur text", "eins\n"})
	for _, c := range [][3]string{{"0123456789ab", "stop", ""}, {"0123456789ab", "rm", "Unbekannte Aktion."}, {"../x", "stop", "Ungültiger Container."}} {
		_, problem := checkContainer(sys.Args{"id": c[0], "op": c[1]})
		eq(t, problem, c[2])
	}
}

func TestContainerOhneWerteDerUmgebung(t *testing.T) {
	d, err := parseContainer(`{"Id":"0123456789abcdef0123","Name":"/web","Created":"2026-12-01T10:00:00.123456789Z","Image":"sha256:fedcba9876543210ffff","RestartCount":2,
		"State":{"Status":"exited","ExitCode":137,"OOMKilled":true,"StartedAt":"2026-12-02T10:00:00Z","FinishedAt":"0001-01-01T00:00:00Z","Health":{"Status":"unhealthy"}},
		"Config":{"Hostname":"web1","Image":"muster/web:1","Env":["DB_PASSWORD=geheim","PATH=/usr/bin"],"Cmd":["--token=geheim"],"Labels":{"com.docker.compose.project":"muster"}},
		"HostConfig":{"RestartPolicy":{"Name":"on-failure","MaximumRetryCount":3},"NanoCpus":1500000000,"Memory":536870912,"NetworkMode":"muster_default"},
		"NetworkSettings":{"Ports":{"80/tcp":[{"HostIp":"0.0.0.0","HostPort":"8080"},{"HostIp":"::","HostPort":"8080"}],"443/tcp":null},"Networks":{"muster_default":{"IPAddress":"172.18.0.2","Gateway":"172.18.0.1","MacAddress":"02:42:ac:12:00:02"}}},
		"Mounts":[{"Type":"volume","Name":"daten","Source":"/var/lib/docker/volumes/daten/_data","Destination":"/data","RW":true},{"Type":"bind","Source":"/etc/web","Destination":"/conf","RW":false}]}`)
	if err != nil {
		t.Fatal(err)
	}
	eq(t, []any{d.Id, d.Name, d.Image, d.ImageId, d.State, d.Health, d.ExitCode, d.OutOfMemory}, []any{"0123456789ab", "web", "muster/web:1", "fedcba987654", "exited", "unhealthy", 137, true})
	eq(t, []any{d.Restart, d.RestartMax, d.Restarts, d.CpuLimit, d.MemoryLimit, d.Project, d.Finished}, []any{"on-failure", 3, 2, 1.5, 512 << 20, "muster", nil})
	eq(t, d.Ports, []string{"443/tcp (nur intern)", "8080→80/tcp"})
	eq(t, []any{d.Mounts[0].Source, d.Mounts[0].Writable, d.Mounts[1].Source, d.Mounts[1].Writable, d.Env}, []any{"/etc/web", false, "daten", true, []string{"DB_PASSWORD", "PATH"}})
	if strings.Contains(sys.JSON(d), "geheim") {
		t.Error("Kennwort verraten")
	}
}

func TestImages(t *testing.T) {
	for name, want := range map[string]*reference{
		"nginx": {hub, "library/nginx", "latest"}, "docker.io/muster/web:1.2": {hub, "muster/web", "1.2"}, "ghcr.io/muster/web": {"ghcr.io", "muster/web", "latest"},
		"registry.example.org:5000/a/b:x": {"registry.example.org:5000", "a/b", "x"}, "localhost/web": {"localhost", "web", "latest"},
		"nginx@sha256:abc": nil, "sha256:abc": nil, "ghcr.io/../x": nil, "Gross/Klein": nil, "a@b.example/x": nil,
	} {
		got := parseImage(name)
		if (got == nil) != (want == nil) || got != nil && *got != *want {
			t.Errorf("%s: %+v", name, got)
		}
	}
	eq(t, parseImage("nginx").String()+" "+parseImage("ghcr.io/a/b:1").String(), "nginx:latest ghcr.io/a/b:1")
	eq(t, tokenAddress(`Bearer realm="https://auth.docker.io/token",service="registry.docker.io",scope="x"`, "library/nginx"), "https://auth.docker.io/token?scope=repository%3Alibrary%2Fnginx%3Apull&service=registry.docker.io")
	for _, header := range []string{`Bearer realm="http://auth.example.org/token"`, `Basic realm="x"`, ""} {
		eq(t, tokenAddress(header, "a"), "")
	}
	old, same, locked := *parseImage("nginx"), *parseImage("redis:7"), *parseImage("ghcr.io/muster/geheim")
	var notes []string
	list := compareImages([]usedImage{{"web", old, []string{"sha256:aaaaaaaaaaaabbbb"}}, {"cache", same, []string{"sha256:1"}}, {"app", locked, []string{"sha256:2"}}},
		map[reference]answer{old: {digest: "sha256:ccccccccccccdddd"}, same: {digest: "sha256:1"}, locked: {outcome: private}}, &notes)
	eq(t, []any{len(list), list[0].Id, list[0].Version, list[0].Available, list[0].Note}, []any{1, "docker:web", "aaaaaaaaaaaa", "cccccccccccc", "Für nginx:latest gibt es ein neueres Image."})
	eq(t, notes, []string{"Docker-Images aus einer Registry mit Anmeldung, nicht prüfbar: ghcr.io/muster/geheim:latest"})
}

const vmConfig = `{"name":"muster-vm","ostype":"l26","sockets":1,"cores":4,"cpu":"host","memory":"8192","balloon":2048,"onboot":1,"bios":"ovmf","machine":"q35","agent":"1,fstrim_cloned_disks=1",
	"net0":"virtio=bc:24:11:00:00:01,bridge=vmbr0,firewall=1,tag=20","scsi0":"local-lvm:vm-100-disk-0,iothread=1,size=32G","ide2":"none,media=cdrom",
	"ide0":"local:iso/muster.iso,media=cdrom,size=600M","efidisk0":"local-lvm:vm-100-disk-1,size=4M","scsihw":"virtio-scsi-single","cipassword":"geheim","description":"Kennwort: geheim","boot":"order=scsi0"}`

func TestProxmoxVM(t *testing.T) {
	d := parseGuest("qemu/100", node(t, vmConfig), node(t, `{"status":"running","qmpstatus":"running","uptime":7200,"cpu":0.0315,"cpus":4,"mem":3221225472,"maxmem":8589934592}`))
	eq(t, []any{d.Status, d.Os, d.HostName, d.GuestAgent, d.Bios, d.Cpus, d.CpuLayout, d.Cpu, d.MaxMem, d.MemoryMin}, []any{"running", "Linux", nil, "on", "UEFI", 4, "1 Sockel, 4 Kerne", 3.2, 8 << 30, 2 << 30})
	eq(t, []any{len(d.Disks), d.Disks[0].Controller, d.Disks[1].Type, d.Disks[2].Controller, d.Disks[2].Size}, []any{3, "efidisk0", "CD/DVD", "scsi0", 32 << 30})
	d.addGuest(true, node(t, `{"result":{"pretty-name":"Debian GNU/Linux 13 (trixie)"}}`), node(t, `{"result":{"host-name":"muster"}}`),
		node(t, `{"result":[{"name":"lo","hardware-address":"00:00:00:00:00:00","ip-addresses":[{"ip-address":"127.0.0.1"}]},{"name":"ens18","hardware-address":"bc:24:11:00:00:01","ip-addresses":[{"ip-address":"192.0.2.10","prefix":24},{"ip-address":"fe80::1"}]}]}`))
	eq(t, []any{d.Os, d.HostName, d.Network}, []any{"Debian GNU/Linux 13 (trixie)", "muster", []guestNet{{"net0 (virtio)", sys.Ptr("vmbr0"), []string{"192.0.2.10", "fe80::1"}, sys.Ptr("BC:24:11:00:00:01"), sys.Ptr(int64(20))}}})
	d.addUsage(node(t, `[{"volid":"local-lvm:vm-100-disk-0","format":"raw","size":34359738368,"used":"10737418240"}]`))
	eq(t, []any{d.Disks[2].Used, d.Disks[2].Format}, []any{10 << 30, "raw"})
	if strings.Contains(sys.JSON(d), "geheim") {
		t.Error("Kennwort verraten")
	}
	silent := parseGuest("qemu/100", node(t, vmConfig), node(t, `{"status":"running"}`))
	silent.addGuest(true, sys.Node{}, sys.Node{}, sys.Node{})
	eq(t, silent.GuestAgent, "silent")
	eq(t, parseGuest("qemu/100", node(t, vmConfig), node(t, `{"status":"running","qmpstatus":"paused"}`)).Status, "paused")
	eq(t, parseGuest("qemu/1", node(t, `{"memory":"current=4096"}`), node(t, `{}`)).MaxMem, 4<<30)
}

func TestProxmoxPassthrough(t *testing.T) {
	config := node(t, `{"hostpci0":"0000:01:00,pcie=1","hostpci1":"02:00.0;0000:02:00.1","hostpci2":"mapping=grafik,pcie=1","hostpci3":"host=0000:09:00.0","hostpci10":"mapping=fehlt","hostpci4":"$(id)","net0":"virtio=bc:24:11:00:00:01,bridge=vmbr0"}`)
	cards := node(t, `[{"id":"0000:01:00.0","class":"0x020000","vendor_name":"Intel Corporation","device_name":"Ethernet Controller I226-V"},{"id":"0000:01:00.1","class":"0x020000","vendor_name":"Intel Corporation","device_name":"Ethernet Controller I226-V"},
		{"id":"0000:02:00.0","class":"0x010700","vendor_name":"Broadcom / LSI","device_name":"SAS3008"},{"id":"0000:03:00.0","class":"0x030000","vendor_name":"NVIDIA Corporation","device_name":"TU104"}]`)
	mapping := node(t, `{"id":"grafik","map":["node=pve2,path=0000:08:00.0,id=10de:1eb8","node=pve1,path=0000:03:00.0,id=10de:1eb8"]}`)
	var got []string
	for _, p := range parsePassed(config, "pve1", map[string]*sys.Node{"grafik": &mapping}, cards) {
		got = append(got, strings.Join([]string{p.Slot, p.Address, sys.Val(p.Name), sys.Val(p.Kind)}, "|"))
	}
	eq(t, got, []string{"hostpci0|0000:01:00.0|Intel Ethernet Controller I226-V|network", "hostpci0|0000:01:00.1|Intel Ethernet Controller I226-V|network", "hostpci1|0000:02:00.0|Broadcom / LSI SAS3008|storage", "hostpci1|0000:02:00.1||",
		"hostpci2|0000:03:00.0|NVIDIA TU104|display", "hostpci3|0000:09:00.0||", "hostpci10|fehlt||"})
	eq(t, len(parsePassed(node(t, vmConfig), "pve1", nil, sys.Node{})), 0)
}

func TestProxmoxContainer(t *testing.T) {
	d := parseGuest("lxc/101", node(t, `{"hostname":"muster-ct","ostype":"debian","cores":2,"memory":1024,"swap":512,"unprivileged":1,"rootfs":"local-lvm:vm-101-disk-0,size=8G","mp0":"/daten,mp=/srv/daten",
		"net0":"name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:02,ip=192.0.2.11/24,type=veth"}`), node(t, `{"status":"running","cpu":"0.5","cpus":2,"mem":"104857600","maxmem":1073741824,"disk":2147483648,"uptime":60}`))
	eq(t, []any{d.Os, d.HostName, d.Unprivileged, d.Cpus, d.Cpu, d.Swap, d.Mem, d.GuestAgent}, []any{"Debian", "muster-ct", true, 2, 50, 512 << 20, 100 << 20, nil})
	eq(t, []any{d.Disks[0].Controller, d.Disks[1].Controller, d.Disks[1].Used}, []any{"mp0 → /srv/daten", "rootfs", 2 << 30})
	d.addGuest(false, sys.Node{}, sys.Node{}, node(t, `[{"name":"eth0","hwaddr":"bc:24:11:00:00:02","inet":"192.0.2.12/24","inet6":"fe80::2/64"}]`))
	eq(t, d.Network[0].Addresses, []string{"192.0.2.12", "fe80::2"})
}

func TestProxmoxAuftraege(t *testing.T) {
	guests := parseGuests(node(t, `[{"id":"lxc/101","type":"lxc","vmid":101,"node":"pve1","status":"stopped","template":0},{"id":"storage/pve1/local","type":"storage","node":"pve1"},{"id":"qemu/100","type":"qemu","vmid":100,"name":"web","node":"pve1","status":"running","cpu":0.25,"maxcpu":2,"template":0}]`))
	eq(t, []any{len(guests), guests[0].Id, guests[0].Cpu, guests[1].Name}, []any{2, "qemu/100", 25, "lxc 101"})
	snaps := parseSnapshots(node(t, `[{"name":"vor_update","description":"Test","snaptime":1766300000},{"name":"current","parent":"vor_update"}]`))
	eq(t, []any{len(snaps), snaps[0].Name}, []any{1, "vor_update"})
	now := time.Date(2026, 12, 22, 3, 4, 0, 0, time.UTC)
	for _, c := range []struct{ id, node, op, name, want string }{
		{"qemu/100", "pve1", "shutdown", "", "create /nodes/pve1/qemu/100/status/shutdown"},
		{"lxc/101", "pve1", "snapshot", "", "create /nodes/pve1/lxc/101/snapshot --snapname bastion_20261222_0304"},
		{"lxc/101", "pve1", "delsnapshot", "alt", "delete /nodes/pve1/lxc/101/snapshot/alt"},
		{"qemu/100;rm", "pve1", "start", "", ""}, {"qemu/100", "../x", "start", "", ""}, {"qemu/100", "pve1", "rollback", "1abc", ""}, {"qemu/100", "pve1", "destroy", "", ""},
	} {
		call, _, problem := buildGuestAction(sys.Args{"id": c.id, "node": c.node, "op": c.op, "name": c.name}, now)
		if got := strings.Join(call, " "); got != c.want || (problem == "") != (c.want != "") {
			t.Errorf("%+v: %q %q", c, got, problem)
		}
	}
	eq(t, []int64{size("32G"), size("528K"), size("1.5T"), size("")}, []int64{32 << 30, 528 << 10, 3 << 39, 0})
	eq(t, []string{parseVersion("pve-manager/8.4.1/abc (running kernel: 6.8)"), parseVersion("anderes/1"), parseVersion("pve-manager/x/")}, []string{"8.4.1", "", ""})
}
