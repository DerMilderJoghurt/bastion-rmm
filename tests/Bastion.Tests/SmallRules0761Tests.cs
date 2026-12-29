using Bastion.Server;
using Bastion.Server.Checks;
using Bastion.Server.Dashboard;
using Bastion.Server.Data;
using Bastion.Server.Favorites;
using Bastion.Server.Recent;
using Bastion.Server.Snmp;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Kleinere Regeln aus der 0.76.1.</summary>
public class SmallRules0761Tests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    [Theory]
    [InlineData(0, 0, 0, "Nichts ist ausgefallen")]
    [InlineData(2, 1, 0, "2 Server, 1 Netzwerkgerät, 3 Netzwerkgeräte mit Agent", 3)]
    [InlineData(1, 0, 0, "1 Server")]
    [InlineData(2, 1, 1, "2 Server, 1 Client, 1 Netzwerkgerät")]
    [InlineData(0, 2, 3, "3 Clients, 2 Netzwerkgeräte")]
    public void Offline_tile_names_its_parts(int servers, int network, int clients, string expected, int boxes = 0) => Assert.Equal(expected, CockpitMetrics.OfflineNote(servers, network, clients, boxes));

    [Theory]
    [InlineData("Server", null, true)]
    [InlineData("Server", false, false)]
    [InlineData("Workstation", null, false)]
    [InlineData("Workstation", true, true)]
    public void Servers_are_watched_by_default_clients_are_not(string type, bool? choice, bool expected)
    {
        var agent = new AgentEntity { OfflineMonitoring = choice, DeviceTypeOverride = type };
        Assert.Equal(expected, agent.Watched);
        Assert.True(new NetworkDeviceEntity().OfflineMonitoring);
    }

    [Fact]
    public void Two_factor_rule_and_exemption()
    {
        var (off, on) = (new TwoFactorSettings(), new TwoFactorSettings { Required = true });
        var user = new UserEntity();
        Assert.False(off.Applies(user));
        Assert.True(on.Applies(user));
        Assert.True(TwoFactorSettings.Set(user, TwoFactorSettings.Never));
        Assert.False(on.Applies(user));
        Assert.Equal(TwoFactorSettings.Never, TwoFactorSettings.RuleOf(user));
        Assert.True(TwoFactorSettings.Set(user, TwoFactorSettings.Always));
        Assert.True(off.Applies(user));
        Assert.False(user.TwoFactorExempt);
        Assert.False(TwoFactorSettings.Set(user, "unsinn"));
        Assert.Equal(TwoFactorSettings.Always, TwoFactorSettings.RuleOf(user));
    }

    [Theory]
    [InlineData("1.3.6.1.4.1.6574.1.2.0", 6574)]
    [InlineData(".1.3.6.1.4.1.9.9", 9)]
    [InlineData("1.3.6.1.2.1.1.1.0", null)]
    [InlineData("1.3.6.1.4.1.", null)]
    [InlineData(null, null)]
    public void Vendor_number_comes_from_the_oid(string? oid, int? expected) => Assert.Equal(expected, MibVendors.NumberOf(oid));

    [Fact]
    public void Missing_mibs_count_values_per_vendor()
    {
        var missing = MibVendors.Missing([.. Enumerable.Range(1, 5).Select(i => $"1.3.6.1.4.1.6574.1.{i}"), "1.3.6.1.4.1.99999.1", "1.3.6.1.2.1.1.1"]);
        Assert.Equal(("Synology", 5), (missing[0].Name, missing[0].Values));
        Assert.Equal((null, 99999), (missing[1].Name, missing[1].Number));
        Assert.All(MibVendors.All.Where(v => v.Url is not null), v => Assert.StartsWith("https://", v.Url));
        Assert.Equal(MibVendors.All.Sum(v => v.Numbers.Length), MibVendors.All.SelectMany(v => v.Numbers).Distinct().Count());
    }

    [Fact]
    public void Snmp_values_are_read_on_their_own()
    {
        var now = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var d = new NetworkDeviceEntity { Snmp = true, AutoRefresh = true, RefreshMinutes = 15 };
        Assert.True(SnmpWalks.IsDue(d, false, null, null, now));
        Assert.False(SnmpWalks.IsDue(d, false, now.AddMinutes(-5), null, now));
        Assert.True(SnmpWalks.IsDue(d, false, now.AddMinutes(-15), null, now));
        Assert.False(SnmpWalks.IsDue(d, false, null, now.AddMinutes(-3), now)); // nach einem Neustart zählt das letzte Ergebnis
        d.AutoRefresh = false;
        Assert.False(SnmpWalks.IsDue(d, false, null, null, now));
        Assert.True(SnmpWalks.IsDue(d, true, null, null, now)); // gleich nach dem Anlegen
        d.Online = false;
        Assert.False(SnmpWalks.IsDue(d, true, null, null, now));
        Assert.Equal(100_000, new NetworkDeviceEntity().SnmpWalkMax);
    }

    [Fact]
    public void Pinned_devices_keep_the_order_of_the_user()
    {
        List<RecentDevices.Entry> list = [new(G(1), true), new(G(2), true), new(G(3), true), new(G(4), false)];
        var sorted = RecentDevices.Sort(list, [G(3), G(1)]);
        Assert.Equal([G(3), G(1), G(2), G(4)], sorted.Select(e => e.Id));
        // Ein Besuch ändert daran nichts.
        Assert.Equal([G(3), G(1), G(2), G(4)], RecentDevices.Visit(sorted, G(2)).Select(e => e.Id));
    }

    [Fact]
    public void Alarm_card_filters_and_forgets_nonsense()
    {
        AlarmRow Row(int n, string severity, string kind = "server", bool contact = false, bool online = true) => new(G(n), G(n), "Ping", "ping", "Ping", null, severity, severity, null, "", "", null,
            new DateTimeOffset(2026, 12, 25, n, 0, 0, TimeSpan.Zero), $"PC-{n}", "Kunde", G(100), null, null, kind, kind, online, false, contact, true, false, false, true, null, 1, null);
        AlarmRow[] rows = [Row(1, "warn"), Row(2, "bad"), Row(3, "bad", contact: true, online: false)];
        Assert.Equal([G(3), G(2), G(1)], new AlarmCardFilter().Apply(rows).Select(r => r.Id));
        Assert.Equal([G(3), G(2)], new AlarmCardFilter { Severity = ["bad"] }.Apply(rows).Select(r => r.Id));
        Assert.Equal([G(1)], new AlarmCardFilter { Severity = ["!bad"] }.Apply(rows).Select(r => r.Id));
        Assert.Equal([G(3)], new AlarmCardFilter { Source = [AlarmCardFilter.FromContact] }.Apply(rows).Select(r => r.Id));
        Assert.Equal([G(2), G(1)], new AlarmCardFilter { OnlineOnly = true }.Apply(rows).Select(r => r.Id));
        var clean = AlarmCardFilter.Parse("""{"severity":["bad","rot"],"customers":["kein-kunde"],"count":7}""");
        Assert.Equal(["bad"], clean.Severity);
        Assert.Equal((0, 10, 1), (clean.Customers.Count, clean.Count, clean.Active));
        Assert.Null(new AlarmCardFilter().ToJson());
        Assert.Equal(0, AlarmCardFilter.Parse("kaputt").Active);
    }

    [Fact]
    public void New_cockpit_areas_appear_but_hidden_ones_stay_hidden()
    {
        // Gespeichert, bevor es die Karte gab: Sie kommt dazu. Danach abgewählt: Sie bleibt weg.
        var before = new CockpitLayout([], CockpitLayout.Default.Sections.Where(s => s != "current-alarms").ToList());
        Assert.Contains("current-alarms", before.Clean().Sections);
        Assert.DoesNotContain("current-alarms", (before with { Known = CockpitLayout.Default.Sections }).Clean().Sections);
    }

    [Fact]
    public void Favorite_kinds_are_known()
    {
        Assert.Equal(["assignment", "customer", "device", "job", "network", "package", "workflow"], FavoriteKinds.All.Select(k => k.Key).Order());
        Assert.Null(FavoriteKinds.Find("gibtesnicht"));
    }
}
