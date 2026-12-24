using Bastion.Server.Topology;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Topologie (0.70.4): welche Geräte in welchem Netz und hinter welchem Router stehen.</summary>
public class TopologyTests
{
    private static TopoNode Agent(string ip, int bits = 24, string? gateway = "192.168.10.1", string? wan = "203.0.113.10", bool online = true, bool laptop = false, params TopoAddress[] more)
        => new(Guid.NewGuid(), null, true, online, laptop, wan, null, [new(ip, bits, gateway, false, "Ethernet"), .. more]);
    private static TopoNode Device(string ip, bool router = false) => new(Guid.NewGuid(), null, false, true, false, null, null, [new(ip, 0, null, false, "")], router);
    private static List<TopoSite> Build(IReadOnlyList<TopoNode> nodes, params TopoFind[] finds) => [.. TopologyBuilder.Sites(null, "s", "Zentrale", nodes, finds)];
    private static NicDto Nic(string name, string? description = null, bool primary = false, string type = "ethernet", IReadOnlyList<int>? prefixes = null, bool up = true, params string[] addresses)
        => new(name, description, type, up, null, addresses, primary ? ["192.168.10.1"] : [], [], 0, null, null, primary, prefixes);

    [Fact]
    public void Entered_router_stands_above_the_net_and_not_in_it()
    {
        var router = Device("192.168.10.1", true);
        var site = Assert.Single(Build([Agent("192.168.10.11"), Agent("192.168.10.12"), Device("192.168.10.20"), router]));
        Assert.Equal(router.Id, Assert.Single(site.Routers).Device);
        var net = Assert.Single(site.Nets);
        Assert.Equal("192.168.10.0/24", net.Name);
        Assert.Equal(3, net.Devices.Count);
        // Nur wer seine Maske selbst meldet, bekommt eine durchgezogene Linie.
        Assert.Equal(2, net.Devices.Count(d => d.Solid));
        Assert.False(net.Guessed);
        Assert.Equal("203.0.113.10", site.Line);
    }

    [Fact]
    public void Gateway_without_entry_is_named_as_such()
    {
        var node = Agent("192.168.10.11");
        var router = Assert.Single(Assert.Single(Build([node])).Routers);
        Assert.Null(router.Device);
        Assert.Equal(("192.168.10.1", node.Id), (router.Ip, router.Via));
    }

    [Fact]
    public void Missing_mask_uses_a_known_net_before_guessing()
    {
        var site = Assert.Single(Build([Agent("10.0.8.11", 22, "10.0.8.1"), Agent("10.0.10.7", 0, "10.0.8.1"), Device("10.0.11.9"), Device("172.16.4.9")]));
        Assert.Equal(["10.0.8.0/22", "172.16.4.0/24"], site.Nets.Select(n => n.Name));
        Assert.Equal(3, site.Nets[0].Devices.Count);
        Assert.True(site.Nets[1].Guessed);
    }

    [Fact]
    public void Two_gateways_are_two_routers_unless_the_scan_shows_the_same_mac()
    {
        TopoNode[] nodes = [Agent("192.168.10.11"), Agent("192.168.20.11", gateway: "192.168.20.1")];
        Assert.Equal(2, Assert.Single(Build(nodes)).Routers.Count);
        TopoFind Gate(string ip) => new(ip, null, "00:00:5E:00:53:01", null, "Router", "router", nodes[0].Id, Gateway: true);
        var site = Assert.Single(Build(nodes, Gate("192.168.10.1"), Gate("192.168.20.1")));
        Assert.All(site.Nets, n => Assert.Equal(Assert.Single(site.Routers).Key, n.Router));
    }

    [Fact]
    public void Laptop_elsewhere_gets_its_own_box()
    {
        var mobile = Agent("172.20.4.18", gateway: "172.20.4.1", wan: "192.0.2.77", laptop: true);
        var sites = Build([Agent("192.168.10.11"), mobile, Agent("192.168.10.30", wan: "198.51.100.9", laptop: true)]);
        Assert.Equal(["Zentrale", "Unterwegs"], sites.Select(s => s.Name));
        // Gleicher Router, nur eine alte öffentliche Adresse: weiter im Haus.
        Assert.Equal(2, sites[0].Nets[0].Devices.Count);
        Assert.Equal(mobile.Id, Assert.Single(sites[1].Nets[0].Devices).Device);
        Assert.Equal("192.0.2.77", sites[1].Line);
    }

