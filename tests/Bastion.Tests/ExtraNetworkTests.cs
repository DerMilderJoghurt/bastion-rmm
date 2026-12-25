using System.Net;
using System.Net.NetworkInformation;
using Bastion.Agent.Channels;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Weitere Netze im VPN ins Agent-Netzwerk (ab 0.80.0): Eingabe, Vererbung, Auftrag an den Agent und Prüfung vom Gerät aus.</summary>
public class ExtraNetworkTests
{
    private static NetPrefix Net(string text) => ExtraNetworks.Read(text)!.Value;

    [Fact]
    public void Mehrere_Netze_mit_Beschreibung_auf_einmal()
    {
        var (entries, error) = ExtraNetworks.Parse("10.20.0.7/24 Produktion, Halle 2\n10.30.0.0/24, 10.40.0.0/24 – Kameras\r\n\n172.16.5.9/32");
        Assert.Null(error);
        Assert.Equal([("10.20.0.0/24", "Produktion, Halle 2"), ("10.30.0.0/24", ""), ("10.40.0.0/24", "Kameras"), ("172.16.5.9/32", "")], entries.Select(e => (e.Net.ToString(), e.Description)));
    }

    [Theory]
    [InlineData("0.0.0.0/0")]
    [InlineData("10.0.0.0/8")]
    [InlineData("8.8.8.0/24")]
    [InlineData("172.32.0.0/16")]
    [InlineData("169.254.0.0/16")]
    [InlineData("127.0.0.0/24")]
    [InlineData("10.20.0.0")]
    [InlineData("10.20.1/24")]
    [InlineData("10.20.0.0/33")]
    [InlineData("fd00::/64")]
    [InlineData("10.20.0.0/24, 10.20.0.0/24")]
    [InlineData("Drucker")]
    public void Zu_gross_oeffentlich_oder_kein_Netz(string text) => Assert.NotNull(ExtraNetworks.Parse(text).Error);

    [Fact]
    public void Zehn_gehen_dreiunddreissig_nicht()
    {
        static string Many(int n) => string.Join('\n', Enumerable.Range(0, n).Select(i => $"10.20.{i}.0/24"));
        Assert.Equal(10, ExtraNetworks.Parse(Many(10)).Entries.Count);
        Assert.Null(ExtraNetworks.Parse(Many(32)).Error);
        Assert.NotNull(ExtraNetworks.Parse(Many(33)).Error);
    }

    private static readonly Guid C = Guid.NewGuid(), S = Guid.NewGuid(), D = Guid.NewGuid();
    private static ExtraNetworkEntity At(string level, string net, bool off = false, string text = "") => new() { CustomerId = level == "c" ? C : null, SiteId = level == "s" ? S : null, AgentId = level == "d" ? D : null, Net = net, Off = off, Description = text };

    [Fact]
    public void Ebenen_werden_zusammengezaehlt_und_doppelte_gelten_einmal()
    {
        var nets = ExtraNets.Resolve([At("d", "10.1.0.0/24", text: "am Gerät"), At("c", "10.1.0.0/24", text: "beim Kunden"), At("c", "10.2.0.0/24"), At("s", "10.3.0.0/24")], "Muster GmbH", "Zentrale");
        Assert.Equal([("10.1.0.0/24", "device", ""), ("10.2.0.0/24", "customer", "Muster GmbH"), ("10.3.0.0/24", "site", "Zentrale")], nets.Select(n => (n.Cidr, n.From, n.Source)));
        Assert.All(nets, n => Assert.True(n.On));
    }

    [Fact]
    public void Geerbtes_laesst_sich_unten_ausschalten_und_bleibt_oben_stehen()
    {
        ExtraNetworkEntity[] rows = [At("c", "10.1.0.0/24"), At("s", "10.1.0.0/24", off: true), At("c", "10.2.0.0/24"), At("d", "10.2.0.0/24", off: true), At("d", "10.9.0.0/24", off: true)];
        var nets = ExtraNets.Resolve(rows);
        Assert.Equal([("10.1.0.0/24", "site"), ("10.2.0.0/24", "device")], nets.Select(n => (n.Cidr, n.OffAt)));
        Assert.All(ExtraNets.Resolve(rows.Where(r => r.CustomerId is not null)), n => Assert.True(n.On));
        // Am Gerät selbst eingetragen gilt es trotz des Ausschaltens am Standort.
        Assert.True(Assert.Single(ExtraNets.Resolve([At("c", "10.1.0.0/24"), At("s", "10.1.0.0/24", off: true), At("d", "10.1.0.0/24")])).On);
    }

    private static readonly IReadOnlyList<ExtraNets.Net> Known = ExtraNets.Resolve([At("c", "10.20.0.0/24"), At("c", "10.30.0.0/24"), At("d", "10.30.0.0/24", off: true)]);

