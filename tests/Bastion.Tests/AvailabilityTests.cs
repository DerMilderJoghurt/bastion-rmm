using Bastion.Server.Agents;
using Bastion.Server.Pages.Devices;

namespace Bastion.Tests;

public class AvailabilityTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AlwaysOnlineIsHundredPercent()
    {
        var r = AvailabilityReport.Build([(Now.AddDays(-40), null)], Now.AddDays(-40), Now, Utc);
        Assert.Equal(100, r.Percent);
        Assert.All(r.DayBars, d => Assert.Equal(100, d.Percent));
        Assert.Empty(r.Outages);
        Assert.Single(r.Recent);
        Assert.True(r.Recent[0].Online);
    }

    [Fact]
    public void DaysBeforeRegistrationHaveNoData()
    {
        var created = Now.AddDays(-2);
        var r = AvailabilityReport.Build([(created, null)], created, Now, Utc);
        Assert.Equal(30, r.DayBars.Count);
        Assert.Null(r.DayBars[0].Percent);
        Assert.Equal(100, r.DayBars[^1].Percent);
        Assert.Equal(100, r.Percent);
    }

    [Fact]
    public void OutageIsDetectedAndCounted()
    {
        var created = Now.AddDays(-10);
        var gapStart = Now.AddHours(-6);
        var gapEnd = Now.AddHours(-3);
        var r = AvailabilityReport.Build([(created, gapStart), (gapEnd, null)], created, Now, Utc);
        var o = Assert.Single(r.Outages);
        Assert.Equal(gapStart, o.Start);
        Assert.Equal(gapEnd, o.End);
        Assert.Equal(TimeSpan.FromHours(3), o.Duration);
        // Heute (0–12 Uhr) 3 von 12 Stunden offline = 75 %.
        Assert.Equal(75, r.DayBars[^1].Percent);
        Assert.Equal(3, r.Recent.Count);
        Assert.Equal([true, false, true], r.Recent.Select(s => s.Online));
    }

    [Fact]
    public void Im_Wartungsmodus_ist_eine_Luecke_kein_Ausfall()
    {
        var created = Now.AddDays(-10);
        var r = AvailabilityReport.Build([(created, Now.AddHours(-6), null), (Now.AddHours(-3), null, null)], created, Now, Utc, maintenance: [new(Now.AddHours(-7), Now.AddHours(-4.5)), new(Now.AddHours(-5), Now.AddHours(-2))]);
        Assert.Empty(r.Outages);
        Assert.Equal((100, TimeSpan.FromHours(3)), (r.DayBars[^1].Percent, r.DayBars[^1].CareTime));
        Assert.Equal([(true, false), (false, true), (true, false)], r.Recent.Select(s => (s.Online == true, s.Care)));
    }

    [Fact]
    public void Nach_dem_Ende_der_Wartung_beginnt_der_Ausfall()
    {
        var created = Now.AddDays(-10);
        var r = AvailabilityReport.Build([(created, Now.AddHours(-6), null)], created, Now, Utc, maintenance: [new(Now.AddHours(-5), Now.AddHours(-2))]);
        Assert.Equal([(Now.AddHours(-6), (DateTimeOffset?)Now.AddHours(-5)), (Now.AddHours(-2), null)], r.Outages.OrderBy(o => o.Start).Select(o => (o.Start, o.End)));
        // Heute 12 Stunden, davon 3 in Wartung: 6 von 9 Stunden online.
        Assert.Equal(66.7, r.DayBars[^1].Percent);
        Assert.Equal("care", AvailabilityReport.Build([(Now.AddDays(-3), Now.AddDays(-2), null)], Now.AddDays(-3), Now, Utc, maintenance: [new(Now.AddDays(-2), Now)]).DayBars[^1].Class);
    }

    [Fact]
    public void War_Bastion_selbst_aus_fehlt_das_Geraet_nicht()
    {
        var created = Now.AddDays(-10);
        var r = AvailabilityReport.Build([(created, Now.AddHours(-6), AvailabilityLog.ServerDown), (Now.AddHours(-3), null, null)], created, Now, Utc);
        Assert.Empty(r.Outages);
        Assert.Equal(100, r.DayBars[^1].Percent);
        Assert.Equal([true, null, true], r.Recent.Select(s => s.Online));
    }

    [Fact]
    public void ShortGapsAreNotListedButCounted()
    {
        var created = Now.AddDays(-1);
        var r = AvailabilityReport.Build([(created, Now.AddMinutes(-64)), (Now.AddMinutes(-60), null)], created, Now, Utc);
        Assert.Empty(r.Outages);
        Assert.True(r.Percent < 100);
    }

    [Fact]
    public void ReconnectsAreShownAsOneOnlinePeriod()
    {
        var created = Now.AddHours(-3);
        var r = AvailabilityReport.Build(
            [(created, Now.AddMinutes(-90)), (Now.AddMinutes(-89.5), Now.AddMinutes(-30)), (Now.AddMinutes(-29), null)],
            created, Now, Utc);
        Assert.Equal(100, r.Percent);
        var online = Assert.Single(r.Recent, s => s.Online == true);
        Assert.Equal(created, online.Start);
        Assert.Equal(Now, online.End);
        Assert.DoesNotContain(r.Recent, s => s.Online == false);
    }

    [Fact]
    public void OngoingOutageHasNoEnd()
    {
        var created = Now.AddDays(-1);
        var r = AvailabilityReport.Build([(created, Now.AddHours(-2))], created, Now, Utc);
        var o = Assert.Single(r.Outages);
        Assert.Null(o.End);
        Assert.False(r.Recent[^1].Online);
    }

    [Fact]
    public void OverlappingIntervalsAreMerged()
    {
        var created = Now.AddDays(-1);
        var r = AvailabilityReport.Build([(created, Now.AddHours(-1)), (Now.AddHours(-5), null)], created, Now, Utc);
        Assert.Equal(100, r.Percent);
    }

    [Fact]
    public void DayDetailsShowTimelineAndOutagesOfThatDay()
    {
        var created = Now.AddDays(-10);
        // Ausfall von gestern 18 Uhr bis heute 6 Uhr.
        var r = AvailabilityReport.Build([(created, Now.AddHours(-18)), (Now.AddHours(-6), null)], created, Now, Utc);
        var today = r.DayBars[^1];
        Assert.Equal(TimeSpan.FromHours(6), today.OnlineTime);
        Assert.Equal(50, today.Percent);
        Assert.Single(today.Outages);
        // 0–6 Uhr offline, 6–12 Uhr online, ab 12 Uhr (jetzt) keine Daten.
        Assert.Equal([false, true, null], today.Segments.Select(x => x.Online));
        Assert.Equal(0.25, today.Segments[0].To, 3);
        Assert.Equal(0.5, today.Segments[1].To, 3);
        var yesterday = r.DayBars[^2];
        Assert.Equal(75, yesterday.Percent);
        Assert.Same(today.Outages[0], yesterday.Outages[0]);
    }

    [Fact]
    public void GermanDates()
    {
        Assert.Equal("Mittwoch, 9. Dezember 2026", DetailsModel.LongDate(new DateOnly(2026, 12, 9)));
        Assert.Equal("Mi., 09.12.", DetailsModel.ShortDate(new DateOnly(2026, 12, 9)));
        Assert.Equal("13 h 20 min", DetailsModel.HoursMinutes(TimeSpan.FromMinutes(800)));
    }

    [Theory]
    [InlineData(100.0, "good")]
    [InlineData(99.5, "good")]
    [InlineData(97.0, "warn")]
    [InlineData(80.0, "bad")]
    [InlineData(null, "none")]
    public void DayColors(double? percent, string css) => Assert.Equal(css, AvailabilityReport.DayClass(percent));

    [Fact]
    public void TagsAreParsedAndCleaned()
    {
        var tags = DetailsModel.ParseTags(" Hyper-V, WORKGROUP,,hyper-v ; " + new string('x', 60)).ToList();
        Assert.Equal(["Hyper-V", "WORKGROUP", new string('x', 40)], tags);
    }

    [Fact]
    public void AgoIsReadable()
    {
        Assert.Equal("nie", DetailsModel.Ago(null));
        Assert.Equal("vor 3 Minuten", DetailsModel.Ago(DateTimeOffset.UtcNow.AddMinutes(-3).AddSeconds(-5)));
    }
}

