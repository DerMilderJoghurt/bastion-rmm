using Bastion.Agent.Interface;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.RustDesk;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Frage und Meldung am Gerät zur Fernwartung (ab 0.65.0): Regeln auf dem Server, Durchsetzung im Agent.</summary>
public sealed class RemoteUserTests
{
    private static AgentEntity Agent(string type = "Workstation") => new() { DeviceType = type, OsPlatform = "windows" };

    // ---- Regeln ----
    [Fact]
    public void Without_any_rule_nobody_is_asked_but_everyone_is_told()
    {
        var rule = new RemoteRule();
        Assert.Equal(RemoteRule.Unattended, rule.AccessFor(Agent()));
        Assert.Equal(RemoteRule.Unattended, rule.AccessFor(Agent("Server")));
        Assert.True(rule is { Notice: true, Nobody: true, Seconds: 30, Timeout: RemoteRule.Deny });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kaputt")]
    public void Broken_rules_count_as_none(string? json) => Assert.Null(RemoteRule.Parse(json));

    [Fact]
    public void Strange_values_are_cleaned()
    {
        var rule = RemoteRule.Parse("""{"access":"alles","serverAccess":"ask","seconds":99999,"timeout":"x"}""")!;
        Assert.True(rule is { Access: RemoteRule.Unattended, ServerAccess: RemoteRule.Ask, Seconds: RemoteRule.MaxSeconds, Timeout: RemoteRule.Deny });
        Assert.Equal(RemoteRule.MinSeconds, (rule with { Seconds = 0 }).Clean().Seconds);
        Assert.Equal(rule, RemoteRule.Parse(rule.ToJson()));
    }

    [Fact]
    public void Site_wins_over_customer()
    {
        var rules = new RemoteRules(null!);
        var site = new SiteEntity { Name = "Zentrale", Customer = new CustomerEntity { Name = "Beispiel GmbH" } };
        Assert.Equal("globaler Standard", rules.ForSite(site).From);
        site.Customer.RemoteRuleJson = new RemoteRule { Access = RemoteRule.Ask }.ToJson();
        Assert.True(rules.ForSite(site) is { Rule.Access: RemoteRule.Ask, From: "Kunde „Beispiel GmbH“" });
        site.RemoteRuleJson = new RemoteRule().ToJson();
        Assert.True(rules.ForSite(site) is { Rule.Access: RemoteRule.Unattended, From: "Standort „Zentrale“" });
        Assert.Equal("Kunde „Beispiel GmbH“", rules.ForSite(site, inherited: true).From);
    }

    [Fact]
    public void With_equal_priority_the_assignment_that_asks_wins()
    {
        static AssignmentRuleEntity Rule(string name) => new()
        {
            Id = Guid.NewGuid(), Name = name, Priority = 100, Active = true,
            FilterJson = AssignmentFilter.Serialize(new FilterNode { Op = "and", Items = [new FilterNode { Field = "class", Cmp = "eq", Value = "Workstation" }] }),
        };
        var (free, ask, device) = (Rule("Frei"), Rule("Fragen"), Guid.NewGuid());
        AssignmentRuleEntity[] rules = [free, ask];
        var hit = AssignmentPick.Pick([new(device, "PC-01", ["Workstation"], "", null, null, null, [], null, null, null, null, [], [])], rules,
            [(free.Id, new RemoteRule()), (ask.Id, new RemoteRule { Access = RemoteRule.Ask })], RemoteRules.Loose, new AssignmentEvaluator(rules.ToDictionary(r => r.Id, RuleDefinition.From)));
        Assert.Equal(ask.Id, hit[device]);
    }

    /// <summary>Bis 0.70.4 kam der Zugriff von RustDesk, auch wenn RustDesk selbst aus war.</summary>
    [Fact]
    public void Access_from_rustdesk_moves_into_the_rules()
    {
        var global = new RustDeskRule { Enabled = false, Access = RustDeskRule.Ask, ServerAccess = RustDeskRule.Unattended };
        Assert.Equal(RustDeskRule.Ask, RemoteAccessUpgrade.Before(global, Agent(), null));
        Assert.Equal(RustDeskRule.Unattended, RemoteAccessUpgrade.Before(global, Agent("Server"), null));
        Assert.Equal(RustDeskRule.Unattended, RemoteAccessUpgrade.Before(global, Agent(), RustDeskRule.Unattended));
        Assert.Equal(RustDeskRule.Ask, RemoteAccessUpgrade.Before(global, Agent(), RustDeskRule.Off));

        var standard = new RemoteRule { Access = RemoteRule.Ask, Seconds = 60, Notice = false }.AsGlobal();
        // Ohne eigenes RustDesk und ohne eigene Fernwartung erbt der Kunde weiter.
        Assert.Null(RemoteAccessUpgrade.ForCustomer(null, null, global, standard));
        Assert.Null(RemoteAccessUpgrade.ForCustomer(null, global, global, standard));
        var customer = RemoteAccessUpgrade.ForCustomer(null, new() { Access = RustDeskRule.Unattended }, global, standard)!;
        Assert.True(customer is { InheritAccess: false, Access: RemoteRule.Unattended, ServerAccess: RemoteRule.Ask, Seconds: 60, Notice: false });
        // Eine eigene Regel behält alles außer dem Zugriff.
        Assert.True(RemoteAccessUpgrade.ForCustomer(new() { Access = RemoteRule.Unattended, Seconds = 45 }, null, global, standard) is { Access: RemoteRule.Ask, ServerAccess: RemoteRule.Unattended, Seconds: 45 });

        Assert.Null(RemoteAccessUpgrade.ForDevice(Agent(), standard, RemoteRule.Ask));
        Assert.True(RemoteAccessUpgrade.ForDevice(Agent(), standard, RemoteRule.Unattended) is { InheritAccess: false, Access: RemoteRule.Unattended, Seconds: 60 });
    }

    [Fact]
    public void Rustdesk_follows_the_remote_rule_only_while_it_is_on()
    {
        var on = new RustDeskRule { Enabled = true };
        Assert.Equal(RustDeskRule.Unattended, RustDeskService.Effective(on, Agent(), null, RemoteRule.Unattended));
        Assert.Equal(RustDeskRule.Ask, RustDeskService.Effective(on, Agent(), RustDeskRule.Unattended, RemoteRule.Ask));
        Assert.Equal(RustDeskRule.Off, RustDeskService.Effective(on, Agent(), RustDeskRule.Off, RemoteRule.Unattended));
        Assert.Equal(RustDeskRule.Off, RustDeskService.Effective(new(), Agent(), null, RemoteRule.Unattended));
        // Ohne den Schalter gilt die eigene Einstellung.
        Assert.Equal(RustDeskRule.Ask, RustDeskService.Effective(on, Agent(), null, null));
    }

    // ---- Durchsetzung am Gerät ----
    private sealed class Door
    {
        public readonly ActiveRemoteSessions Active = new();
        public readonly List<string> Reports = [], Said = [];
        public ScreenUser? User = new(1, "PC-01\\erika");
        public Func<Task<bool?>> Plain = () => Task.FromResult<bool?>(null);
        public readonly RemoteVisitors Visitors;
        public readonly InterfaceCaller Caller = new(1, "PC-01\\erika");

        public Door(TimeSpan? wait = null) => Visitors = new(Active, null!, NullLogger<RemoteVisitors>.Instance)
        {
            Who = _ => User, WindowWait = wait ?? TimeSpan.FromSeconds(5), Reported = (_, answer, _) => { lock (Reports) Reports.Add(answer); },
            AskPlain = (_, _, _, _) => Plain(),
        };

        public ActiveRemoteSessions.Entry Entry(string user = "techniker", bool ask = true, bool connect = false, bool nobody = true, bool notice = true, uint? screen = null)
            => Active.Add(new(Guid.NewGuid(), user, DateTimeOffset.UtcNow, () => screen, () => { }, false, new RemoteUserDto(ask, 5, connect, nobody, notice, "Beispiel GmbH")) { Shown = false });

        public Task<string?> Allow(ActiveRemoteSessions.Entry e) => Visitors.AllowAsync(e, t => { Said.Add(t); return Task.CompletedTask; }, CancellationToken.None);

        public RemoteQuestion Question()
        {
            for (var i = 0; i < 100; i++, Thread.Sleep(10)) if (Visitors.StateFor(Caller).Ask is { } ask) return ask;
            throw new TimeoutException();
        }
    }

    [Fact]
    public async Task Without_rules_or_question_it_connects_at_once()
    {
        var d = new Door();
        Assert.Null(await d.Allow(d.Entry(ask: false)));
        Assert.Null(await d.Allow(new(Guid.NewGuid(), "techniker", DateTimeOffset.UtcNow, () => null, () => { }))); // älterer Server
        Assert.Empty(d.Reports);
    }

    [Fact]
    public async Task User_accepts_and_is_not_asked_again_right_away()
    {
        var d = new Door();
        var e = d.Entry();
        var waiting = d.Allow(e);
        var ask = d.Question();
        Assert.Equal(("techniker", 5000), (ask.User, ask.Total));
        Assert.Empty(d.Visitors.MissingWindows()); // das Fenster hat sich eben gemeldet
        Assert.False(d.Visitors.Answer($"{ask.Id}:yes", new InterfaceCaller(2, "PC-01\\max")).Ok); // jemand anders
        Assert.False(d.Visitors.Answer($"{ask.Id}:vielleicht", d.Caller).Ok);
        Assert.True(d.Visitors.Answer($"{ask.Id}:yes", d.Caller).Ok);
        Assert.Null(await waiting);
        Assert.Null(await d.Allow(d.Entry())); // Seite neu geladen
        Assert.Equal([RemoteAnswers.Accepted], d.Reports);
        // Ein anderer Techniker wird gefragt.
        var other = d.Allow(d.Entry("azubi"));
        Assert.True(d.Visitors.Answer($"{d.Question().Id}:no", d.Caller).Ok);
        Assert.Contains("abgelehnt", await other);
    }

    [Fact]
    public async Task Ending_it_takes_the_permission_back()
    {
        var d = new Door();
        var e = d.Entry();
        var waiting = d.Allow(e);
        d.Visitors.Answer($"{d.Question().Id}:yes", d.Caller);
        await waiting;
        e.EndedByUser = true;
        d.Active.Remove(e);
        d.Visitors.Ended(e);
        var again = d.Allow(d.Entry());
        d.Visitors.Answer($"{d.Question().Id}:no", d.Caller);
        Assert.NotNull(await again);
    }

    [Theory]
    [InlineData(true, RemoteAnswers.NobodyConnected)]
    [InlineData(false, RemoteAnswers.NobodyDeclined)]
    public async Task Nobody_there(bool connect, string report)
    {
        var d = new Door { User = null };
        Assert.Equal(connect, await d.Allow(d.Entry(nobody: connect)) is null);
        Assert.Equal([report], d.Reports);
    }

    [Theory]
    [InlineData(true, RemoteAnswers.TimeoutConnected)]
    [InlineData(false, RemoteAnswers.TimeoutDeclined)]
    public async Task No_answer(bool connect, string report)
    {
        var d = new Door();
        var waiting = d.Allow(d.Entry(connect: connect));
        d.Question();
        Assert.Equal(connect, await waiting is null);
        Assert.Equal([report], d.Reports);
    }

    [Fact]
    public async Task Without_the_window_the_system_asks()
    {
        var d = new Door(TimeSpan.FromMilliseconds(50)) { Plain = () => Task.FromResult<bool?>(true) };
        Assert.Null(await d.Allow(d.Entry()));
        d = new Door(TimeSpan.FromMilliseconds(50)) { Plain = () => Task.FromResult<bool?>(false) };
        Assert.NotNull(await d.Allow(d.Entry()));
    }

    [Fact]
    public async Task Question_nobody_could_see_never_connects()
    {
        var d = new Door(TimeSpan.FromMilliseconds(50));
        Assert.Contains("nicht anzeigen", await d.Allow(d.Entry(connect: true)));
        Assert.Equal([RemoteAnswers.Failed], d.Reports);
    }

    [Fact]
    public void Notice_names_everyone_and_only_on_the_right_screen()
    {
        var d = new Door();
        foreach (var e in new[] { d.Entry("techniker", ask: false), d.Entry("azubi", ask: false), d.Entry("still", ask: false, notice: false), d.Entry("woanders", ask: false, screen: 7) }) e.Shown = true;
        var state = d.Visitors.StateFor(d.Caller);
        Assert.Equal(["azubi", "techniker"], state.Visits.Select(v => v.User).Order());
        Assert.Equal("Beispiel GmbH", state.Company);
        Assert.Null(d.Visitors.NoticeOf(state.Visits[0].Id.ToString(), new InterfaceCaller(7, "PC-01\\max")));
        Assert.NotNull(d.Visitors.NoticeOf(state.Visits[0].Id.ToString(), d.Caller));
    }
}
