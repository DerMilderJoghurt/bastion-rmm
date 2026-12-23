using System.Net;
using Bastion.Agent.Channels;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Namen im VPN: DNS-Server am Gerät, eigene Bastion-Namen und welche Ziele der Agent zulässt.</summary>
public class NetNamesTests
{
    private static readonly LocalNetwork Lan = new(IPAddress.Parse("192.0.2.10"), [NetPrefix.Of(IPAddress.Parse("192.0.2.10"), 24)],
        [IPAddress.Parse("198.51.100.53"), IPAddress.Loopback], ["firma.example"]);

    private static NetScope? Scope(string option) => NetScope.Parse(option, () => Lan);
    private static bool Allowed(NetScope scope, string ip, int port, byte protocol = RemoteNetProtocol.Tcp) => scope.Targets(IPAddress.Parse(ip), port, protocol).Count > 0;

    [Fact]
    public void DnsServersOutsideTheNetworkAreReachableOnPort53Only()
    {
        var net = Scope("network")!;
        Assert.True(Allowed(net, "198.51.100.53", 53));
        Assert.True(Allowed(net, "198.51.100.53", 53, RemoteNetProtocol.Udp));
        Assert.True(Allowed(net, "127.0.0.1", 53, RemoteNetProtocol.Udp));
        Assert.False(Allowed(net, "198.51.100.53", 443));
        Assert.False(Allowed(net, "198.51.100.53", 0, 0));
        Assert.False(Allowed(net, "127.0.0.1", 22));
        Assert.False(Allowed(net, "198.51.100.54", 53));
        Assert.False(Allowed(Scope("device")!, "198.51.100.53", 53));
        Assert.Null(Scope("device")!.Dns);
    }

    [Fact]
    public void HostScopeAllowsExactlyOnePortOfOneNeighbour()
    {
        var s = Scope("host:192.0.2.77:22")!;
        Assert.Equal([IPAddress.Parse("192.0.2.77")], s.Targets(IPAddress.Any, 22, RemoteNetProtocol.Tcp));
        Assert.False(Allowed(s, "0.0.0.0", 23));
        Assert.False(Allowed(s, "0.0.0.0", 22, RemoteNetProtocol.Udp));
        Assert.False(Allowed(s, "192.0.2.10", 22));
        Assert.False(Allowed(s, "127.0.0.1", 22));
    }

    [Theory]
    [InlineData("host:203.0.113.5:22")] // nicht im Netz des Agents
    [InlineData("host:127.0.0.1:22")]
    [InlineData("host:192.0.2.255:22")]
    [InlineData("host:192.0.2.77:0")]
    [InlineData("host:192.0.2.77")]
    [InlineData("host:192.0.2.77:22:1")]
    [InlineData("host:2001:db8::1:22")]
    [InlineData("port:+22")]
    [InlineData("alles")]
    public void InvalidScopesAreRefused(string option) => Assert.Null(Scope(option));

    [Fact]
    public void ReadsResolvConf()
    {
        var (servers, search) = LocalNetwork.ParseResolvConf(["# Kommentar", "nameserver 192.0.2.1", "nameserver\t2001:db8::1", "search firma.example lan", "options edns0"]);
        Assert.Equal(["192.0.2.1", "2001:db8::1"], servers.Select(s => s.ToString()));
        Assert.Equal(["firma.example", "lan"], search);
    }

    [Fact]
    public void ServerOfTheCardWithGatewayComesFirst()
    {
        var dns = LocalNetwork.ChooseDns([(IPAddress.Parse("198.51.100.1"), false), (IPAddress.IPv6Loopback, true), (IPAddress.Parse("2001:db8::1"), true), (IPAddress.Parse("192.0.2.1"), true), (IPAddress.Parse("192.0.2.1"), false)]);
        Assert.Equal(["127.0.0.1", "192.0.2.1", "198.51.100.1"], dns.Select(d => d.ToString()));
        Assert.Equal(["firma.example", "lan"], LocalNetwork.ChooseDomains(["Firma.Example.", "", null, "(none)", "lan", "firma.example"]));
    }

    [Theory]
    [InlineData("Müller & Söhne GmbH", "mueller-soehne-gmbh")]
    [InlineData("SRV_01", "srv-01")]
    [InlineData("Café", "cafe")]
    [InlineData("---", null)]
    public void NamesBecomeDnsLabels(string text, string? label) => Assert.Equal(label, ConnectNames.Label(text));

    [Fact]
    public void CustomersWithTheSameNameStayApart()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        (Guid, string)[] all = [(a, "Muster GmbH"), (b, "Muster-GmbH")];
        Assert.Equal("muster-gmbh", ConnectNames.CustomerLabel(all, a));
        Assert.Equal("muster-gmbh-2", ConnectNames.CustomerLabel(all, b));
        Assert.Equal("geraete", ConnectNames.CustomerLabel([], null));
    }

    [Fact]
    public void DevicesGetTheirHostnameAndDuplicatesANumber()
    {
        static string Nic(string ip) => $$"""[{"Name":"eth0","Mac":"00:00:5E:00:53:01","IPv4":["{{ip}}","169.254.1.1"],"Up":true}]""";
        var own = Guid.NewGuid();
        var n = ConnectNames.Build("muster", [new(Guid.NewGuid(), "PC-01", Nic("192.0.2.1")), new(own, "pc-01.firma.example", Nic("192.0.2.2")), new(Guid.NewGuid(), "LEER", null)], own);
        Assert.Equal("muster.bastion.internal", n.Zone);
        Assert.Equal(["192.0.2.1"], n.Hosts["pc-01"]);
        Assert.Equal(["192.0.2.2"], n.Hosts["pc-01-2"]);
        Assert.Equal(2, n.Hosts.Count);
        Assert.Equal("pc-01-2.muster.bastion.internal", n.Own);
    }
}
