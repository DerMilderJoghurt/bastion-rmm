using Bastion.Sensors;
using Bastion.Server.Checks;
using Bastion.Server.Data;

namespace Bastion.Tests;

public class StartDelayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyList<ZoneOffset> Utc = DailyClock.Offsets(TimeZoneInfo.Utc, Now);
    private static StartDelay Of(int minutes) { var d = new StartDelay(); d.Set(minutes); return d; }
    private static DateTimeOffset Ago(double minutes) => Now.AddMinutes(-minutes);

    [Fact]
    public void Ten_minutes_from_the_factory() => Assert.Equal(10, new StartDelay().Minutes);

    [Theory]
    [InlineData(-1, false), InlineData(0, true), InlineData(7, true), InlineData(240, true), InlineData(241, false)]
    public void Allowed_values(int minutes, bool ok)
    {
        Assert.Equal(ok, StartDelay.IsValid(minutes));
        Assert.Equal(ok ? minutes : StartDelay.Default, Of(minutes).Minutes);
    }

    [Theory]
    [InlineData(0, "Sofort"), InlineData(1, "1 Minute"), InlineData(10, "10 Minuten"), InlineData(60, "1 Stunde"), InlineData(90, "90 Minuten"), InlineData(120, "2 Stunden")]
    public void Texts(int minutes, string text) => Assert.Equal(text, StartDelay.Text(minutes));

    [Fact]
    public void Waits_only_after_a_start()
    {
        Assert.Null(Of(10).Until(null, Now));
        Assert.Equal(Now.AddMinutes(7), Of(10).Until(Ago(3), Now));
        Assert.Null(Of(10).Until(Ago(10), Now));
        Assert.Null(Of(0).Until(Now, Now));
    }

    [Fact]
    public void Results_from_the_wait_do_not_count()
    {
        Assert.True(Of(10).Covers(Ago(20), Ago(19)));
        Assert.False(Of(10).Covers(Ago(20), Ago(10)));
        // Vor dem Neustart gemessen und erst jetzt angekommen.
        Assert.False(Of(10).Covers(Ago(20), Ago(21)));
        Assert.False(Of(0).Covers(Ago(20), Ago(20)));
    }

    [Fact]
    public void Start_follows_the_boot_time()
    {
        // Erste Meldung nach dem Update von Bastion.
        Assert.Equal(Ago(500), StartDelay.Started(null, Ago(500), Ago(500), Now));
        // Dasselbe Gerät meldet sich wieder, der Zeitpunkt schwankt um Sekunden.
        Assert.Equal(Ago(500), StartDelay.Started(Ago(500), Ago(500), Ago(500).AddSeconds(3), Now));
        // Neu gestartet.
        Assert.Equal(Ago(1), StartDelay.Started(Ago(500), Ago(500), Ago(1), Now));
        // Schnellstart von Windows: Der Startzeitpunkt bleibt gleich, die Verbindung danach zählt.
        Assert.Equal(Ago(0.1), StartDelay.Started(Ago(0.1), Ago(500), Ago(500), Now));
        // Die Uhr des Geräts geht vor.
        Assert.Equal(Now, StartDelay.Started(Ago(500), Ago(500), Now.AddHours(2), Now));
        // Ältere Agents melden nichts.
        Assert.Equal(Ago(500), StartDelay.Started(Ago(500), Ago(500), null, Now));
    }

    [Fact]
    public void Daily_checks_stay_unless_due_in_the_wait()
    {
        CheckEntity Daily(string at, bool catchUp = false) => new() { DailyAt = [(int)TimeSpan.Parse(at).TotalMinutes], CatchUp = catchUp };
        bool Due(CheckEntity c, DateTimeOffset? last) => StartDelay.Due(c, last, Now, Now.AddMinutes(10), Utc);
        Assert.True(Due(new(), Ago(5)));
        Assert.True(Due(Daily("08:05"), Ago(1435)));
        Assert.False(Due(Daily("09:00"), Ago(1380)));
        Assert.False(Due(Daily("07:00"), Ago(1500)));
        // Um 7 Uhr war das Gerät aus.
        Assert.True(Due(Daily("07:00", catchUp: true), Ago(1500)));
        Assert.False(Due(Daily("07:00", catchUp: true), Ago(60)));
        Assert.True(Due(Daily("09:00"), null));
    }

    [Fact]
    public void Waiting_shows_its_own_status()
    {
        var bad = new CheckStateEntity { Status = (short)SensorStatus.Error, Measured = (short)SensorStatus.Error };
        DeviceCheck Of(bool enabled = true, bool setup = false, bool held = false) => new(new() { Enabled = enabled }, null, null, null, null, setup, held) { After = Now.AddMinutes(5) };
        Assert.False(Of().Runs);
        Assert.True(Of().Waits);
        Assert.Equal((CheckViews.Starting, CheckViews.StartingReason), CheckViews.Shown(Of(), bad, true, false, null));
        Assert.Equal("Wartet nach Start", CheckViews.StatusText(CheckViews.Starting));
        // Was der Benutzer selbst eingestellt hat, geht vor.
        Assert.Equal("off", CheckViews.Shown(Of(enabled: false), bad, true, false, null).Status);
        Assert.Equal(CheckViews.Setup, CheckViews.Shown(Of(setup: true), bad, true, false, null).Status);
        Assert.Equal(CheckViews.Held, CheckViews.Shown(Of(held: true), bad, true, false, null).Status);
        Assert.False(Of(held: true).Waits);
    }
}