    [Theory]
    [InlineData(null, "network:=,+10.20.0.0/24")]
    [InlineData("=", "network:=")]
    [InlineData("=10.10.0.0/24,+10.20.0.0/24", "network:=10.10.0.0/24,+10.20.0.0/24")]
    [InlineData("+10.30.0.0/24", null)]
    [InlineData("+10.99.0.0/24", null)]
    [InlineData("10.20.0.0/24", null)]
    [InlineData("=quatsch", null)]
    [InlineData("", null)]
    public void Der_Server_laesst_nur_eingetragene_Netze_zu(string? chosen, string? scope) => Assert.Equal(scope, ExtraNets.Scope(chosen, Known));

    [Fact]
    public void Ohne_weitere_Netze_bleibt_der_Auftrag_wie_bisher() => Assert.Equal("network", ExtraNets.Scope(null, []));

    private static readonly LocalNetwork Lan = new(IPAddress.Parse("10.10.0.5"), [NetPrefix.Of(IPAddress.Parse("10.10.0.5"), 24), NetPrefix.Of(IPAddress.Parse("10.11.0.5"), 24)], [], []);

    [Theory]
    [InlineData("network:=", "10.10.0.0/24, 10.11.0.0/24")]
    [InlineData("network:=10.10.0.0/24,+10.20.0.0/24", "10.10.0.0/24, 10.20.0.0/24")]
    [InlineData("network:=10.99.0.0/24,+10.20.0.0/24", "10.20.0.0/24")]
    [InlineData("network:=,+10.10.0.0/16", "10.11.0.0/24, 10.10.0.0/16")]
    [InlineData("network:=10.99.0.0/24", null)]
    [InlineData("network:+0.0.0.0/0", null)]
    [InlineData("network:+8.8.8.0/24", null)]
    public void Der_Agent_prueft_selbst_noch_einmal(string option, string? networks) => Assert.Equal(networks, NetScope.Parse(option, () => Lan) is { } s ? string.Join(", ", s.Networks) : null);

    [Theory]
    [InlineData("host:10.20.0.9:22", false)]
    [InlineData("host:10.20.0.9:22:10.20.0.0/24", true)]
    [InlineData("host:10.21.0.9:22:10.20.0.0/24", false)]
    [InlineData("host:8.8.8.8:22:8.8.8.0/24", false)]
    [InlineData("host:10.10.0.9:22", true)]
    [InlineData("host:10.20.0.9:22:10.20.0.0/24:x", false)]
    public void Ssh_in_ein_weiteres_Netz_nur_mit_Eintrag(string option, bool allowed) => Assert.Equal(allowed, NetScope.Parse(option, () => Lan) is not null);

    [Fact]
    public void Wege_und_Vorschlaege_aus_der_Routing_Tabelle()
    {
        var ways = NetworkCheck.Ways([new("0.0.0.0/0", "10.10.0.1", "eth0", 0), new("10.10.0.0/24", null, "eth0", 0), new("10.50.0.0/24", "10.10.0.2", "eth0", 0), new("10.8.0.0/24", null, "wg0", 0), new("172.17.0.0/16", null, "docker0", 0), new("10.0.0.0/8", "10.10.0.1", "eth0", 0), new("fd00::/64", null, "eth0", 0)]);
        Assert.Equal(["10.8.0.0/24", "10.50.0.0/24"], NetworkCheck.Suggest(ways, Lan.Networks).Select(r => r.Net));
    }

    [Fact]
    public void Schweigen_heisst_nicht_geprueft()
    {
        var (net, ip) = (Net("10.50.0.0/24"), IPAddress.Parse("10.50.0.1"));
        var router = IPAddress.Parse("10.10.0.1");
        Assert.Equal("unknown", NetworkCheck.Judge(net, null, [], null).State);
        Assert.Contains("10.10.0.1", NetworkCheck.Judge(net, new(net, router, "eth0"), [], null).Reason, StringComparison.Ordinal);
        Assert.Equal("ok", NetworkCheck.Judge(net, null, [(ip, router, IPStatus.DestinationNetworkUnreachable), (ip, ip, IPStatus.Success)], null).State);
        Assert.Equal("ok", NetworkCheck.Judge(net, null, [], ip).State);
        Assert.Equal("unreachable", NetworkCheck.Judge(net, null, [(ip, router, IPStatus.DestinationNetworkUnreachable)], null).State);
        Assert.Contains("Firewall", NetworkCheck.Judge(net, null, [(ip, router, IPStatus.DestinationProhibited)], null).Reason, StringComparison.Ordinal);
        Assert.Equal("unknown", NetworkCheck.Judge(net, null, [(ip, router, IPStatus.DestinationHostUnreachable)], null).State);
    }

    [Theory]
    [InlineData("10.50.0.0/24", "10.50.0.254")]
    [InlineData("10.50.0.0/16", "10.50.255.254")]
    [InlineData("10.50.0.8/30", "10.50.0.10")]
    [InlineData("10.50.0.9/32", "10.50.0.9")]
    public void Spricht_nur_Adressen_im_Netz_an(string net, string last)
    {
        var hosts = NetworkCheck.Candidates(Net(net));
        Assert.All(hosts, h => Assert.True(Net(net).ContainsHost(h)));
        Assert.Contains(IPAddress.Parse(last), hosts);
        Assert.InRange(hosts.Count, 1, 16);
    }
}
