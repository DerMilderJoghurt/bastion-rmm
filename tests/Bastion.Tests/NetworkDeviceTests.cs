using Bastion.Agent.Discovery;
using Bastion.Agent.Uninstall;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Pages;
using Bastion.Shared.Contracts;
using Lextm.SharpSnmpLib;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Tests;

/// <summary>Netzwerkgeräte ohne Agent (ab 0.66.0).</summary>
public class NetworkDeviceTests
{
    private static readonly DateTimeOffset At = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Customer = Guid.NewGuid();

    private static NetworkDeviceInput Input(Action<NetworkDeviceInput>? change = null)
    {
        var input = new NetworkDeviceInput { Customer = Customer, Name = "Switch Keller", Host = "192.0.2.10", Kind = "switch", Ping = true, Snmp = true, Community = "geheim", AutoRefresh = true };
        change?.Invoke(input);
        return input;
    }

    private static NetworkDeviceEntity Device() => new() { Id = Guid.NewGuid(), CustomerId = Customer, Host = "192.0.2.10", Ping = true, Snmp = true, AutoRefresh = true, RefreshMinutes = 15 };

    [Fact]
    public void Walk_limit_is_kept_with_the_device()
    {
        var d = Device();
        Assert.True(d is { SnmpWalkMax: 100_000, SnmpWalkVendor: true });
        Assert.Null(Input(i => (i.SnmpWalkMax, i.SnmpWalkVendor) = (50_000, false)).Apply(d, new(), out _));
        Assert.True(d is { SnmpWalkMax: 50_000, SnmpWalkVendor: false });
        Assert.Contains("100.000", Input(i => i.SnmpWalkMax = 100_001).Apply(d, new(), out _));
        Assert.NotNull(Input(i => i.SnmpWalkMax = 99).Apply(d, new(), out _));
    }

    private static SnmpInterfaceDto Port(int index, ulong? bytesIn, ulong? bytesOut, bool wide = true, long speed = 1_000_000_000)
        => new(index, $"Port {index}", null, 6, speed, null, true, "up", bytesIn, bytesOut, wide, 0, 0, 0, 0);

    private static NetworkDeviceData Data(int seconds, long uptime, params SnmpInterfaceDto[] ports)
        => new(new("switch", null, uptime, null, null, null, At.AddSeconds(seconds)), ports, null);

    private static NetDeviceResult Result(double? ping = null, bool snmp = false, string? snmpError = null, NetworkDeviceData? data = null)
        => new(Guid.Empty, "192.0.2.10", "02:00:00:00:00:01", ping, snmp, snmpError, false, null, data?.System, data?.Interfaces);

    // ---------- Eingaben ----------

    [Theory]
    [InlineData("192.0.2.10", "192.0.2.10")]
    [InlineData(" NAS.Beispiel.local. ", "nas.beispiel.local")]
    [InlineData("drucker_1", "drucker_1")]
    [InlineData("192.0.2.300", null)]
    [InlineData("192.0.2", null)]
    [InlineData("127.0.0.1", null)]
    [InlineData("localhost", null)]
    [InlineData("0.0.0.0", null)]
    [InlineData("224.0.0.1", null)]
    [InlineData("http://192.0.2.10", null)]
    [InlineData("192.0.2.10:8080", null)]
    [InlineData("nas; rm", null)]
    [InlineData("", null)]
    public void HostsAreAddressesOrNames(string text, string? expected) => Assert.Equal(expected, NetworkDeviceInput.NormalizeHost(text));

    [Fact]
    public void InvalidInputIsExplained()
    {
        string? Try(Action<NetworkDeviceInput> change) => Input(change).Apply(Device(), new(), out _);
        Assert.Null(Try(_ => { }));
        Assert.Contains("Namen", Try(i => i.Name = " "));
        Assert.Contains("Port", Try(i => i.WebPort = 70000));
        Assert.Contains("Community", Try(i => i.Community = ""));
        Assert.Contains("Intervall", Try(i => i.RefreshMinutes = 1));
        Assert.Contains("SNMP-Benutzer", Try(i => i.SnmpVersion = "3"));
        Assert.Contains("Anmeldung", Try(i => (i.SnmpVersion, i.SnmpUser, i.AuthPassword) = ("3", "lesen", "kurz")));
        Assert.Contains("Verschlüsselung", Try(i => (i.SnmpVersion, i.SnmpUser, i.AuthPassword) = ("3", "lesen", "lang-genug")));
        Assert.Null(Try(i => (i.SnmpVersion, i.SnmpUser, i.SnmpLevel) = ("3", "lesen", SnmpOptions.NoAuth)));
    }

