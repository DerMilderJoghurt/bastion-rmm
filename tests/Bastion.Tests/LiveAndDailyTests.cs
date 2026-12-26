using Bastion.Agent.Sensors;
using Bastion.Sensors;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Checks zur festen Uhrzeit und im Live-Betrieb (0.76.0).</summary>
public sealed class LiveAndDailyTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly IReadOnlyList<ZoneOffset> Offsets = DailyClock.Offsets(Berlin, new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
    private static DateTime Utc(string text) => DateTime.SpecifyKind(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

    [Fact]
    public void Umstellungen_auf_die_Minute()
        => Assert.Equal([(-1, 60), (Utc("2026-03-29 01:00").Ticks, 120), (Utc("2026-10-25 01:00").Ticks, 60), (Utc("2027-03-28 01:00").Ticks, 120), (Utc("2027-10-31 01:00").Ticks, 60)],
            Offsets.Select(o => (o.FromUtc == DateTimeOffset.MinValue ? -1 : o.FromUtc.UtcTicks, o.Minutes)));

    [Theory]
    [InlineData("2026-12-25 01:59", 180, "2026-12-25 02:00")]
    [InlineData("2026-12-25 02:00", 180, "2026-12-26 02:00")]
    [InlineData("2026-07-01 12:00", 180, "2026-07-02 01:00")]
    // Kurz nach Mitternacht ist es in Berlin schon der nächste Tag.
    [InlineData("2026-12-25 23:30", 45, "2026-12-25 23:45")]
    // Sommerzeit beginnt: 02:30 gibt es an dem Tag nicht, dann gilt 03:30.
    [InlineData("2026-03-28 12:00", 150, "2026-03-29 01:30")]
    [InlineData("2026-03-29 01:30", 150, "2026-03-30 00:30")]
    // Sommerzeit endet: 02:30 gibt es zweimal, es läuft nur beim ersten Mal.
    [InlineData("2026-10-24 12:00", 150, "2026-10-25 00:30")]
    [InlineData("2026-10-25 00:30", 150, "2026-10-26 01:30")]
    public void Naechster_Termin(string now, int minute, string expected)
    {
        Assert.Equal(Utc(expected), DailyClock.Next(Utc(now), [minute], Offsets));
        Assert.Equal(Utc(expected), DailyClock.Last(Utc(expected), [minute], Offsets));
        Assert.True(DailyClock.Last(Utc(now), [minute], Offsets) <= Utc(now));
    }

    [Fact]
    public void Mehrere_Uhrzeiten_am_Tag()
    {
        int[] times = [180, 720, 1080];
        List<DateTime> next = [Utc("2026-12-25 01:00")];
        for (var i = 0; i < 4; i++) next.Add(DailyClock.Next(next[^1], times, Offsets));
        Assert.Equal([Utc("2026-12-25 02:00"), Utc("2026-12-25 11:00"), Utc("2026-12-25 17:00"), Utc("2026-12-26 02:00")], next.Skip(1));
        Assert.Equal(Utc("2026-12-25 11:00"), DailyClock.Last(Utc("2026-12-25 16:59"), times, Offsets));
        Assert.Equal(Utc("2026-12-24 17:00"), DailyClock.Last(Utc("2026-12-25 01:00"), times, Offsets));
    }

    [Fact]
    public void Ohne_Zeitzone_gilt_UTC() => Assert.Equal(Utc("2026-12-25 03:00"), DailyClock.Next(Utc("2026-12-25 01:00"), [180], null));

    // ---- Live ----

    private static readonly DateTimeOffset T0 = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static SensorManifest Ping => PingManifest.Value;
    private static readonly Lazy<SensorManifest> PingManifest = new(() => System.Text.Json.JsonSerializer.Deserialize<SensorManifest>(File.ReadAllText(Path.Combine(Root(), "src/Bastion.Sensors.Ping/sensor.json")), System.Text.Json.JsonSerializerOptions.Web)!);
    private static string Root() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!File.Exists(Path.Combine(d!.FullName, "AgentVersion.props")) && !Directory.Exists(Path.Combine(d.FullName, "src"))) d = d.Parent; return d.FullName; }

    /// <summary>Eine Messung alle fünf Sekunden: Antwortzeit oder null für einen verlorenen Ping.</summary>
    private static List<CheckResultDto> Watch(IEnumerable<double?> times, int confirm = 1)
    {
        var check = new CheckDto(Guid.NewGuid(), "ping", "Leitung", 60, new Dictionary<string, string>(), SensorRules.UsualLimits(Ping), LiveSeconds: 5);
        var (window, all) = (new LiveWindow(), new List<CheckResultDto>());
        foreach (var (time, i) in times.Select((t, i) => (t, i)))
        {
            SensorReading reading = time is { } ms ? new($"{ms} ms", new Dictionary<string, double> { ["avg"] = ms, ["max"] = ms, ["min"] = ms, ["loss"] = 0 }) : new("Keine Antwort", new Dictionary<string, double> { ["loss"] = 100 }, SensorStatus.Error);
            all.AddRange(window.Add(Ping, check, T0.AddSeconds(5 * i), reading, SensorRules.Rate(Ping, check.Limits, reading), 1, confirm));
        }
        return all;
    }
    private static IEnumerable<double?> Good(int n) => Enumerable.Repeat<double?>(10, n);
    private static IEnumerable<double?> Lost(int n) => Enumerable.Repeat<double?>(null, n);

    [Fact]
    public void Live_schreibt_ein_Ergebnis_je_Minute()
    {
        var all = Watch(Good(61));
        Assert.InRange(all.Count, 5, 6);
        Assert.All(all, r => Assert.Equal((int)SensorStatus.Ok, r.Status));
    }

    [Fact]
    public void Ein_verlorener_Ping_ist_kein_Ausfall()
        => Assert.All(Watch([.. Good(10), .. Lost(1), .. Good(20), .. Lost(2), .. Good(20)]), r => Assert.Equal((int)SensorStatus.Ok, r.Status));

    [Fact]
    public void Drei_in_Folge_melden_sofort_und_die_Rueckkehr_auch()
    {
        var all = Watch([.. Good(4), .. Lost(6), .. Good(6)]);
        var bad = all.First(r => r.Status == (int)SensorStatus.Error);
        Assert.Equal(T0.AddSeconds(5 * 6), bad.AtUtc);
        Assert.Equal((100, "Keine Antwort"), (bad.Values["loss"], bad.Message));
        // Der Teil davor bleibt gut.
        Assert.Equal((int)SensorStatus.Ok, all[all.IndexOf(bad) - 1].Status);
        Assert.Equal((T0.AddSeconds(5 * 12), (int)SensorStatus.Ok), (all[^1].AtUtc, all[^1].Status));
    }

    [Fact]
    public void Erst_melden_nach_mehr_Messungen_gilt_auch_live()
        => Assert.Equal(T0.AddSeconds(5 * 8), Watch([.. Good(4), .. Lost(8)], confirm: 5).First(r => r.Status == (int)SensorStatus.Error).AtUtc);

    [Fact]
    public void Jeder_zweite_verloren_ist_auch_ohne_drei_in_Folge_schlecht()
    {
        var all = Watch([.. Good(1), .. Enumerable.Range(0, 40).Select(i => i % 2 == 0 ? (double?)null : 10)]);
        Assert.Contains(all, r => r.Status == (int)SensorStatus.Error && r.Values["loss"] >= 50);
    }

    [Fact]
    public void Antwortet_nie_etwas_ist_es_nach_drei_Messungen_kritisch()
        => Assert.Equal((T0.AddSeconds(10), (int)SensorStatus.Error), Watch(Lost(3)).Select(r => (r.AtUtc, r.Status)).Single());

    [Fact]
    public void Live_schickt_nur_einen_Ping_je_Messung()
    {
        var check = new CheckEntity { Sensor = "ping", Live = true, IntervalSeconds = 60, Confirm = 4, Settings = new() { ["address"] = "192.0.2.1", ["count"] = "4" } };
        var dto = CheckService.Describe(check, Ping);
        Assert.Equal(("1", 5, 4), (dto.Settings["count"], dto.LiveSeconds, dto.Confirm));
        check.Live = false;
        Assert.Equal(("4", null, 1), (CheckService.Describe(check, Ping).Settings["count"], CheckService.Describe(check, Ping).LiveSeconds, CheckService.Describe(check, Ping).Confirm));
    }

    [Fact]
    public void Takt_in_Worten()
    {
        Assert.Equal("Live", CheckService.Every(new CheckEntity { Live = true, IntervalSeconds = 60 }));
        Assert.Equal("täglich um 03:05", CheckService.Every(new CheckEntity { DailyAt = [185], IntervalSeconds = 86400 }));
        Assert.Equal("täglich um 03:00, 12:00", CheckService.Every(new CheckEntity { DailyAt = [180, 720] }));
        Assert.Equal("4× täglich", CheckService.Every(new CheckEntity { DailyAt = [0, 360, 720, 1080] }));
        Assert.Equal("alle 2 h", CheckService.Every(new CheckEntity { IntervalSeconds = 7200 }));
    }

    [Fact]
    public void Ergebnisse_am_Tag()
    {
        Assert.Equal(96, CheckService.RunsPerDay(new CheckEntity { IntervalSeconds = 900 }));
        Assert.Equal(1440, CheckService.RunsPerDay(new CheckEntity { Live = true, IntervalSeconds = 60 }));
        Assert.Equal(3, CheckService.RunsPerDay(new CheckEntity { DailyAt = [180, 720, 1080], IntervalSeconds = 32400 }));
    }

    [Fact]
    public void Paket_zaehlt_nur_was_ausgerollt_und_freigegeben_ist()
    {
        var (branch, a, b) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        CheckEntity always = new() { Id = Guid.NewGuid(), IntervalSeconds = 3600 }, inside = new() { Id = Guid.NewGuid(), IntervalSeconds = 900, BranchId = branch };
        var pack = new CheckPackageEntity { Name = "Paket" };
        (Guid, CheckService.Place)[] places = [(a, new(pack, null, branch)), (b, new(pack, null, null))];
        (int, long) Reach(params CheckOverrideEntity[] overrides) => CheckService.Reach(places, [always, inside], _ => true, overrides.ToLookup(o => o.AgentId));

        Assert.Equal((2, 24 + 24 + 96), Reach());
        Assert.Equal((2, 24 + 24), Reach(new CheckOverrideEntity { CheckId = inside.Id, AgentId = a, Paused = true }));
        Assert.Equal((1, 24 + 96), Reach(new CheckOverrideEntity { CheckId = always.Id, AgentId = b, Removed = true }));
        inside.Enabled = false;
        Assert.Equal((2, 24 + 24), Reach());
        always.Rollout = false;
        Assert.Equal((1, 0), Reach());
    }
}
