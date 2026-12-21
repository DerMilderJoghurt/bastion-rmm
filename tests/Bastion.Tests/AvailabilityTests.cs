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
        Assert.Single(r.Last24h);
        Assert.True(r.Last24h[0].Online);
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
        Assert.Equal(3, r.Last24h.Count);
        Assert.Equal([true, false, true], r.Last24h.Select(s => s.Online));
    }

    [Fact]
    public void ShortGapsAreNotListedButCounted()
    {
        var created = Now.AddDays(-1);
        var r = AvailabilityReport.Build([(created, Now.AddMinutes(-62)), (Now.AddMinutes(-60), null)], created, Now, Utc);
        Assert.Empty(r.Outages);
        Assert.True(r.Percent < 100);
    }

    [Fact]
    public void OngoingOutageHasNoEnd()
    {
        var created = Now.AddDays(-1);
        var r = AvailabilityReport.Build([(created, Now.AddHours(-2))], created, Now, Utc);
        var o = Assert.Single(r.Outages);
        Assert.Null(o.End);
        Assert.False(r.Last24h[^1].Online);
    }

    [Fact]
    public void OverlappingIntervalsAreMerged()
    {
        var created = Now.AddDays(-1);
        var r = AvailabilityReport.Build([(created, Now.AddHours(-1)), (Now.AddHours(-5), null)], created, Now, Utc);
        Assert.Equal(100, r.Percent);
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
