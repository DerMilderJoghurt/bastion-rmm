using System.Text.Json;
using Bastion.Agent.Services;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class InventorySyncTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    /// <summary>Berliner Uhrzeit im Januar, also UTC+1.</summary>
    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 1, day, hour, minute, 0, TimeSpan.FromHours(1));

    private static InventoryDto Data(string drive = "C:", string service = "Spooler") => new("PC-01", "windows", "Windows 11", "10.0", "x64", "CPU", 4, 8, "0.78.0",
        Drives: [new DriveDto(drive, null, "NTFS", 100, 50, true)], Services: [new ServiceDto(service, service, "running", "auto", 4, null)],
        Health: new AgentHealthDto(null, null, null, []), Snapshots: new Dictionary<string, string> { [AgentActions.SystemPorts] = "[]" });

    [Fact]
    public void Only_changed_sections_are_sent()
    {
        var before = InventoryCollector.Sums(Data());
        Assert.Equal(["drives", AgentActions.Services, AgentActions.SystemPorts], before.Keys.Order(StringComparer.Ordinal).ToArray().OrderBy(k => k == "drives" ? 0 : k == AgentActions.Services ? 1 : 2));
        Assert.Equal(before, InventoryCollector.Sums(Data()));
        var changed = Data(service: "Dnscache");
        var needed = InventorySync.Needed(before, InventoryCollector.Sums(changed));
        Assert.Equal([AgentActions.Services], needed);
        var sent = InventoryCollector.Only(changed, needed);
        Assert.Null(sent.Drives);
        Assert.NotNull(sent.Services);
        Assert.Empty(sent.Snapshots!);
        // Der Zustand kommt immer mit.
        Assert.NotNull(sent.Health);
    }

    [Fact]
    public void A_fixed_time_waits_for_the_next_day_and_is_caught_up()
    {
        var seven = new FixedTime(7 * 60, CatchUp: true);
        Assert.Equal(At(11, 7), seven.Next(At(10, 7, 12), 24, At(10, 12), Berlin, default));
        // Erst um 10 Uhr nachgeholt: morgen trotzdem wieder um 7.
        Assert.Equal(At(11, 7), seven.Next(At(10, 10), 24, At(10, 12), Berlin, default));
        // Vor 7 Uhr von Hand: heute um 7 trotzdem.
        Assert.Equal(At(10, 7), seven.Next(At(10, 5), 24, At(10, 6), Berlin, default));
        Assert.Equal(At(17, 7), seven.Next(At(10, 7), 168, At(12, 6), Berlin, default));
        // Drei Tage aus: sofort.
        Assert.True(seven.Next(At(10, 7), 24, At(13, 9), Berlin, default) <= At(13, 9));
        // Ohne Nachholen erst wieder um 7, kurz danach gilt noch als pünktlich.
        var strict = seven with { CatchUp = false };
        Assert.Equal(At(14, 7), strict.Next(At(10, 7), 24, At(13, 9), Berlin, default));
        Assert.True(strict.Next(At(10, 7), 24, At(13, 7, 20), Berlin, default) <= At(13, 7, 20));
        Assert.Equal(At(11, 7, 4), seven.Next(At(10, 7, 6), 24, At(10, 12), Berlin, TimeSpan.FromMinutes(4)));
    }

    [Theory, InlineData("07:30", 450), InlineData("00:00", 0), InlineData("24:00", null), InlineData("", null), InlineData(null, null), InlineData("7", null)]
    public void Times_are_parsed(string? text, int? minute) => Assert.Equal(minute, FixedTime.Parse(text));

    [Fact]
    public void Full_plan_keeps_a_time_only_from_daily_on()
    {
        Assert.Equal("Wöchentlich", new FullInventoryPlan().Text);
        Assert.Equal("Täglich um 07:00 Uhr, wird nachgeholt", new FullInventoryPlan(24, 420).Text);
        Assert.Null(new FullInventoryPlan(12, 420).Clean().At);
        Assert.Equal(At(10, 12), new FullInventoryPlan(4).Next(null, At(10, 12), Berlin, default));
        Assert.Equal(At(10, 14), new FullInventoryPlan(4).Next(At(10, 10), At(10, 12), Berlin, default));
    }

    [Fact]
    public void Scan_plan_takes_either_a_window_or_a_fixed_time()
    {
        var plan = ScanPlan.Read(24, "fixed", 22, 6, "02:30", true)!;
        Assert.Equal((150, 0, 0), (plan.At!.Value, plan.From, plan.To));
        Assert.Equal("Täglich um 02:30 Uhr", plan.Text);
        Assert.Equal(At(11, 2, 30), plan.Next(At(10, 2, 45), At(10, 12), null, Berlin));
        Assert.Equal("Täglich, 22 bis 6 Uhr", ScanPlan.Read(24, "window", 22, 6, "02:30", true)!.Text);
        Assert.Null(ScanPlan.Read(24, "fixed", 0, 0, "x", true));
        Assert.True(ScanPlan.Read(6, "fixed", 0, 0, "02:30", true)!.Anytime);
        // Vor der 0.70.4 gespeicherte Vorgaben bleiben, wie sie waren.
        var old = JsonSerializer.Deserialize<ScanPlan>("""{"Hours":24,"From":22,"To":5}""")!;
        Assert.Equal(new ScanPlan { Hours = 24, From = 22, To = 5 }, old);
    }

    [Fact]
    public void Snapshots_of_the_system_tab_are_checked()
    {
        Assert.Null(SnapshotStore.Normalize(AgentActions.SystemPorts, "{}"));
        Assert.Contains("443", SnapshotStore.Normalize(AgentActions.SystemPorts, """[{"protocol":"TCP","port":443,"address":"Alle","local":false,"process":"web\u0000"}]"""));
        Assert.DoesNotContain("\\u0000", SnapshotStore.Normalize(AgentActions.SystemPorts, """[{"protocol":"TCP","port":443,"address":"Alle","local":false,"process":"web\u0000"}]"""));
        Assert.NotNull(SnapshotStore.Normalize(AgentActions.SystemNetwork, """{"dns":["192.0.2.1"],"suffixes":[],"proxy":null,"routes":[],"hosts":[]}"""));
        Assert.All(AgentActions.SystemKinds, k => Assert.True(k.Length <= 32));
    }

    [Theory]
    [InlineData("appscan", false, false, true)]
    [InlineData("scan", false, false, true)]
    [InlineData("install", false, false, true)] // verdeckt die Suche, die daneben läuft
    [InlineData("appscan", false, true, false)]
    [InlineData("scan", true, false, false)]    // neue Suche auf einem Gerät ohne Paketverwaltung
    [InlineData(null, false, false, false)]     // fertig gesucht und nichts gefunden
    public void Waehrend_der_ersten_Suche_bleibt_der_gespeicherte_Stand(string? job, bool scanned, bool found, bool keep)
    {
        var state = new UpdateStateDto(scanned ? DateTimeOffset.UnixEpoch : null, null, [], [], job, 0, null, null, false, true, [], found ? ["brew", "cask"] : [], []);
        Assert.Equal(keep, SnapshotStore.StillSearching(AgentActions.Updates, SnapshotStore.Normalize(AgentActions.Updates, JsonSerializer.Serialize(state, JsonSerializerOptions.Web))!));
        Assert.False(SnapshotStore.StillSearching(AgentActions.SystemPorts, "[]"));
    }
}
