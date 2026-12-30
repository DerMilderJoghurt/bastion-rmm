using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Languages;

namespace Bastion.Tests;

/// <summary>Jobs (ab 0.100.0): Zeitplan, Regeln, Angaben und Ursachen.</summary>
public class JobTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static DateTimeOffset Local(int year, int month, int day, int hour = 0, int minute = 0)
    {
        var at = new DateTime(year, month, day, hour, minute, 0);
        return new(at, Berlin.GetUtcOffset(at));
    }

    private static JobEntity Job(Action<JobEntity>? change = null)
    {
        var j = new JobEntity { Id = Guid.NewGuid(), Name = "Test", Kind = JobKinds.Scan, OptionsJson = "{}", Devices = [Guid.NewGuid()], Times = [180], Days = 1 << 6 };
        change?.Invoke(j);
        return j;
    }

    private static JobEntity Of(string kind, JobOptions options, Action<JobEntity>? change = null)
    {
        var j = Job(change);
        (j.Kind, j.OptionsJson) = (kind, JobRules.ToJson(JobRules.Clean(kind, options)));
        return j;
    }

    private static void Same(DateTimeOffset expected, DateTimeOffset? actual) => Assert.Equal(expected.UtcDateTime, actual?.UtcDateTime);

    // ---- Zeitplan ----

    [Fact]
    public void Woechentlich_am_Sonntag_um_drei()
    {
        var j = Job();
        Assert.Equal("Jeden Sonntag um 03:00 Uhr", JobPlan.Text(j));
        Same(Local(2027, 1, 3, 3), JobPlan.Next(j, Berlin, Local(2026, 12, 28, 12), null));
        Same(Local(2027, 1, 10, 3), JobPlan.Next(j, Berlin, Local(2027, 1, 3, 3), null));
        Same(Local(2026, 12, 27, 3), JobPlan.Last(j, Berlin, Local(2026, 11, 1), Local(2026, 12, 28, 12), null));
        Assert.Null(JobPlan.Last(j, Berlin, Local(2026, 12, 27, 3), Local(2026, 12, 28, 12), null));
    }

    [Fact]
    public void Monatlich_vierteljaehrlich_und_jaehrlich()
    {
        // Den 31. gibt es im Februar nicht, dann zählt der letzte Tag.
        var last = Job(j => (j.Repeat, j.MonthDay) = (JobPlan.Monthly, 31));
        Same(Local(2027, 2, 28, 3), JobPlan.Next(last, Berlin, Local(2027, 1, 31, 4), null));
        Assert.Equal("Am letzten Tag im Monat um 03:00 Uhr", JobPlan.Text(last));

        var friday = Job(j => (j.Repeat, j.MonthWeek, j.Days) = (JobPlan.Monthly, 5, 1 << 4));
        Same(Local(2027, 1, 29, 3), JobPlan.Next(friday, Berlin, Local(2027, 1, 1), null));

        var quarter = Job(j => (j.Repeat, j.MonthDay, j.Month) = (JobPlan.Quarterly, 15, 2));
        Same(Local(2027, 2, 15, 3), JobPlan.Next(quarter, Berlin, Local(2026, 12, 28), null));
        Same(Local(2027, 5, 15, 3), JobPlan.Next(quarter, Berlin, Local(2027, 2, 15, 3), null));

        var year = Job(j => (j.Repeat, j.MonthDay, j.Month) = (JobPlan.Yearly, 1, 12));
        Same(Local(2027, 12, 1, 3), JobPlan.Next(year, Berlin, Local(2026, 12, 2), null));
        Same(Local(2026, 12, 1, 3), JobPlan.Last(year, Berlin, Local(2026, 1, 1), Local(2027, 6, 1), null));
    }

    [Fact]
    public void Die_Uhrzeit_bleibt_bei_der_Zeitumstellung()
    {
        var j = Job(j => j.Repeat = JobPlan.Daily);
        Same(new(2027, 3, 27, 2, 0, 0, TimeSpan.Zero), JobPlan.Next(j, Berlin, Local(2027, 3, 27, 1), null));
        Same(new(2027, 3, 28, 1, 0, 0, TimeSpan.Zero), JobPlan.Next(j, Berlin, Local(2027, 3, 27, 12), null));
    }

    [Fact]
    public void Abstand_ab_Systemstart()
    {
        var j = Job(j => (j.Schedule, j.Every, j.FromBoot, j.Days) = (JobPlan.Every, 240, true, 127));
        var boot = Local(2026, 12, 28, 7, 13);
        Same(Local(2026, 12, 28, 15, 13), JobPlan.Next(j, Berlin, Local(2026, 12, 28, 12), boot));
        Same(Local(2026, 12, 28, 11, 13), JobPlan.Last(j, Berlin, Local(2026, 12, 27), Local(2026, 12, 28, 12), boot));
        Assert.True(JobPlan.Repeating(j));
        Assert.Null(JobRules.Problem(j));
        Assert.NotNull(JobPlan.Problem(Job(x => (x.Schedule, x.Every, x.Days) = (JobPlan.Every, 5, 127))));
    }

    [Fact]
    public void Einmalig_kommt_nur_einmal()
    {
        var j = Job(j => (j.Schedule, j.OnceAt) = (JobPlan.Once, new DateTime(2027, 1, 10, 22, 0, 0)));
        Assert.False(JobPlan.Repeating(j));
        Same(Local(2027, 1, 10, 22), JobPlan.Next(j, Berlin, Local(2026, 12, 28), null));
        Assert.Null(JobPlan.Next(j, Berlin, Local(2027, 1, 10, 22), null));
        Same(Local(2027, 1, 10, 22), JobPlan.Last(j, Berlin, Local(2026, 12, 28), Local(2027, 2, 1), null));
        Assert.Equal("Bitte Datum und Uhrzeit angeben.", JobPlan.Problem(Job(x => x.Schedule = JobPlan.Once)));
    }

    [Theory]
    [InlineData(21, false)]
    [InlineData(22, true)]
    [InlineData(23, true)]
    [InlineData(3, true)]
    [InlineData(5, false)]
    public void Einmal_je_Geraet_im_Zeitfenster_ueber_Mitternacht(int hour, bool may)
    {
        var j = Job(j => (j.Schedule, j.WindowFrom, j.WindowTo, j.FirstAt) = (JobPlan.Device, 22 * 60, 5 * 60, new DateTime(2027, 1, 1)));
        Assert.Null(JobPlan.Problem(j));
        Assert.Equal(may, JobPlan.DeviceTime(j, Berlin, Local(2027, 1, 5, hour)));
        Assert.False(JobPlan.DeviceTime(j, Berlin, Local(2026, 12, 30, hour)));
    }

    [Fact]
    public void Nachholen_reicht_nie_ueber_den_naechsten_Abstand_hinaus()
    {
        var (slot, grace) = (Local(2027, 1, 1, 3), TimeSpan.FromMinutes(10));
        Same(slot.AddMinutes(10), JobPlan.Until(Job(), slot, grace));
        Same(slot.AddDays(7), JobPlan.Until(Job(j => j.CatchUp = 7 * JobPlan.Day), slot, grace));
        Same(slot.AddMinutes(60), JobPlan.Until(Job(j => (j.Schedule, j.Every, j.CatchUp) = (JobPlan.Every, 60, 7 * JobPlan.Day)), slot, grace));
    }

    // ---- Regeln ----

    [Fact]
    public void Ein_Neustart_laeuft_nie_beim_Systemstart()
    {
        Assert.Null(JobRules.Problem(Of(JobKinds.Power, new())));
        Assert.Contains("käme nie zur Ruhe", JobRules.Problem(Of(JobKinds.Power, new(), j => j.AtBoot = true)));
        Assert.Contains("mindestens eine Stunde", JobRules.Problem(Of(JobKinds.Power, new(), j => (j.Schedule, j.Every, j.FromBoot, j.Days) = (JobPlan.Every, 30, true, 127))));
        Assert.Null(JobRules.Problem(Of(JobKinds.Scan, new(), j => j.AtBoot = true)));
    }

    [Fact]
    public void Gefaehrliches_ist_ab_Werk_aus()
    {
        Assert.True(JobRules.Clean(JobKinds.Power, new()) is { Force: false, Users: JobRules.Ask, Warn: 5, Asks: 3 });
        var j = new JobEntity { Kind = JobKinds.Power };
        Assert.Null(new JobInput { Plan = new() { Times = ["03:00"], Repeat = JobPlan.Daily } }.Apply(j, new()));
        Assert.Equal(0, j.CatchUp);
        var scan = new JobEntity { Kind = JobKinds.Scan };
        Assert.Null(new JobInput { Plan = new() { Times = ["03:00"], Repeat = JobPlan.Daily } }.Apply(scan, new()));
        Assert.Equal(JobSettings.DefaultCatchUp, scan.CatchUp);
    }

    [Theory]
    [InlineData("quatsch", "Diese Art gibt es nicht.")]
    public void Unbekannte_Arten_gibt_es_nicht(string kind, string problem) => Assert.Equal(problem, JobRules.Problem(Job(j => j.Kind = kind)));

    [Fact]
    public void Jede_Art_prueft_ihre_Angaben()
    {
        Assert.Equal("Bitte mindestens eine Zuweisung oder ein Gerät wählen.", JobRules.Problem(Job(j => j.Devices = [])));
        Assert.StartsWith("Der Befehl braucht", JobRules.Problem(Of(JobKinds.Cmd, new() { Script = " \n" })));
        Assert.Null(JobRules.Problem(Of(JobKinds.Cmd, new() { Script = "ipconfig /flushdns" })));
        Assert.Equal("Bitte mindestens einen Dienst wählen.", JobRules.Problem(Of(JobKinds.Service, new() { Services = [new("  ")] })));
        Assert.Null(JobRules.Problem(Of(JobKinds.Service, new() { Services = [new("Spooler", "Druckwarteschlange")] })));
        Assert.Contains("kein Paket dieser Quelle", JobRules.Problem(Of(JobKinds.Uninstall, new() { Source = "winget", Programs = [new("a b; rm", "X")] })));
        Assert.Equal("apt:curl", JobRules.Options(Of(JobKinds.Uninstall, new() { Source = "apt", Programs = [new("curl", "curl")] })).Programs![0].Id);
        Assert.Null(JobRules.Problem(Of(JobKinds.Uninstall, new() { Programs = [new("Beispiel 1.0", "Beispiel 1.0")] })));
        Assert.StartsWith("Die Nachricht braucht", JobRules.Problem(Of(JobKinds.Notice, new())));
        Assert.StartsWith("Bitte einen Namen für die Wartung", JobRules.Problem(Of(JobKinds.Maintenance, new())));
        Assert.Null(JobRules.Problem(Of(JobKinds.Wol, new() { Macs = ["001122aabbcc", "unsinn"] })));
    }

    [Theory]
    [InlineData("00-11-22-aa-bb-cc", "00:11:22:AA:BB:CC")]
    [InlineData("0011.22aa.bbcc", "00:11:22:AA:BB:CC")]
    [InlineData("00:11:22:aa:bb", null)]
    [InlineData("zz:11:22:aa:bb:cc", null)]
    public void MAC_Adressen_in_jeder_Schreibweise(string text, string? mac) => Assert.Equal(mac, JobRules.Mac(text));

    [Fact]
    public void Nullzeichen_kommen_nicht_in_die_Datenbank()
    {
        var j = Job();
        Assert.Null(new JobInput { Name = "Dr\0ucker", Kind = JobKinds.Cmd, Options = new() { Script = "echo\0 1" } }.Apply(j, new()));
        Assert.Equal("Drucker", j.Name);
        Assert.DoesNotContain("\\u0000", j.OptionsJson);
        Assert.Equal("echo 1", JobRules.Options(j).Script);
    }

    [Fact]
    public void Was_fehlt_bleibt_beim_Aendern()
    {
        var j = Of(JobKinds.Service, new() { Op = JobRules.Stop, Services = [new("Spooler")] });
        var (before, devices) = (j.OptionsJson, j.Devices);
        Assert.Null(new JobInput { Name = "Neu" }.Apply(j, new()));
        Assert.Equal(("Neu", before, devices, JobPlan.Weekly), (j.Name, j.OptionsJson, j.Devices, j.Repeat));
        // Lesen und unverändert zurückschreiben ändert nichts.
        Assert.Null(JobInput.Of(j).Apply(j, new()));
        Assert.Equal((before, 64, 180), (j.OptionsJson, j.Days, Assert.Single(j.Times)));
        // Eine andere Art nimmt keine alten Angaben mit.
        Assert.Null(new JobInput { Kind = JobKinds.Scan }.Apply(j, new()));
        Assert.Null(JobRules.Options(j).Services);
        Assert.Equal("Bitte die Uhrzeiten so angeben: 03:00.", new JobInput { Plan = new() { Times = ["drei"] } }.Apply(j, new()));
    }

    [Fact]
    public void Jede_Art_laeuft_nur_wo_sie_passt()
    {
        var cmd = Of(JobKinds.Cmd, new() { Script = "ver" });
        Assert.Null(JobRules.Unfit(cmd, JobRules.Options(cmd), "windows"));
        Assert.NotNull(JobRules.Unfit(cmd, JobRules.Options(cmd), "linux"));
        var brew = Of(JobKinds.Uninstall, new() { Source = "brew", Programs = [new("wget", "wget")] });
        Assert.Null(JobRules.Unfit(brew, JobRules.Options(brew), "macos"));
        Assert.NotNull(JobRules.Unfit(brew, JobRules.Options(brew), "windows"));
        Assert.Null(JobRules.Unfit(Job(), new(), "linux"));
    }

    [Theory]
    [InlineData(0, 10080, "warn", true)]
    [InlineData(-1, 10080, "warn", false)]
    [InlineData(120, 0, "warn", false)]
    [InlineData(120, 240, "egal", false)]
    public void Vorgaben_haben_Grenzen(int delay, int catchUp, string alarm, bool ok) => Assert.Equal(ok, JobSettings.Problem(delay, catchUp, alarm) is null);

    [Theory]
    [InlineData(0, "ok"), InlineData(1, "bad"), InlineData(2, "warn"), InlineData(3, "bad"), InlineData(null, "bad")]
    public void Befehle_enden_wie_Skripte(int? code, string state)
        => Assert.Equal(state, JobService.CommandState(new(Guid.NewGuid(), code, "", "", null, 5)));

    [Fact]
    public void Ein_Skript_gilt_je_Einsatz()
    {
        Bastion.Server.Library.IndexedScript Of(bool jobs, bool checks, bool flows) => new(Guid.NewGuid(), "Probe", "", "", jobs, checks, "released", "own", 1, new()) { ForWorkflows = flows };
        Assert.Null(Bastion.Server.Library.ScriptIndex.UnusableInWorkflow(Of(false, false, true)));
        Assert.NotNull(Bastion.Server.Library.ScriptIndex.UnusableInWorkflow(Of(true, true, false)));
        Assert.Null(Bastion.Server.Library.ScriptIndex.UnusableForHealing(Of(false, true, false)));
        Assert.NotNull(Bastion.Server.Library.ScriptIndex.UnusableForHealing(Of(false, false, true)));
    }

    // ---- Ursachen ----

    private static JobRunEntity Run(string message, int? code = null, string errors = "", string state = JobRunEntity.Failed) => new() { State = state, Message = message, Code = code, Errors = errors };

    [Fact]
    public void Ursachen_in_einfachen_Worten()
    {
        var service = Of(JobKinds.Service, new() { Services = [new("Spooler")] });
        Assert.Equal("disabled", JobCauses.Of(service, Run("Fehler", 1058))?.Key);
        Assert.Equal("denied", JobCauses.Of(service, Run("Zugriff verweigert"))?.Key);
        Assert.Equal("service", JobCauses.Of(service, Run("Unbekannt"))?.Key);
        Assert.Equal("unknown", JobCauses.Of(Of(JobKinds.Cmd, new() { Script = "x" }), Run("Code 9009", 9009))?.Key);
        Assert.Equal("exit", JobCauses.Of(Of(JobKinds.Cmd, new() { Script = "x" }), Run("Code 7", 7))?.Key);
        Assert.Equal("offline", JobCauses.Of(service, Run("", state: JobRunEntity.Expired))?.Key);
        Assert.Null(JobCauses.Of(service, Run("", state: JobRunEntity.Ok)));
        Assert.Null(JobCauses.Of(service, Run("", state: JobRunEntity.Cancelled)));
    }

    // ---- Zugang ----

    [Fact]
    public void Jede_Art_braucht_ihr_eigenes_Recht()
    {
        Assert.All(JobKinds.All, k => Assert.True(k.Permission.StartsWith("any:", StringComparison.Ordinal) || FinerPermissionTests.Asks(k.Permission), k.Key));
        Assert.True(FinerPermissionTests.Asks(Bastion.Server.Users.Permissions.JobsRunStart));
    }

    // ---- Englisch ----

    private static string English(string text)
    {
        var (before, english) = (Texts.Current, new LanguageStore().Find("en")!);
        try { Texts.Current = new(english, DateStyle.For(null, english)); return Texts.Say(text); }
        finally { Texts.Current = before; }
    }

    [Fact]
    public void Der_Zeitplan_steht_auch_auf_Englisch_da()
    {
        void Check(string expected, Action<JobEntity> change) => Assert.Equal(expected, English(JobPlan.Text(Job(change))));
        Check("Every Sunday at 03:00", _ => { });
        Check("Every Sunday at 03:00 and at system start", j => j.AtBoot = true);
        Check("Daily at 03:00, 15:30", j => (j.Repeat, j.Times) = (JobPlan.Daily, [180, 930]));
        Check("On the last day of the month at 03:00", j => (j.Repeat, j.MonthDay) = (JobPlan.Monthly, 31));
        Check("On day 15 of the month at 03:00", j => (j.Repeat, j.MonthDay) = (JobPlan.Monthly, 15));
        Check("On the last Friday of the month at 03:00", j => (j.Repeat, j.MonthWeek, j.Days) = (JobPlan.Monthly, 5, 16));
        Check("On day 15 of month 2 of the quarter at 03:00", j => (j.Repeat, j.MonthDay, j.Month) = (JobPlan.Quarterly, 15, 2));
        Check("On March 1 at 03:00", j => (j.Repeat, j.MonthDay, j.Month) = (JobPlan.Yearly, 1, 3));
        Check("Every 4 hours, from system start", j => (j.Schedule, j.Every, j.FromBoot, j.Days) = (JobPlan.Every, 240, true, 127));
        Check("Once per device", j => j.Schedule = JobPlan.Device);
        Check("At system start", j => (j.Schedule, j.AtBoot) = (JobPlan.None, true));
    }

    [Theory]
    [InlineData("Der Job beginnt (Neustarten, nachgeholt)", "The job starts (Restart, caught up)")]
    [InlineData("Der Befehl endete mit Code 3.", "The command ended with code 3.")]
    [InlineData("Neu gestartet, nach 3 Minuten wieder da", "Restarted, back after 3 minutes")]
    [InlineData("Neustart beauftragt, Vorwarnung 5 Minuten vorher", "Restart ordered, warning 5 minutes before")]
    [InlineData("„Druckwarteschlange“ neu gestartet", "“Druckwarteschlange” restarted")]
    [InlineData("„Druckwarteschlange“ gibt es auf diesem Gerät nicht", "“Druckwarteschlange” does not exist on this device")]
    [InlineData("Startet das Gerät neu, wenn es seit 7 Tagen keinen Neustart gab", "Restarts the device if there was no restart for 7 days")]
    [InlineData("Von Hand gestartet von Alex, das Gerät ist offline", "Started by hand by Alex, the device is offline")]
    [InlineData("Auf 4 Geräten gestartet. 1 laufen schon. Offline sind 2, dort geht es los, sobald sie wieder da sind.", "Started on 4 devices. 1 are already running. 2 are offline, it starts there as soon as they are back.")]
    public void Meldungen_stehen_auch_auf_Englisch_da(string german, string english) => Assert.Equal(english, English(german));

    [Fact]
    public void Ein_Neustart_von_Hand_gilt_nicht_als_Erfolg_des_aufgehaltenen_Jobs()
    {
        var start = DateTimeOffset.UtcNow;
        var step = new JobStep { Phase = JobStep.Asked, Since = start, Job = "1", Boot = start.AddDays(-1), Until = start.AddHours(1) };
        DateTimeOffset boot = start.AddMinutes(6), back = start.AddMinutes(7);
        (string State, string Message)? End(JobStep s, DateTimeOffset? connected, DateTimeOffset at, bool off = false, bool down = false, bool confirms = true) => JobService.PowerEnd(s, off, connected, boot, down, confirms, at);

        Assert.Null(End(step, null, back));
        Assert.Null(End(step, back, back.AddMinutes(2)));
        Assert.Equal((JobRunEntity.Warning, JobService.OtherRestart), End(step, back, back.AddMinutes(4)));
        // Ältere Agents bestätigen zu spät, und eine abgelöste Rückfrage bestätigt niemand mehr.
        Assert.Equal(JobRunEntity.Ok, End(step, back, back, confirms: false)?.State);
        Assert.Equal(JobRunEntity.Ok, End(step with { Job = null }, back, back)?.State);
        Assert.Equal((JobRunEntity.Ok, "Neu gestartet, nach 2 Minuten wieder da"), End(step with { Phase = JobStep.Restarting, Since = start.AddMinutes(5) }, back, back));
        // Kein Neustart: Das Gerät lief die ganze Zeit.
        Assert.Equal(JobRunEntity.Failed, JobService.PowerEnd(step, false, start.AddDays(-1), step.Boot, false, true, start.AddMinutes(61))?.State);

        Assert.Null(End(step, null, back, off: true));
        Assert.Equal((JobRunEntity.Ok, "Heruntergefahren."), End(step, null, back, off: true, down: true));
    }
}
