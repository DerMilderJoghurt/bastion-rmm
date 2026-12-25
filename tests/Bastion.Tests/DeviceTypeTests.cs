using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Remote;
using Bastion.Server.Search;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Firewall, Router und NAS mit Agent (ab 0.82.1).</summary>
public class DeviceTypeTests
{
    private static SystemDetailsDto Details(string? maker = null, string? model = null, string? virtualization = VirtualKinds.None)
        => new(maker, model, null, null, "Server", null, null, null, null, null, true, null, virtualization);

    [Theory]
    [InlineData("opnsense", "Firewall")]
    [InlineData("pfsense", "Firewall")]
    [InlineData("openwrt", "Router")]
    [InlineData("synology", "NAS")]
    [InlineData("qnap", "NAS")]
    [InlineData("unraid", "NAS")]
    [InlineData("truenas", "NAS")]
    [InlineData("alpine", null)]
    [InlineData("freebsd", null)]
    [InlineData(null, null)]
    public void KnowsTheSystem(string? system, string? expected) => Assert.Equal(expected, DeviceTypes.Of("linux", system, Details()));

    [Theory]
    [InlineData("linux", "UGREEN", "Beispiel 4-Bay", VirtualKinds.None, "NAS")]
    [InlineData("linux", "ASUSTOR Inc.", null, VirtualKinds.None, "NAS")]
    [InlineData("linux", "Synology Inc.", "VirtualDSM", null, null)]
    [InlineData("linux", "Synology", "Beispiel", VirtualKinds.Kvm, null)]
    [InlineData("windows", "UGREEN", null, VirtualKinds.None, null)]
    [InlineData("linux", "Dell Inc.", null, VirtualKinds.None, null)]
    public void KnowsMakersOfNas(string platform, string maker, string? model, string? virtualization, string? expected)
        => Assert.Equal(expected, DeviceTypes.Of(platform, null, Details(maker, model, virtualization)));

    [Theory]
    [InlineData("freebsd", "Firewall", null, "Netzwerkgerät mit Agent", "firewall")]
    [InlineData("linux", "Router", null, "Netzwerkgerät mit Agent", "router")]
    [InlineData("linux", "NAS", null, "Netzwerkgerät mit Agent", "nas")]
    [InlineData("linux", "NAS", "Server", "Server", "server")]
    [InlineData("linux", "NAS", "Workstation", "Workstation", "workstation")]
    [InlineData("linux", "NAS", "Netzwerkgerät", "Netzwerkgerät mit Agent", "nas")]
    [InlineData("windows", "Workstation", "Netzwerkgerät mit Agent", "Netzwerkgerät mit Agent", "other")]
    [InlineData("linux", "Server", null, "Server", "server")]
    [InlineData("linux", null, null, "Server", "server")]
    [InlineData("windows", "Laptop", null, "Workstation", "workstation")]
    public void ChosenTypeWins(string platform, string? detected, string? chosen, string expected, string kind)
    {
        var agent = new AgentEntity { OsPlatform = platform, DeviceType = detected, DeviceTypeOverride = chosen };
        Assert.Equal(expected, agent.EffectiveDeviceType);
        Assert.Equal(kind, NetworkDeviceKinds.ForAgent(agent).Key);
    }

    [Fact]
    public void AgentDevicesAreTheirOwnClass()
    {
        var firewall = new AgentEntity { OsPlatform = "freebsd", DeviceType = "Firewall" };
        Assert.True(firewall.Watched);
        Assert.Equal(RemoteFunctions.AgentNetwork, RemoteFunctions.GroupOf(firewall));
        Assert.Equal(["Linux", "Netzwerkgerät mit Agent"], AssignmentLoader.ClassesOf("freebsd", "Firewall", null));
        Assert.Equal(["Linux", "Server"], AssignmentLoader.ClassesOf("linux", "NAS", "Server"));
        Assert.Equal("netagent", Bastion.Server.CustomFields.CustomFieldRules.KindOf(firewall));
        // Die Alarmübersicht hat nur, was der Agent erkannt hat.
        Assert.Equal("netagent", Bastion.Server.CustomFields.CustomFieldRules.KindOf("linux", "NAS"));
    }

