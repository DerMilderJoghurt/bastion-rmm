using System.Diagnostics;
using Bastion.Agent.Actions.Autostart;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Geplante Aufgaben anlegen und bearbeiten (ab Agent 0.72.0).</summary>
public class TaskEditTests
{
    private static readonly TaskPlanDto Daily = new("Sicherung", TaskKinds.Daily, "/opt/sicherung.sh --voll", Time: "03:15");

    public static TheoryData<string> Kinds => [TaskKinds.Boot, TaskKinds.Once, TaskKinds.Interval, TaskKinds.Daily, TaskKinds.Weekly, TaskKinds.Monthly];

    private static TaskPlanDto Of(string kind) => kind switch
    {
        TaskKinds.Once => Daily with { Kind = kind, Date = "2027-02-03" },
        TaskKinds.Interval => Daily with { Kind = kind, Time = null, Minutes = 30 },
        TaskKinds.Weekly => Daily with { Kind = kind, Weekdays = [1, 5, 7] },
        TaskKinds.Monthly => Daily with { Kind = kind, Days = [1, 15] },
        TaskKinds.Boot => Daily with { Kind = kind, Time = null },
        _ => Daily with { Kind = kind },
    };

    [Theory, MemberData(nameof(Kinds))]
    public void Plan_IsComplete(string kind) => Assert.Null(Of(kind).Problem("linux", existing: false));

    [Fact]
    public void Plan_RejectsWhatDoesNotFit()
    {
        Assert.NotNull((Daily with { Name = "a/b" }).Problem("linux", false));
        Assert.NotNull((Daily with { Command = " " }).Problem("linux", false));
        Assert.NotNull((Daily with { Command = "a\nb" }).Problem("linux", false));
        Assert.NotNull((Daily with { Time = "25:00" }).Problem("linux", false));
        Assert.NotNull((Daily with { User = "a;b" }).Problem("linux", false));
        Assert.NotNull((Daily with { User = TaskUsers.SignedIn }).Problem("linux", false));
        Assert.NotNull((Daily with { Kind = TaskKinds.Weekly, Weekdays = [] }).Problem("linux", false));
        Assert.NotNull((Daily with { Kind = TaskKinds.Monthly, Days = [32] }).Problem("linux", false));
        Assert.NotNull((Daily with { Kind = TaskKinds.Logon }).Problem("linux", false));
        Assert.NotNull((Daily with { Kind = TaskKinds.Once, Date = "2027-02-03" }).Problem("macos", false));
        Assert.NotNull((Daily with { Kind = TaskKinds.Keep }).Problem("windows", false));
        Assert.Null((Daily with { Kind = TaskKinds.Keep, Command = null, User = TaskUsers.Keep }).Problem("windows", true));
        // Eine Cron-Angabe darf keine zweite Zeile und keinen Befehl einschleusen.
        Assert.Null((Daily with { Kind = TaskKinds.Cron, Cron = "0 3 * * 1-5" }).Problem("linux", true));
        Assert.NotNull((Daily with { Kind = TaskKinds.Cron, Cron = "0 3 * * 1-5 root rm" }).Problem("linux", true));
        Assert.NotNull((Daily with { Kind = TaskKinds.Cron, Cron = "0 3 * * 1-5" }).Problem("linux", false));
    }

    [Theory, MemberData(nameof(Kinds))]
    [InlineData(TaskKinds.Logon), InlineData(TaskKinds.Manual)]
    public void Windows_ReadsBackWhatItWrote(string kind)
    {
        var plan = Of(kind) with { Command = @"C:\Tools\sync.exe", Arguments = "/quiet \"a & b\"", Folder = @"C:\Tools" };
        var (xml, logon) = TaskXml.Create(plan);
        Assert.Equal(5, logon);
        var back = TaskXml.ToPlan(xml, plan.Name);
        Assert.Equal((kind, plan.Command, plan.Arguments, plan.Folder, TaskUsers.System), (back.Kind, back.Command, back.Arguments, back.Folder, back.User));
        if (kind is not (TaskKinds.Boot or TaskKinds.Interval or TaskKinds.Logon or TaskKinds.Manual)) Assert.Equal(plan.Time, back.Time);
        Assert.Equal((plan.Weekdays ?? [], plan.Days ?? [], plan.Date), (back.Weekdays ?? [], back.Days ?? [], back.Date), (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2) && a.Item3 == b.Item3);
        Assert.Equal(plan.Minutes, back.Minutes);
    }

