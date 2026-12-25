using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Updates;

namespace Bastion.Tests;

/// <summary>Reihenfolge der Agent-Updates (ab 0.63.0): wer bekommt eine freigegebene Version wann.</summary>
public class AgentScheduleTests
{
    private static readonly Guid Pc = Guid.NewGuid(), Server = Guid.NewGuid(), New = Guid.NewGuid();
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset Released = Utc("2026-06-01 10:00"); // 12:00 in Berlin

    private static DateTimeOffset Utc(string text) => new(DateTime.Parse(text), TimeSpan.Zero);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => Berlin;
    }

    [Theory]
    [InlineData(0, null, null, "2026-06-01 10:00", "2026-06-01 10:00")]
    [InlineData(3, null, null, "2026-06-01 10:00", "2026-06-04 10:00")]
    [InlineData(3, null, null, "2026-06-09 10:00", "2026-06-09 10:00")] // längst dran
    [InlineData(0, "22:00", "06:00", "2026-06-01 10:00", "2026-06-01 20:00")] // heute Abend
    [InlineData(0, "22:00", "06:00", "2026-06-02 01:00", "2026-06-02 01:00")] // nach Mitternacht noch offen
    [InlineData(0, "22:00", "06:00", "2026-06-02 04:00", "2026-06-02 20:00")] // 6:00 ist vorbei
    [InlineData(0, "09:00", "11:00", "2026-06-01 10:00", "2026-06-02 07:00")] // morgen früh
    public void Zeitpunkt(int days, string? from, string? to, string now, string expected)
        => Assert.Equal(Utc(expected), new AgentStage(null, days, from, to).Next(Released, Utc(now), Berlin));

    [Fact]
    public void Uhrzeit_die_es_bei_der_Zeitumstellung_nicht_gibt()
        // Am 29.03.2026 springt die Uhr von 2:00 auf 3:00, dann gilt die nächste gültige Minute.
        => Assert.Equal(Utc("2026-03-29 01:00"), new AgentStage(null, 0, "02:15", "05:00").Next(Utc("2026-03-28 22:00"), Utc("2026-03-28 22:00"), Berlin));

    private static AssignmentRuleEntity Rule(string name, int priority, string deviceClass, bool active = true) => new()
    {
        Id = Guid.NewGuid(), Name = name, Priority = priority, Active = active,
        FilterJson = AssignmentFilter.Serialize(new FilterNode { Op = "and", Items = [new FilterNode { Field = "class", Cmp = "eq", Value = deviceClass }] }),
    };

    private static DeviceFacts Device(Guid id, params string[] classes) => new(id, "PC-01", classes, "", null, null, null, [], null, null, null, null, [], []);

    [Fact]
    public void Hoehere_Prioritaet_gewinnt_bei_gleicher_die_vorsichtigere()
    {
        AssignmentRuleEntity low = Rule("Server", 100, "Server"), high = Rule("Wichtig", 200, "Server"), slow = Rule("Vorsichtig", 200, "Server"), off = Rule("Aus", 900, "Server", active: false);
        AssignmentRuleEntity[] rules = [low, high, slow, off];
        string? Hit(params (AssignmentRuleEntity Rule, int Days)[] stages) => AgentSchedule.Assign([Device(Server, "Server"), Device(Pc, "Workstation")], rules,
            stages.Select(s => new AgentStage(s.Rule.Id, s.Days)).ToList(), new AssignmentEvaluator(rules.ToDictionary(r => r.Id, RuleDefinition.From))) is var all && !all.ContainsKey(Pc) && all.TryGetValue(Server, out var hit) ? hit.Rule : null;

        Assert.Equal("Wichtig", Hit((low, 30), (high, 1)));
        Assert.Equal("Vorsichtig", Hit((high, 1), (slow, 7)));
        Assert.Equal("Wichtig", Hit((high, AgentStage.Manual), (slow, 7)));
        Assert.Equal("Server", Hit((low, 7), (off, 0)));
        Assert.Null(Hit((off, 7)));
    }

    private static AgentSchedule Schedule(Clock clock, AgentRolloutSettings settings, params string[] failedOnPc)
    {
        var schedule = new AgentSchedule(clock);
        schedule.Use(settings, settings.Stages is null ? [] : new Dictionary<Guid, (AgentStage, string)> { [Server] = (settings.Stages[0], "Server") }, new HashSet<Guid> { Pc, Server },
            failedOnPc.ToDictionary(v => v, _ => (IReadOnlySet<Guid>)new HashSet<Guid> { Pc }));
        return schedule;
    }

    private static readonly AgentRelease Old = new(Guid.NewGuid(), "0.57.0", false, null, new HashSet<Guid>(), true, Released.AddDays(-20));
    private static readonly AgentRelease Current = new(Guid.NewGuid(), "0.58.0", false, null, new HashSet<Guid>(), true, Released);

    [Fact]
    public void Server_bekommen_die_neue_Version_spaeter_und_solange_die_vorige()
    {
        var clock = new Clock(Released);
        var schedule = Schedule(clock, new(Stages: [new(Guid.NewGuid(), 7)]));
        string? For(Guid id) => AgentReleases.Pick([Current, Old], id, "win-x64", schedule)?.Version;

        Assert.Equal(("0.58.0", "0.57.0"), (For(Pc), For(Server)));
        // Ein gerade angemeldetes Gerät wartet, bis feststeht, welche Zuweisung es trifft.
        Assert.Null(For(New));
        Assert.Equal(new AgentWait(AgentWaitReason.Time, Released.AddDays(7), "Server"), schedule.WaitFor(Server, "0.58.0", Released));
        clock.Now = Released.AddDays(7);
        Assert.Equal("0.58.0", For(Server));
    }

    [Fact]
    public void Ohne_Reihenfolge_und_auf_Testgeraeten_gilt_alles_sofort()
    {
        var clock = new Clock(Released);
        Assert.False(Schedule(clock, new()).IsActive);
        Assert.Equal("0.58.0", AgentReleases.Pick([Current], New, "win-x64", Schedule(clock, new()))!.Version);
        var manual = Schedule(clock, new(Others: new(Days: AgentStage.Manual)));
        Assert.Equal(AgentWaitReason.Manual, manual.WaitFor(Pc, "0.58.0", Released)!.Reason);
        Assert.Equal("0.58.0", AgentReleases.Pick([Current with { TestAgents = new HashSet<Guid> { Pc } }], Pc, "win-x64", manual)!.Version);
    }

    [Fact]
    public void Fehler_haelt_nur_Geraete_mit_Wartezeit_an()
    {
        var clock = new Clock(Released.AddDays(30));
        AgentRolloutSettings settings = new(Stages: [new(Guid.NewGuid(), 7)]);
        Assert.Equal(AgentWaitReason.Failed, Schedule(clock, settings, "0.58.0").WaitFor(Server, "0.58.0", Released)!.Reason);
        Assert.Null(Schedule(clock, settings, "0.57.0").WaitFor(Server, "0.58.0", Released)); // andere Version
        Assert.Null(Schedule(clock, settings with { HoldOnFailure = false }, "0.58.0").WaitFor(Server, "0.58.0", Released));
        Assert.Null(Schedule(clock, settings, "0.58.0").WaitFor(Pc, "0.58.0", Released)); // ohne Wartezeit
        Assert.Null(Schedule(clock, new(Others: new(Days: 1)), "0.58.0").WaitFor(Pc, "0.58.0", Released)); // darf selbst weiter versuchen
    }

    [Fact]
    public void Pakete_bleiben_bis_auch_die_langsamste_Gruppe_sie_hat()
    {
        AgentReleaseEntity R(string version, int? daysAgo) => new() { Version = version, ReleasedUtc = daysAgo is { } d ? Released.AddDays(-d) : null };
        AgentReleaseEntity[] all = [R("0.62.0", null), R("0.61.0", 1), R("0.60.0", 5), R("0.59.0", 20), R("0.58.0", 30), R("0.57.0", 40)];
        string Gone(int days) => string.Join(' ', AgentSource.Superfluous(all, days, Released).Select(r => r.Version));
        Assert.Equal("0.59.0 0.58.0 0.57.0", Gone(0));
        Assert.Equal("0.57.0", Gone(14));
        Assert.Equal("", Gone(60));
    }

    [Theory]
    [InlineData("", 0, "", "", true)]
    [InlineData("", 7, "22:00", "06:00", true)]
    [InlineData("", 5, "", "", true)]
    [InlineData("", 366, "", "", false)]
    [InlineData("", -2, "", "", false)]
    [InlineData("", 0, "22:00", "", false)]
    [InlineData("", 0, "22:00", "22:00", false)]
    [InlineData("", 0, "25:00", "06:00", false)]
    [InlineData("", AgentStage.Manual, "22:00", "", true)] // Uhrzeit spielt dann keine Rolle
    [InlineData("kaputt", 0, "", "", false)]
    public void Eingaben(string rule, int days, string from, string to, bool ok)
        => Assert.Equal(ok, UpdateCards.ParseStage(rule, days, from, to, out var problem) is not null && problem is null);

    [Fact]
    public void Alte_Einstellung_bleibt_gueltig()
    {
        var settings = JsonSerializer.Deserialize<AgentRolloutSettings>("""{"Automatic":true}""")!;
        Assert.Equal((true, true, 0), (settings.Automatic, settings.HoldOnFailure, settings.MaxDays));
        var full = settings with { Stages = [new(Guid.NewGuid(), 14, "22:00", "06:00")], Others = new(Days: AgentStage.Manual) };
        var back = JsonSerializer.Deserialize<AgentRolloutSettings>(JsonSerializer.Serialize(full))!;
        Assert.Equal((full.Stages[0], full.Others, 14), (back.Stages![0], back.Others, back.MaxDays));
        Assert.Equal("Nach 14 Tagen, 22:00 bis 06:00 Uhr", back.Stages[0].Label);
    }
}