    [Theory]
    [InlineData("in", "Server, Netzwerkgerät mit Agent", true, true, false)]
    [InlineData("notin", "Server, Netzwerkgerät mit Agent", false, false, true)]
    [InlineData("eq", "Server", true, false, false)]
    [InlineData("eq", "Netzwerkgerät", false, false, true)]
    [InlineData("neq", "Netzwerkgerät mit Agent", true, false, true)]
    public void ConditionsKeepTheFourApart(string cmp, string value, bool server, bool nas, bool printer)
    {
        var node = AssignmentFilter.Sanitize(new() { Op = "and", Items = [new() { Field = "class", Cmp = cmp, Value = value }] });
        RuleDefinition rule = new(Guid.NewGuid(), "x", AllCustomers: true, new HashSet<Guid>(), new HashSet<Guid>(), node);
        bool Hit(params string[] classes) => new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [rule.Id] = rule }).Matches(rule, new(Guid.NewGuid(), "x", classes, "", null, null, null, [], null, null, null, null, [], []));
        Assert.Equal((server, nas, printer), (Hit("Linux", "Server"), Hit([.. AssignmentLoader.ClassesOf("linux", "NAS", null)]), Hit(NetworkDeviceKinds.Class)));
    }

    [Fact]
    public void OldFilesMeanBothWithServer()
    {
        const string Rule = """{"format":"bastion-assignments","version":1,"items":[{"name":"Alle","rules":[{"filter":{"op":"and","items":[{"field":"class","cmp":"neq","value":"Server"}]}}]}]}""";
        FilterNode Of(string json) => AssignmentTransfer.Parse(json).File!.Items![0].Rules![0].Filter!.Items![0];
        Assert.Equal(("notin", "Server, Netzwerkgerät mit Agent"), (Of(Rule).Cmp, Of(Rule).Value));
        Assert.Equal(("neq", "Server"), (Of(Rule.Replace("\"version\":1", "\"version\":2")).Cmp, Of(Rule.Replace("\"version\":1", "\"version\":2")).Value));
    }

    [Fact]
    public void OldRemoteRulesCoverThemLikeServers()
    {
        var old = RemoteRule.Parse("""{"allow":{"s.shell":false,"w.files":false}}""")!;
        Assert.Equal(["a.shell", "s.shell", "w.files"], old.Allow!.Keys.Order());
        // Einmal gespeichert, gilt nur noch, was für sie selbst dasteht.
        Assert.Equal(["s.shell"], RemoteRule.Parse((old with { Allow = new Dictionary<string, bool> { ["s.shell"] = false } }).ToJson())!.Allow!.Keys);
    }

    [Theory]
    [InlineData("NAS", null, "NAS")]
    [InlineData("NAS", "Server", "NAS")]
    [InlineData("Firewall", null, "Firewall")]
    [InlineData("Server", "Netzwerkgerät", "Netzwerkgerät")]
    [InlineData("Server", null, "Notebook")]
    public void NasIsNoNotebook(string detected, string? chosen, string expected)
    {
        // Gehäuse 9 ist ein Laptop, so meldet es manches NAS.
        var agent = new AgentEntity { OsPlatform = "linux", DeviceType = detected, DeviceTypeOverride = chosen };
        var view = DeviceOverview.From(agent, new(new(null, 4, 4, 1, null, null, null, null, null, null, null, 9), [], null, null, null), []);
        Assert.Equal((expected, expected), (view.FormFactor, view.SystemType));
    }

    private static NicDto Card(string name, string mac, string ip, string? gateway = null, string? label = null, string type = "Ethernet")
        => new(name, label, type, true, mac, [ip], gateway is null ? [] : [gateway], [], 0, false, null, gateway is not null, [24]);

    private static DeviceOverview Look(string type, params NicDto[] cards) => DeviceOverview.From(new() { OsPlatform = "freebsd", DeviceType = type }, new(null, cards, null, null, null), []);

    [Fact]
    public void FirewallShowsItsLanAddress()
    {
        NicDto wan = Card("igc0", "02:00:00:00:00:01", "198.51.100.20", "198.51.100.1", "WAN"), guests = Card("vlan040", "02:00:00:00:00:02", "10.0.40.1", null, "Gäste", "VLAN"),
            other = Card("igc2", "02:00:00:00:00:03", "10.0.90.1", null, "Labor"), lan = Card("igc1", "02:00:00:00:00:04", "10.0.10.1", null, "LAN"), vpn = Card("wg0", "", "10.99.0.1", null, "LAN", "VPN");
        var view = Look("Firewall", wan, vpn, guests, other, lan);
        Assert.Equal(("10.0.10.1", "02:00:00:00:00:04", "198.51.100.1"), (view.PrivateIp, view.Mac, view.Gateway));
        // Heißt keine „LAN“, zählt die erste echte Karte ohne Gateway.
        Assert.Equal("10.0.90.1", Look("Firewall", wan, vpn, guests, other).PrivateIp);
        // Hinter einem anderen Router ist auch das WAN privat.
        Assert.Equal("10.0.10.1", Look("Router", Card("eth1", "02:00:00:00:00:05", "10.0.0.2", "10.0.0.1"), Card("br-lan", "02:00:00:00:00:06", "10.0.10.1", null, null, "Bridge")).PrivateIp);
        // Ein gewöhnliches Gerät geht über seine eine Karte hinaus.
        Assert.Equal("10.0.0.2", Look("Server", Card("eth1", "02:00:00:00:00:07", "10.0.10.1"), Card("eth0", "02:00:00:00:00:08", "10.0.0.2", "10.0.0.1")).PrivateIp);
    }

    [Fact]
    public void PublicAddressIsNeverPrivate()
    {
        var view = Look("Server", Card("eth0", "02:00:00:00:00:01", "203.0.113.9", "203.0.113.1"), Card("docker0", "02:00:00:00:00:02", "172.17.0.1", null, null, "Bridge"));
        Assert.Equal((null, "02:00:00:00:00:01"), (view.PrivateIp, view.Mac));
        Assert.Null(Bastion.Server.Pages.IndexModel.LanIp("""[{"Name":"eth0","Mac":"","IPv4":["203.0.113.9"],"Up":true}]"""));
        Assert.Equal("10.0.10.1", Bastion.Server.Pages.IndexModel.LanIp("""[{"Name":"igc0","Mac":"","IPv4":["198.51.100.20"],"Up":true},{"Name":"igc1","Mac":"","IPv4":["10.0.10.1"],"Up":true}]"""));
    }

    [Fact]
    public void ListsStartWithTheLan()
    {
        List<NetworkAdapterDto> network = [new("eth1", "02:00:00:00:00:01", ["10.0.0.2"], true), new("br-lan", "02:00:00:00:00:02", ["10.0.10.1"], true)];
        Assert.Equal(["br-lan", "eth1"], DeviceOverview.LanFirst(network, [Card("eth1", "", "10.0.0.2", "10.0.0.1"), Card("br-lan", "", "10.0.10.1")]).Select(n => n.Name));
        Assert.Equal(["eth1", "br-lan"], DeviceOverview.LanFirst(network, null).Select(n => n.Name));
    }

    [Theory]
    [InlineData("nas", new[] { "NAS" })]
    [InlineData("Netzwerkgerät", new[] { "NAS", "Firewall", "Router", "Netzwerkgerät mit Agent", "Netzwerkgerät" })]
    [InlineData("drucker", new string[0])]
    public void SearchFindsTheKind(string word, string[] expected)
        => Assert.Equal(expected, new SearchWord(word, "", new Dictionary<Guid, string>(), SearchWords.KindsWith(word)).NetworkTypes);
}