    [Fact]
    public void StoredPasswordsStayOnlyForTheSameTarget()
    {
        var old = new DeviceSecrets(Community: "alt");
        Assert.Null(Input(i => i.Community = "").Apply(Device(), old, out var kept));
        Assert.Equal("alt", kept.Community);
        // Andere Adresse oder anderer Kunde: Das Kennwort darf nicht dorthin geschickt werden.
        Assert.NotNull(Input(i => (i.Community, i.Host) = ("", "192.0.2.99")).Apply(Device(), old, out _));
        Assert.NotNull(Input(i => (i.Community, i.Customer) = ("", Guid.NewGuid())).Apply(Device(), old, out _));
    }

    [Fact]
    public void UnusedPasswordsAreForgottenAndANewTargetStartsFresh()
    {
        var device = Device();
        (device.Online, device.DataJson, device.Mac) = (true, "{}", "02:00:00:00:00:01");
        Assert.Null(Input(i => (i.Snmp, i.Host) = (false, "192.0.2.11")).Apply(device, new("alt", "a", "b", "c"), out var secrets));
        Assert.Equal(new DeviceSecrets(), secrets);
        Assert.Equal((null, null, null), (device.Online, device.DataJson, device.Mac));
    }

    [Theory]
    [InlineData(443, "auto", "https://nas")]
    [InlineData(80, "auto", "http://nas")]
    [InlineData(8080, "auto", "http://nas:8080")]
    [InlineData(5001, "auto", "https://nas:5001")]
    [InlineData(80, "https", "https://nas:80")]
    [InlineData(443, "http", "http://nas:443")]
    public void WebAddress(int port, string scheme, string expected)
        => Assert.Equal(expected, NetworkDeviceInput.WebUrl(new() { Host = "nas", WebPort = port, WebScheme = scheme }));

    [Fact]
    public void SecretsAreEncryptedPerDevice()
    {
        var store = new NetworkDeviceSecrets(new EphemeralDataProtectionProvider());
        var (a, b) = (Device(), Device());
        store.Write(a, new(Community: "geheim"));
        Assert.DoesNotContain("geheim", a.Secrets);
        Assert.Equal("geheim", store.Read(a).Community);
        b.Secrets = a.Secrets;
        Assert.Null(store.Read(b).Community);
        store.Write(a, new());
        Assert.Null(a.Secrets);
    }

    // ---------- Verkehr ----------

    [Fact]
    public void TrafficIsTheAverageBetweenTwoReadings()
    {
        var before = Data(0, 100, Port(1, 1000, 500), Port(2, 5, 5));
        var rate = Assert.Single(NetworkTraffic.Between(before, Data(10, 110, Port(1, 11_000, 1_750))));
        Assert.Equal(new TrafficRate(1, 8000, 1000), rate);
        Assert.Equal([rate], NetworkTraffic.Parse(NetworkTraffic.Serialize([rate])));
        Assert.Empty(NetworkTraffic.Parse("kaputt"));
    }

    [Fact]
    public void TrafficIgnoresRestartsAndImpossibleJumps()
    {
        Assert.Empty(NetworkTraffic.Between(null, Data(0, 100, Port(1, 1, 1))));
        Assert.Empty(NetworkTraffic.Between(Data(0, 100, Port(1, 1000, 1000)), Data(10, 5, Port(1, 2000, 2000))));
        Assert.Empty(NetworkTraffic.Between(Data(0, 100, Port(1, 1000, 1000)), Data(10, 110, Port(1, 500, 2000)))); // 64 Bit läuft nicht über
        Assert.Empty(NetworkTraffic.Between(Data(0, 100, Port(1, 0, 0, speed: 1_000_000)), Data(1, 101, Port(1, 10_000_000, 0, speed: 1_000_000))));
        Assert.Equal(8 * 1000 / 10, Assert.Single(NetworkTraffic.Between(Data(0, 100, Port(1, uint.MaxValue - 499, 0, wide: false)), Data(10, 110, Port(1, 500, 0, wide: false)))).In);
    }

    // ---------- Status ----------

    [Fact]
    public void OneMissedAnswerIsNotOffline()
    {
        var device = Device();
        NetworkDeviceMonitor.Store(device, Result(ping: 1.5), false, At);
        Assert.Equal((true, At), (device.Online, device.LastSeenUtc));
        NetworkDeviceMonitor.Store(device, Result(), false, At.AddMinutes(1));
        Assert.True(device.Online);
        NetworkDeviceMonitor.Store(device, Result(), false, At.AddMinutes(2));
        Assert.False(device.Online);
        Assert.Equal(At, device.LastSeenUtc);
        NetworkDeviceMonitor.Store(device, Result(snmp: true), false, At.AddMinutes(3));
        Assert.Equal((true, 0), (device.Online, device.Failures));
    }

