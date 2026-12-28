using System.IO.Compression;
using System.Net;
using Bastion.Agent.Discovery;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Router über TR-064 steuern (ab 0.66.0).</summary>
public class RouterControlTests
{
    private static readonly string[] Everything = [Tr064Actions.Reboot, Tr064Actions.Reconnect, Tr064Actions.Wlan, Tr064Actions.Wake, Tr064Actions.Block, Tr064Actions.UpdateSearch,
        Tr064Actions.UpdateInstall, Tr064Actions.Backup, Tr064Actions.ForwardAdd, Tr064Actions.ForwardRemove, Tr064Actions.Plug];

    private static Tr064Dto Router(bool own = true, params string[] actions) => new("Musterbox", null, "Musterbox 7000", "1.0",
        Hosts: [new("Drucker", "192.0.2.11", "02:00:00:00:00:01", true, "Ethernet", false)],
        Features: new(actions.Length > 0 ? actions : Everything, [new(0, "Büro", true, false, "2400", "6"), new(2, "Gast", false, true, null, null)], new(false, null, "NoUpdate"),
            [new(null, 443, "TCP", 8443, "192.0.2.20", true, "Web")], [new("11657 0000001", "Lampe", true, true, 4.2)], own));

    private static readonly NetworkDeviceEntity Device = new() { Host = "router.example", Ip = "192.0.2.1", Mac = "02-00-00-00-00-aa" };

    private static RouterControl.Order Good(RouterInput input, Tr064Dto? router = null)
    {
        var (order, error) = RouterControl.Check(input, router ?? Router(), Device);
        Assert.Null(error);
        return order!;
    }

    private static string Bad(RouterInput input, Tr064Dto? router = null)
    {
        var (order, error) = RouterControl.Check(input, router ?? Router(), Device);
        Assert.Null(order);
        return error!;
    }

    [Fact]
    public void OnlyWhatTheRouterOffers()
    {
        var little = Router(actions: Tr064Actions.Reboot);
        Assert.Equal("Neustart", Good(new() { Action = Tr064Actions.Reboot }, little).What);
        Assert.All(Everything.Skip(1), a => Assert.Contains("bietet dieser Router nicht an", Bad(new() { Action = a }, little)));
        Bad(new() { Action = "factoryreset" });
        Bad(new());
        Assert.Contains("bietet", RouterControl.Check(new() { Action = Tr064Actions.Reboot }, Router() with { Features = null }, Device).Error);
        Assert.NotNull(RouterControl.Check(new() { Action = Tr064Actions.Reboot }, null, Device).Error);
    }

    [Fact]
    public void TheRouterItselfCannotBeBlocked()
    {
        var router = Router() with { Hosts = [new("Musterbox", "192.0.2.1", null, true, null, false), new("Musterbox", "198.51.100.1", "02:00:00:00:00:AA", true, null, false), new(null, "192.0.2.11", null, true, null, false)] };
        RouterInput Block(string ip, bool on = true) => new() { Action = Tr064Actions.Block, Ip = ip, On = on };
        Assert.Contains("Router selbst", Bad(Block("192.0.2.1"), router));
        Assert.Contains("Router selbst", Bad(Block("198.51.100.1"), router));
        Good(Block("192.0.2.11"), router);
        Good(Block("192.0.2.1", on: false), router); // eine alte Sperre lässt sich aufheben
    }

    [Fact]
    public void OnlyDevicesTheRouterKnows()
    {
        Assert.Equal("Gerät wecken: „Drucker“", Good(new() { Action = Tr064Actions.Wake, Mac = "02:00:00:00:00:01" }).What);
        Bad(new() { Action = Tr064Actions.Wake, Mac = "02:00:00:00:00:99" });
        var block = Good(new() { Action = Tr064Actions.Block, Ip = "192.0.2.11", On = true });
        Assert.Equal(("192.0.2.11", "1", "Internet sperren: „Drucker“"), (block.Args["ip"], block.Args["on"], block.What));
        Bad(new() { Action = Tr064Actions.Block, Ip = "192.0.2.99", On = true });
        Assert.Equal("Gast-WLAN „Gast“ einschalten", Good(new() { Action = Tr064Actions.Wlan, Index = 2, On = true }).What);
        Bad(new() { Action = Tr064Actions.Wlan, Index = 1 });
        Assert.Equal("Steckdose „Lampe“ ausschalten", Good(new() { Action = Tr064Actions.Plug, Plug = "11657 0000001" }).What);
        Bad(new() { Action = Tr064Actions.Plug, Plug = "x" });
    }

