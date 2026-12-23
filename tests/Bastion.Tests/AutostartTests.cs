#pragma warning disable CA1416 // Die geprüften Teile rechnen nur und brauchen kein Windows.
using Bastion.Agent.Actions.Autostart;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Autostart und geplante Aufgaben: was der Agent aus Windows, systemd, cron und launchd liest.</summary>
public sealed class AutostartTests
{
    private static string Task(string triggers) => $"""
        <?xml version="1.0"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Sichert die Daten.</Description></RegistrationInfo>
          <Triggers>{triggers}</Triggers>
          <Principals><Principal id="Author"><UserId>S-1-5-18</UserId></Principal></Principals>
          <Actions><Exec><Command>C:\Tools\backup.exe</Command><Arguments>/full</Arguments></Exec></Actions>
        </Task>
        """;

    [Theory]
    [InlineData("<CalendarTrigger><StartBoundary>2026-01-01T03:00:00</StartBoundary><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>", "Täglich um 03:00")]
    [InlineData("<CalendarTrigger><StartBoundary>2026-01-01T03:00:00</StartBoundary><ScheduleByWeek><DaysOfWeek><Monday/><Friday/></DaysOfWeek><WeeksInterval>2</WeeksInterval></ScheduleByWeek></CalendarTrigger>", "Alle 2 Wochen: Mo, Fr um 03:00")]
    [InlineData("<LogonTrigger/><BootTrigger><Enabled>false</Enabled></BootTrigger>", "Bei jeder Anmeldung")]
    [InlineData("<TimeTrigger><StartBoundary>2020-01-01T00:00:00</StartBoundary><Repetition><Interval>PT5M</Interval></Repetition></TimeTrigger>", "Alle 5 Minuten")]
    [InlineData("", null)]
    public void Windows_Aufgaben(string triggers, string? schedule)
    {
        var info = TaskXml.Parse(Task(triggers));
        Assert.Equal((@"C:\Tools\backup.exe /full", schedule, "S-1-5-18", "Sichert die Daten."), (info.Command, info.Schedule, info.User, info.Description));
    }

    [Fact]
    public void Kaputte_Aufgaben_stoeren_nicht() => Assert.Null(TaskXml.Parse("<Task><kaputt").Command);

    [Fact]
    public void Windows_merkt_sich_ausgeschaltete_Programme()
    {
        Assert.True(WindowsAutostart.IsOn(null));
        Assert.True(WindowsAutostart.IsOn([2, 0, 0, 0]));
        Assert.True(WindowsAutostart.IsOn([6, 0, 0, 0]));
        Assert.False(WindowsAutostart.IsOn([3, 0, 0, 0]));
        var now = DateTimeOffset.UtcNow;
        Assert.True(WindowsAutostart.IsOn(WindowsAutostart.ApprovedValue(true, now)));
        var off = WindowsAutostart.ApprovedValue(false, now);
        Assert.False(WindowsAutostart.IsOn(off));
        Assert.Equal((12, now.ToFileTime()), (off.Length, BitConverter.ToInt64(off, 4)));
        Assert.Equal((false, true), (WindowsAutostart.Outcome(0).Failed, WindowsAutostart.Outcome(1).Failed));
    }

    private const string Crontab = """
        # Kommentar
        PATH=/usr/bin:/bin
        */5 * * * * root /opt/check.sh --quick
        #bastion-aus# 30 2 * * 1-5 backup /opt/backup.sh > /dev/null 2>&1
        @reboot root /opt/start.sh
        kaputt
        """;

    [Fact]
    public void Cron_liest_und_schaltet_einzelne_Zeilen()
    {
        var jobs = CronTable.Parse(Crontab, withUser: true);
        Assert.Equal(["Alle 5 Minuten", "Mo–Fr um 02:30", "Beim Start des Geräts"], jobs.Select(j => CronTable.Describe(j.When)));
        Assert.Equal([true, false, true], jobs.Select(j => j.Enabled));
        Assert.Equal(("backup", "/usr/bin:/bin"), (jobs[1].User, jobs[1].Environment["PATH"]));

        var off = CronTable.Switch(Crontab, jobs[0].Line, on: false)!;
        Assert.Contains("\n#bastion-aus# */5 * * * * root /opt/check.sh --quick\n", off);
        Assert.False(CronTable.Parse(off, true)[0].Enabled);
        // Wieder ein: Datei wie vorher, auch der Rest ist unberührt.
        Assert.Equal(Crontab, CronTable.Switch(off, jobs[0].Line, on: true));
        Assert.Null(CronTable.Switch(Crontab, "0 0 * * * root /opt/anders", on: false));
        Assert.Null(CronTable.Switch(Crontab, jobs[0].Line, on: true));
        // Ohne Benutzer in der Zeile (crontab eines Benutzers) gehört alles zum Befehl.
        Assert.Equal("root /opt/check.sh --quick", CronTable.Parse(Crontab, withUser: false)[0].Command);
    }

    [Theory]
    [InlineData("0 3 * * *", "Täglich um 03:00")]
    [InlineData("15 * * * *", "Stündlich, Minute 15")]
    [InlineData("0 0 1 * *", "Monatlich am 1. um 00:00")]
    [InlineData("0 6 * * 0,3", "Wöchentlich: So, Mi um 06:00")]
    [InlineData("1-59/2 3 * 2 *", "1-59/2 3 * 2 *")]
    [InlineData("0 3 1 * 1", "0 3 1 * 1")]
    public void Cron_als_Text(string when, string text) => Assert.Equal(text, CronTable.Describe(when));

