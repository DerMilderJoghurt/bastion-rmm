using Bastion.Agent.Sensors;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Was eine Messung für Status und Alarm bedeutet, ohne Datenbank (0.76.0).</summary>
public sealed class CheckTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Check = Guid.NewGuid(), Device = Guid.NewGuid();
    private const short Ok = (short)SensorStatus.Ok, Warning = (short)SensorStatus.Warning, Error = (short)SensorStatus.Error, Unknown = (short)SensorStatus.Unknown;

    /// <summary>Ein Check, der nacheinander Ergebnisse bekommt, wie der Server sie verarbeitet.</summary>
    private sealed class Line(int confirm = 1)
    {
        public CheckStateEntity State { get; } = new() { CheckId = Check, DeviceId = Device, Status = CheckStateEntity.Pending, Measured = CheckStateEntity.Pending, AtUtc = T0.AddDays(-1), SinceUtc = T0.AddDays(-1) };
        public CheckAlarmEntity? Alarm { get; private set; }
        public List<CheckAlarmEntity> All { get; } = [];

        public Line Gets(int minute, short status, bool late = false, bool quiet = false)
        {
            var before = State.Measured;
            var result = new CheckResultEntity { CheckId = Check, DeviceId = Device, AtUtc = T0.AddMinutes(minute), Status = status, Late = late };
            if (!CheckService.Apply(State, result, confirm)) return this;
            if (CheckService.Judge(Alarm, State, before, result, quiet) is { } raised) All.Add(Alarm = raised);
            if (Alarm?.EndedUtc is not null) Alarm = null;
            return this;
        }
    }

    [Fact]
    public void Ein_Befund_oeffnet_sofort_und_OK_schliesst()
    {
        var line = new Line().Gets(0, Ok).Gets(1, Warning);
        Assert.Equal((Warning, T0.AddMinutes(1)), (line.Alarm!.Status, line.Alarm.StartedUtc));
        line.Gets(2, Ok);
        Assert.Null(line.Alarm);
        Assert.Equal(T0.AddMinutes(2), Assert.Single(line.All).EndedUtc);
    }

    [Fact]
    public void Nicht_messbar_oeffnet_erst_beim_zweiten_Mal()
    {
        var line = new Line().Gets(0, Ok).Gets(1, Unknown);
        Assert.Null(line.Alarm);
        Assert.Null(line.Gets(2, Ok).Alarm);
        Assert.True(line.Gets(3, Unknown).Gets(4, Unknown).Alarm!.Unclear);
    }

    [Fact]
    public void Erst_nach_mehreren_Messungen_in_Folge()
    {
        var line = new Line(confirm: 3).Gets(0, Ok).Gets(1, Error).Gets(2, Error);
        Assert.Equal((Ok, Error, 2), (line.State.Status, line.State.Measured, line.State.Streak));
        Assert.Null(line.Alarm);
        Assert.Equal(Error, line.Gets(3, Error).Alarm!.Status);
        Assert.Equal((Ok, 0), (line.Gets(4, Ok).State.Status, line.State.Streak));
    }

    [Fact]
    public void Schlimmer_hebt_die_Bestaetigung_auf_besser_nicht()
    {
        var line = new Line().Gets(0, Warning);
        (line.Alarm!.HandledUtc, line.Alarm.HandledBy) = (T0, "t.muster");
        line.Gets(1, Warning);
        Assert.True(line.Alarm.Handled(T0));
        line.Gets(2, Error);
        Assert.Equal((Error, false), (line.Alarm.Status, line.Alarm.Handled(T0)));
        (line.Alarm.HandledUtc, line.Alarm.HandledBy) = (T0, "t.muster");
        // Pendelt der Wert, bleibt es ein Alarm mit dem schlimmsten Stand.
        line.Gets(3, Warning).Gets(4, Error);
        Assert.True(line.Alarm.Handled(T0));
        Assert.Single(line.All);
    }

    [Fact]
    public void Nachgereichtes_oeffnet_nichts_ein_OK_schliesst_aber()
    {
        Assert.Null(new Line().Gets(0, Ok).Gets(1, Error, late: true).Alarm);
        Assert.Null(new Line().Gets(0, Error).Gets(1, Ok, late: true).Alarm);
        // Älter als der letzte Stand: nur für den Verlauf.
        Assert.Equal(Ok, new Line().Gets(5, Ok).Gets(1, Error).State.Status);
    }

    [Fact]
    public void Ohne_Alarm_oder_in_Wartung_oeffnet_nichts()
    {
        var line = new Line().Gets(0, Error, quiet: true);
        Assert.Null(line.Alarm);
        Assert.NotNull(line.Gets(1, Error).Alarm);
        Assert.Null(line.Gets(2, Ok, quiet: true).Alarm);
    }

    [Fact]
    public void Zurueckgestellt_gilt_bis_zum_Zeitpunkt()
    {
        var alarm = new CheckAlarmEntity { HandledUtc = T0, SnoozeUntilUtc = T0.AddHours(1) };
        Assert.True(alarm.Handled(T0.AddMinutes(59)));
        Assert.False(alarm.Handled(T0.AddMinutes(61)));
        Assert.Equal("snoozed", AlarmHandling.Of(alarm, T0)!.Kind);
        Assert.Null(AlarmHandling.Of(alarm, T0.AddHours(2)));
    }

    [Fact]
    public void Warnung_und_Kritisch_steht_nur_mit_Alarm_da()
    {
        DeviceCheck On(bool silent = false, bool enabled = true) => new(new() { Id = Check, Silent = silent, Enabled = enabled }, null, null, null, null);
        var bad = new CheckStateEntity { Status = Error, Measured = Error, Streak = 1, SinceUtc = T0 };
        Assert.Equal(("bad", null), CheckViews.Shown(On(), bad, alarm: true, maintenance: false, closed: null));
        Assert.Equal((CheckViews.Quiet, "Alarm ausgeschaltet"), CheckViews.Shown(On(silent: true), bad, false, false, null));
        Assert.Equal((CheckViews.Quiet, "In Wartung"), CheckViews.Shown(On(), bad, false, true, null));
        Assert.Equal((CheckViews.Quiet, "Alarm geschlossen"), CheckViews.Shown(On(), bad, false, false, T0.AddMinutes(1)));
        Assert.Equal((CheckViews.Quiet, "Einmaliger Aussetzer"), CheckViews.Shown(On(), new() { Status = Unknown, Measured = Unknown, Streak = 1 }, false, false, null));
        Assert.Equal("off", CheckViews.Shown(On(enabled: false), bad, false, false, null).Status);
        Assert.Equal("pending", CheckViews.Shown(On(), null, false, false, null).Status);
    }

    [Fact]
    public void Geraeteliste_zaehlt_Checks_je_Zustand()
    {
        var counts = CheckCounts.Of([("ok", "A"), ("bad", "Zeta"), ("off", "Aus"), ("bad", "Alpha"), (CheckCounts.Handled, "Bekannt"), .. Enumerable.Range(1, 12).Select(i => ("warn", $"W{i:00}"))])!;
        Assert.Equal(new Dictionary<string, int> { ["ok"] = 1, ["bad"] = 2, [CheckCounts.Handled] = 1, ["warn"] = 12 }, counts.Count.ToDictionary());
        Assert.Equal(["Alpha", "Zeta"], counts.Names["bad"]);
        Assert.Equal(CheckCounts.MaxNames, counts.Names["warn"].Count);
        // Bei „OK“ reicht die Zahl. Deaktivierte sind weder das eine noch das andere.
        Assert.False(counts.Names.ContainsKey("ok"));
        Assert.Null(CheckCounts.Of([("off", "Aus")]));
    }

    [Fact]
    public void Der_Punkt_am_Reiter_ist_rot_bei_Fehler_und_orange_bei_Warnung()
    {
        DeviceCheck Of(Guid id, bool silent = false) => new(new() { Id = id, Silent = silent }, null, null, null, null);
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        Dictionary<Guid, CheckStateEntity> states = new() { [a] = new() { Status = Warning }, [b] = new() { Status = Error } };
        string? Dot(IEnumerable<DeviceCheck> checks, params Guid[] open) => CheckService.DotOf(checks, states, new(open.ToDictionary(x => x, _ => new CheckAlarmEntity()), new Dictionary<Guid, DateTimeOffset>(), false), T0);
        Assert.Equal("bad", Dot([Of(a), Of(b)], a, b));
        Assert.Equal("warn", Dot([Of(a), Of(b, silent: true)], a, b));
        Assert.Null(Dot([Of(a), Of(b)]));
        // Bestätigt und zurückgestellt zählt nicht (ab 0.79.0), abgelaufenes Zurückstellen schon wieder.
        string? With(CheckAlarmEntity alarm) => CheckService.DotOf([Of(a), Of(b)], states, new(new Dictionary<Guid, CheckAlarmEntity> { [a] = new(), [b] = alarm }, new Dictionary<Guid, DateTimeOffset>(), false), T0);
        Assert.Equal("warn", With(new() { HandledUtc = T0.AddHours(-2) }));
        Assert.Equal("warn", With(new() { HandledUtc = T0.AddHours(-2), SnoozeUntilUtc = T0.AddHours(1) }));
        Assert.Equal("bad", With(new() { HandledUtc = T0.AddHours(-2), SnoozeUntilUtc = T0.AddHours(-1) }));
    }

    [Theory]
    [InlineData(60, "alle 1 min")]
    [InlineData(900, "alle 15 min")]
    [InlineData(3600, "stündlich")]
    [InlineData(7200, "alle 2 h")]
    [InlineData(2700, "alle 45 min")]
    public void Intervall_in_Worten(int seconds, string text) => Assert.Equal(text, CheckService.Every(new CheckEntity { IntervalSeconds = seconds }));

    [Fact]
    public void Zusammenfassung_nennt_das_Schlimmste_zuerst()
    {
        CheckResultDto R(SensorStatus s, string text = "") => new(Check, T0, (int)s, text, new Dictionary<string, double>(), 5);
        Assert.Equal(("Warnung: 210 ms", "warn"), CheckViews.Summary([R(SensorStatus.Warning, "210 ms")]));
        Assert.Equal(("3 Checks ausgeführt: 1 Kritisch, 2 OK", "bad"), CheckViews.Summary([R(SensorStatus.Ok), R(SensorStatus.Error), R(SensorStatus.Ok)]));
    }

    // ---- Kontakt ----

    [Fact]
    public void Nur_ueberwachte_Server_loesen_Offline_Alarm_aus()
    {
        AgentEntity Agent(string type, bool watched = true) => new() { Id = Device, DeviceType = type, OfflineMonitoring = watched, LastSeenUtc = T0 };
        DeviceState Gone(OfflineLevel level, string key = "offline") => new(key, "", level, T0);
        var server = Agent("Server");
        var alarm = ContactAlarms.Judge(null, server, Gone(OfflineLevel.Warning), T0.AddMinutes(6))!;
        Assert.Equal((Warning, T0), (alarm.Status, alarm.StartedUtc));
        alarm.HandledUtc = T0;
        Assert.Null(ContactAlarms.Judge(alarm, server, Gone(OfflineLevel.Fault), T0.AddMinutes(11)));
        Assert.Equal((Error, null), (alarm.Status, alarm.HandledUtc));
        // In Wartung bleibt ein offener Alarm stehen, ein neuer kommt nicht dazu.
        Assert.Null(ContactAlarms.Judge(null, server, Gone(OfflineLevel.None), T0.AddMinutes(12)));
        ContactAlarms.Judge(alarm, server, Gone(OfflineLevel.None), T0.AddMinutes(12));
        Assert.Null(alarm.EndedUtc);
        ContactAlarms.Judge(alarm, server, Gone(OfflineLevel.None, "online"), T0.AddMinutes(13));
        Assert.Equal(T0.AddMinutes(13), alarm.EndedUtc);
        // Seit 0.76.1 zählt der Schalter am Gerät, auch bei Clients.
        Assert.Null(ContactAlarms.Judge(null, Agent("Laptop", false), Gone(OfflineLevel.Fault), T0));
        Assert.NotNull(ContactAlarms.Judge(null, Agent("Laptop"), Gone(OfflineLevel.Fault), T0));
        Assert.Null(ContactAlarms.Judge(null, Agent("Server", watched: false), Gone(OfflineLevel.Fault), T0));
        Assert.Null(ContactAlarms.Judge(null, server, Gone(OfflineLevel.None, "down"), T0));
    }

    [Fact]
    public void Folgealarme_nennen_das_Geraet_davor()
    {
        Assert.Equal("Folge des Ausfalls von Router", ContactAlarms.Follows("Router"));
        Assert.Equal(200, ContactAlarms.Follows(new string('x', 300)).Length);
    }

    [Fact]
    public void Netzwerkgeraet_ohne_Ping_Check_loest_Alarm_aus()
    {
        ContactAlarms.NetworkContact D(bool? online, bool asked = true, bool seen = true) => new(Device, online, seen ? T0 : null, asked);
        CheckAlarmEntity? Judge(CheckAlarmEntity? alarm, ContactAlarms.NetworkContact d, bool elsewhere = false, bool measured = true, bool care = false) => ContactAlarms.Judge(alarm, d, elsewhere, measured, care, T0.AddMinutes(5));
        var alarm = Judge(null, D(false))!;
        Assert.Equal((Error, T0, Device), (alarm.Status, alarm.StartedUtc, alarm.DeviceId));
        Assert.Null(Judge(null, D(true)));
        Assert.Null(Judge(null, D(null)));
        Assert.Null(Judge(null, D(false, asked: false)));
        Assert.Null(Judge(null, D(false, seen: false)));
        Assert.Null(Judge(null, D(false), care: true));
        // Meldet es der Ping-Check, gibt es keinen zweiten Alarm.
        Assert.Null(Judge(null, D(false), elsewhere: true));
        // Ist das überwachende Gerät weg oder läuft eine Wartung, bleibt der Alarm, wie er ist.
        Assert.Null(Judge(null, D(false), measured: false));
        Judge(alarm, D(true), measured: false); Judge(alarm, D(false), care: true); Judge(alarm, D(false));
        Assert.Null(alarm.EndedUtc);
        Judge(alarm, D(true));
        Assert.Equal(T0.AddMinutes(5), alarm.EndedUtc);
    }

    [Theory]
    [InlineData(true, "", null, true)]
    [InlineData(false, "NAS.example.net", null, true)]
    [InlineData(false, "router.example.net", null, false)]
    [InlineData(true, "", "Agent zu alt", false)]
    public void Ping_Check_auf_das_Geraet_selbst_meldet_den_Ausfall(bool auto, string address, string? problem, bool expected)
    {
        var check = new CheckEntity { Sensor = CheckService.PingSensor, Auto = auto, Settings = new() { ["address"] = address } };
        Assert.Equal(expected, new CheckService.NetworkChecks(Device, "nas.example.net", null, null, null, [new(check, null, null, null, problem)]).HasPing);
        Assert.False(new CheckService.NetworkChecks(Device, "nas.example.net", null, null, null, []).HasPing);
    }

    // ---- Am Gerät ----

    [Fact]
    public void Nach_langer_Pause_wird_nichts_nachgeholt()
    {
        var due = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var every = TimeSpan.FromMinutes(5);
        Assert.Equal(due + every, CheckRunner.Following(due, due.AddSeconds(3), every));
        Assert.Equal(due.AddHours(3) + every, CheckRunner.Following(due, due.AddHours(3), every));
        // Uhr zurückgestellt.
        Assert.Equal(due.AddHours(-2) + every, CheckRunner.Following(due, due.AddHours(-2), every));
    }

    [Fact]
    public void Ergebnisse_ueberstehen_einen_Neustart_des_Agents()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.Delete(file);
            CheckResultDto R(int n) => new(Check, T0.AddMinutes(n), 0, "OK", new Dictionary<string, double> { ["avg"] = n }, 5);
            var first = new CheckResults(file);
            for (var n = 0; n < 3; n++) first.Add(R(n));
            File.AppendAllText(file, "{\"CheckId\":\"abgebroch");
            var second = new CheckResults(file);
            second.Load();
            Assert.Equal([0.0, 1, 2], second.Next().Select(r => r.Values["avg"]));
            second.Done(second.Next());
            var third = new CheckResults(file);
            third.Load();
            Assert.Equal(0, third.Count);
        }
        finally { File.Delete(file); }
    }
}