    [Fact]
    public void UpdateNeedsOneToInstall()
    {
        Assert.Contains("kein neues Update", Bad(new() { Action = Tr064Actions.UpdateInstall }));
        var router = Router();
        Assert.Contains("8.50", Good(new() { Action = Tr064Actions.UpdateInstall }, router with { Features = router.Features! with { Update = new(true, "8.50", "UpdateAvailable") } }).What);
    }

    private static RouterInput Add(string? ports, string? client = null, int? inside = null, string protocol = "TCP")
        => new() { Action = Tr064Actions.ForwardAdd, Ports = ports, Internal = inside, Client = client, Protocol = protocol };

    [Fact]
    public void ForwardsCheckTargetAndPorts()
    {
        var own = Good(Add("8080", inside: 80));
        Assert.Contains("überwachende Gerät", own.What);
        Assert.Null(own.Target);
        var other = Good(Add("8080", " 192.0.2.30 "));
        Assert.Equal(("192.0.2.30", "192.0.2.30", "8080"), (other.Args["client"], other.Target, other.Args["internal"]));
        foreach (var client in new[] { "nas", "5", "0.0.0.0", "127.0.0.1", "224.0.0.1", "255.255.255.255", "2001:db8::1" }) Bad(Add("8080", client));
        foreach (var ports in new[] { null, "", "0", "65536", "-5", "5-", "10-5", "1-2-3", "abc", "+5" }) Bad(Add(ports));
        Bad(Add("8080", inside: 0));
        Assert.Contains("192.0.2.20", Bad(Add("440-450")));
        Good(Add("443", protocol: "UDP"));
    }

    [Fact]
    public void RangesHaveALimit()
    {
        var order = Good(Add("5000 - 5010", inside: 6000));
        Assert.Equal(("5000", "6000", "11"), (order.Args["external"], order.Args["internal"], order.Args["count"]));
        Assert.Contains("TCP 5000-5010 an das überwachende Gerät, Port 6000-6010", order.What);
        Assert.Equal("64", Good(Add("5000-5063")).Args["count"]);
        Assert.Contains("höchstens 64", Bad(Add("5000-5064")));
        Bad(Add("5000-5010", inside: 65530));
    }

    [Fact]
    public void NeighbouringForwardsAreShownAndRemovedTogether()
    {
        Tr064ForwardDto F(int external, int inside, string protocol = "TCP", string client = "192.0.2.20") => new(null, external, protocol, inside, client, true, "Spiel");
        Tr064ForwardDto[] all = [F(5002, 6002), F(5000, 6000), F(5001, 6001), F(5000, 6000, "UDP"), F(5001, 6001, "UDP"), F(5003, 7000), F(5004, 7001, client: "192.0.2.21")];
        Assert.Equal(["TCP 5000-5002>6000-6002", "UDP 5000-5001>6000-6001", "TCP 5003>7000", "TCP 5004>7001"], PortForwards.Group(all).Select(r => $"{r.First.Protocol} {r.External}>{r.Internal}"));
        var router = Router();
        router = router with { Features = router.Features! with { Forwards = all } };
        RouterInput Remove(int external, int? count) => new() { Action = Tr064Actions.ForwardRemove, External = external, Count = count, Protocol = "TCP" };
        var order = Good(Remove(5000, 3), router);
        Assert.Equal(("5000", "3", "192.0.2.20"), (order.Args["external"], order.Args["count"], order.Target));
        // Hat sich der Bereich inzwischen geändert, wird nichts davon entfernt.
        Bad(Remove(5000, 2), router);
        Bad(Remove(5001, 1), router);
        Good(Remove(5003, null), router);
    }