    [Fact]
    public void FailedSnmpKeepsTheLastDataAndSaysWhy()
    {
        var device = Device();
        NetworkDeviceMonitor.Store(device, Result(1, true, data: Data(0, 100, Port(1, 0, 0))), true, At);
        var rates = NetworkDeviceMonitor.Store(device, Result(1, true, data: Data(10, 110, Port(1, 1000, 0))), true, At.AddSeconds(10));
        Assert.Equal(800, Assert.Single(rates).In);
        var stored = device.DataJson;
        Assert.Empty(NetworkDeviceMonitor.Store(device, Result(1, snmpError: "Keine Antwort."), true, At.AddMinutes(15)));
        Assert.Equal(stored, device.DataJson);
        Assert.Equal("SNMP: Keine Antwort.", device.Problem);
        Assert.Equal("switch", NetworkDeviceData.Parse(device.DataJson)!.System!.Name);
        Assert.Null(NetworkDeviceData.Parse("kaputt"));
    }

    [Fact]
    public void ReadingFollowsTheInterval()
    {
        var device = Device();
        Assert.True(NetworkDeviceMonitor.IsDue(device, At));
        device.RefreshedUtc = At;
        Assert.False(NetworkDeviceMonitor.IsDue(device, At.AddMinutes(14)));
        Assert.True(NetworkDeviceMonitor.IsDue(device, At.AddMinutes(15).AddSeconds(-5)));
        device.Online = false;
        Assert.False(NetworkDeviceMonitor.IsDue(device, At.AddHours(1)));
        (device.Online, device.AutoRefresh) = (true, false);
        Assert.False(NetworkDeviceMonitor.IsDue(device, At.AddHours(1)));
    }

    [Fact]
    public void StatusIsUnknownWhenNobodyCanLook()
    {
        var device = Device();
        (device.Online, device.LastSeenUtc, device.PingMs) = (true, At, 2.5);
        NetworkDeviceLink Link(Guid? monitor, bool online) => new("", "", "", monitor, null, online, "", "", "", []);
        Assert.Equal("online", NetworkDeviceState.For(device, Link(Guid.NewGuid(), true)).Key);
        Assert.Equal("Ping 2,5 ms", NetworkDeviceState.For(device, Link(Guid.NewGuid(), true)).Hint);
        // Fällt das überwachende Gerät aus, steht genau das da und nicht „Offline“.
        Assert.Equal("Nicht geprüft", NetworkDeviceState.For(device, Link(Guid.NewGuid(), false)).Label);
        Assert.StartsWith("Das überwachende Gerät", NetworkDeviceState.For(device, Link(Guid.NewGuid(), false)).Hint);
        Assert.Equal("Nicht geprüft", NetworkDeviceState.For(device, Link(null, false)).Label);
        device.Online = false;
        Assert.Equal(("offline", false), (NetworkDeviceState.For(device, Link(Guid.NewGuid(), true)).Key, NetworkDeviceState.For(device, Link(Guid.NewGuid(), true)).Fault));
    }

    // ---------- Anzeige ----------

    [Theory]
    [InlineData("FRITZ!Box 7590", "154.08.02", "FRITZ!OS 8.02")]
    [InlineData("FRITZ!Box 7590 AX", "259.07.80", "FRITZ!OS 7.80")]
    [InlineData("Musterbox", "154.08.02", "154.08.02")]
    [InlineData("FRITZ!Box 7590", null, null)]
    public void FritzVersionIsShownAsOnTheBox(string model, string? firmware, string? expected)
        => Assert.Equal(expected, NetworkDeviceFormat.Firmware(new(null, null, model, firmware)));

    // ---------- Auslesen im Agent ----------

    [Fact]
    public void SnmpValuesFromTheDeviceAreCleaned()
    {
        Assert.Equal("Büro", SnmpClient.Text(new OctetString([0x42, 0xFC, 0x72, 0x6F]))); // Latin-1
        Assert.Equal("a b", SnmpClient.Text(new OctetString("a\nb")));
        Assert.Null(SnmpClient.Text(new OctetString("")));
        Assert.Equal(500, SnmpClient.Text(new OctetString(new string('x', 900)))!.Length);
        Assert.Equal("02:00:00:00:00:0A", SnmpClient.MacOf(new OctetString([2, 0, 0, 0, 0, 10])));
        Assert.Null(SnmpClient.MacOf(new OctetString([0, 0, 0, 0, 0, 0])));
        Assert.Equal(7UL, SnmpClient.Number(new Counter64(7)));
        Assert.Equal("lowerLayerDown", SnmpClient.StatusOf(7));
        Assert.Equal("unknown", SnmpClient.StatusOf(null));
    }