    [Fact]
    public void Windows_ChangeLeavesTheRestAlone()
    {
        const string xml = """
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><RegistrationInfo><Author>Muster</Author></RegistrationInfo>
              <Triggers><EventTrigger><Subscription>x</Subscription></EventTrigger><LogonTrigger /></Triggers>
              <Principals><Principal id="Eins"><UserId>S-1-5-21-1</UserId><LogonType>S4U</LogonType></Principal></Principals>
              <Settings><Priority>7</Priority></Settings><Actions Context="Eins"><Exec id="los"><Command>alt.exe</Command><Arguments>/x</Arguments></Exec></Actions></Task>
            """;
        var plan = TaskXml.ToPlan(xml, "A");
        Assert.Equal((TaskKinds.Keep, TaskUsers.Keep, "alt.exe"), (plan.Kind, plan.User, plan.Command));
        var (next, logon) = TaskXml.Change(xml, plan with { Command = "neu.exe", Arguments = null });
        Assert.Equal(2, logon);
        Assert.Contains("<Priority>7</Priority>", next);
        Assert.Contains("EventTrigger", next);
        Assert.Contains("neu.exe", next);
        Assert.DoesNotContain("/x", next);
        Assert.Throws<InvalidOperationException>(() => TaskXml.Change(xml.Replace("S4U", "Password"), plan));
        Assert.Equal(5, TaskXml.Change(xml.Replace("S4U", "Password"), plan with { User = TaskUsers.System }).Logon);
    }

    [Theory]
    [InlineData("15 3 * * *", TaskKinds.Daily), InlineData("0 0 1,15 * *", TaskKinds.Monthly), InlineData("30 7 * * 1-5", TaskKinds.Weekly), InlineData("*/5 * * * *", TaskKinds.Interval)]
    [InlineData("0 */4 * * *", TaskKinds.Interval), InlineData("@reboot", TaskKinds.Boot), InlineData("0 3 1 1 *", TaskKinds.Cron), InlineData("7,9 3 * * *", TaskKinds.Cron), InlineData("0 3 1 * 1", TaskKinds.Cron)]
    public void Cron_IsReadAsAPlan(string when, string kind)
    {
        var plan = LinuxAutostart.CronPlan("x", when, "echo 1", "root");
        Assert.Equal((kind, TaskUsers.System), (plan.Kind, plan.User));
        Assert.Equal(when == "30 7 * * 1-5" ? "30 7 * * 1,2,3,4,5" : when, LinuxAutostart.CronWhen(plan));
    }

    [Fact]
    public void Cron_ReplacesOnlyThatLine()
    {
        const string text = "PATH=/bin\n# Notiz\n0 1 * * * root a\n0 1 * * * root b\n";
        var job = CronTable.Parse(text, withUser: true)[1];
        Assert.Equal("PATH=/bin\n# Notiz\n0 1 * * * root a\n15 3 * * * root echo 5\\%\n", CronTable.Replace(text, job.Line, true, LinuxAutostart.CronLine(Daily with { Command = "echo 5%" }, "root")));
        Assert.Equal("PATH=/bin\n# Notiz\n0 1 * * * root a\n", CronTable.Replace(text, job.Line, true, null));
        Assert.Null(CronTable.Replace(text, "0 9 * * * root fehlt", true, null));
    }

    [Theory, MemberData(nameof(Kinds))]
    public void Systemd_KnowsItsOwnUnitsUntilSomeoneEditsThem(string kind)
    {
        const string marker = "# Angelegt mit Bastion RMM ";
        var plan = Of(kind);
        var unit = LinuxAutostart.TimerUnit(plan);
        Assert.Equal(plan.ToJson(), LinuxAutostart.Decode(unit, marker, LinuxAutostart.TimerUnit)?.ToJson());
        Assert.Null(LinuxAutostart.Decode(unit + "OnBootSec=5\n", marker, LinuxAutostart.TimerUnit));
        Assert.Null(LinuxAutostart.Decode(marker + "kein-base64!\n", marker, LinuxAutostart.TimerUnit));
    }

    [Fact]
    public void Systemd_AcceptsTheCalendar()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/systemd-analyze")) return;
        foreach (var kind in new[] { TaskKinds.Once, TaskKinds.Daily, TaskKinds.Weekly, TaskKinds.Monthly, TaskKinds.Interval })
        {
            var calendar = LinuxAutostart.OnCalendar(Of(kind)).Split('\n')[0]["OnCalendar=".Length..];
            using var p = Process.Start(new ProcessStartInfo("systemd-analyze", ["calendar", calendar]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, calendar);
        }
    }

    [Fact]
    public void Systemd_LeavesTheCommandToTheShell()
        => Assert.Contains("ExecStart=/bin/sh -c \"echo \\\"$$HOME\\\" 5%% a\\\\b\"\n", LinuxAutostart.ServiceUnit(Daily with { Command = "echo \"$HOME\" 5% a\\b" }));

    [Theory, MemberData(nameof(Kinds))]
    public void Mac_ReadsBackWhatItWrote(string kind)
    {
        if (kind == TaskKinds.Once) return; // kennt macOS nicht
        var plan = Of(kind) with { Command = "echo <a> & b" };
        var text = MacAutostart.Plist(plan, "de.bastion-rmm.task.x");
        Assert.Contains("echo &lt;a&gt; &amp; b", text);
        Assert.Equal(plan.ToJson(), LinuxAutostart.Decode(text, "<!--Angelegt mit Bastion RMM ", p => MacAutostart.Plist(p, "de.bastion-rmm.task.x"))?.ToJson());
    }
}