    [Fact]
    public void TargetsAreMatchedToTheirAgents()
    {
        Guid site = Guid.NewGuid(), elsewhere = Guid.NewGuid(), monitor = Guid.NewGuid(), nas = Guid.NewGuid(), twin = Guid.NewGuid();
        PortForwards.Owner[] owners =
        [
            new(monitor, "server-01", "0.64.0", site, true, [("192.0.2.5", "020000000005")]),
            new(twin, "nas-filiale", "0.64.0", elsewhere, true, [("192.0.2.20", "020000000099"), ("192.0.2.40", "020000000098")]),
            new(nas, "nas-01", "0.64.0", site, true, [("192.0.2.20", "020000000020"), ("192.0.2.41", "020000000021")]),
        ];
        var router = Router() with { Hosts = [new("alt", "192.0.2.20", "02:00:00:00:00:20", true, null), new("drucker", "192.0.2.11", "02:00:00:00:00:01", true, null), new(null, "192.0.2.5", "02:00:00:00:00:05", true, null)] };
        ForwardTarget Find(string ip) => PortForwards.Targets(owners, monitor, router, ip).Single(t => t.Ip == ip);
        Assert.Equal((nas, "nas-01", false), (Find("192.0.2.20").Agent, Find("192.0.2.20").Name, Find("192.0.2.20").Monitor));
        Assert.True(Find("192.0.2.5").Monitor);
        Assert.Null(Find("192.0.2.11").Agent);
        // Kennt der Router die Adresse nicht, zählt nur der eigene Standort.
        Assert.Null(Find("192.0.2.40").Agent);
        Assert.Equal(nas, Find("192.0.2.41").Agent);
    }

    [Fact]
    public void TheTargetsOwnAgentAsksTheRouter()
    {
        var agent = Guid.NewGuid();
        var one = Good(Add("8080", "192.0.2.20"));
        var many = Good(Add("8080-8081", "192.0.2.20"));
        ForwardTarget T(bool online = true, string version = "0.64.0", bool monitor = false) => new("192.0.2.20", "nas-01", agent, version, online, monitor);
        Assert.Equal(agent, RouterControl.Choose(one, T(version: "0.63.0"), "0.64.0").Route!.Via);
        Assert.Contains("0.64.0", RouterControl.Choose(many, T(version: "0.63.0"), "0.64.0").Error);
        Assert.Contains("offline", RouterControl.Choose(one, T(online: false), "0.64.0").Error);
        Assert.Equal(new RouterControl.Route(null, null), RouterControl.Choose(one, T(monitor: true), "0.63.0").Route);
        Assert.Contains("überwachende", RouterControl.Choose(many, T(monitor: true), "0.63.0").Error);
        // Ohne Agent am Ziel: versuchen und einen Fehler erklären.
        Assert.Contains("AVM", RouterControl.Choose(one, new("192.0.2.11", null, null, null, false, false), "0.64.0").Route!.Hint);
        Assert.Null(RouterControl.Choose(one, null, "0.64.0").Route!.Hint);
        // Entfernen geht notfalls über das überwachende Gerät.
        var remove = Good(new() { Action = Tr064Actions.ForwardRemove, External = 443, Protocol = "TCP" });
        Assert.Null(RouterControl.Choose(remove, T(online: false), "0.64.0").Route!.Via);
        Assert.Equal(agent, RouterControl.Choose(remove, T(), "0.64.0").Route!.Via);
    }

    [Fact]
    public void BackupPasswordStaysOutOfTheLog()
    {
        Bad(new() { Action = Tr064Actions.Backup, Password = "kurz" });
        var order = Good(new() { Action = Tr064Actions.Backup, Password = "lang-genug" });
        Assert.Equal("lang-genug", order.Args["password"]);
        Assert.DoesNotContain("lang-genug", order.What);
    }

