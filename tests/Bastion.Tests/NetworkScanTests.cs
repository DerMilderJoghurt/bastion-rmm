using System.Net;
using System.Text;
using Bastion.Agent.Channels;
using Bastion.Agent.Discovery;
using Bastion.Server.Discovery;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class NetworkScanTests
{
    private static readonly DateTimeOffset At = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
    private static NetScanHostDto Host(string ip, string? mac = null, params int[] ports) => new(ip, mac, null, ports);
    private static NetScanDto Scan(string id, params NetScanHostDto[] hosts) => new(id, At, At, 100, ["192.0.2.0/24"], false, hosts);

    [Fact]
    public void LargeNetworksAreCutToThePartAroundTheDevice()
    {
        var (networks, limited) = NetworkScanner.Plan([new(IPAddress.Parse("10.20.30.40"), 16, true), new(IPAddress.Parse("192.0.2.5"), 24, false), new(IPAddress.Parse("198.51.100.1"), 32, false)]);
        Assert.Equal(["10.20.28.0/22", "192.0.2.0/24"], networks.Select(n => n.ToString()));
        Assert.True(limited);
        Assert.False(NetworkScanner.Plan([new(IPAddress.Parse("192.0.2.5"), 24, true)]).Limited);
        Assert.Empty(NetworkScanner.Plan([]).Networks);
    }

    [Fact]
    public void HostsLeaveOutNetworkAndBroadcast()
    {
        var hosts = NetPrefix.Of(IPAddress.Parse("192.0.2.9"), 29).Hosts(100).Select(h => h.ToString()).ToList();
        Assert.Equal(["192.0.2.9", "192.0.2.10", "192.0.2.11", "192.0.2.12", "192.0.2.13", "192.0.2.14"], hosts);
        Assert.Equal(3, NetPrefix.Of(IPAddress.Parse("192.0.2.9"), 24).Hosts(3).Count());
    }

    [Theory]
    [InlineData("192.0.2.0/24", 254, "192.0.2.0/24")]
    [InlineData("192.0.2.77/24", 254, "192.0.2.0/24")]
    [InlineData("192.0.2.10-50", 41, "192.0.2.10-50")]
    [InlineData("192.0.2.10 - 192.0.2.50", 41, "192.0.2.10-50")]
    [InlineData("192.0.2.250-198.51.100.3", 0, null)]
    [InlineData("10.0.0.250-10.0.1.4", 11, "10.0.0.250-10.0.1.4")]
    [InlineData("192.0.2.7;192.0.2.7\n198.51.100.0/31", 3, "192.0.2.7, 198.51.100.0/31")]
    [InlineData("192.0.2.7/32", 1, "192.0.2.7/32")]
    [InlineData("10.0.0.0/21", 2046, "10.0.0.0/21")]
    [InlineData("10.0.0.0/20", 0, null)]
    [InlineData("0.0.0.0/1", 0, null)]
    [InlineData("192.0.2", 0, null)]
    [InlineData("192.0.2.50-10", 0, null)]
    [InlineData("192.0.2.1-300", 0, null)]
    [InlineData("127.0.0.1", 0, null)]
    [InlineData("126.0.0.1-128.0.0.1", 0, null)]
    [InlineData("224.0.0.1", 0, null)]
    [InlineData("2001:db8::/64", 0, null)]
    [InlineData("nas.example", 0, null)]
    public void ReadsOwnRanges(string text, int count, string? shown)
    {
        var (ranges, error) = ScanRanges.Parse(text);
        Assert.Equal(count, ranges.SelectMany(r => r.Hosts()).Count());
        Assert.Equal(shown, error is null ? string.Join(", ", ranges.Select(r => r.Text)) : null);
    }

    [Fact]
    public void EmptyRangesMeanTheNetworkOfTheDevice()
    {
        Assert.Equal((0, null), (ScanRanges.Parse(" , ").Ranges.Count, ScanRanges.Parse(null).Error));
        Assert.NotNull(ScanRanges.Parse(string.Join(',', Enumerable.Range(1, ScanRanges.MaxRanges + 1).Select(n => $"192.0.2.{n}"))).Error);
    }

    [Fact]
    public void ReadsNeighbourTables()
    {
        var linux = NeighbourTable.ParseLinux(["IP address       HW type     Flags       HW address            Mask     Device",
            "192.0.2.1        0x1         0x2         00:00:5e:00:53:01     *        eth0", "192.0.2.2        0x1         0x0         00:00:00:00:00:00     *        eth0"]);
        Assert.Equal("00:00:5E:00:53:01", Assert.Single(linux).Value);
        var mac = NeighbourTable.ParseMac(["? (192.0.2.1) at 0:0:5e:0:53:1 on en0 ifscope [ethernet]", "? (192.0.2.2) at (incomplete) on en0 ifscope [ethernet]", "? (224.0.0.251) at 1:0:5e:0:0:fb on en0 ifscope permanent [ethernet]"]);
        Assert.Equal("00:00:5E:00:53:01", Assert.Single(mac).Value);
    }

    [Fact]
    public void NetBiosNameIsTheUniqueEntryWithSuffixZero()
    {
        static byte[] Entry(string name, byte suffix, byte flags) => [.. Encoding.ASCII.GetBytes(name.PadRight(15)), suffix, flags, 0];
        byte[] reply = [0x42, 0x52, .. new byte[54], 3, .. Entry("GRUPPE", 0, 0x84), .. Entry("PC-01", 0x20, 4), .. Entry("PC-01", 0, 4)];
        Assert.Equal("PC-01", NetBios.Parse(reply));
        Assert.Null(NetBios.Parse(reply.AsSpan(0, 60)));
        Assert.Null(NetBios.Parse([1, 2, 3]));
        Assert.Equal(50, NetBios.Query.Length);
    }

    [Theory]
    [InlineData("00:11:32:00:00:01", "Synology Incorporated")]
    [InlineData("52:54:00:12:34:56", "QEMU/KVM")]
    [InlineData("A2:11:22:33:44:55", null)]
    [InlineData("kaputt", null)]
    [InlineData(null, null)]
    public void FindsVendors(string? mac, string? vendor) => Assert.Equal(vendor, MacVendors.Find(mac));

    [Fact]
    public void NewMeansNeverSeenBefore()
    {
        var a = Host("192.0.2.1", "00:00:5E:00:53:01");
        var b = Host("192.0.2.2", "00:00:5E:00:53:02");
        var c = Host("192.0.2.3");
        var first = NetworkScans.Merge(null, Scan("1", a, b), At);
        Assert.Empty(first.New); // sonst wäre beim ersten Mal alles neu
        var second = NetworkScans.Merge(first, Scan("2", a, c), At.AddDays(1));
        Assert.Equal(["192.0.2.3"], second.New);
        // Gerät b war nur kurz weg und hat jetzt eine andere Adresse.
        Assert.Empty(NetworkScans.Merge(second, Scan("3", a, b with { Ip = "192.0.2.9" }, c), At.AddDays(2)).New);
    }

    [Fact]
    public void CleansWhatTheAgentSends()
    {
        var scan = NetworkScans.Clean(Scan("1", Host("192.0.2.1", "<b>", 80, 80, 0, 70000), Host("kein", null), Host("2001:db8::1"), Host("192.0.2.1")) with { Networks = [new string('x', 500)] });
        var h = Assert.Single(scan.Hosts);
        Assert.Null(h.Mac);
        Assert.Equal([80], h.Ports);
        Assert.Equal(32, scan.Networks[0].Length);
    }

    [Fact]
    public void RowsKnowDevicesWithAgentByMac()
    {
        Guid self = Guid.NewGuid(), other = Guid.NewGuid();
        var stored = NetworkScans.Merge(null, Scan("1", Host("192.0.2.10", "00:00:5E:00:53:02", 135, 445), Host("192.0.2.9") with { Self = true }, Host("192.0.2.200", "00:00:5E:00:53:03")), At);
        var rows = NetworkScans.Rows(stored, new Dictionary<string, (Guid, string)> { ["00:00:5E:00:53:02"] = (other, "PC-02") }, (self, "SRV-01"));
        Assert.Equal(["192.0.2.9", "192.0.2.10", "192.0.2.200"], rows.Select(r => r.Ip));
        Assert.Equal([self, other, null], rows.Select(r => r.AgentId));
        Assert.Equal("Windows", rows[1].Kind);
    }

    [Theory]
    [InlineData(new[] { 80, 9100 }, null, "Drucker")]
    [InlineData(new[] { 5000, 7000 }, "Apple, Inc.", "Apple-Gerät")]
    [InlineData(new[] { 22, 443 }, "QNAP Systems, Inc.", "NAS")]
    [InlineData(new[] { 53, 135, 389, 445 }, null, "Domänencontroller")]
    [InlineData(new[] { 443 }, null, null)]
    public void GuessesTheKind(int[] ports, string? vendor, string? kind) => Assert.Equal(kind, NetworkScans.Kind(Host("192.0.2.1", null, ports), vendor));

    [Fact]
    public void PortListIsChecked()
    {
        Assert.Equal([22, 80, 443], ScanPorts.Parse("443, 80;22\n80"));
        foreach (var bad in new[] { "", "0", "65536", "80a", "-1", string.Join(',', Enumerable.Range(1, 65)) }) Assert.Null(ScanPorts.Parse(bad));
        Assert.Equal([8081, 9443], ScanPorts.Parse("9443, 8081", ScanPorts.MaxExtra));
        Assert.Null(ScanPorts.Parse("1,2,3", 2));
        Assert.True(ScanPorts.Max + ScanPorts.MaxExtra <= NetworkScanner.MaxPorts);
        Assert.All(ScanPorts.Default, p => Assert.Contains(p, ScanPorts.Names.Keys));
        Assert.Equal(ScanPorts.Default, ScanPorts.Default.Order());
        Assert.True(ScanPorts.Default.Count <= Math.Min(ScanPorts.Max, NetworkScanner.MaxPorts));
    }
}
