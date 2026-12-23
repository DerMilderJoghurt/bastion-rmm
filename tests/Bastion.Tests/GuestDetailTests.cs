using System.Text.Json;
using Bastion.Agent.Actions;

namespace Bastion.Tests;

/// <summary>Einzelheiten zu Proxmox-Gästen und Containern (Agent ab 0.68.0).</summary>
public class GuestDetailTests
{
    private const string Vm = """
        {"name":"muster-vm","ostype":"l26","sockets":1,"cores":4,"cpu":"host","memory":"8192","balloon":2048,"onboot":1,"bios":"ovmf","machine":"q35","agent":"1,fstrim_cloned_disks=1",
         "net0":"virtio=bc:24:11:00:00:01,bridge=vmbr0,firewall=1,tag=20","scsi0":"local-lvm:vm-100-disk-0,iothread=1,size=32G","ide2":"none,media=cdrom",
         "ide0":"local:iso/muster.iso,media=cdrom,size=600M","efidisk0":"local-lvm:vm-100-disk-1,size=4M","scsihw":"virtio-scsi-single","cipassword":"geheim","description":"Kennwort: geheim","boot":"order=scsi0"}
        """;

    [Fact]
    public void Proxmox_Vm_mit_Gast_Agent()
    {
        var d = ProxmoxActions.ParseDetail("qemu/100", Vm, """{"status":"running","qmpstatus":"running","uptime":7200,"cpu":0.0315,"cpus":4,"mem":3221225472,"maxmem":8589934592}""");
        Assert.Equal(("running", "Linux", (string?)null, "on", "UEFI", 4, 3.2, 8L << 30, 2L << 30), (d.Status, d.Os, d.HostName, d.GuestAgent, d.Bios, d.Cpus, d.Cpu, d.MaxMem, d.MemoryMin));
        Assert.Equal(["efidisk0", "ide0", "scsi0"], d.Disks.Select(x => x.Controller));
        Assert.Equal(32L << 30, d.Disks[2].Size);
        d = ProxmoxActions.AddGuest(d, true, """{"result":{"pretty-name":"Debian GNU/Linux 13 (trixie)"}}""", """{"result":{"host-name":"muster"}}""",
            """{"result":[{"name":"lo","hardware-address":"00:00:00:00:00:00","ip-addresses":[{"ip-address":"127.0.0.1"}]},{"name":"ens18","hardware-address":"bc:24:11:00:00:01","ip-addresses":[{"ip-address":"192.0.2.10","prefix":24},{"ip-address":"fe80::1"}]}]}""");
        Assert.Equal(("Debian GNU/Linux 13 (trixie)", "muster"), (d.Os, d.HostName));
        var net = Assert.Single(d.Network);
        Assert.Equal(("net0 (virtio)", "vmbr0", 20, "BC:24:11:00:00:01"), (net.Name, net.Switch, net.Vlan, net.Mac));
        Assert.Equal(["192.0.2.10", "fe80::1"], net.Addresses);
        d = ProxmoxActions.AddUsage(d, """[{"volid":"local-lvm:vm-100-disk-0","format":"raw","size":34359738368,"used":"10737418240"}]""");
        Assert.Equal((10L << 30, "raw"), (d.Disks[2].Used, d.Disks[2].Format));
        Assert.DoesNotContain("geheim", JsonSerializer.Serialize(d));
    }

    [Fact]
    public void Proxmox_Gast_Agent_antwortet_nicht()
    {
        var d = ProxmoxActions.ParseDetail("qemu/100", Vm, """{"status":"running","qmpstatus":"running"}""");
        Assert.Equal("silent", ProxmoxActions.AddGuest(d, true, null, null, null).GuestAgent);
        Assert.Equal("paused", ProxmoxActions.ParseDetail("qemu/100", Vm, """{"status":"running","qmpstatus":"paused"}""").Status);
    }

