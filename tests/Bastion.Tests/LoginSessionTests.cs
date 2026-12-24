using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;

namespace Bastion.Tests;

/// <summary>Automatisches Abmelden, ab 0.70.3.</summary>
public sealed class LoginSessionTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2030, 1, 1, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private readonly Clock _time = new();
    private readonly SignOutSettings _settings = new();
    private readonly RemoteSessionStore _remotes;
    private readonly LoginSessions _sessions;
    private readonly UserEntity _user = new() { Id = Guid.NewGuid(), Username = "anna", SecurityStamp = "a" };

    public LoginSessionTests() { _remotes = new(_time); _sessions = new(_settings, _remotes, _time); }

    private LoginSession Start(SignOutRule? own = null) { _user.SignOutJson = own?.ToJson(); return _sessions.Start(null, _user, "192.0.2.1", "Firefox auf Linux"); }
    private void Pass(double minutes) => _time.Now += TimeSpan.FromMinutes(minutes);

    [Fact]
    public void Ohne_Eingabe_endet_die_Anmeldung_und_Eingaben_zaehlen()
    {
        var s = Start(new() { Minutes = 15 });
        Pass(14);
        Assert.Null(_sessions.Due(s));
        Assert.Equal(60, _sessions.Alive(s, "a", 14 * 60, false)!.Value, 1);
        // Eingabe in einem anderen Tab vor zehn Sekunden.
        Assert.Equal(890, _sessions.Alive(s, "b", 10, false)!.Value, 1);
        Pass(14.5);
        Assert.Null(_sessions.Due(s));
        Pass(1);
        Assert.Equal(SignOutReasons.Idle, _sessions.Due(s));
    }

    [Fact]
    public void Lebenszeichen_ohne_Eingabe_halten_die_Anmeldung_nicht()
    {
        var s = Start(new() { Minutes = 15 });
        for (var i = 1; i <= 15; i++) { Pass(1); _sessions.Alive(s, "a", i * 60, false); }
        Assert.Equal(SignOutReasons.Idle, _sessions.Due(s));
    }

    [Fact]
    public void Fernwartung_haelt_die_Anmeldung_und_endet_mit_ihr()
    {
        var s = Start(new() { Minutes = 15 });
        var remote = new RemoteSession(Guid.NewGuid(), Guid.NewGuid(), "anna", _time.GetUtcNow()) { LoginId = s.Id };
        _remotes.Add(remote);
        remote.Viewer.SetResult(null!); remote.Agent.SetResult(null!);
        Pass(60);
        Assert.Null(_sessions.Alive(s, "a", 3600, false));
        Assert.Null(_sessions.Due(s));
        Assert.True(_sessions.End(s, SignOutReasons.Lock));
        Assert.False(_sessions.End(s, SignOutReasons.Idle));
        Assert.True(remote.Ended.IsCancellationRequested);
    }

    [Fact]
    public void Offener_Dateibrowser_haelt_nur_waehrend_Daten_fliessen()
    {
        var s = Start(new() { Minutes = 15 });
        var files = new RemoteSession(Guid.NewGuid(), Guid.NewGuid(), "anna", _time.GetUtcNow(), kind: "files") { LoginId = s.Id };
        _remotes.Add(files);
        files.Viewer.SetResult(null!); files.Agent.SetResult(null!);
        Pass(20);
        files.LastData = _time.GetUtcNow().ToUnixTimeSeconds();
        Assert.Null(_sessions.Due(s));
        Pass(16);
        Assert.Equal(SignOutReasons.Idle, _sessions.Due(s));
    }

    [Fact]
    public void Browser_zu_meldet_nach_zwei_Minuten_ab_aber_Neuladen_nicht()
    {
        var s = Start(new() { Close = true });
        _sessions.Alive(s, "a", 0, false);
        _sessions.Alive(s, "b", 0, false);
        _sessions.Alive(s, "a", 0, true);
        Pass(10);
        Assert.Null(_sessions.Due(s)); // „b“ ist noch offen, wenn auch gedrosselt
        _sessions.Alive(s, "b", 0, true);
        Pass(1);
        _sessions.Alive(s, "c", 0, false); // neu geladen
        Pass(5);
        Assert.Null(_sessions.Due(s));
        _sessions.Alive(s, "c", 0, true);
        Pass(1.9);
        Assert.Null(_sessions.Due(s));
        Pass(.2);
        Assert.Equal(SignOutReasons.Close, _sessions.Due(s));
    }

    [Fact]
    public void Ohne_Abschied_dauert_es_eine_halbe_Stunde()
    {
        var s = Start(new() { Close = true });
        _sessions.Alive(s, "a", 0, false);
        Pass(29);
        Assert.Null(_sessions.Due(s));
        Pass(2);
        Assert.Equal(SignOutReasons.Close, _sessions.Due(s));
    }

    [Fact]
    public void Vorgabe_laesst_sich_nur_verschaerfen()
    {
        var given = new SignOutRule { Close = true, Minutes = 60 };
        Assert.Equal(new SignOutRule { Close = true, Lock = true, Minutes = 30 }, given.With(new() { Lock = true, Minutes = 30 }));
        Assert.Equal(60, given.With(new() { Minutes = 0 }).Minutes);
        Assert.Equal(60, given.With(new() { Minutes = 240 }).Minutes);
        Assert.Equal(15, new SignOutRule { Minutes = 0 }.With(new() { Minutes = 15 }).Minutes);
        Assert.True(new SignOutRule { Minutes = 0 }.With(null).Unlimited);
        Assert.Equal(720, new SignOutRule().Minutes);
        Assert.False(new SignOutRule().Close || new SignOutRule().Lock);
    }

    [Fact]
    public void Unbegrenzt_endet_nie_von_selbst()
    {
        var s = Start(new() { Minutes = 0 });
        Assert.NotNull(_sessions.Alive(s, "a", 0, false)); // Vorgabe 12 Stunden gilt weiter
        typeof(SignOutSettings).GetField("_current", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(_settings, new SignOutRule { Minutes = 0 });
        Assert.Null(_sessions.Alive(s, "a", 0, false));
        Pass(60 * 24 * 300);
        Assert.Null(_sessions.Due(s));
    }

    [Fact]
    public void Alle_anderen_abmelden_laesst_den_eigenen_Browser()
    {
        var (a, b, c) = (Start(), Start(), Start());
        Assert.Equal(2, _sessions.EndAll(_user.Id, a.Id, SignOutReasons.Revoked));
        Assert.Equal([a.Id], _sessions.Of(_user.Id).Select(s => s.Id));
        Assert.Equal(SignOutReasons.Revoked, b.Ended);
        // Ein neues Passwort im selben Browser behält die Anmeldung, eine beendete kommt nicht zurück.
        Assert.Same(a, _sessions.Start(a.Id, _user, "", ""));
        Assert.NotSame(c, _sessions.Start(c.Id, _user, "", ""));
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36 Edg/140.0.0.0", "Edge auf Windows")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15", "Safari auf Mac")]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0", "Firefox auf Linux")]
    [InlineData("", "Browser")]
    public void Browser_erkennen(string agent, string name) => Assert.Equal(name, LoginSessions.BrowserName(agent));
}
