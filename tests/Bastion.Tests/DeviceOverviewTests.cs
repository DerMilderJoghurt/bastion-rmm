using Bastion.Agent.Platform;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Pages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class DeviceOverviewTests
{
    [Theory]
    [InlineData("SRV-01", "firma.example", "srv-01.firma.example")]
    [InlineData("SRV-01", "WORKGROUP (Arbeitsgruppe)", "srv-01")]
    [InlineData("SRV-01", "buero.nord (Arbeitsgruppe)", "srv-01")]
    [InlineData("SRV-01", "FIRMA", "srv-01")]
    [InlineData("web.firma.example", "firma.example", "web.firma.example")]
    [InlineData("SRV-01", null, "srv-01")]
    public void Dns_name(string host, string? domain, string expected) => Assert.Equal(expected, DeviceOverview.DnsNameOf(host, domain));

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    [InlineData("10.1.2.3", null)]
    [InlineData("172.31.0.1", null)]
    [InlineData("192.168.10.5", null)]
    [InlineData("::ffff:192.168.10.5", null)]
    [InlineData("100.64.0.1", null)]
    [InlineData("127.0.0.1", null)]
    [InlineData("::1", null)]
    [InlineData("fd00::1", null)]
    [InlineData("fe80::1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Public_ip_only_if_public(string? remote, string? expected) => Assert.Equal(expected, DeviceOverview.PublicIpOf(remote));

    [Theory]
    [InlineData(3, false, "Workstation", "Desktop")]
    [InlineData(3, false, "Server", "Desktop")]
    [InlineData(23, false, "Server", "Server")]
    [InlineData(10, true, "Workstation", "Notebook")]
    [InlineData(1, false, "Server", "Server")]
    [InlineData(null, null, "Workstation", "Desktop")]
    [InlineData(null, null, null, null)]
    public void System_type(int? chassis, bool? laptop, string? type, string? expected) => Assert.Equal(expected, DeviceOverview.SystemTypeOf(chassis, laptop, type));

    private static NicDto Nic(string name, bool primary, string[] ips, string[] gw, string[] dns)
        => new(name, null, "ethernet", true, "02:00:00:00:00:0" + (primary ? "1" : "2"), ips, gw, dns, 0, null, null, primary);

    [Fact]
    public void Uses_primary_adapter_and_hardware()
    {
        var a = new AgentEntity { Hostname = "SRV-01", OsPlatform = "linux", Manufacturer = "QEMU", Model = "Standard PC (i440FX + PIIX, 1996)", IsLaptop = false, CpuCores = 4 };
        var hw = new HardwareDto(
            new FirmwareDto("Beispiel-CPU", 4, 2, 1, "X64", null, null, null, null, null, null, 1),
            [Nic("docker0", false, ["172.17.0.1"], [], []), Nic("eth0", true, ["fe80::1", "10.0.0.10"], ["fe80::2", "192.0.2.1"], ["192.0.2.53", "192.0.2.54"])],
            null, null, [new GpuDto("Beispiel-Grafik", null, null)]);
        var o = DeviceOverview.From(a, hw, []);
        Assert.Equal("Linux · Server", o.Type);
        Assert.Equal("10.0.0.10", o.PrivateIp);
        Assert.Equal("192.0.2.1", o.Gateway);
        Assert.Equal("192.0.2.53, 192.0.2.54", o.DnsServers);
        Assert.Equal("02:00:00:00:00:01", o.Mac);
        Assert.Equal("Virtuelle Maschine (QEMU/KVM)", o.Virtualization);
        Assert.Equal("Desktop / Server", o.FormFactor);
        Assert.Equal((4, 2, 1), (o.LogicalCores, o.PhysicalCores, o.Sockets));
        Assert.Equal("Beispiel-Grafik", o.Gpu);
    }

    [Fact]
    public void Unknown_values_stay_empty()
    {
        var o = DeviceOverview.From(new AgentEntity { Hostname = "PC-01", OsPlatform = "windows" }, null, []);
        Assert.Null(o.Virtualization); Assert.Null(o.FormFactor); Assert.Null(o.PrivateIp); Assert.Null(o.Gateway); Assert.Null(o.PhysicalCores);
    }

    [Theory]
    [InlineData("srv.firma.example", "", "firma.example")]
    [InlineData("srv", "nameserver 192.0.2.53\nsearch firma.example intern.example", "firma.example")]
    [InlineData("srv", "domain alt.example\nsearch neu.example", "neu.example")]
    [InlineData("srv", "search .", null)]
    [InlineData("srv", "# search kommentar.example", null)]
    public void Linux_domain(string host, string resolv, string? expected) => Assert.Equal(expected, PlatformInfoFactory.LinuxDomain(host, resolv.Split('\n')));

    [Fact]
    public void Remote_desktop_for_linux_only_with_a_desktop()
    {
        static AgentEntity Agent(string os, string version, bool? desktop = null)
            => new() { OsPlatform = os, AgentVersion = version, HealthJson = HealthStore.Serialize(new AgentHealthDto(null, null, null, null, Desktop: desktop)) };
        AgentEntity server = Agent("linux", "0.61.0", false), pc = Agent("linux", "0.61.0", true), windows = Agent("windows", "0.40.0");
        Assert.False(AgentFeatures.HasRemoteDesktop(server));
        Assert.True(AgentFeatures.HasRemoteDesktop(pc));
        Assert.False(AgentFeatures.HasRemoteDesktop(Agent("linux", "0.60.0")));
        Assert.False(AgentFeatures.HasRemoteDesktop(Agent("macos", "0.60.0")));
        Assert.True(AgentFeatures.HasRemoteDesktop(Agent("macos", "0.61.0")));
        Assert.True(AgentFeatures.HasRemoteDesktop(windows));
        var access = new EffectiveAccess([(Permissions.FullAccess, null)]);
        Assert.DoesNotContain("remote", IndexModel.ActsFor(access, null, server, new(new(), "")));
        Assert.Contains("remote", IndexModel.ActsFor(access, null, windows, new(new(), "")));
        Assert.Contains("shell", IndexModel.ActsFor(access, null, server, new(new(), "")));
        // Beim Kunden, am Standort und in den Favoriten liest das Rechtsklickmenü eine Zeile je Aktion, denn Gründe wie „shell=Gesperrt (…)“ enthalten Leerzeichen.
        Assert.Equal(["maintenance", "bitlocker", "shell=Gesperrt (Beispiel GmbH)"], Bastion.Server.Pages.Customers.DetailsModel.ToRow(windows, "", true, DateTimeOffset.UtcNow, ["maintenance", "bitlocker", "shell=Gesperrt (Beispiel GmbH)"], false, new(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), default)).Acts.Split('\n'));
    }
}