    [Fact]
    public void Container_nets_never_join_but_vpn_nets_do()
    {
        TopoAddress Docker() => new("172.17.0.1", 16, null, true, "docker0");
        TopoAddress Vpn(string ip) => new(ip, 24, null, true, "wg0");
        var site = Assert.Single(Build([Agent("192.168.10.11", more: [Docker(), Vpn("10.9.0.2")]), Agent("192.168.10.12", more: [Docker(), Vpn("10.9.0.3")])]));
        Assert.Equal(2, site.Nets.Count(n => n.Name == "172.17.0.0/16" && n.Devices.Count == 1));
        Assert.Equal(2, Assert.Single(site.Nets, n => n.Name == "10.9.0.0/24").Devices.Count);
        Assert.Equal(site.Nets.Count, site.Nets.Select(n => n.Key).Distinct().Count());
        // Ein virtuelles Netz macht aus einem Gerät ohne Adresse keines mit.
        Assert.Empty(site.Loose);
    }

    [Fact]
    public void Devices_without_address_are_listed_apart()
    {
        var bare = new TopoNode(Guid.NewGuid(), null, true, false, false, null, null, []);
        var named = new TopoNode(Guid.NewGuid(), null, false, false, false, null, null, [new("drucker.example", 0, null, false, "")]);
        var site = Assert.Single(Build([bare, named]));
        Assert.Equal([bare.Id, named.Id], site.Loose);
        Assert.Empty(site.Nets);
        Assert.Null(site.Line);
    }

    [Fact]
    public void Same_net_at_two_sites_has_two_keys()
    {
        var a = TopologyBuilder.Sites(null, "a", "A", [Agent("192.168.1.10", gateway: "192.168.1.1")], []).Single();
        var b = TopologyBuilder.Sites(null, "b", "B", [Agent("192.168.1.10", gateway: "192.168.1.1")], []).Single();
        Assert.NotEqual(a.Nets[0].Key, b.Nets[0].Key);
        Assert.NotEqual(a.Routers[0].Key, b.Routers[0].Key);
    }

    [Fact]
    public void Virtual_adapters_are_recognized()
    {
        Assert.True(TopologyBuilder.IsVirtual(Nic("docker0")));
        Assert.True(TopologyBuilder.IsVirtual(Nic("Ethernet 3", "VirtualBox Host-Only Ethernet Adapter")));
        Assert.True(TopologyBuilder.IsVirtual(Nic("tun0", type: "tunnel")));
        // Die Karte mit der Standardroute zählt immer, auch hinter einem virtuellen Switch von Hyper-V. In einer VM ist deren Karte die echte.
        Assert.False(TopologyBuilder.IsVirtual(Nic("vEthernet (Extern)", "Hyper-V Virtual Ethernet Adapter", primary: true)));
        Assert.False(TopologyBuilder.IsVirtual(Nic("Ethernet", "Microsoft Hyper-V Network Adapter")));
        Assert.False(TopologyBuilder.IsVirtual(Nic("vmbr1")));
    }

    [Fact]
    public void Old_agents_without_masks_still_have_addresses()
    {
        var hardware = new HardwareDto(null, [Nic("Ethernet", primary: true, prefixes: null, addresses: ["fe80::1", "169.254.3.4", "192.168.10.5"]), Nic("Alt", up: false, addresses: ["10.1.1.1"])], null, null, null);
        Assert.Equal(new TopoAddress("192.168.10.5", 0, "192.168.10.1", false, "Ethernet"), Assert.Single(TopologyBuilder.AddressesOf(hardware, [])));
        Assert.Equal("10.2.0.4", Assert.Single(TopologyBuilder.AddressesOf(null, [new("eth0", "", ["127.0.0.1", "10.2.0.4"], true)])).Ip);
    }

    [Fact]
    public void Moves_are_kept_per_view_and_cleaned()
    {
        var json = TopologyMoves.Set(null, "all", new() { ["a"] = [10, -20], ["b"] = [0, 0], ["c"] = [1], ["d"] = [999999, 1], [new string('x', 200)] = [1, 1] });
        var all = TopologyMoves.Parse(json)["all"];
        Assert.Equal([10, -20], all["a"]);
        Assert.Equal(20000, all["d"][0]);
        Assert.Equal(2, all.Count);
        Assert.Null(TopologyMoves.Set(json, "all", null));
        Assert.Empty(TopologyMoves.Parse("kaputt"));
    }
}