    [Fact]
    public void BackupIsUnpackedWithALimit()
    {
        static string Pack(byte[] data)
        {
            using var packed = new MemoryStream();
            using (var zip = new GZipStream(packed, CompressionLevel.Fastest)) zip.Write(data);
            return Convert.ToBase64String(packed.ToArray());
        }
        Assert.Equal([1, 2, 3], RouterControl.Unpack(Pack([1, 2, 3])));
        Assert.Null(RouterControl.Unpack(Pack(new byte[9 * 1024 * 1024])));
        Assert.Null(RouterControl.Unpack("kein base64"));
        Assert.Null(RouterControl.Unpack(Convert.ToBase64String([1, 2, 3])));
        Assert.Null(RouterControl.Unpack(null));
    }

    [Fact]
    public void ControlNeedsItsOwnRightAndANewAgent()
    {
        Assert.DoesNotContain(Permissions.All, p => p.Old != "routers.control" && p.Implies.Any(i => Permissions.Find(i)!.Old == "routers.control"));
        Assert.All(Permissions.All.Where(p => p.Old == "routers.control"), p => Assert.True(p.CustomerScoped));
        Assert.Equal(AgentFeatures.NetControlMinVersion, AgentFeatures.MinVersionFor(AgentActions.NetControl, new Dictionary<string, string>()));
    }

    // ---------- Agent ----------

    [Fact]
    public void EnvelopeEscapesValuesAndCarriesTheToken()
    {
        var plain = Tr064Client.Envelope("urn:dslforum-org:service:Hosts:1", "Test", null, ("NewName", "<a&b>"));
        Assert.Equal("<a&b>", Tr064Client.Parse(plain)!.Descendants().Single(e => e.Name.LocalName == "NewName").Value);
        Assert.DoesNotContain("Header", plain);
        var token = Tr064Client.Parse(Tr064Client.Envelope("urn:dslforum-org:service:Hosts:1", "Test", "abc"))!.Descendants().Single(e => e.Name.LocalName == "token");
        Assert.Equal(("abc", "avm.de"), (token.Value, token.Name.NamespaceName));
    }

    [Fact]
    public void ErrorsAndActionsAreRead()
    {
        Assert.Equal(866, Tr064Client.ErrorCode(Tr064Client.Parse("<e><detail><UPnPError xmlns=\"urn:dslforum-org:control-1-0\"><errorCode>866</errorCode></UPnPError></detail></e>")));
        Assert.Equal(0, Tr064Client.ErrorCode(null));
        Assert.Contains("Fehler 999", Tr064Client.Explain(999));
        // Die Namen der Parameter zählen nicht als Aktion.
        Assert.Equal(["Reboot"], Tr064Client.ActionNames(Tr064Client.Parse("<scpd><actionList><action><name>Reboot</name><argumentList><argument><name>NewX</name></argument></argumentList></action></actionList></scpd>")));
        Assert.Empty(Tr064Client.ActionNames(null));
    }

    [Theory]
    [InlineData("LOCATION: http://192.0.2.1:5000/desc.xml\r\nST: urn:dslforum-org:device:InternetGatewayDevice:1", true)]
    [InlineData("location: http://192.0.2.1:5000/desc.xml\r\nst: urn:dslforum-org:device:InternetGatewayDevice:1", true)]
    [InlineData("LOCATION: http://192.0.2.2:5000/desc.xml\r\nST: urn:dslforum-org:device:InternetGatewayDevice:1", false)]
    [InlineData("LOCATION: http://192.0.2.1:5000/desc.xml\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1", false)]
    [InlineData("LOCATION: file:///etc/passwd\r\nST: urn:dslforum-org:device:InternetGatewayDevice:1", false)]
    [InlineData("ST: urn:dslforum-org:device:InternetGatewayDevice:1", false)]
    public void TheDescriptionMustBeOnTheSameDevice(string reply, bool ok)
        => Assert.Equal(ok, Tr064Client.Location("HTTP/1.1 200 OK\r\n" + reply + "\r\n\r\n", IPAddress.Parse("192.0.2.1")) is not null);
}
