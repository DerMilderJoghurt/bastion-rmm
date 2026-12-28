using Bastion.Agent.Actions;
using Bastion.Agent.Interface;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Languages;
using Bastion.Server.Patching;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Patchmanagement für Windows-Updates (ab 0.98.0).</summary>
public class PatchingTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    /// <summary>Sonntag, 27.12.2026, 12 Uhr UTC.</summary>
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private const int Saturday = 1 << 5, Thursday = 1 << 3;

    private static UpdateDto U(string id, string? kb = null, DateTimeOffset? date = null, string? categories = null, string? category = null) => new(id, "Update " + id, kb, category, null, null, "available", date, false, Categories: categories);
    private static PatchCategoryEntity Cat(string name, string severity, int delay = 0) => new() { Id = Guid.NewGuid(), Name = name, Severity = severity, DelayDays = delay };

    private static PatchPolicyEntity Policy(Action<PatchPolicyEntity>? change = null)
    {
        var p = PatchRules.Fresh();
        (p.Id, p.Name, p.Enabled) = (Guid.NewGuid(), "Test", true);
        change?.Invoke(p);
        return p;
    }

    private static string Approve(string critical, string important, string rest) => PatchRules.ToJson(new Dictionary<string, PatchApproval> { ["critical"] = new(critical), ["important"] = new(important), ["moderate"] = new(rest), ["low"] = new(rest), ["other"] = new(rest) });

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute = 0)
    {
        var at = new DateTime(year, month, day, hour, minute, 0);
        return new(at, Berlin.GetUtcOffset(at));
    }

    // ---- Termine ----

    [Fact]
    public void Domaenencontroller_am_Samstag_um_18_Uhr()
    {
        var p = Policy(x => { (x.Times, x.Days, x.Restart) = ([18 * 60], Saturday, PatchRules.Needed); x.ApprovalsJson = Approve(PatchRules.Allow, PatchRules.Allow, PatchRules.Ignore); });
        Assert.Null(PatchRules.Problem(p));
        Assert.Equal("Samstag um 18:00 Uhr", PatchRules.ScheduleText(p));
        Assert.Equal(Local(2027, 1, 2, 18), Timetable.Next(p, Berlin, T0, null));

        // Vorher nichts, dann eine halbe Stunde lang, danach erst wieder in einer Woche.
        Assert.Null(Timetable.Current(p, Berlin, Local(2027, 1, 2, 17, 59), T0, null));
        Assert.Equal(Local(2027, 1, 2, 18), Timetable.Current(p, Berlin, Local(2027, 1, 2, 18, 29), T0, null)!.Value.Start);
        Assert.Null(Timetable.Current(p, Berlin, Local(2027, 1, 2, 18, 30), T0, null));
        Assert.Equal(Local(2027, 1, 9, 18), Timetable.Next(p, Berlin, Local(2027, 1, 2, 18, 30), null));

        string Effect(string severity) => PatchRules.Decide(U("a"), [Cat("X", severity)], [], p).Effect;
        Assert.Equal([PatchRules.Allow, PatchRules.Allow, PatchRules.Ignore, PatchRules.Ignore, PatchRules.Ignore], new[] { "critical", "important", "moderate", "low", "other" }.Select(Effect));
        Assert.Equal("restart", PatchRules.RestartAfter(p.Restart, true, true));
        Assert.Null(PatchRules.RestartAfter(p.Restart, false, true));
    }

    [Theory]
    [InlineData(1, 2027, 1, 7)]
    [InlineData(2, 2027, 1, 14)]
    [InlineData(4, 2027, 1, 28)]
    [InlineData(Timetable.LastWeek, 2026, 12, 31)]
    public void Monatlich_an_einem_Wochentag(int week, int year, int month, int day)
    {
        var p = Policy(x => (x.Repeat, x.MonthWeek, x.Days, x.Times) = ("monthly", week, Thursday, [22 * 60]));
        Assert.Null(PatchRules.Problem(p));
        Assert.Equal(Local(year, month, day, 22), Timetable.Next(p, Berlin, T0, null));
    }

    [Fact]
    public void Monatlich_an_einem_Tag_und_taeglich()
    {
        Assert.Equal(Local(2027, 1, 15, 2), Timetable.Next(Policy(x => (x.Repeat, x.MonthDay) = ("monthly", 15)), Berlin, T0, null));
        var daily = Policy(x => (x.Repeat, x.Times) = ("daily", [12 * 60, 18 * 60]));
        Assert.Equal(Local(2026, 12, 27, 18), Timetable.Next(daily, Berlin, T0, null));
        Assert.Equal(Local(2026, 12, 28, 12), Timetable.Next(daily, Berlin, Local(2026, 12, 27, 18), null));
    }

    [Fact]
    public void Den_ganzen_Tag_nutzen_und_verpasste_Termine()
    {
        var p = Policy(x => (x.Repeat, x.Times, x.Missed) = ("daily", [12 * 60], PatchRules.SameDay));
        Assert.Equal(Local(2026, 12, 27, 12), Timetable.Current(p, Berlin, Local(2026, 12, 27, 23, 59), T0.AddDays(-9), null)!.Value.Start);
        Assert.Null(Timetable.Current(p, Berlin, Local(2026, 12, 28, 0, 0), T0.AddDays(-9), null));

        // Lief Bastion zur Uhrzeit nicht, bleibt eine Stunde statt einer halben.
        p.Missed = PatchRules.Skip;
        var late = Local(2026, 12, 27, 12, 45);
        Assert.Null(Timetable.Current(p, Berlin, late, T0.AddDays(-9), null));
        Assert.NotNull(Timetable.Current(p, Berlin, late, Local(2026, 12, 27, 12, 40), null));
    }

    [Fact]
    public void Die_Uhrzeit_bleibt_bei_der_Zeitumstellung()
    {
        var p = Policy(x => (x.Repeat, x.Times) = ("daily", [18 * 60]));
        Assert.Equal(new DateTimeOffset(2027, 3, 27, 17, 0, 0, TimeSpan.Zero), Timetable.Next(p, Berlin, new(2027, 3, 27, 0, 0, 0, TimeSpan.Zero), null));
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 16, 0, 0, TimeSpan.Zero), Timetable.Next(p, Berlin, new(2027, 3, 28, 0, 0, 0, TimeSpan.Zero), null));
    }

    [Theory]
    [InlineData("weekly", 31, 0, "Montag bis Freitag um 02:00 Uhr", "Monday to Friday at 02:00")]
    [InlineData("weekly", Saturday, 0, "Samstag um 02:00 Uhr", "Saturday at 02:00")]
    [InlineData("daily", 0, 0, "Täglich um 02:00 Uhr", "Daily at 02:00")]
    [InlineData("monthly", Thursday, 2, "Am zweiten Donnerstag im Monat um 02:00 Uhr", "On the second Thursday of the month at 02:00")]
    [InlineData("monthly", Thursday, 5, "Am letzten Donnerstag im Monat um 02:00 Uhr", "On the last Thursday of the month at 02:00")]
    [InlineData("monthly", 0, 0, "Am 1. im Monat um 02:00 Uhr", "On day 1 of the month at 02:00")]
    public void Zeitplan_in_Worten(string repeat, int days, int week, string german, string english)
    {
        var text = PatchRules.ScheduleText(Policy(x => (x.Repeat, x.Days, x.MonthWeek) = (repeat, days, week)));
        Assert.Equal(german, text);
        Assert.Equal(english, new LanguageStore().Find("en")!.Say(text));
    }

    // ---- Angaben prüfen ----

    [Fact]
    public void Uhrzeiten_brauchen_zwei_Stunden_Abstand_auch_ueber_Mitternacht()
    {
        string? With(params int[] times) => PatchRules.Problem(Policy(x => (x.Repeat, x.Times) = ("daily", [.. times])));
        Assert.Null(With(0, 120, 240, 360));
        Assert.NotNull(With(0, 119));
        Assert.NotNull(With(23 * 60, 30));
        Assert.NotNull(With(0, 120, 240, 360, 480));
        Assert.NotNull(With());
    }

    [Fact]
    public void Falsche_Angaben_werden_abgelehnt()
    {
        Assert.Null(PatchRules.Problem(Policy()));
        Assert.NotNull(PatchRules.Problem(Policy(x => x.Name = " ")));
        Assert.NotNull(PatchRules.Problem(Policy(x => x.Days = 0)));
        Assert.NotNull(PatchRules.Problem(Policy(x => x.Mode = "x")));
        Assert.NotNull(PatchRules.Problem(Policy(x => x.Restart = "x")));
        Assert.NotNull(PatchRules.Problem(Policy(x => (x.Restart, x.Asks) = (PatchRules.Ask, 0))));
        Assert.NotNull(PatchRules.Problem(Policy(x => x.ApprovalsJson = """{"critical":{"action":"allow","days":-1}}""")));
        // „Immer“ ohne Uhrzeit wäre ein Neustart nach dem anderen.
        Assert.NotNull(PatchRules.Problem(Policy(x => (x.Schedule, x.Restart) = (PatchRules.Now, PatchRules.Always))));
        Assert.NotNull(PatchRules.Problem(Policy(x => (x.Repeat, x.MonthWeek, x.Days) = ("monthly", 2, 3))));
    }

    [Theory]
    [InlineData("KB5031234", "KB5031234")]
    [InlineData(" kb 5031234 ", "KB5031234")]
    [InlineData("5031234", "KB5031234")]
    [InlineData("KB12", null)]
    [InlineData("abc", null)]
    [InlineData(null, null)]
    public void KB_Nummer_in_jeder_Schreibweise(string? text, string? expected) => Assert.Equal(expected, PatchRules.Kb(text));

    [Fact]
    public void Nachholen_bis_zum_naechsten_Termin()
    {
        // Am Samstag war das Gerät aus. Bis zum nächsten Samstag kommt es noch dran, dann zählt der neue Termin.
        var p = Policy(x => (x.Times, x.Days, x.Missed) = ([18 * 60], Saturday, PatchRules.UntilNext));
        Assert.Equal((Local(2027, 1, 2, 18), Local(2027, 1, 9, 18)), Timetable.Current(p, Berlin, Local(2027, 1, 8, 9), T0.AddDays(-9), null) is { } s ? (s.Start, s.Until) : default);
        Assert.Equal(Local(2027, 1, 9, 18), Timetable.Current(p, Berlin, Local(2027, 1, 9, 18), T0.AddDays(-9), null)!.Value.Start);
        Assert.Equal(Local(2027, 1, 9, 18), Timetable.Next(p, Berlin, Local(2027, 1, 8, 9), null));

        // Auch über einen ganzen Monat, und bei zwei Uhrzeiten nur bis zur zweiten.
        p = Policy(x => (x.Repeat, x.MonthDay, x.Times, x.Missed) = ("monthly", 28, [22 * 60], PatchRules.UntilNext));
        Assert.Equal(Local(2027, 1, 28, 22), Timetable.Current(p, Berlin, Local(2027, 2, 28, 21, 59), T0.AddDays(-9), null)!.Value.Start);
        p = Policy(x => (x.Repeat, x.Times, x.Missed) = ("daily", [2 * 60, 14 * 60], PatchRules.SameDay));
        Assert.Equal(Local(2026, 12, 27, 14), Timetable.Current(p, Berlin, Local(2026, 12, 27, 3), T0.AddDays(-9), null)!.Value.Until);

        p.Missed = "irgendwann";
        Assert.NotNull(PatchRules.Problem(p));
    }

    [Theory]
    [InlineData(PatchRules.Always, PatchRules.Needed)]
    [InlineData(PatchRules.AlwaysOff, PatchRules.Needed)]
    [InlineData(PatchRules.NeededOff, PatchRules.Needed)]
    [InlineData(PatchRules.Ask, PatchRules.Ask)]
    [InlineData(PatchRules.Never, PatchRules.Never)]
    [InlineData(PatchRules.Installed, PatchRules.Installed)]
    public void Wer_sein_Geraet_gerade_einschaltet_dem_faehrt_es_nicht_herunter(string mode, string then) => Assert.Equal(then, PatchRules.Gentle(mode));

    [Fact]
    public void Zusaetze_zum_Zeitplan_in_Worten()
    {
        Assert.Empty(PatchRules.Extras(Policy()));
        Assert.Equal(["Auch nach Neustart", "Holt Verpasstes nach"], PatchRules.Extras(Policy(x => (x.AtBoot, x.Missed) = (true, PatchRules.UntilNext))));
        Assert.Empty(PatchRules.Extras(Policy(x => (x.AtBoot, x.Schedule) = (true, PatchRules.Now))));
    }

    // ---- Entscheiden ----

    [Theory]
    [InlineData("Critical", "critical")]
    [InlineData("Low", "low")]
    [InlineData("Unspecified", "important")]
    [InlineData(null, "important")]
    public void Ab_Werk_gilt_der_Schweregrad_von_Microsoft(string? microsoft, string severity)
    {
        PatchCategoryEntity[] fresh = [.. PatchRules.Unknown([new("", "Security Updates", null, null), new("", "Windows 11", null, null)], [], T0)];
        var u = U("a") with { Severity = microsoft };
        Assert.Equal((severity, severity == "important" ? PatchRules.ByDefault : PatchRules.ByMicrosoft), PatchRules.SeverityOf(u, fresh));
        // Eine eigene Bewertung geht beidem vor.
        fresh[1].Severity = "moderate";
        Assert.Equal(("moderate", PatchRules.ByCategory), PatchRules.SeverityOf(u, fresh));
    }

    [Fact]
    public void Der_hoechste_Schweregrad_zaehlt_und_die_laengste_Verzoegerung()
    {
        var p = Policy(x => x.ApprovalsJson = Approve(PatchRules.Allow, PatchRules.Allow, PatchRules.Manual));
        PatchCategoryEntity[] both = [Cat("Windows 11", "other", 3), Cat("Security Updates", "important", 7)];
        var v = PatchRules.Decide(U("a", date: T0), both, [], p);
        Assert.Equal((PatchRules.Allow, "important", (DateTimeOffset?)T0.AddDays(7)), (v.Effect, v.Severity, v.From));
        Assert.False(v.Due(T0.AddDays(6)));
        Assert.True(v.Due(T0.AddDays(7)));

        // Die Verzögerung aus der Richtlinie geht vor, auch 0. Ohne Datum wartet niemand.
        p.ApprovalsJson = PatchRules.ToJson(new Dictionary<string, PatchApproval> { ["important"] = new(PatchRules.Allow, 0) });
        Assert.Null(PatchRules.Decide(U("a", date: T0), both, [], p).From);
        p.ApprovalsJson = Approve(PatchRules.Allow, PatchRules.Allow, PatchRules.Manual);
        Assert.Null(PatchRules.Decide(U("a"), both, [], p).From);
        // Ohne Kategorie gilt „Andere“.
        Assert.Equal((PatchRules.Manual, "other"), (PatchRules.Decide(U("a"), [], [], p).Effect, PatchRules.Decide(U("a"), [], [], p).Severity));
    }

    [Fact]
    public void Sperr_Regeln_gehen_der_Richtlinie_vor_und_die_strengste_gewinnt()
    {
        var p = Policy();
        PatchBlockEntity B(string criterion, string value, string effect = "block") => new() { Id = Guid.NewGuid(), Name = "x", Criterion = criterion, Value = value, Effect = effect };
        PatchCategoryEntity[] security = [Cat("Security Updates", "critical")];
        var u = U("11111111-1111-1111-1111-111111111111", "KB5031234");
        string Effect(params PatchBlockEntity[] blocks) => PatchRules.Decide(u, security, blocks, p).Effect;
        Assert.Equal(PatchRules.Allow, Effect());
        Assert.Equal(PatchRules.Allow, Effect(B("kb", "KB5031235")));
        Assert.Equal(PatchRules.Blocked, Effect(B("kb", "5031234")));
        Assert.Equal(PatchRules.Blocked, Effect(B("id", u.Id.ToUpperInvariant())));
        Assert.Equal(PatchRules.Blocked, Effect(B("title", "update 1111")));
        Assert.Equal(PatchRules.Blocked, Effect(B("category", "security updates")));
        Assert.Equal(PatchRules.Blocked, Effect(B("kb", "KB5031234", PatchRules.Allow), B("title", "Update"), B("kb", "KB5031234", PatchRules.Manual)));
        Assert.Equal(PatchRules.Manual, Effect(B("kb", "KB5031234", PatchRules.Allow), B("kb", "KB5031234", PatchRules.Manual)));
        // Gesperrt bleibt gesperrt, auch ohne Richtlinie. Erlauben allein installiert dort nichts.
        Assert.Equal(PatchRules.Blocked, PatchRules.Decide(u, security, [B("kb", "KB5031234")], null).Effect);
        Assert.Equal(PatchRules.None, PatchRules.Decide(u, security, [B("kb", "KB5031234", PatchRules.Allow)], null).Effect);
    }

    [Fact]
    public void Richtlinien_ohne_Installation_geben_nichts_frei()
    {
        Assert.Equal(PatchRules.None, PatchRules.Decide(U("a"), [Cat("X", "critical")], [], Policy(x => x.Mode = PatchRules.None)).Effect);
        Assert.Equal(PatchRules.None, PatchRules.Decide(U("a"), [Cat("X", "critical")], [], Policy(x => x.Mode = PatchRules.Windows)).Effect);
    }

    [Fact]
    public void Buch_waehlt_die_erste_aktive_Richtlinie_und_beachtet_die_Reichweite_der_Sperren()
    {
        var (agent, customer) = (Guid.NewGuid(), Guid.NewGuid());
        PatchPolicyEntity off = Policy(x => x.Enabled = false), on = Policy();
        PatchBlockEntity Block(string kb, Guid? forCustomer = null, Guid? rule = null, bool active = true) => new() { Id = Guid.NewGuid(), Name = kb, Value = kb, CustomerId = forCustomer, RuleId = rule, Active = active };
        PatchBlockEntity hit = Block("KB5000004", rule: Guid.NewGuid()), miss = Block("KB5000005", rule: Guid.NewGuid());
        var book = new PatchBook
        {
            Policies = [off, on],
            Hits = new Dictionary<Guid, IReadOnlyList<PatchHit>> { [agent] = [new(off, "A", "/a", 90), new(on, "B", "/b", 10)] },
            Blocks = [Block("KB5000001"), Block("KB5000002", customer), Block("KB5000003", Guid.NewGuid()), hit, miss, Block("KB5000006", active: false)],
            BlockDevices = new Dictionary<Guid, HashSet<Guid>> { [hit.Id] = [agent], [miss.Id] = [Guid.NewGuid()] },
        };
        Assert.Same(on, book.Winner(agent)!.Policy);
        Assert.Null(book.Winner(Guid.NewGuid()));
        Assert.Equal(["KB5000001", "KB5000002", "KB5000004"], book.BlocksFor(agent, customer).Select(b => b.Value));
    }

    [Fact]
    public void Kategorie_ueber_die_Kennung_sonst_ueber_den_Namen()
    {
        var id = Guid.NewGuid().ToString();
        PatchCategoryEntity german = new() { Id = Guid.NewGuid(), CategoryId = id, Name = "Sicherheitsupdates" };
        var book = new PatchBook { Categories = [german] };
        Assert.Same(german, Assert.Single(book.CategoriesOf(U("a", categories: id.ToUpperInvariant(), category: "Security Updates"))));
        Assert.Same(german, Assert.Single(book.CategoriesOf(U("a", category: "sicherheitsupdates"))));
        Assert.Empty(book.CategoriesOf(U("a", category: "Security Updates")));
    }

    [Fact]
    public void Neue_Kategorien_entstehen_einmal_und_Treiber_bleiben_bei_Andere()
    {
        const string critical = "e6cf1350-c01b-414d-a61f-263d14d133b4";
        var fresh = PatchRules.Unknown([new(critical, "Wichtige Updates", null, "UpdateClassification"), new(critical.ToUpperInvariant(), "Critical Updates", null, null), new("", "Treiber", null, null)], [], T0);
        Assert.Equal([("Wichtige Updates", "auto", "critical"), ("Treiber", "other", "other")], fresh.Select(c => (c.Name, c.Severity, PatchRules.DefaultSeverity(c.CategoryId, c.Name))));
        // Meldet ein neuerer Agent die Kennung dazu, bleibt die eigene Bewertung.
        PatchCategoryEntity old = new() { Name = "Sicherheitsupdates", Severity = "low" };
        Assert.Empty(PatchRules.Unknown([new(Guid.Empty.ToString(), "Sicherheitsupdates", null, null)], [old], T0));
        Assert.Equal((Guid.Empty.ToString(), "low"), (old.CategoryId, old.Severity));
    }

    // ---- Neustart und Steuerung ----

    [Theory]
    [InlineData("never", true, true, null)]
    [InlineData("ask", true, true, "ask")]
    [InlineData("ask", false, true, null)]
    [InlineData("needed", null, true, null)]
    [InlineData("neededoff", true, false, "off")]
    [InlineData("always", false, false, "restart")]
    [InlineData("alwaysoff", false, false, "off")]
    [InlineData("installed", false, true, "restart")]
    [InlineData("installed", true, false, null)]
    public void Neustart_nach_dem_Durchgang(string mode, bool? reboot, bool installed, string? expected) => Assert.Equal(expected, PatchRules.RestartAfter(mode, reboot, installed));

    [Fact]
    public void Automatische_Updates_gehen_nur_mit_aktiver_Richtlinie_aus()
    {
        Assert.False(PatchRules.Hold(null, false));
        Assert.False(PatchRules.Hold(Policy(x => x.Enabled = false), true));
        Assert.False(PatchRules.Hold(Policy(x => x.Mode = PatchRules.Windows), true));
        Assert.True(PatchRules.Hold(Policy(), false));
        // Installiert sie nichts mehr, macht es Windows wieder selbst. „Manuell“ heißt dagegen: nur, was jemand von Hand freigibt.
        var ignores = Policy(x => x.ApprovalsJson = Approve(PatchRules.Ignore, PatchRules.Ignore, PatchRules.Ignore));
        Assert.False(PatchRules.Hold(ignores, false));
        Assert.True(PatchRules.Hold(Policy(x => x.ApprovalsJson = Approve(PatchRules.Manual, PatchRules.Manual, PatchRules.Manual)), false));
        Assert.True(PatchRules.Hold(Policy(x => x.ApprovalsJson = Approve(PatchRules.Allow, PatchRules.Ignore, PatchRules.Ignore)), false));
    }

    [Fact]
    public void Eine_Regel_die_Updates_erlaubt_haelt_die_Vorgabe_auch_wenn_die_Richtlinie_alles_ignoriert()
    {
        PatchDevice pc = new(Guid.NewGuid(), "PC", "Workstation", null, null, "", Berlin, "0.94.1", T0, null, null);
        var policy = Policy(x => x.ApprovalsJson = Approve(PatchRules.Ignore, PatchRules.Ignore, PatchRules.Ignore));
        PatchBook Book(params PatchBlockEntity[] blocks) => new() { Policies = [policy], Blocks = blocks, Hits = new Dictionary<Guid, IReadOnlyList<PatchHit>> { [pc.Id] = [new(policy, "Alle", "/", 0)] } };
        Assert.Equal("0|", Book().StateFor(pc));
        Assert.Equal("0|", Book(new PatchBlockEntity { Effect = "block", Value = "KB1" }).StateFor(pc));
        Assert.Equal("1|", Book(new PatchBlockEntity { Effect = PatchRules.Allow, Value = "KB1" }).StateFor(pc));
        Assert.Equal("0|", Book(new PatchBlockEntity { Effect = PatchRules.Allow, Value = "KB1", Active = false }).StateFor(pc));
    }

    [Theory]
    [InlineData(true, 1, false)]
    [InlineData(true, 0, true)]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    [InlineData(false, 0, false)]
    public void Der_Agent_setzt_den_Wert_wieder_wenn_er_fehlt(bool hold, int? now, bool lost) => Assert.Equal(lost, WindowsAutomatic.Lost(new(Hold: hold), now));

    [Fact]
    public void Neue_Richtlinien_verzoegern_nichts_und_starten_nichts_neu()
    {
        Assert.All(PatchRules.Approvals(PatchRules.Fresh()).Values, x => Assert.Null(x.Days));
        Assert.Equal(PatchRules.Never, PatchRules.Fresh().Restart);
        Assert.Equal(0, Assert.Single(PatchRules.Unknown([new("", "Updates", null, null)], [], T0)).DelayDays);
    }

    [Fact]
    public void In_der_Pause_installiert_niemand_von_selbst()
    {
        var paused = Policy(x => x.Mode = PatchRules.Pause);
        Assert.Null(PatchRules.Problem(paused));
        // Die automatischen Updates von Windows bleiben aus, auch wenn die Richtlinie sonst alles ignoriert.
        Assert.True(PatchRules.Hold(paused, false));
        Assert.True(PatchRules.Hold(Policy(x => { x.Mode = PatchRules.Pause; x.ApprovalsJson = Approve(PatchRules.Ignore, PatchRules.Ignore, PatchRules.Ignore); }), false));
        Assert.False(PatchRules.Hold(Policy(x => { x.Mode = PatchRules.Pause; x.Enabled = false; }), true));
        // Auch „Sofort erlauben“ aus einer Sperr-Regel wartet.
        Assert.Equal(PatchRules.None, PatchRules.Decide(U("a", "KB5000001"), [], [new PatchBlockEntity { Effect = PatchRules.Allow, Criterion = "kb", Value = "KB5000001" }], paused).Effect);
        Assert.Equal(PatchRules.Paused, PatchRules.Control(paused, true, "blocked", true, null, true).State);
        Assert.Equal(PatchRules.Paused, PatchRules.Control(paused, true, "auto", null, null, false).State);
        Assert.Equal("Pausiert", PatchRules.Text(paused));
    }

    [Fact]
    public void Rot_wird_es_nur_wenn_wirklich_niemand_installiert()
    {
        string State(PatchPolicyEntity? p, string? mode, bool? held = null, bool? wsus = null) => PatchRules.Control(p, PatchRules.Hold(p, false), mode, held, wsus, true).State;
        Assert.Equal(PatchRules.Windows, State(null, "auto"));
        Assert.Equal(PatchRules.Windows, State(null, "auto", wsus: true));
        Assert.Contains("WSUS", PatchRules.Control(null, false, "auto", false, true, true).Reason);
        Assert.Equal(PatchRules.None, State(null, "blocked"));
        // Bastion hat sie selbst ausgeschaltet und nimmt das gleich zurück.
        Assert.Equal(PatchRules.Windows, State(null, "blocked", held: true));
        Assert.Equal(PatchRules.None, State(null, "disabled"));
        Assert.Equal(PatchRules.Policy, State(Policy(), "blocked", held: true));
        Assert.Equal(PatchRules.None, State(Policy(), "disabled"));
        // Ignoriert die Richtlinie alles, installiert Windows. War es schon vor Bastion ausgeschaltet, bekommt das Gerät nichts.
        var ignores = Policy(x => x.ApprovalsJson = Approve(PatchRules.Ignore, PatchRules.Ignore, PatchRules.Ignore));
        Assert.Equal(PatchRules.Windows, State(ignores, "auto"));
        Assert.Equal(PatchRules.None, State(ignores, "blocked", held: false));
        Assert.Contains("Dienst", PatchRules.Advice("disabled"));
        Assert.Contains("Richtlinie", PatchRules.Advice("blocked"));
    }

    [Theory]
    [InlineData("Bastion", false, "bastion")]
    [InlineData("UpdateOrchestrator", false, "windows")]
    [InlineData("Windows Defender Antivirus (77BDAF73)", true, "defender")]
    [InlineData("wusa", false, "manual")]
    [InlineData("Irgendwas", false, "other")]
    [InlineData(null, false, "unknown")]
    public void Ausloeser_im_Verlauf(string? client, bool minor, string expected) => Assert.Equal(expected, PatchRules.Trigger(client, minor, "Titel"));

    // ---- Gesperrte Updates in Aufträgen und Zahlen ----

    [Fact]
    public void Gesperrte_Updates_fliegen_aus_Auftraegen_und_Zahlen()
    {
        var agent = Guid.NewGuid();
        var guard = new PatchGuard();
        guard.Set(new Dictionary<Guid, IReadOnlySet<string>> { [agent] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "b" } });
        Dictionary<string, string> Args(string ids) => new() { ["op"] = "install", ["ids"] = ids };
        Assert.Equal("a,c", guard.Filter(agent, AgentActions.UpdateAction, Args("a,B,c"))!["ids"]);
        Assert.Null(guard.Filter(agent, AgentActions.UpdateAction, Args("b")));
        Assert.Equal("b", guard.Filter(Guid.NewGuid(), AgentActions.UpdateAction, Args("b"))!["ids"]);
        Assert.Null(guard.Open(agent, null));
    }

    // ---- Agent: Updates für andere Microsoft-Produkte ----

    [Fact]
    public void Andere_Microsoft_Produkte_einschalten_nur_mit_Richtlinie_und_nie_gegen_einen_WSUS()
    {
        ExtraUpdateDto off = new("msproducts:enable", "x", "msproducts", "Aus", null, "enable", null), managed = off with { Action = null };
        WindowsAutomatic.State policy = new(Hold: true), none = new();
        Assert.True(WindowsAutomatic.Products(policy, off));
        Assert.False(WindowsAutomatic.Products(policy, managed));
        Assert.False(WindowsAutomatic.Products(policy, null));
        Assert.False(WindowsAutomatic.Products(none, null));
        Assert.False(WindowsAutomatic.Products(none, off));
    }

    // ---- Log ----

    [Fact]
    public void Das_Log_nennt_den_Anlass()
    {
        PatchRunEntity Run(string occasion = PatchRules.AtSlot, bool policy = true) => new() { By = policy ? "Server" : "tina", PolicyId = policy ? Guid.NewGuid() : null, Occasion = occasion };
        Assert.Equal("Richtlinie „Server“, nach Zeitplan", PatchRules.Why(Run(), PatchRules.Timed));
        Assert.Equal("Richtlinie „Server“, sofort", PatchRules.Why(Run(), PatchRules.Now));
        Assert.Equal("Richtlinie „Server“, nachgeholt", PatchRules.Why(Run(PatchRules.CaughtUp), PatchRules.Timed));
        Assert.Equal("Richtlinie „Server“, nach Neustart", PatchRules.Why(Run(PatchRules.Booted), PatchRules.Timed));
        Assert.Equal("eingeplant von tina", PatchRules.Why(Run(policy: false), null));

        Assert.Equal("keine aktive Richtlinie", PatchRules.Why((PatchPolicyEntity?)null));
        Assert.Equal("Richtlinie „Test“", PatchRules.Why(Policy()));
        Assert.Equal("Richtlinie „Test“, pausiert", PatchRules.Why(Policy(x => x.Mode = PatchRules.Pause)));
        // Jede Einstellung hat einen Namen, sonst stünde der Schlüssel im Log.
        Assert.DoesNotContain(PatchRules.Restarts, r => PatchRules.RestartName(r) == r);
    }

    [Fact]
    public void Das_Log_nennt_was_nicht_dabei_ist_und_warum()
    {
        var agent = Guid.NewGuid();
        var policy = Policy(x => x.ApprovalsJson = Approve(PatchRules.Allow, PatchRules.Manual, PatchRules.Ignore));
        PatchDevice Device(params UpdateDto[] updates) => new(agent, "PC01", "Workstation", null, null, "", Berlin, PatchRules.AgentMinVersion, T0, new AgentHealthDto(null, null, null, null) { OsUpdateList = updates }, null);
        var book = new PatchBook
        {
            Categories = [Cat("Kritisch", "critical"), Cat("Wichtig", "important"), Cat("Niedrig", "low"), Cat("Später", "critical", 7)], Policies = [policy],
            Hits = new Dictionary<Guid, IReadOnlyList<PatchHit>> { [agent] = [new(policy, "A", "/a", 1)] },
            Blocks = [new() { Id = Guid.NewGuid(), Name = "x", Value = "KB5000001", Active = true }],
        };
        UpdateDto[] all = [U("a", "KB5000001", T0, category: "Kritisch"), U("b", "KB5000002", T0, category: "Wichtig"), U("c", "KB5000003", T0, category: "Niedrig"), U("d", "KB5000004", T0, category: "Später"), U("e", "KB5000005", T0.AddDays(-1), category: "Kritisch")];
        PatchItemEntity[] chosen = [new() { UpdateId = "E", Title = "Update e" }];
        Assert.Equal(". Nicht dabei: KB5000001 (gesperrt), KB5000002 (nur von Hand), KB5000003 (ignoriert), KB5000004 (noch verzögert)", PatchService.LeftOut(book, Device(all), chosen, T0));
        Assert.Equal(". Nicht dabei: KB5000005 (vor Kurzem schon versucht)", PatchService.LeftOut(book, Device(all[4]), [], T0));
        Assert.Equal("", PatchService.LeftOut(book, Device(all[4]), chosen, T0));
    }

    /// <summary>So legt Bastion sie beim ersten Start an.</summary>
    private static PatchCategoryEntity[] Standing() => [.. PatchRules.Unknown(PatchRules.Standing, [], T0)];

    [Fact]
    public void Vier_Kategorien_stehen_von_Anfang_an_auf_Andere()
    {
        var standing = Standing();
        Assert.Equal(["Funktionsupdates", "Treiber", "Firmware & BIOS", "Optionale Updates"], standing.Select(c => c.Name));
        Assert.All(standing, c => Assert.Equal((PatchRules.Other, 0), (c.Severity, c.DelayDays)));
        // Nennt ein Gerät sie unter dem Namen von Windows, entsteht keine zweite.
        Assert.Empty(PatchRules.Unknown([.. PatchRules.Standing, new(PatchRules.DriverId.ToUpperInvariant(), "Drivers", null, "UpdateClassification")], standing, T0));
        Assert.Equal("Treiber", Assert.Single(PatchRules.Unknown([new(PatchRules.DriverId, "Controladores", "Von Windows", "UpdateClassification"), new("", "Drivers", null, null)], [], T0)).Name);
        // Schon vorher gemeldet: neuer Name, die eigene Einstellung bleibt.
        PatchCategoryEntity[] old = [new() { CategoryId = PatchRules.DriverId, Name = "Drivers", Severity = "low", DelayDays = 3 }, new() { CategoryId = PatchRules.UpgradeId, Name = "Upgrades", Severity = PatchRules.Auto }];
        Assert.Equal([PatchRules.FirmwareId, PatchRules.OptionalId], PatchRules.Unknown(PatchRules.Standing, old, T0).Select(c => c.CategoryId));
        Assert.Equal([("Treiber", "low", 3), ("Funktionsupdates", PatchRules.Other, 0)], old.Select(c => (c.Name, c.Severity, c.DelayDays)));
    }

    [Theory]
    [InlineData("2026-12 Update (KB1) (26300.10253)", "cd5ffd1e-e932-4e3a-bf74-18bf0b1bbd83", true, PatchRules.OptionalId)]
    [InlineData("2026-12 Kumulatives Update für Windows 11, version 25H2 (KB1)", "0fa1201d-4330-4fa8-8ae9-b877473b6441", false, null)]
    [InlineData("Windows 11, version 26H2", "3689BDC8-B205-4AF4-8D4A-A63924C5E9D5", true, PatchRules.UpgradeId)]
    // Auch mit falscher Klasse und nicht als optional angeboten.
    [InlineData("Windows 11, version 26H2", "0fa1201d-4330-4fa8-8ae9-b877473b6441", false, PatchRules.UpgradeId)]
    [InlineData("Funktionsupdate für Windows 11, Version 26H2", null, false, PatchRules.UpgradeId)]
    [InlineData("Windows Server 2025", null, true, PatchRules.UpgradeId)]
    [InlineData("Beispiel - Firmware - 1.2.3", "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0", true, PatchRules.FirmwareId)]
    [InlineData("Beispiel - Net - 1.2.3", "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0", true, PatchRules.DriverId)]
    [InlineData("Beispiel - Net - 1.2.3", "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0", false, PatchRules.DriverId)]
    // Neuere Treiber nennen die Klasse nicht mehr im Titel. Die Klasse geht dem Titel vor.
    [InlineData("Beispiel 1.2.3", "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0", true, PatchRules.FirmwareId, "Firmware")]
    [InlineData("Beispiel 1.2.3", null, false, PatchRules.FirmwareId, "firmware")]
    [InlineData("Beispiel Firmware Tool 1.2.3", "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0", true, PatchRules.DriverId, "SoftwareComponent")]
    [InlineData("Beispiel 1.2.3", "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0", true, PatchRules.DriverId)]
    // Kein Treiber: Das Wort im Titel allein reicht nicht.
    [InlineData("2026-12 Update für UEFI (KB1)", "cd5ffd1e-e932-4e3a-bf74-18bf0b1bbd83", true, PatchRules.OptionalId)]
    [InlineData("Irgendetwas", null, true, PatchRules.OptionalId)]
    public void Fuer_Treiber_Funktionsupdates_und_Optionales_zaehlt_nur_ihre_Kategorie(string title, string? categories, bool optional, string? kind, string? driverClass = null)
    {
        var agent = Guid.NewGuid();
        // Microsoft nennt es kritisch, und ein Produkt steht auch auf „Kritisch“.
        var update = new UpdateDto("x", title, "KB1", null, "Critical", null, "available", T0, true, Categories: categories, Optional: optional ? true : null, DriverClass: driverClass);
        Assert.Equal(kind, PatchRules.KindOf(update, []));
        var standing = Standing();
        var policy = Policy(x => { x.Id = Guid.NewGuid(); x.ApprovalsJson = PatchRules.Fresh().ApprovalsJson; });
        PatchDevice device = new(agent, "PC01", "Workstation", null, null, "", Berlin, PatchRules.AgentMinVersion, T0, new AgentHealthDto(null, null, null, null) { OsUpdateList = optional ? [] : [update], OptionalUpdates = optional ? [update] : null }, null);
        PatchVerdict Verdict(params PatchBlockEntity[] blocks) => new PatchBook { Categories = standing, Policies = [policy], Blocks = blocks, Hits = new Dictionary<Guid, IReadOnlyList<PatchHit>> { [agent] = [new(policy, "A", "/a", 1)] } }.Decide(device, device.Updates[0]);
        Assert.Equal(kind is null ? (PatchRules.Allow, "critical") : (PatchRules.Manual, "other"), (Verdict().Effect, Verdict().Severity));
        if (kind is null) return;
        // Eigener Schweregrad und Verzögerung gelten nur für diese Kategorie.
        foreach (var c in standing.Where(c => c.CategoryId != kind)) (c.Severity, c.DelayDays) = ("critical", 30);
        Assert.Equal(PatchRules.Manual, Verdict().Effect);
        var own = standing.Single(c => c.CategoryId == kind);
        (own.Severity, own.DelayDays) = ("moderate", 7);
        Assert.Equal((PatchRules.Allow, "moderate", (DateTimeOffset?)T0.AddDays(7)), (Verdict().Effect, Verdict().Severity, Verdict().From));
        // Eine Sperre geht vor, auch über den Namen der Kategorie.
        Assert.Equal(PatchRules.Blocked, Verdict(new PatchBlockEntity { Id = Guid.NewGuid(), Name = "x", Value = "KB1", Active = true }).Effect);
        Assert.Equal(PatchRules.Blocked, Verdict(new PatchBlockEntity { Id = Guid.NewGuid(), Name = "x", Criterion = "category", Value = own.Name, Active = true }).Effect);
        // Eine Sperre für Treiber trifft Firmware nicht.
        if (kind == PatchRules.FirmwareId) Assert.Equal(PatchRules.Allow, Verdict(new PatchBlockEntity { Id = Guid.NewGuid(), Name = "x", Criterion = "category", Value = "Treiber", Active = true }).Effect);
    }

    [Fact]
    public void Alte_Agents_nennen_Treiber_nur_beim_Namen()
        => Assert.Equal(PatchRules.DriverId, PatchRules.KindOf(new UpdateDto("x", "Beispiel", null, "Treiber", null, null, "available", null, false), []));

    [Fact]
    public void Das_Log_nennt_optionale_Updates_und_die_Freigabe()
    {
        var agent = Guid.NewGuid();
        PatchDevice device = new(agent, "PC01", "Workstation", null, null, "", Berlin, PatchRules.AgentMinVersion, T0, new AgentHealthDto(null, null, null, null) { OptionalUpdates = [U("vorschau", "KB5000009", T0)] }, null);
        var policy = PatchRules.Fresh();
        PatchBook book = new() { Categories = Standing(), Policies = [policy], Hits = new Dictionary<Guid, IReadOnlyList<PatchHit>> { [agent] = [new(policy, "A", "/a", 1)] } };
        policy.Enabled = true;
        Assert.Equal(". Nicht dabei: KB5000009 (optional, nur von Hand)", PatchService.LeftOut(book, device, [], T0));
        policy.ApprovalsJson = PatchRules.ToJson(new Dictionary<string, PatchApproval> { ["critical"] = new(PatchRules.Allow, 1), ["important"] = new(PatchRules.Allow, 7) });
        Assert.Equal("Kritisch: Erlauben nach 1 Tag, Wichtig: Erlauben nach 7 Tagen, Mäßig: Manuell, Niedrig: Manuell, Andere: Manuell", PatchRules.ApprovalText(policy));
    }

    [Fact]
    public void Der_Hinweis_erklaert_jede_Einstellung_von_Windows()
    {
        static string? Hint(AgentHealthDto? health, DateTimeOffset at) => Bastion.Server.Pages.Devices.DetailsModel.WindowsUpdateHint(health, at);
        AgentHealthDto With(string? mode, bool? held) => new(mode, null, null, null) { UpdatesHeld = held };
        Assert.Null(Hint(null, T0));
        Assert.Null(Hint(With("etwas Neues", null), T0));
        foreach (var mode in (string[])["default", "scheduled", "download", "notify", "local", "disabled", "blocked"]) Assert.Contains("\nGemeldet ", Hint(With(mode, null), T0));
        foreach (var mode in (string[])["scheduled", "download", "notify", "local"]) Assert.Contains("keine Richtlinie von Bastion", Hint(With(mode, null), T0));
        var held = Hint(With("blocked", true), DateTimeOffset.UtcNow.AddMinutes(-3))!.Split('\n');
        Assert.Equal(2, held.Length);
        Assert.Contains("Patch-Richtlinie", held[0]);
        Assert.Equal("Gemeldet vor 3 Minuten", held[1]);
        // Ohne Bastion war es etwas anderes, zum Beispiel eine Gruppenrichtlinie.
        Assert.Contains("nicht Bastion", Hint(With("blocked", null), T0));
    }

    [Fact]
    public void Der_Agent_schreibt_nur_echte_Aenderungen_ins_Log()
    {
        WindowsAutomatic.State off = new(false, null, []), on = new(true, null, ["a", "b"]);
        Assert.Equal(["Automatische Updates von Windows ausgeschaltet, Bastion installiert sie (Richtlinie „Test“)", "Gesperrt sind jetzt 2 Windows-Updates, vorher 0"], WindowsAutomatic.Changes(off, on, "Richtlinie „Test“"));
        Assert.Equal(["Automatische Updates von Windows wieder eingestellt wie vorher", "Kein Windows-Update ist mehr gesperrt, vorher 2"], WindowsAutomatic.Changes(on, off, null));
        Assert.Empty(WindowsAutomatic.Changes(on, on with { Blocked = ["B", "a"] }, "Richtlinie „Test“"));
    }

    [Fact]
    public void Der_Agent_nennt_jedes_Update_mit_Ergebnis()
    {
        var u = U("a", "KB5000001");
        Assert.Equal("Update a (KB5000001)", UpdateManager.Named(u));
        Assert.Equal("Update KB5000001", UpdateManager.Named(u with { Title = "Update KB5000001" }));
        Dictionary<string, int?> outcome = new() { ["Update a"] = null };
        Assert.Equal("installiert", UpdateManager.Outcome(u, null, outcome));
        outcome["Update a"] = unchecked((int)0x80070643);
        Assert.Equal("fehlgeschlagen (0x80070643)", UpdateManager.Outcome(u, null, outcome));
        Assert.Equal("nicht mehr gefunden", UpdateManager.Outcome(u, null, new Dictionary<string, int?>()));
        Assert.Equal("nicht installiert, Zeit abgelaufen", UpdateManager.Outcome(u, "Zeit abgelaufen.", outcome));
        Assert.Equal("42 s", UpdateManager.Took(TimeSpan.FromSeconds(42)));
        Assert.Equal("75 min 5 s", UpdateManager.Took(new(1, 15, 5)));
    }

    [Fact]
    public void Was_schon_installiert_war_hat_nicht_Bastion_installiert()
    {
        var gone = UpdateManager.WindowsGone("progress 5 x\r\ngone installed AAAA-1\r\ngone missing bbbb-2\r\nnone\r\n");
        Assert.Equal((2, GoneUpdates.Installed, GoneUpdates.Missing), (gone.Count, gone["aaaa-1"], gone["BBBB-2"]));
        InstallReportDto report = new(InstallActions.Upgrade, "aaaa-1", "Signatur", "windows", true, T0);
        Assert.Equal((PatchRunEntity.Ok, (string?)null, (int?)null), PatchService.Result(report));
        Assert.Equal((PatchItemEntity.Gone, "Das Update war schon installiert, bevor Bastion an der Reihe war.", (int?)null), PatchService.Result(report with { Gone = GoneUpdates.Installed }));
        Assert.StartsWith("Windows bietet dieses Update nicht mehr an", PatchService.Result(report with { Gone = GoneUpdates.Missing }).Message);
        Assert.Equal((PatchRunEntity.Failed, "Fehler", (int?)5), PatchService.Result(report with { Ok = false, Message = "Fehler", Code = 5 }));
        // Ein Server vor diesem Stand liest die Meldung weiter, ein Agent davor nennt das Feld nicht.
        Assert.DoesNotContain("gone", System.Text.Json.JsonSerializer.Serialize(report, System.Text.Json.JsonSerializerOptions.Web), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ein_teilweises_Ergebnis_ist_kein_Erfolg()
    {
        // So schreibt es das Skript auf dem Gerät: ein Update gut, eins mit Fehlern installiert, eins gescheitert.
        const string output = "progress 50 x\r\nlog Installiert: Update a\r\nlog Installiert, mit Fehlern (0x8024200B): Update b\r\nlog Fehlgeschlagen (0x80070643): Update c\r\nresult 3 0\r\n";
        Assert.Equal(new Dictionary<string, int?> { ["Update a"] = null, ["Update b"] = null, ["Update c"] = unchecked((int)0x80070643) }, UpdateManager.WindowsResults(output));
        Assert.Equal(unchecked((int)0x8024200B), Assert.Single(UpdateManager.WindowsHints(output)).Value);
        Assert.Equal("Teilweise fehlgeschlagen: 1 von 3 Updates wurde nicht installiert.", UpdateManager.PartlyFailed(1, 3));
        Assert.Equal("Teilweise fehlgeschlagen: 2 von 3 Updates wurden nicht installiert.", UpdateManager.PartlyFailed(2, 3));

        InstallReportDto report = new(InstallActions.Upgrade, "b", "Update b", "windows", true, T0, Code: 5, Partial: true);
        Assert.Equal((PatchRunEntity.Partial, PatchService.PartialText, (int?)5), PatchService.Result(report));
        Assert.DoesNotContain("partial", System.Text.Json.JsonSerializer.Serialize(report with { Partial = false }, System.Text.Json.JsonSerializerOptions.Web), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Bastion.Server.Pages.Patching.IndexModel.States, s => s == (PatchRunEntity.Partial, "Teilweise fehlgeschlagen"));
        PatchItemEntity[] items = [new() { State = PatchRunEntity.Ok }, new() { State = PatchRunEntity.Partial }, new() { State = PatchRunEntity.Failed }, new() { State = PatchRunEntity.Failed }];
        Assert.Equal("1 installiert, 1 mit Fehlern installiert, 2 fehlgeschlagen", PatchService.Counts(items));
    }

    [Theory]
    [InlineData("ok", true, false, "ok,ok")]
    [InlineData("ok", true, false, "gone")]
    [InlineData("ok", true, false, "ok,running")]
    [InlineData("failed", false, false, "failed,failed")]
    [InlineData("failed", false, false, "running,running")]
    [InlineData("failed", false, false, "failed,gone")]
    [InlineData("partial", true, true, "ok,partial")] // Agent ab 0.94.5
    [InlineData("partial", false, true, "running,running")]
    [InlineData("partial", true, false, "ok,failed")] // ältere Agents melden nur Erfolg
    [InlineData("partial", false, false, "ok,failed")]
    [InlineData("partial", true, false, "partial")]
    public void Der_Durchgang_nennt_ein_gemischtes_Ergebnis(string expected, bool ok, bool partial, string items) => Assert.Equal(expected, PatchService.RunState(ok, partial, items.Split(',')));

    [Fact]
    public void Ein_optionales_Update_steht_im_Log_in_der_Einzahl()
    {
        Assert.Equal("1 optionales Windows-Update gefunden, es zählt nicht als ausstehend", UpdateManager.OptionalFound(1));
        Assert.Equal("2 optionale Windows-Updates gefunden, sie zählen nicht als ausstehend", UpdateManager.OptionalFound(2));
    }

    // ---- Agent: Rückfrage vor dem Neustart ----

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = T0;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Restarts : IDisposable
    {
        public readonly Clock Clock = new();
        public readonly List<int> Seconds = [];
        public readonly List<RestartQuestion> Questions = [];
        public readonly List<UpdateRestarts.PowerCall> Calls = [];
        public readonly List<TimeSpan> Limits = [];
        public readonly string File = Path.Combine(Path.GetTempPath(), "bastion-" + Guid.NewGuid().ToString("N") + ".json");
        public bool? Answer = false;
        /// <summary>So lange braucht der Benutzer.</summary>
        public TimeSpan Wait;
        public IReadOnlyList<NoticeScreen> Screens = [];
        /// <summary>In dieser Sitzung fragt ein Programm nach dem Speichern, sie bleibt. <see cref="Stuck"/> lässt sich gar nicht abmelden.</summary>
        public uint? Unsaved, Stuck;
        /// <summary>Antwort der Programme in einer gesperrten oder getrennten Sitzung.</summary>
        public SignOut.Answer Away = new("");
        /// <summary>Der Benutzer sperrt den Bildschirm, sobald das Abmelden angestoßen ist.</summary>
        public bool Locks;
        /// <summary>Nach so vielen Fragen hat der Benutzer gespeichert.</summary>
        public int Saves = int.MaxValue;
        /// <summary>Zustand der Sitzung bei jeder Frage und welche Prozesse in Ruhe bleiben, „-“ bei der ersten.</summary>
        public readonly List<string> States = [];
        public long Ticks = 1_000_000;
        public readonly List<uint> SignedOut = [];
        public UpdateRestarts New(DateTimeOffset? boot = null, UpdateManager? updates = null) => new(updates ?? new UpdateManager(NullLogger<UpdateManager>.Instance), new RestartQuestions(NullLogger<RestartQuestions>.Instance), Clock, NullLogger<UpdateRestarts>.Instance)
        {
            FilePath = File, Boot = () => boot ?? T0.AddDays(-3), Screens = () => Screens, Ticks = () => Ticks, Look = TimeSpan.FromMilliseconds(1), Patience = TimeSpan.FromMilliseconds(500), Again = TimeSpan.FromMilliseconds(100),
            SignOut = (s, spared) =>
            {
                SignedOut.Add(s.Key);
                States.Add($"{s.State} {(spared is null ? "-" : string.Join(",", spared))}".TrimEnd());
                if (spared is not null && SignedOut.Count > Saves) Screens = [.. Screens.Where(x => x.Key != s.Key)];
                if (Stuck == s.Key) throw new InvalidOperationException("Windows meldet Fehler 5, Zugriff verweigert");
                if (Unsaved is not { } keeps || keeps != s.Key) Screens = [.. Screens.Where(x => x.Key != s.Key)];
                else if (s.State != "active") return Task.FromResult(Away);
                else if (Locks) Screens = [.. Screens.Select(x => x.Key == s.Key ? x with { State = "locked" } : x)];
                return Task.FromResult(new SignOut.Answer(""));
            },
            Ask = (_, question, limit) => { lock (Questions) { Questions.Add(question); Limits.Add(limit); } Clock.Now += Wait; return Task.FromResult(Answer); },
            Restart = call => { lock (Seconds) { Seconds.Add(call.Seconds); Calls.Add(call); } return Task.CompletedTask; },
        };
        public void Dispose() => System.IO.File.Delete(File);
    }

    private static NoticeScreen Screen(uint key, string state = "active") => new(key, "PC\\benutzer" + key, state);
    private static readonly Dictionary<string, string> Twice = new() { ["postpone"] = "1", ["asks"] = "2", ["every"] = "60" };

    [Fact]
    public async Task Ohne_Benutzer_startet_das_Geraet_sofort_neu()
    {
        using var t = new Restarts();
        var r = t.New();
        Assert.True(r.Start(Twice).Ok);
        await r.TickAsync();
        Assert.Equal([60], t.Seconds);

        // Der Neustart wurde abgebrochen und der Dienst startet neu: Es fängt nicht von vorn an.
        var again = t.New();
        again.Restore();
        await again.TickAsync();
        Assert.Equal([60], t.Seconds);
        Assert.False(File.Exists(t.File));
    }

    [Fact]
    public async Task Verschieben_geht_nur_so_oft_wie_erlaubt()
    {
        using var t = new Restarts { Screens = [Screen(1)] };
        var r = t.New();
        var job = r.Start(Twice).Output;
        await r.TickAsync();
        await r.TickAsync();
        Assert.Single(t.Questions);
        t.Clock.Now = T0.AddMinutes(60);
        await r.TickAsync();
        Assert.Equal([1, 0], t.Questions.Select(q => q.More));
        // Die Uhrzeit des Neustarts steht von der ersten Meldung an fest.
        Assert.All(t.Questions, q => Assert.True(q.Asks == 2 && q.End == T0.AddMinutes(150)));
        Assert.Empty(t.Seconds);
        // Danach gibt es nur noch die Vorwarnungen, 30, 15, 5 und 1 Minute vorher, auch wenn der Benutzer jedes Mal auf „OK“ klickt.
        var due = T0.AddMinutes(150);
        foreach (var (before, count) in new[] { (30, 3), (29, 3), (15, 4), (6, 4), (5, 5), (2, 5), (1, 6) })
        {
            t.Clock.Now = due.AddMinutes(-before);
            await r.TickAsync();
            await WaitFor(() => t.Questions.Count == count);
        }
        await Task.Delay(50);
        Assert.Equal(6, t.Questions.Count);
        Assert.All(t.Questions.Skip(2), q => Assert.True(q.Due && q.End == due && q.Next == default));
        Assert.Equal([30, 15, 5, 1], t.Limits.Skip(2).Select(l => (int)l.TotalMinutes));
        t.Clock.Now = due.AddSeconds(-1);
        Assert.InRange(r.Pause().TotalSeconds, 1, 1.1);
        await r.TickAsync();
        Assert.Empty(t.Seconds);
        t.Clock.Now = due;
        await r.TickAsync();
        Assert.Equal([5], t.Seconds);

        // Das Gerät ist oft aus, bevor das Ergebnis beim Server ankommt. Nach dem Start meldet der Agent es noch einmal.
        var (updates, after) = (new UpdateManager(NullLogger<UpdateManager>.Instance), due.AddMinutes(2));
        t.New(after, updates).Restore();
        Assert.True(updates.TryPeekResult(out var result) && result.Ok && result.Message == "Das Gerät wurde neu gestartet." && job!.EndsWith(result.JobId, StringComparison.Ordinal));
        Assert.False(File.Exists(t.File));
    }

    [Fact]
    public void Nach_dem_Start_des_Geraets_ist_die_Rueckfrage_erledigt()
    {
        PatchRunEntity run = new() { RestartState = PatchRunEntity.RestartAsked, FinishedUtc = T0 };
        Assert.False(PatchService.Answered(run, null));
        Assert.False(PatchService.Answered(run, T0.AddDays(-3)));
        Assert.Equal(PatchRunEntity.RestartAsked, run.RestartState);
        Assert.True(PatchService.Answered(run, T0.AddMinutes(20)));
        Assert.Equal((PatchRunEntity.RestartDone, "Das Gerät wurde neu gestartet."), (run.RestartState, run.RestartMessage));
        run.RestartState = PatchRunEntity.RestartDue;
        Assert.False(PatchService.Answered(run, T0.AddMinutes(20)));
    }

    /// <summary>Fund vom Test auf echtem Windows: Erfolg gemeldet, nach dem Neustart aber wieder angeboten.</summary>
    [Fact]
    public void Ein_Update_das_nach_dem_Neustart_wieder_ansteht_gilt_nicht_als_installiert()
    {
        var boot = T0.AddMinutes(30);
        PatchItemEntity Item(string id, string state = PatchRunEntity.Ok, string? kb = null, int? code = null) => new() { UpdateId = id, Title = "Update " + id, State = state, Kb = kb, Code = code };
        PatchRunEntity Run(DateTimeOffset finished, params PatchItemEntity[] items) => new() { State = PatchRunEntity.Ok, FinishedUtc = finished, Items = [.. items] };
        HashSet<string> Ids(params string[] ids) => new(ids, StringComparer.OrdinalIgnoreCase);
        string States(PatchRunEntity r) => string.Join(',', r.Items.Select(i => i.State));
        var run = Run(T0, Item("a"), Item("b"), Item("c", PatchRunEntity.Partial, code: 5), Item("d", PatchRunEntity.Failed), Item("e", PatchItemEntity.Gone), Item("s", kb: "KB2267602"));
        var all = Ids("A", "c", "d", "e", "s");

        // Vor dem Neustart, ohne Suche danach und lange nach dem Start sagt die Liste nichts darüber.
        Assert.Empty(PatchService.OfferedAgain([run], null, boot.AddMinutes(5), all, Ids()));
        Assert.Empty(PatchService.OfferedAgain([run], T0.AddDays(-1), T0.AddMinutes(5), all, Ids()));
        Assert.Empty(PatchService.OfferedAgain([run], boot, null, all, Ids()));
        Assert.Empty(PatchService.OfferedAgain([run], boot, boot.AddMinutes(-5), all, Ids()));
        Assert.Empty(PatchService.OfferedAgain([run], boot, boot.AddDays(2), all, Ids()));
        Assert.Empty(PatchService.OfferedAgain([Run(boot.AddDays(-9), Item("a")), Run(boot.AddMinutes(1), Item("a"))], boot, boot.AddMinutes(5), all, Ids()));

        Assert.Equal(["a", "c"], PatchService.OfferedAgain([run], boot, boot.AddMinutes(5), all, Ids()).Select(i => i.UpdateId));
        Assert.Equal("again,ok,again,failed,gone,ok", States(run));
        Assert.Equal(PatchService.AgainText, run.Items[0].Message);
        Assert.Empty(PatchService.OfferedAgain([run], boot, boot.AddMinutes(9), all, Ids()));
        Assert.Contains(Bastion.Server.Pages.Patching.IndexModel.States, s => s == (PatchItemEntity.Again, "Steht wieder aus"));
        Assert.Equal("1 installiert, 1 wieder ausstehend", PatchService.Counts([.. run.Items.Take(2)]));

        // „a“ hat inzwischen jemand noch einmal installiert, „c“ war nur noch nicht fertig.
        Assert.Equal(["c"], PatchService.OfferedAgain([run], boot, boot.AddHours(2), Ids(), Ids("a")).Select(i => i.UpdateId));
        Assert.Equal((PatchItemEntity.Again, PatchRunEntity.Partial, PatchService.PartialText), (run.Items[0].State, run.Items[2].State, run.Items[2].Message));
        PatchService.OfferedAgain([run], boot, boot.AddHours(2), Ids(), Ids());
        Assert.Equal((PatchRunEntity.Ok, (string?)null), (run.Items[0].State, run.Items[0].Message));
    }

    [Theory]
    [InlineData("gone installed a\r\nnone\r\n", true)]
    [InlineData("none", true)]
    [InlineData("log Installiert: Update none\r\nresult 2 0\r\n", false)]
    [InlineData("", false)]
    public void Ohne_Installation_ist_kein_Neustart_noetig(string output, bool none) => Assert.Equal(none, UpdateManager.WindowsNone(output));

    /// <summary>Der Neustart kommt zur angezeigten Uhrzeit, egal wie lange der Benutzer für die Antwort braucht oder ob er gar nicht antwortet.</summary>
    [Fact]
    public async Task Uhrzeit_des_Neustarts_gilt_auch_ohne_Antwort()
    {
        using var t = new Restarts { Screens = [Screen(1)], Answer = null };
        var r = t.New();
        r.Start(new Dictionary<string, string> { ["postpone"] = "1", ["asks"] = "3", ["every"] = "120", ["warnings"] = "10,2" });
        var end = T0.AddMinutes(3 * 120 + 10);
        for (var i = 0; i < 3; i++)
        {
            t.Clock.Now = T0.AddMinutes(i * 120).AddMilliseconds(i * 50);
            t.Wait = TimeSpan.FromMinutes(i * 15);
            await r.TickAsync();
            Assert.True(t.Questions[i] is { Every: 120, Asks: 3 } q && q.More == 2 - i && q.End == end && q.Next == T0.AddMinutes((i + 1) * 120));
        }
        t.Clock.Now = end.AddMinutes(-10);
        await r.TickAsync();
        await WaitFor(() => t.Questions.Count == 4);
        Assert.True(t.Questions[3] is { Due: true } last && last.End == end);
        t.Clock.Now = end;
        await r.TickAsync();
        Assert.Equal([5], t.Seconds);
    }

    [Fact]
    public async Task Nach_dem_Ruhezustand_beginnen_die_Vorwarnungen_von_vorn()
    {
        using var t = new Restarts { Screens = [Screen(1)] };
        var r = t.New();
        r.Start(Twice);
        await r.TickAsync();
        // Zugeklappt, erst Stunden später wieder an: Die zweite Frage kommt mit neuer Uhrzeit.
        t.Clock.Now = T0.AddHours(5);
        await r.TickAsync();
        Assert.Equal(T0.AddMinutes(5 * 60 + 90), t.Questions[1].End);
        t.Clock.Now = T0.AddHours(12);
        await r.TickAsync();
        await WaitFor(() => t.Questions.Count == 3);
        t.Clock.Now = T0.AddHours(20);
        await r.TickAsync();
        await WaitFor(() => t.Questions.Count == 4);
        Assert.Empty(t.Seconds);
        Assert.Equal(T0.AddHours(20).AddMinutes(30), t.Questions[3].End);
        t.Clock.Now = T0.AddHours(20).AddMinutes(30);
        await r.TickAsync();
        Assert.Equal([5], t.Seconds);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(20);
        Assert.True(done());
    }

    [Theory]
    [InlineData("active", true)]
    [InlineData("disconnected", false)] // Wer getrennt ist, hat nicht zugestimmt. Die Vorwarnung sehen die anderen trotzdem.
    public async Task Ohne_Verschieben_kommt_die_Vorwarnung_und_wer_will_startet_gleich(string second, bool early)
    {
        using var t = new Restarts { Screens = [Screen(1), Screen(2, second)], Answer = true };
        var r = t.New();
        r.Start(new Dictionary<string, string> { ["postpone"] = "0", ["company"] = "Muster IT", ["color"] = "#2563eb" });
        await r.TickAsync();
        await WaitFor(() => t.Questions.Count == (early ? 2 : 1));
        Assert.All(t.Questions, q => Assert.True(q is { Due: true, Company: "Muster IT", Color: "#2563eb" }));
        if (early) await WaitFor(() => { r.TickAsync().Wait(); return t.Seconds.Count == 1; });
        await Task.Delay(50);
        await r.TickAsync();
        Assert.Equal(early ? 1 : 0, t.Seconds.Count);
    }

    [Fact]
    public async Task Die_Richtlinie_bestimmt_die_Vorwarnungen()
    {
        using var t = new Restarts { Screens = [Screen(1)] };
        var r = t.New();
        r.Start(new Dictionary<string, string> { ["postpone"] = "0", ["warnings"] = "2,10" });
        foreach (var (minute, count) in new[] { (0, 1), (5, 1), (8, 2), (9, 2) })
        {
            t.Clock.Now = T0.AddMinutes(minute);
            await r.TickAsync();
            await WaitFor(() => t.Questions.Count == count);
        }
        Assert.Equal([10, 2], t.Limits.Select(l => (int)l.TotalMinutes));
        t.Clock.Now = T0.AddMinutes(10);
        await r.TickAsync();
        Assert.Equal([5], t.Seconds);

        Assert.Equal([30, 5], UpdateRestarts.Steps("5, 30,x,0,-1,999,5"));
        Assert.Empty(UpdateRestarts.Steps(null));
        Assert.Equal("Vorwarnungen 30, 5 Minuten", UpdateRestarts.Announced([30, 5]));
        Assert.Equal("Vorwarnung 5 Minuten", UpdateRestarts.Announced([5]));
        Assert.Equal("Vorwarnung 1 Minute", UpdateRestarts.Announced([1]));
        Assert.Equal(PatchRules.Warnings, UpdateRestarts.Warnings);
    }

    [Fact]
    public void Vorwarnungen_brauchen_gueltige_Minuten()
    {
        Assert.Equal([30, 15, 5, 1], PatchRules.Fresh().Warnings);
        PatchPolicyEntity With(params int[] minutes) => Policy(x => (x.Restart, x.Warnings) = (PatchRules.Ask, [.. minutes]));
        Assert.Null(PatchRules.Problem(With(30, 15, 5, 1)));
        Assert.Null(PatchRules.Problem(With(240)));
        foreach (var wrong in new[] { With(), With(0), With(241), With(5, 5), With(1, 2, 3, 4, 5, 6, 7) }) Assert.NotNull(PatchRules.Problem(wrong));
        Assert.Equal("Neustart: Mit Rückfrage beim Benutzer (3 Mal um 120 Minuten verschieben, Vorwarnungen 30, 5 Minuten vorher)", PatchRules.RestartText(Policy(x => (x.Restart, x.Postpone, x.Asks, x.AskEvery, x.Warnings) = (PatchRules.Ask, true, 3, 120, [5, 30]))));
        // Ohne Rückfrage spielen sie keine Rolle.
        Assert.Null(PatchRules.Problem(Policy(x => (x.Restart, x.Warnings) = (PatchRules.Needed, []))));
    }

    [Fact]
    public async Task Vorwarnung_uebersteht_einen_Neustart_des_Dienstes()
    {
        using var t = new Restarts { Screens = [Screen(1)] };
        var r = t.New();
        r.Start(new Dictionary<string, string> { ["postpone"] = "0" });
        await r.TickAsync();
        await WaitFor(() => t.Questions.Count == 1);
        t.Clock.Now = T0.AddMinutes(10);
        var again = t.New();
        again.Restore();
        await again.TickAsync();
        await WaitFor(() => t.Questions.Count == 2);
        await again.TickAsync();
        Assert.Empty(t.Seconds);
        Assert.Equal(2, t.Questions.Count);
        t.Clock.Now = T0.AddMinutes(30);
        await again.TickAsync();
        Assert.Equal([5], t.Seconds);
    }

    // ---- Fenster für die Frage ----

    private static readonly RestartQuestion Hourly = new(2, 60, false, "Muster IT", "#2563eb", "AAAA", 3, new DateTimeOffset(DateTime.Today.AddDays(1).AddHours(1.5)));

    [Theory]
    [InlineData("yes", true)]
    [InlineData("no", false)]
    public async Task Fenster_fragt_nur_in_der_eigenen_Sitzung(string answer, bool expected)
    {
        InterfaceCaller mine = new(1, "PC\\benutzer1"), other = new(2, "PC\\benutzer2");
        var opened = 0;
        var q = new RestartQuestions(NullLogger<RestartQuestions>.Instance) { Tool = _ => "connect", Open = (_, _) => { opened++; return Task.CompletedTask; }, Plain = (_, _, _, _) => throw new InvalidOperationException() };
        Assert.True(q.Current(mine).Quit);
        var asking = q.AskAsync(Screen(1), Hourly, TimeSpan.FromMinutes(30));
        var view = q.Current(mine);
        Assert.True(view is { Quit: false, More: 2, Every: 60, Due: false, Company: "Muster IT", LogoId.Length: 16, Total: 1800000, Asks: 3 } && view.End == Hourly.End.ToUnixTimeMilliseconds());
        Assert.InRange(view.Left, 1700000, 1800000);
        Assert.Equal("AAAA", q.Logo(mine));
        // Eine andere Sitzung sieht nichts und kann nicht antworten.
        Assert.True(q.Current(other).Quit);
        Assert.False(q.Answer(other, view.Id + ":yes").Ok);
        Assert.False(q.Answer(mine, "x:yes").Ok);
        Assert.False(q.Answer(mine, view.Id + ":vielleicht").Ok);
        Assert.True(q.Answer(mine, $"{view.Id}:{answer}").Ok);
        Assert.Equal(expected, await asking);
        Assert.Equal(1, opened);
        Assert.True(q.Current(mine).Quit);
    }

    [Fact]
    public async Task Die_naechste_Vorwarnung_ersetzt_die_vorige()
    {
        InterfaceCaller mine = new(1, "PC\\benutzer1");
        var q = new RestartQuestions(NullLogger<RestartQuestions>.Instance) { Tool = _ => "connect", Open = (_, _) => Task.CompletedTask };
        var first = q.AskAsync(Screen(1), Hourly with { Due = true }, TimeSpan.FromMinutes(30));
        var id = q.Current(mine).Id;
        var second = q.AskAsync(Screen(1), Hourly with { Due = true }, TimeSpan.FromMinutes(5));
        Assert.Null(await first);
        var view = q.Current(mine);
        Assert.NotEqual(id, view.Id);
        Assert.Equal(300000, view.Total);
        Assert.False(q.Answer(mine, id + ":yes").Ok);
        Assert.True(q.Answer(mine, view.Id + ":yes").Ok);
        Assert.True(await second);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("connect")]
    public async Task Ohne_eigenes_Fenster_fragt_Windows(string? tool)
    {
        var text = "";
        var q = new RestartQuestions(NullLogger<RestartQuestions>.Instance) { Tool = _ => tool, Download = TimeSpan.Zero, Wait = TimeSpan.Zero, Open = (_, _) => throw new InvalidOperationException("geht nicht"), Plain = (_, _, t, _) => { text = t; return true; } };
        Assert.True(await q.AskAsync(Screen(1), Hourly, TimeSpan.FromMinutes(30)));
        Assert.Contains($"Bei „Nein“ wird der Neustart um eine Stunde verschoben. Bisher 0 von 3 Mal verschoben. Der Computer startet spätestens am {DateTime.Today.AddDays(1):dd.MM.} um 01:30 Uhr von selbst neu.", text);
        Assert.Contains("wird der Neustart bis 12:15 Uhr verschoben.", (Hourly with { Next = new(DateTime.Today.AddHours(12.25)) }).Plain(30));
        Assert.Contains("um 23:59 Uhr von selbst neu, also in 1 Minute.", (Hourly with { Due = true, End = new(DateTime.Today.AddHours(23).AddMinutes(59)) }).Plain(1));
    }

    [Fact]
    public async Task Alle_Benutzer_muessen_zustimmen()
    {
        using var t = new Restarts { Screens = [Screen(1), Screen(2, "disconnected")], Answer = true };
        var r = t.New();
        r.Start(Twice);
        await r.TickAsync();
        Assert.Empty(t.Seconds);
        t.Screens = [Screen(1), Screen(2)];
        t.Clock.Now = T0.AddMinutes(60);
        await r.TickAsync();
        Assert.Equal([5], t.Seconds);
    }

    [Fact]
    public async Task Rueckfrage_uebersteht_den_Dienst_aber_nicht_den_Neustart()
    {
        using var t = new Restarts { Screens = [Screen(1)] };
        t.New().Start(Twice);
        var again = t.New();
        again.Restore();
        await again.TickAsync();
        Assert.Single(t.Questions);
        var booted = t.New(T0);
        booted.Restore();
        t.Clock.Now = T0.AddDays(1);
        await booted.TickAsync();
        Assert.Single(t.Questions);
        Assert.Empty(t.Seconds);
    }

    // ---- Neustart und Herunterfahren aus einem Job (Agent ab 0.97.0) ----

    [Theory]
    // Sitzung 2 ist getrennt und kommt zuerst dran. Hält sie auf, bleibt Sitzung 1 unberührt.
    [InlineData(2u, null, "0", new uint[] { 2 }, "Bei PC\\benutzer2 hat ein Programm das Abmelden aufgehalten, meist wegen nicht gespeicherter Arbeit. Das Gerät läuft weiter. ")]
    [InlineData(1u, null, "0", new uint[] { 2, 1 }, "Bei PC\\benutzer1 hat ein Programm das Abmelden aufgehalten, meist wegen nicht gespeicherter Arbeit. Schon abgemeldet: PC\\benutzer2. Das Gerät läuft weiter. ")]
    [InlineData(null, 2u, "0", new uint[] { 2 }, "PC\\benutzer2 ließ sich nicht abmelden: Windows meldet Fehler 5, Zugriff verweigert. Das Gerät läuft weiter. ")]
    [InlineData(null, null, "0", new uint[] { 2, 1 }, null)]
    [InlineData(1u, null, "1", new uint[0], null)]
    public async Task Ohne_Zwang_haelt_ein_Programm_mit_ungespeicherter_Arbeit_den_Neustart_auf(uint? unsaved, uint? stuck, string force, uint[] asked, string? held)
    {
        using var t = new Restarts { Screens = [Screen(1), Screen(2, "disconnected")], Unsaved = unsaved, Stuck = stuck, Away = new("", "") };
        var restarts = held is null;
        var updates = new UpdateManager(NullLogger<UpdateManager>.Instance);
        var r = t.New(updates: updates);
        Assert.Equal("Der Benutzer wird vorgewarnt.", r.Start(new Dictionary<string, string> { ["purpose"] = "job", ["force"] = force, ["warnings"] = "1" }).Message);
        await r.TickAsync();
        t.Clock.Now = T0.AddMinutes(1);
        await r.TickAsync();
        Assert.Equal(asked, t.SignedOut);
        Assert.Equal(restarts ? 1 : 0, t.Calls.Count);
        Assert.True(updates.TryPeekResult(out var result));
        Assert.Equal(restarts, result.Ok);
        if (held is not null) Assert.StartsWith(held, result.Message);
        await r.TickAsync();
        Assert.Equal(restarts ? 1 : 0, t.Calls.Count);
    }

    [Theory]
    // Gesperrt oder getrennt fragt der Agent selbst und kennt deshalb das Programm.
    [InlineData("locked", "Editor", null, 1, "Bei PC\\benutzer1 hat „Editor“ das Abmelden aufgehalten, meist wegen nicht gespeicherter Arbeit. Das Gerät läuft weiter. Lass ")]
    [InlineData("disconnected", "Editor", "Dokument1 ist nicht gespeichert", 1, "Bei PC\\benutzer1 hat „Editor“ das Abmelden aufgehalten: Dokument1 ist nicht gespeichert. Das Gerät läuft weiter. Lass ")]
    [InlineData("locked", "", null, 1, "Bei PC\\benutzer1 hat ein Programm das Abmelden aufgehalten, meist wegen nicht gespeicherter Arbeit. ")]
    // Alle haben zugestimmt, trotzdem bleibt die Sitzung: Dafür kann kein Programm etwas.
    [InlineData("locked", null, null, 1, "PC\\benutzer1 ließ sich nicht abmelden: Windows hat die Sitzung nicht beendet. Das Gerät läuft weiter. Melde ")]
    public async Task Gesperrte_und_getrennte_Sitzungen_nennen_das_Programm(string state, string? program, string? reason, int asked, string held)
    {
        using var t = new Restarts { Screens = [Screen(1, state)], Unsaved = 1, Away = new("", program, reason) };
        var updates = new UpdateManager(NullLogger<UpdateManager>.Instance);
        var r = t.New(updates: updates);
        r.Start(new Dictionary<string, string> { ["purpose"] = "job", ["force"] = "0", ["warnings"] = "1" });
        await r.TickAsync();
        t.Clock.Now = T0.AddMinutes(1);
        await r.TickAsync();
        Assert.Equal(asked, t.SignedOut.Count);
        Assert.All(t.States, s => Assert.Equal(state + " -", s));
        Assert.Empty(t.Calls);
        Assert.True(updates.TryPeekResult(out var result) && !result.Ok);
        Assert.StartsWith(held, result.Message);
        Assert.Equal(program is null ? "signout" : "blocked", JobCauses.Of(new JobEntity { Kind = JobKinds.Power }, new JobRunEntity { State = JobRunEntity.Failed, Message = result.Message })?.Key);
    }

    /// <summary>Windows gibt nach einer Minute auf und sperrt den Bildschirm. Danach fragt der Agent selbst weiter, bis die fünf Minuten um sind.</summary>
    [Theory]
    [InlineData(3, null)]
    [InlineData(int.MaxValue, "Bei PC\\benutzer1 hat „Editor“ das Abmelden aufgehalten, meist wegen nicht gespeicherter Arbeit. Das Gerät läuft weiter. Lass ")]
    public async Task Bei_entsperrtem_Bildschirm_bleibt_die_ganze_Zeit_zum_Speichern(int saves, string? held)
    {
        using var t = new Restarts { Screens = [Screen(1)], Unsaved = 1, Locks = true, Saves = saves, Away = new("", "Editor", null, 7) };
        var updates = new UpdateManager(NullLogger<UpdateManager>.Instance);
        var r = t.New(updates: updates);
        r.Start(new Dictionary<string, string> { ["purpose"] = "job", ["force"] = "0", ["warnings"] = "1" });
        await r.TickAsync();
        t.Clock.Now = T0.AddMinutes(1);
        await r.TickAsync();
        // Wer beim zweiten Mal ein Fenster geöffnet hat, bekommt danach keins mehr.
        Assert.Equal(["active -", "locked", "locked 7"], t.States.Take(3));
        Assert.InRange(t.States.Count, 3, 6);
        Assert.Equal(held is null ? 1 : 0, t.Calls.Count);
        Assert.True(updates.TryPeekResult(out var result));
        Assert.Equal(held is null, result.Ok);
        if (held is not null) Assert.StartsWith(held, result.Message);
    }

    [Fact]
    public async Task Kurz_nach_dem_vorigen_Start_erkennt_der_Agent_den_Neustart_trotzdem()
    {
        using var t = new Restarts { Ticks = 120_000 };
        var r = t.New();
        r.Start(Twice);
        await r.TickAsync();
        var updates = new UpdateManager(NullLogger<UpdateManager>.Instance);
        t.Ticks = 30_000;
        t.New(T0.AddDays(-3).AddMinutes(3), updates).Restore();
        Assert.True(updates.TryPeekResult(out var result) && result.Message == "Das Gerät wurde neu gestartet.");
    }

    [Fact]
    public async Task Ein_Job_faehrt_herunter_ohne_Programme_zwangsweise_zu_schliessen()
    {
        using var t = new Restarts { Screens = [Screen(1)], Answer = true };
        var r = t.New();
        r.Start(new Dictionary<string, string>(Twice) { ["purpose"] = "job", ["off"] = "1", ["force"] = "0" });
        await r.TickAsync();
        Assert.True(t.Questions[0] is { ForJob: true, Off: true });
        Assert.True(Assert.Single(t.Calls) is { Off: true, Force: false, Text: "Das Gerät fährt herunter." } call && UpdateRestarts.Arguments(call) is ["/s", "/t", "0", ..]);
        Assert.Contains("/f", UpdateRestarts.Arguments(new(false, true, 60, "x")));
        Assert.DoesNotContain("/f", UpdateRestarts.Arguments(new(false, false, 60, "x")));
        // Nach Updates bleibt alles, wie es war.
        using var u = new Restarts();
        u.New().Start(Twice);
        await u.New().TickAsync();
        Assert.All(u.Calls, c => Assert.True(c is { Off: false, Force: true, Text: "Updates sind installiert, das Gerät startet neu." }));
    }

    [Fact]
    public async Task Abbrechen_gilt_nur_fuer_Jobs()
    {
        using var t = new Restarts { Screens = [Screen(1)] };
        var r = t.New();
        r.Start(new Dictionary<string, string>(Twice) { ["purpose"] = "job" });
        await r.TickAsync();
        Assert.True(r.Start(new Dictionary<string, string> { ["op"] = "cancel" }).Ok);
        t.Clock.Now = T0.AddDays(1);
        await r.TickAsync();
        Assert.Empty(t.Seconds);
        Assert.False(r.Start(new Dictionary<string, string> { ["op"] = "cancel" }).Ok);
        // Die Rückfrage nach Updates lässt sich so nicht abbrechen.
        r.Start(Twice);
        Assert.False(r.Start(new Dictionary<string, string> { ["op"] = "cancel" }).Ok);
        await r.TickAsync();
        Assert.Equal(2, t.Questions.Count);
    }

    [Fact]
    public void Die_Meldung_von_Windows_spricht_bei_Jobs_nicht_von_Updates()
    {
        var job = Hourly with { ForJob = true };
        Assert.StartsWith("Ihr Computer soll neu starten.", job.Plain(30));
        Assert.Contains("wird das Herunterfahren", (job with { Off = true }).Plain(30));
        Assert.DoesNotContain("Updates", (job with { Off = true, Due = true }).Plain(5));
    }

    /// <summary>Ein älteres Fenster spräche von Updates, dann fragt lieber Windows.</summary>
    [Fact]
    public async Task Jobs_brauchen_das_neue_Fenster()
    {
        var titles = new List<string>();
        var q = new RestartQuestions(NullLogger<RestartQuestions>.Instance) { Tool = v => v <= new Version(1, 19, 0) ? "connect" : null, Download = TimeSpan.Zero, Open = (_, _) => throw new InvalidOperationException("zu alt"), Plain = (_, title, _, _) => { titles.Add(title); return true; } };
        Assert.True(await q.AskAsync(Screen(1), Hourly with { ForJob = true, Off = true }, TimeSpan.FromMinutes(30)));
        Assert.Equal(["Herunterfahren"], titles);
    }
}
