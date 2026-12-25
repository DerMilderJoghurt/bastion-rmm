using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Abgleich der VMs und Container jede Minute und Snapshots mit Zahl und Baum (ab 0.80.0).</summary>
public class GuestWatchTests
{
    private const string List = """{"version":7,"ids":{"100":{"node":"pve1","type":"qemu","version":12},"101":{"node":"pve2","type":"lxc","version":3}}}""";
    private const string Rrd = "pve2-node/pve1:100:0.1\npve2.3-vm/100:5000:web:running:0:1766600000:4:0.02\npve-vm-9.0/101::db:stopped:0:1766600000:2:\npve2-storage/pve1/local:1:2\n";

    [Fact]
    public void Liest_Gaeste_mit_Knoten_und_Zustand_aus_dem_Clusterdateisystem()
        => Assert.Equal([new("qemu/100", "pve1", 12, "running"), new("lxc/101", "pve2", 3, "stopped")], ProxmoxFiles.Parse(List, Rrd)!);

    [Theory]
    [InlineData("kein json", Rrd)]
    [InlineData("[]", Rrd)]
    [InlineData("""{"version":1}""", Rrd)]
    [InlineData("""{"ids":{"100":{"type":"qemu"}}}""", Rrd)]
    [InlineData(List, "neuer Aufbau")]
    [InlineData(List, "")]
    public void Unbekannter_Aufbau_gilt_als_nicht_lesbar(string list, string states) => Assert.Null(ProxmoxFiles.Parse(list, states));

    [Fact]
    public void Ein_Knoten_ohne_Gaeste_ist_lesbar() => Assert.Empty(ProxmoxFiles.Parse("""{"version":1,"ids":{}}""", "")!);

    private const string Conf = "cores: 4\nname: web\nparent: vor_update\n\n[PENDING]\ncores: 8\n\n[grundsystem]\ncores: 4\n\n[vor_update]\ncores: 4\nparent: grundsystem\n\n[special:cloudinit]\nx: 1\n";

    [Fact]
    public void Zaehlt_nur_echte_Snapshots() => Assert.Equal(2, ProxmoxFiles.ParseConfig(Conf).Snapshots);

    [Fact]
    public void Eine_laufende_Sicherung_aendert_die_Pruefsumme_nicht()
    {
        var before = ProxmoxFiles.ParseConfig(Conf);
        Assert.Equal(before, ProxmoxFiles.ParseConfig("lock: backup\n" + Conf + "[vzdump]\ncores: 4\n"));
        Assert.NotEqual(before.Sum, ProxmoxFiles.ParseConfig(Conf.Replace("cores: 4\nname", "cores: 6\nname", StringComparison.Ordinal)).Sum);
    }

    [Theory]
    [InlineData("../x", "qemu/100")]
    [InlineData("..", "qemu/100")]
    [InlineData("pve1", "docker/100")]
    [InlineData("pve1", "qemu")]
    public void Liest_keine_fremden_Pfade(string node, string id) => Assert.Null(ProxmoxFiles.Config(node, id));

    private static Dictionary<string, GuestMark> Marks(params (string Id, string Stand, string? Config)[] marks) => marks.ToDictionary(m => m.Id, m => new GuestMark(m.Stand, m.Config));

    [Fact]
    public void Meldet_nur_Aenderungen_und_fragt_Einzelheiten_nur_wo_noetig()
    {
        var known = Marks(("a", "n1|running", "1"), ("b", "n1|running", "1"));
        Assert.Equal((true, 0), Count(null, known));
        Assert.Equal((false, 0), Count(known, Marks(("a", "n1|running", "1"), ("b", "n1|running", "1"))));
        // Umzug oder Start: neue Liste, aber keine neuen Einzelheiten.
        Assert.Equal((true, 0), Count(known, Marks(("a", "n2|running", "1"), ("b", "n1|stopped", "1"))));
        Assert.Equal((true, 0), Count(known, Marks(("a", "n1|running", "1"))));
        Assert.Equal(["c"], GuestWatch.Compare(known, Marks(("a", "n1|running", "1"), ("b", "n1|running", "1"), ("c", "n1|running", "1"))).Details);
        Assert.Equal(["b"], GuestWatch.Compare(known, Marks(("a", "n1|running", "1"), ("b", "n1|running", "2"))).Details);
        // Wechselt der Agent zwischen den beiden Wegen, fehlt die Prüfsumme. Das ist keine Änderung am Gast.
        Assert.Equal((false, 0), Count(known, Marks(("a", "n1|running", null), ("b", "n1|running", null))));

        static (bool, int) Count(Dictionary<string, GuestMark>? known, Dictionary<string, GuestMark> seen) { var (changed, details) = GuestWatch.Compare(known, seen); return (changed, details.Count); }
    }

    [Fact]
    public void Auslastung_und_Laufzeit_sind_keine_Aenderung()
    {
        static string Pve(double cpu, long up) => JsonSerializer.Serialize(new[] { new PveGuestDto("qemu/100", 100, "qemu", "web", "pve1", "running", cpu, 4, (long)(cpu * 100), 9, 9, up, false, null, null, 2) }, JsonSerializerOptions.Web);
        Assert.Equal(GuestWatch.Marks(AgentActions.ProxmoxList, Pve(1, 10)), GuestWatch.Marks(AgentActions.ProxmoxList, Pve(80, 70)));
        static string Hv(int cpu, long up, string state) => JsonSerializer.Serialize(new[] { new VmDto("1", "web", state, cpu, cpu, cpu, up, 1) }, JsonSerializerOptions.Web);
        Assert.Equal(GuestWatch.Marks(AgentActions.HyperVList, Hv(1, 1, "running")), GuestWatch.Marks(AgentActions.HyperVList, Hv(9, 9, "running")));
        Assert.NotEqual(GuestWatch.Marks(AgentActions.HyperVList, Hv(1, 1, "running")), GuestWatch.Marks(AgentActions.HyperVList, Hv(1, 1, "off")));
    }

    [Fact]
    public void Der_laufende_Stand_zeigt_auf_seinen_Snapshot()
    {
        var found = ProxmoxActions.ParseSnapshots("""[{"name":"alt","snaptime":100},{"name":"neu","snaptime":200,"parent":"alt"},{"name":"current","parent":"alt","description":"You are here!"}]""");
        Assert.Equal([("neu", false), ("alt", true)], found.Select(s => (s.Name, s.Current == true)));
        Assert.All(ProxmoxActions.ParseSnapshots("""[{"name":"alt","snaptime":100},{"name":"current"}]"""), s => Assert.False(s.Current));
    }

    [Fact]
    public void Aenderungen_ersetzen_nur_die_genannten_Gaeste()
    {
        var merged = GuestDetails.Merge("""{"a":{"x":1},"b":{"x":1},"weg":{"x":1}}""", new Dictionary<string, string> { ["b"] = """{"x":2}""", ["neu"] = "[]", ["fremd"] = "{}", ["a"] = "kaputt{" }, ["a", "b", "neu"]);
        Assert.Equal("""{"a":{"x":1},"b":{"x":2},"neu":[]}""", merged);
        Assert.Equal("{}", GuestDetails.Merge(null, null, []));
    }
}