    [Fact]
    public void Proxmox_Container()
    {
        var d = ProxmoxActions.ParseDetail("lxc/101", """
            {"hostname":"muster-ct","ostype":"debian","cores":2,"memory":1024,"swap":512,"unprivileged":1,"rootfs":"local-lvm:vm-101-disk-0,size=8G","mp0":"/daten,mp=/srv/daten",
             "net0":"name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:02,ip=192.0.2.11/24,type=veth"}
            """, """{"status":"running","cpu":"0.5","cpus":2,"mem":"104857600","maxmem":1073741824,"disk":2147483648,"uptime":60}""");
        Assert.Equal(("Debian", "muster-ct", true, 2, 50.0, 512L << 20, 100L << 20), (d.Os, d.HostName, d.Unprivileged, d.Cpus, d.Cpu, d.Swap, d.Mem));
        Assert.Null(d.GuestAgent);
        Assert.Equal(("mp0 → /srv/daten", "rootfs", 2L << 30), (d.Disks[0].Controller, d.Disks[1].Controller, d.Disks[1].Used));
        d = ProxmoxActions.AddGuest(d, false, null, null, """[{"name":"eth0","hwaddr":"bc:24:11:00:00:02","inet":"192.0.2.12/24","inet6":"fe80::2/64"}]""");
        Assert.Equal(["192.0.2.12", "fe80::2"], Assert.Single(d.Network).Addresses);
    }

    [Theory]
    [InlineData("32G", 32L << 30)]
    [InlineData("528K", 528L << 10)]
    [InlineData("1.5T", 3L << 39)]
    [InlineData(null, 0)]
    public void Proxmox_Groessen(string? text, long bytes) => Assert.Equal(bytes, ProxmoxActions.Size(text));

    [Fact]
    public void Container_ohne_Werte_der_Umgebung()
    {
        var d = DockerActions.ParseDetail("""
            {"Id":"0123456789abcdef0123","Name":"/web","Created":"2026-12-01T10:00:00.123456789Z","Image":"sha256:fedcba9876543210ffff","RestartCount":2,
             "State":{"Status":"exited","ExitCode":137,"OOMKilled":true,"StartedAt":"2026-12-02T10:00:00Z","FinishedAt":"0001-01-01T00:00:00Z","Health":{"Status":"unhealthy"}},
             "Config":{"Hostname":"web1","Image":"muster/web:1","Env":["DB_PASSWORD=geheim","PATH=/usr/bin"],"Cmd":["--token=geheim"],"Labels":{"com.docker.compose.project":"muster"}},
             "HostConfig":{"RestartPolicy":{"Name":"on-failure","MaximumRetryCount":3},"NanoCpus":1500000000,"Memory":536870912,"NetworkMode":"muster_default"},
             "NetworkSettings":{"Ports":{"80/tcp":[{"HostIp":"0.0.0.0","HostPort":"8080"},{"HostIp":"::","HostPort":"8080"}],"443/tcp":null},"Networks":{"muster_default":{"IPAddress":"172.18.0.2","Gateway":"172.18.0.1","MacAddress":"02:42:ac:12:00:02"}}},
             "Mounts":[{"Type":"volume","Name":"daten","Source":"/var/lib/docker/volumes/daten/_data","Destination":"/data","RW":true},{"Type":"bind","Source":"/etc/web","Destination":"/conf","RW":false}]}
            """);
        Assert.Equal(("0123456789ab", "web", "muster/web:1", "fedcba987654", "exited", "unhealthy", 137, true), (d.Id, d.Name, d.Image, d.ImageId, d.State, d.Health, d.ExitCode, d.OutOfMemory));
        Assert.Equal(("on-failure", 3, 2, 1.5, 512L << 20, "muster"), (d.Restart, d.RestartMax, d.Restarts, d.CpuLimit, d.MemoryLimit, d.Project));
        Assert.Null(d.Finished);
        Assert.Equal(["8080→80/tcp", "443/tcp (nur intern)"], d.Ports);
        Assert.Equal([("/etc/web", false), ("daten", true)], d.Mounts.Select(m => (m.Source, m.Writable)));
        Assert.Equal(["DB_PASSWORD", "PATH"], d.Env);
        Assert.DoesNotContain("geheim", JsonSerializer.Serialize(d));
    }
}