    [Fact]
    public void RouterDescriptionAndHosts()
    {
        var root = Tr064Client.Parse("""
            <root xmlns="urn:dslforum-org:device-1-0"><systemVersion><Display>154.08.02</Display></systemVersion>
            <device><friendlyName>Musterbox</friendlyName><modelName>Musterbox 7000</modelName><serviceList><service>
            <serviceType>urn:dslforum-org:service:DeviceInfo:1</serviceType><controlURL>/upnp/control/deviceinfo</controlURL></service></serviceList></device></root>
            """)!;
        Assert.Equal(("Musterbox", "Musterbox 7000", "154.08.02"), Tr064Client.Describe(root) is { } d ? (d.Name, d.Model, d.Firmware) : default);
        Assert.Equal(new("urn:dslforum-org:service:DeviceInfo:1", "/upnp/control/deviceinfo", ""), Assert.Single(Tr064Client.Services(root)));

        var hosts = Tr064Client.ParseHosts(Tr064Client.Parse("""
            <List><Item><IPAddress>192.0.2.11</IPAddress><MACAddress>02:00:00:00:00:01</MACAddress><Active>1</Active><HostName>host1</HostName>
            <InterfaceType>802.11</InterfaceType><X_AVM-DE_FriendlyName>Drucker</X_AVM-DE_FriendlyName></Item><Item><HostName>host2</HostName><Active>0</Active></Item></List>
            """))!;
        Assert.Equal([new("Drucker", "192.0.2.11", "02:00:00:00:00:01", true, "802.11"), new("host2", null, null, false, null)], hosts);
        // Verweise auf fremde Dateien (XXE) werden nicht gelesen.
        Assert.Null(Tr064Client.Parse("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>"));
        Assert.Null(Tr064Client.Parse("kein xml"));
    }

    // ---------- Zuweisungen und Sammelaktionen ----------

    [Fact]
    public void AssignmentsKnowTheCategory()
    {
        static bool Match(string cmp, string value, string? category)
        {
            var rule = new RuleDefinition(Guid.NewGuid(), "Regel", true, new HashSet<Guid>(), new HashSet<Guid>(), new() { Field = "category", Cmp = cmp, Value = value });
            return new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [rule.Id] = rule })
                .Matches(rule, new(Guid.NewGuid(), "x", ["Netzwerkgerät"], "", null, null, null, [], null, null, null, null, [], [], Category: category));
        }
        Assert.True(Match("eq", "Switch", "Switch"));
        Assert.False(Match("eq", "Switch", "Drucker"));
        Assert.False(Match("eq", "Switch", null));
    }

    [Fact]
    public void TagsAreMergedWithoutDuplicates()
        => Assert.Equal(["Keller", "Neu"], IndexModel.MergeTags(["Keller", "Alt"], ["keller", "Neu"], ["ALT"]));

    // ---------- „Agent deinstalliert“ ----------

    [Fact]
    public void UninstallScriptsLeaveTheMarkerBeforeTheyStopTheService()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "packaging"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("packaging");
        foreach (var (file, stop) in new[] { ("linux/uninstall.sh", "\n    stop_service"), ("macos/uninstall.sh", "\n    stop_service"), ("windows/uninstall.ps1", "sc.exe stop") })
        {
            var script = File.ReadAllText(Path.Combine(root, "packaging", file));
            var marker = script.IndexOf(AgentUninstaller.LocalMarker + "'", StringComparison.Ordinal) is >= 0 and var a ? a : script.IndexOf("/" + AgentUninstaller.LocalMarker, StringComparison.Ordinal);
            Assert.InRange(marker, 0, script.IndexOf(stop, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ConfirmingAnUpdateWorksWithoutAnyUpdate()
    {
        var directory = Directory.CreateTempSubdirectory("bastion-test").FullName;
        try { new Bastion.Agent.Updates.UpdateGuard(Microsoft.Extensions.Options.Options.Create(new Bastion.Agent.AgentOptions { DataDirectory = directory }), null!, null!).Confirm(); }
        finally { Directory.Delete(directory, true); }
    }
}
