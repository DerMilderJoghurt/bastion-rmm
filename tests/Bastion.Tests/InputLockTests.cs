using Bastion.Agent.Remote;

namespace Bastion.Tests;

/// <summary>Eingabesperre der Fernwartung: Niemand darf ausgesperrt bleiben.</summary>
public sealed class InputLockTests
{
    private sealed class Blocker : IInputBlocker
    {
        public bool On;
        public string? Refuse;
        public bool Keep = true;
        public bool? Own;
        public string? Block(bool renew) { if (Refuse is null) On = true; return Refuse; }
        public void Release() => On = false;
        public bool KeepsAfterSwitch(bool ownKeys) { Own = ownKeys; return Keep || ownKeys; }
    }

    private sealed class Clock : TimeProvider
    {
        private long _now = 1;
        public void Advance(TimeSpan by) => _now += by.Ticks;
        public override long GetTimestamp() => _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private readonly Blocker _blocker = new();
    private readonly Clock _time = new();
    private InputLockKeeper Keeper() => new(_blocker, _time);

    [Fact]
    public void FallsWhenTheBrowserIsSilent()
    {
        var keeper = Keeper();
        Assert.True(keeper.Lock().On);
        for (var i = 0; i < 12; i++) // eine Minute mit Antworten
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            Assert.True(keeper.Tick(false)?.On); // fragt nach
            keeper.Alive();
        }
        _time.Advance(TimeSpan.FromSeconds(21));
        Assert.False(keeper.Hangs(InputLockKeeper.Overdue));
        var report = keeper.Tick(false)!.Value;
        Assert.False(report.On);
        Assert.Contains("unterbrochen", report.Reason);
        Assert.False(_blocker.On);
        Assert.Null(keeper.Tick(false));
    }

    /// <summary>Hängt der Eingabe-Thread, merkt es der Wächter und beendet den Helfer.</summary>
    [Fact]
    public void AHangingThreadIsNoticed()
    {
        var keeper = Keeper();
        Assert.False(keeper.Hangs(TimeSpan.Zero));
        keeper.Lock();
        _time.Advance(TimeSpan.FromSeconds(27));
        Assert.True(keeper.Hangs(InputLockKeeper.Overdue));
        Assert.False(keeper.Hangs(InputLockKeeper.Hopeless));
        keeper.End();
        Assert.False(_blocker.On);
        Assert.False(keeper.Hangs(InputLockKeeper.Overdue));
    }

    [Fact]
    public void TheUserGetsOutWithCtrlAltDel()
    {
        var keeper = Keeper();
        keeper.Lock();
        Assert.Null(keeper.Tick(true)); // UAC: bleibt
        Assert.True(_blocker.On);
        _blocker.Keep = false;
        keeper.OwnKeys(); // der Techniker selbst
        Assert.Null(keeper.Tick(true));
        Assert.True(_blocker.Own);
        _time.Advance(TimeSpan.FromSeconds(6));
        keeper.Alive();
        Assert.Contains("Strg+Alt+Entf", keeper.Tick(true)!.Value.Reason);
        Assert.False(_blocker.On);
    }

    [Fact]
    public void ARefusalIsReported()
    {
        var keeper = Keeper();
        _blocker.Refuse = "geht nicht";
        Assert.Equal(new InputLockKeeper.Report(false, "geht nicht"), keeper.Lock());
        _blocker.Refuse = null;
        keeper.Lock();
        _blocker.Refuse = "geht nicht"; // auf dem anderen Desktop abgelehnt: nicht so tun, als wäre gesperrt
        Assert.False(keeper.Tick(true)!.Value.On);
        Assert.False(_blocker.On);
    }
}
