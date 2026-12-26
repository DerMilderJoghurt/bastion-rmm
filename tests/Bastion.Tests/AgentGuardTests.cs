using Bastion.Agent.Guard;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Der Wächter des Agents (ab 0.84.0): Entscheidungen des Windows-Dienstes, der gemeinsame Ordner und was der Server daraus macht.</summary>
public class AgentGuardTests
{
    private static readonly DateTimeOffset Boot = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), Now = Boot.AddDays(3);

    private static GuardLook Look(GuardService service, GuardEnd? end = null, GuardAlive? alive = null, bool disabled = false, bool blocked = false, int hangs = 0)
        => new(Now, Boot, service, disabled, blocked, 7, end, alive, hangs);

    /// <summary>Wiederholt dieselbe Prüfung, bis der Wächter etwas tut.</summary>
    private static (GuardStep Step, TimeSpan After) Until(GuardLogic logic, GuardLook look, int max = 2000)
    {
        for (var i = 1; i <= max; i++) if (logic.Next(look) is { Act: not GuardAct.Nothing } step) return (step, i * GuardLogic.Every);
        return (new(GuardAct.Nothing), TimeSpan.Zero);
    }

    /// <summary>Direkt auf der Karte stehen höchstens zwei Eingriffe der letzten 7 Tage (ab 0.89.0).</summary>
    [Theory]
    [InlineData("", 0, 0)]
    [InlineData("1", 1, 0)]
    [InlineData("1,2,3", 2, 1)]
    [InlineData("1,8", 1, 1)]
    [InlineData("7,30", 0, 2)]
    public void OldEventsMoveToEarlierOnes(string days, int recent, int earlier)
    {
        var events = days.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(d => new GuardEventDto(d, Now.AddDays(-int.Parse(d)), GuardReason.Stopped)).ToList();
        var (now, before) = new AgentGuardState(new(GuardKind.Service, true), events).Split(Now);
        Assert.Equal((recent, earlier), (now.Count, before.Count));
        Assert.Equal(events, now.Concat(before));
    }

    [Fact]
    public void PausedDisabledOrMissingStaysStopped()
    {
        var alive = new GuardAlive(7, 5, Now);
        Assert.Equal(GuardAct.Nothing, Until(new(), Look(GuardService.Stopped, null, alive, disabled: true)).Step.Act);
        Assert.Equal(GuardAct.Nothing, Until(new(), Look(GuardService.Stopped, null, alive, blocked: true)).Step.Act);
        Assert.Equal(GuardAct.Nothing, Until(new(), Look(GuardService.Missing, null, alive)).Step.Act);
    }

    [Fact]
    public void StoppedServiceComesBack()
    {
        var alive = new GuardAlive(7, 5, Now);
        var (step, after) = Until(new(), Look(GuardService.Stopped, new(Now, GuardEnd.Stop), alive));
        Assert.Equal((GuardAct.Start, GuardReason.Stopped), (step.Act, step.Reason));
        Assert.Equal(GuardLogic.DownLimit, after);
        // Auch der Wächter lief nicht, bis ihn die geplante Aufgabe gestartet hat.
        (step, after) = Until(new(), Look(GuardService.Stopped, new(Now.AddMinutes(-5), GuardEnd.Stop), alive));
        Assert.Equal((GuardAct.Start, GuardReason.Stopped, Now.AddMinutes(-5)), (step.Act, step.Reason, step.Since!.Value));
        Assert.Equal(GuardLogic.Every, after);
        // Vor dem letzten Einschalten beendet.
        Assert.Equal(GuardReason.Boot, Until(new(), Look(GuardService.Stopped, new(Boot.AddDays(-1), GuardEnd.Stop))).Step.Reason);
    }

    [Fact]
    public void StartsAfterCrashAndUnfinishedUpdate()
    {
        var (step, after) = Until(new(), Look(GuardService.Stopped, null, new(7, 5, Now)));
        Assert.Equal((GuardAct.Start, GuardReason.Crashed), (step.Act, step.Reason));
        Assert.Equal(TimeSpan.FromSeconds(90), after);
        (step, after) = Until(new(), Look(GuardService.Stopped, new(Now, GuardEnd.Restart), new(7, 5, Now)));
        Assert.Equal((GuardAct.Start, GuardReason.Stopped), (step.Act, step.Reason));
        Assert.Equal(GuardLogic.DownLimit, after);
    }

    [Fact]
    public void ScheduledTaskStartsTheGuard()
    {
        var xml = System.Xml.Linq.XDocument.Parse(GuardKeeper.TaskXml[GuardKeeper.TaskXml.IndexOf('\n')..]);
        string Value(string name) => xml.Descendants().Single(e => e.Name.LocalName == name).Value;
        Assert.Equal("PT5M", Value("Interval"));
        Assert.Equal("S-1-5-18", Value("UserId"));
        Assert.Equal($"/d /c \"sc.exe start {GuardKeeper.ServiceName} >nul 2>&1 & exit /b 0\"", Value("Arguments"));
    }

    [Fact]
    public void RepeatedStartsWaitLongerAndCountOnce()
    {
        var logic = new GuardLogic();
        var look = Look(GuardService.Stopped, null, new(7, 5, Now));
        Assert.NotNull(Until(logic, look).Step.Reason);
        var second = Until(logic, look);
        var third = Until(logic, look);
        Assert.Null(second.Step.Reason);
        Assert.Null(third.Step.Reason);
        Assert.True(third.After > second.After && second.After >= TimeSpan.FromMinutes(2), $"{second.After} {third.After}");
    }

    [Fact]
    public void HungAgentIsKilledOnlyWhenItStoppedBeating()
    {
        var logic = new GuardLogic();
        for (var beat = 0; beat < 500; beat++) Assert.Equal(GuardAct.Nothing, logic.Next(Look(GuardService.Running, null, new(7, beat, Now))).Act);
        var (step, after) = Until(logic, Look(GuardService.Running, null, new(7, 499, Now)));
        Assert.Equal((GuardAct.Kill, GuardReason.Hung), (step.Act, step.Reason));
        Assert.Equal(GuardLogic.HangLimit, after);
        // Ein Agent ohne Lebenszeichen, etwa nach einem zurückgenommenen Update.
        Assert.Equal(GuardAct.Nothing, Until(new(), Look(GuardService.Running, null, new(6, 1, Now))).Step.Act);
        Assert.Equal(GuardAct.Nothing, Until(new(), Look(GuardService.Running)).Step.Act);
        Assert.Equal(TimeSpan.FromMinutes(60), GuardLogic.LimitFor(1));
        Assert.Equal(GuardLogic.HangMax, GuardLogic.LimitFor(50));
    }

    [Fact]
    public void StuckServiceIsFreed()
    {
        var (step, after) = Until(new(), Look(GuardService.Changing));
        Assert.Equal((GuardAct.Kill, (string?)null), (step.Act, step.Reason));
        Assert.Equal(TimeSpan.FromMinutes(5), after);
    }

    [Fact]
    public void FilesKeepPauseAndEvents()
    {
        var folder = Directory.CreateTempSubdirectory("guard-").FullName;
        try
        {
            var files = new GuardFiles(folder);
            var now = DateTimeOffset.UtcNow;
            Assert.Null(files.Pause(now));
            files.SetPause(new(now.AddHours(1), "Test"));
            Assert.Equal("Test", files.Pause(now)?.By);
            Assert.Null(files.Pause(now.AddHours(2)));
            files.SetPause(new(null, "Test"));
            Assert.NotNull(files.Pause(now.AddYears(1)));
            files.SetPause(null);
            Assert.Null(files.Pause(now));

            files.Note(GuardReason.Crashed, now, "kaputt\0");
            files.Note(GuardReason.Guard);
            var events = files.Events();
            Assert.Equal([GuardReason.Crashed, GuardReason.Guard], events.Select(e => e.Reason));
            Assert.Equal("kaputt", events[0].Detail);
            files.Reported([events[0]]);
            Assert.Equal(GuardReason.Guard, Assert.Single(files.Events()).Reason);

            files.AddHang(now.AddHours(-30));
            files.AddHang(now);
            Assert.Single(files.Hangs(now));
            files.SetCrash("Fehler: x\nZeile 2");
            Assert.Equal("Fehler: x", files.TakeCrash());
            Assert.Null(files.TakeCrash());
        }
        finally { Directory.Delete(folder, true); }
    }

    // ---- Server ----

    private static GuardReportDto Report(params GuardEventDto[] events) => new(new(GuardKind.Schedule, true), events);

    [Fact]
    public void EachEventCountsOnce()
    {
        GuardEventDto a = new("a", Now.AddHours(-2), GuardReason.Stopped, Now.AddHours(-3), "qpkg_service"), b = new("b", Now.AddHours(1), GuardReason.Hung);
        var (state, added) = AgentGuardState.Next(null, Report(a, a), Now);
        Assert.Single(added);
        (state, added) = AgentGuardState.Next(state, Report(a, b), Now);
        Assert.Equal("b", Assert.Single(added).Id);
        Assert.Equal(Now, added[0].AtUtc); // eine vorgehende Uhr
        Assert.Equal(["b", "a"], state!.Events.Select(e => e.Id));
        Assert.Equal(state.Events, AgentGuardState.Parse(state.ToJson())!.Events);
        (state, _) = AgentGuardState.Next(state, Report([.. Enumerable.Range(0, 60).Select(i => new GuardEventDto($"x{i}", Now, GuardReason.Boot))]), Now);
        Assert.Equal(10, state!.Events.Count);
    }

    [Fact]
    public void ForeignValuesAreRejected()
    {
        Assert.Null(AgentGuardState.Next(null, null, Now).State);
        Assert.Null(AgentGuardState.Next(null, new(new("fremd", true)), Now).State);
        var (state, added) = AgentGuardState.Next(null, Report(new("a", Now, "fremd"), new(new string('x', 99), Now, GuardReason.Boot), new("c", Now, GuardReason.Crashed, null, new string('y', 5000))), Now);
        Assert.Equal("c", Assert.Single(added).Id);
        Assert.Equal(500, added[0].Detail!.Length);
        Assert.Null(AgentGuardState.Parse("{}"));
        Assert.Null(AgentGuardState.Parse("kaputt"));
        Assert.NotNull(state);
    }

    [Fact]
    public void PauseEndsByItself()
    {
        var state = new AgentGuardState(new(GuardKind.Service, true, null, true, Now.AddHours(1), "Test"), []);
        Assert.True(state.Paused(Now));
        Assert.False(state.Paused(Now.AddHours(2)));
        Assert.True((state with { Status = state.Status with { PausedUntilUtc = null } }).Paused(Now.AddYears(1)));
    }

    [Fact]
    public void ActivityFeedNamesTheCause()
        => Assert.Contains("Beendet über: qpkg_service", AgentGuardState.Sentence(new("a", Now, GuardReason.Stopped, Now.AddHours(-1), "qpkg_service")));
}
