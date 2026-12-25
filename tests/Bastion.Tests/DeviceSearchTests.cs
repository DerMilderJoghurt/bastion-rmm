using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Search;
using Xunit;
using Fact = Bastion.Server.Infrastructure.InfraSearch.Fact;

namespace Bastion.Tests;

/// <summary>„In diesem Gerät suchen“ und der Papierkorb für Checks (ab 0.79.0).</summary>
public class DeviceSearchTests
{
    private static DeviceSearch.Entry Program(string name, string version, string publisher) => new(name, [new("Version", version), new("Hersteller", publisher)], $"{version} · {publisher}");

    private static readonly DeviceSearch.Area[] Areas =
    [
        new("services", "Dienste", "M0 0", "/devices/1?tab=services", [new("Druckwarteschlange", [new("Dienstname", "Spooler"), new("Konto", "LocalSystem")], "Spooler", Mark: ["Spooler"])]),
        new("software", "Software", "M0 0", "/devices/1?tab=software", [Program("Google Chrome", "143.0.1", "Google LLC"), Program("Beispiel Drucker-Hilfe", "1.0", "Google LLC"), .. Enumerable.Range(1, 12).Select(i => Program($"Muster {i:00}", "2.0", "Muster AG"))]),
        new("checks", "Checks", "M0 0", "/devices/1?tab=checks", [new("Internet", [], Href: "/devices/1?tab=checks&check=5")], Marks: false),
    ];

    [Fact]
    public void Jedes_Wort_muss_am_selben_Eintrag_stehen()
    {
        var hit = Assert.Single(Assert.Single(DeviceSearch.Find(Areas, "google 143", null)).Hits);
        Assert.Equal("Google Chrome", hit.Title);
        Assert.Contains("143.0.1", hit.Sub);
        Assert.Empty(DeviceSearch.Find(Areas, "chrome spooler", null));
    }

    [Fact]
    public void Treffer_im_Namen_stehen_vorn_und_kennen_ihre_Zeile()
    {
        var groups = DeviceSearch.Find(Areas, "druck", null);
        Assert.Equal(["services", "software"], groups.Select(g => g.Key));
        Assert.Equal(["Druckwarteschlange", "Spooler"], groups[0].Hits[0].Mark);
        // „Google“ steht bei Chrome im Namen, bei der Hilfe nur als Hersteller.
        Assert.Equal(["Google Chrome", "Beispiel Drucker-Hilfe"], DeviceSearch.Find(Areas, "google", null)[0].Hits.Select(h => h.Title));
    }

    [Fact]
    public void Je_Bereich_nur_wenige_Treffer_ausser_er_ist_allein_gefragt()
    {
        var short_ = Assert.Single(DeviceSearch.Find(Areas, "muster", null));
        Assert.Equal((12, DeviceSearch.PerArea), (short_.Total, short_.Hits.Count));
        Assert.Equal(12, Assert.Single(DeviceSearch.Find(Areas, "muster", "software")).Hits.Count);
        Assert.Empty(DeviceSearch.Find(Areas, "muster", "services"));
    }

    [Fact]
    public void Ein_Check_oeffnet_sich_selbst()
    {
        var hit = Assert.Single(Assert.Single(DeviceSearch.Find(Areas, "internet", null)).Hits);
        Assert.Equal("/devices/1?tab=checks&check=5", hit.Href);
        Assert.Null(hit.Mark);
    }

    [Theory, InlineData(""), InlineData(" "), InlineData("g"), InlineData("\0")]
    public void Zu_kurze_Eingaben_finden_nichts(string text) => Assert.Empty(DeviceSearch.Find(Areas, text, null));

    [Fact]
    public void Abgekoppelter_Check_steht_im_Papierkorb_nicht_doppelt()
    {
        var package = new CheckPackageEntity { Id = Guid.NewGuid(), Name = "Netz" };
        DeviceCheck Left(Guid id) => new(new() { Id = id, PackageId = package.Id }, package, null, new() { CheckId = id, Removed = true }, null);
        var (gone, detached, trashed) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        DeviceCheck[] all = [Left(gone), Left(detached), Left(trashed), new(new() { Id = Guid.NewGuid(), DetachedCheckId = detached }, null, null, null, null)];
        CheckEntity[] own = [new() { Id = Guid.NewGuid(), DetachedCheckId = trashed, DeletedUtc = DateTimeOffset.UnixEpoch }];
        Assert.Equal([gone], CheckTrash.LeftOut(all, own).Select(c => c.Check.Id));
    }
}