public class AvailabilityTipTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DayTipShowsOnlineAndOutage()
    {
        var created = Now.AddDays(-5);
        // 09.12.: offline 00:00–10:40, danach online
        var r = Bastion.Server.Agents.AvailabilityReport.Build(
            [(created, new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero)), (new DateTimeOffset(2026, 12, 9, 10, 40, 0, TimeSpan.Zero), null)],
            created, Now, TimeZoneInfo.Utc);
        var day = r.DayBars.Single(d => d.Date == new DateOnly(2026, 12, 9));
        Assert.Equal("Mi., 09.12. · 55,6 % · 13 h 20 min online · 10 h 40 min Ausfall", Bastion.Server.Pages.Devices.DetailsModel.DayTip(day));
        var full = r.DayBars.Single(d => d.Date == new DateOnly(2026, 12, 7));
        Assert.Equal("Mo., 07.12. · 100 % · 24 h online", Bastion.Server.Pages.Devices.DetailsModel.DayTip(full));
        Assert.Equal("Offline\n00:00 – 10:40\n10 h 40 min", Bastion.Server.Pages.Devices.DetailsModel.SegmentTip(day.Segments[0], TimeZoneInfo.Utc));
        Assert.Equal("Online\n10:40 – 00:00\n13 h 20 min", Bastion.Server.Pages.Devices.DetailsModel.SegmentTip(day.Segments[1], TimeZoneInfo.Utc));
    }
}