    [Fact]
    public void Cron_Befehl_mit_Prozentzeichen()
    {
        Assert.Equal("date +%F", CronTable.ShellCommand(@"date +\%F"));
        Assert.Null(CronTable.ShellCommand("mail root%Hallo"));
        Assert.Equal("certbot", LinuxAutostart.Title("test -x /usr/bin/certbot && certbot -q renew"));
        Assert.Equal("sessionclean", LinuxAutostart.Title("[ -x /usr/lib/php/sessionclean ] && if [ ! -d /run/systemd/system ]; then /usr/lib/php/sessionclean; fi"));
        Assert.Equal("python3 job.py", LinuxAutostart.Title("cd /srv && python3 -u /srv/job.py"));
    }

    [Fact]
    public void Timer_von_systemd()
    {
        const string List = """
            Thu 2026-12-24 00:00:00 UTC 6h left       Wed 2026-12-23 00:00:12 UTC 17h ago      logrotate.timer  logrotate.service
            -                           -             Tue 2026-12-22 10:00:00 UTC 1 day ago    einmal.timer     einmal.service
            -                           -             -                           -            nie.timer        nie.service

            3 timers listed.
            """;
        var timers = LinuxAutostart.ParseTimers(List);
        Assert.Equal(["logrotate.timer", "einmal.timer", "nie.timer"], timers.Select(t => t.Unit));
        Assert.Equal((new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 23, 0, 0, 12, TimeSpan.Zero)), (timers[0].Next, timers[0].Last));
        Assert.Equal((null, new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero)), (timers[1].Next, timers[1].Last));
        Assert.Equal((null, null), (timers[2].Next, timers[2].Last));

        var show = LinuxAutostart.ParseShow("""
            Id=logrotate.timer
            Unit=logrotate.service
            Description=Daily rotation of log files
            UnitFileState=enabled
            ActiveState=active
            FragmentPath=/usr/lib/systemd/system/logrotate.timer
            TimersCalendar={ OnCalendar=*-*-* 00:00:00 ; next_elapse=Thu 2026-12-24 00:00:00 UTC }

            Id=logrotate.service
            ActiveState=inactive
            Result=exit-code
            ExecMainStatus=1
            ExecStart={ path=/usr/sbin/logrotate ; argv[]=/usr/sbin/logrotate /etc/logrotate.conf ; ignore_errors=no ; status=1/FAILURE }
            """);
        var entry = LinuxAutostart.ToTimer("logrotate.timer", show["logrotate.timer"], timers[0], show).ToDto();
        Assert.Equal(("logrotate", true, true, true, "Täglich um 00:00", "/usr/sbin/logrotate /etc/logrotate.conf"), (entry.Name, entry.Enabled, entry.System, entry.CanToggle, entry.Schedule, entry.Command));
        Assert.Equal((true, "Fehlgeschlagen (exit-code, Code 1)"), (entry.Failed, entry.Result));
        var masked = LinuxAutostart.ToTimer("x.timer", new() { ["UnitFileState"] = "masked" }, null, []).ToDto();
        Assert.Equal((false, false), (masked.CanToggle, masked.CanRun));
    }

    [Fact]
    public void Zeitplaene_von_launchd()
    {
        static (bool, string) Plan(Dictionary<string, object?> plist, string type = "agent") => MacAutostart.Schedule(plist, type);
        Assert.Equal((true, "Alle 6 Stunden"), Plan(new() { ["StartInterval"] = 21600L }));
        Assert.Equal((true, "Täglich um 04:30"), Plan(new() { ["StartCalendarInterval"] = new Dictionary<string, object?> { ["Hour"] = 4L, ["Minute"] = 30L } }));
        Assert.Equal((false, "Bei der Anmeldung"), Plan(new() { ["RunAtLoad"] = true }));
        Assert.Equal((false, "Läuft dauernd"), Plan(new() { ["KeepAlive"] = true, ["RunAtLoad"] = true }, "daemon"));
        var entry = MacAutostart.FromPlist("/Library/LaunchDaemons/x.plist", new Dictionary<string, object?> { ["Label"] = "com.example.job", ["ProgramArguments"] = new List<object?> { "/usr/local/bin/job", "-v" } }, "daemon", null)!;
        Assert.Equal(("com.example.job", "/usr/local/bin/job -v", "root"), (entry.Name, entry.Command, entry.User));
        Assert.Null(MacAutostart.FromPlist("/x.plist", new Dictionary<string, object?> { ["Label"] = "a;b" }, "daemon", null));
    }

    [Fact]
    public void Der_Server_nimmt_nur_lesbare_Listen_an()
    {
        var state = new AutostartDto([new("run|x", false, "run", "Beispiel", true, "x.exe", CanToggle: true)], ["Cron: gesperrt"], 3);
        var stored = AutostartDto.Parse(SnapshotStore.Normalize(AgentActions.Autostart, state.Pack()))!;
        Assert.Equal((state.Items[0], 3), (stored.Items[0], stored.More));
        Assert.Null(SnapshotStore.Normalize(AgentActions.Autostart, "{}"));
        Assert.Null(SnapshotStore.Normalize(AgentActions.Autostart, "kein Paket"));
    }
}
