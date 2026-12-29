using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Library;

namespace Bastion.Tests;

/// <summary>Bedingungen aus Inventar, Checks und Jobs (ab 0.111.0): drei Ergebnisse, Wartezeit und Schutz vor Schleifen.</summary>
public class ConditionTests
{
    private static FilterNode Cond(string field, string cmp, string value = "", string? version = null, int? wait = null) => new() { Field = field, Cmp = cmp, Value = value, Version = version, Wait = wait };
    private static DeviceFacts Dev(params (string Key, Fact Fact)[] more)
        => new(Guid.NewGuid(), "pc1", ["Workstation"], "Windows 11 Pro", null, null, null, [], null, null, null, null, [], [], More: more.ToDictionary(m => m.Key, m => m.Fact));
    private static RuleDefinition Rule(FilterNode node) => new(Guid.NewGuid(), "Regel", true, new HashSet<Guid>(), new HashSet<Guid>(), new() { Op = "and", Items = [node] });
    private static bool Match(FilterNode node, DeviceFacts d) => Rule(node) is var r && new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [r.Id] = r }).Matches(r, d);

    [Fact]
    public void Every_field_is_complete_and_unknown_never_matches()
    {
        Assert.Equal(AssignmentFilter.Fields.Count, AssignmentFilter.Fields.Select(f => f.Key).Distinct().Count());
        foreach (var f in AssignmentFilter.Fields)
        {
            Assert.NotEmpty(f.Group);
            if (!f.Lazy || f.Key == MoreConditions.Random) continue;
            Assert.NotEmpty(AssignmentFilter.Operators[f.Kind]);
            // Auch verneint nicht, sonst träfe jede Bedingung alle Geräte, von denen Bastion noch nichts weiß.
            foreach (var op in AssignmentFilter.Operators[f.Kind]) foreach (var value in new[] { "1", "false", "" })
                Assert.False(Match(Cond(f.Key, op.Key, value, "1"), Dev()), $"{f.Key} {op.Key}");
        }
    }

    [Fact]
    public void Else_waits_while_data_is_missing()
    {
        var rule = Rule(Cond("ram", "lt", "8"));
        var evaluator = new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [rule.Id] = rule });
        Assert.True(evaluator.Undecided(rule, Dev()));
        Assert.False(evaluator.Undecided(rule, Dev(("ram", Fact.Of(16)))));
        // Nachgesehen und nicht vorhanden ist eine Antwort.
        Assert.False(evaluator.Undecided(rule, Dev(("ram", Fact.None))));
        Assert.False(evaluator.Undecided(rule, Dev(("ram", Fact.Of(4)))));
    }

    [Theory]
    [InlineData("26100.4061", "eq", "26100", true)]
    [InlineData("26100.4061", "ge", "26100.4000", true)]
    [InlineData("26100.4061", "lt", "26100.4061", false)]
    [InlineData("19045.1", "lt", "26100", true)]
    [InlineData("26100.4061", "neq", "26100", false)]
    public void Builds_compare_only_as_far_as_typed(string actual, string cmp, string value, bool hit)
        => Assert.Equal(hit, Match(Cond("osBuild", cmp, value), Dev(("osBuild", Fact.Text(actual)))));

    [Theory]
    [InlineData("192.168.10.5", "192.168.10.0/24", true)]
    [InlineData("192.168.11.5", "192.168.10.0/23", true)]
    [InlineData("192.168.12.5", "192.168.10.0/23", false)]
    [InlineData("192.168.10.40", "192.168.10.20-192.168.10.90", true)]
    [InlineData("192.168.10.40", "192.168.10.20-39", false)]
    [InlineData("192.168.10.40", "192.168.10.*", true)]
    [InlineData("192.168.10.40", "192.168.10.4", false)]
    [InlineData("2001:db8::5", "2001:db8::/32", true)]
    [InlineData("192.168.10.40", "2001:db8::/32", false)]
    public void Addresses_match_networks_and_ranges(string address, string range, bool inside)
    {
        Assert.True(MoreConditions.ValidRange(range));
        Assert.Equal(inside, Match(Cond("ip", "in", range), Dev(("ip", Fact.List([address])))));
        Assert.Equal(!inside, Match(Cond("ip", "notin", range), Dev(("ip", Fact.List([address])))));
    }

    [Fact]
    public void Values_are_checked_before_saving()
    {
        FilterNode Clean(FilterNode n, bool holds = true) => AssignmentFilter.Sanitize(new() { Op = "and", Items = [n] }, null, holds).Items![0];
        Assert.Throws<ArgumentException>(() => Clean(Cond("ip", "in", "192.168.10.0/40")));
        Assert.Throws<ArgumentException>(() => Clean(Cond("openPort", "in", "443, 70000")));
        Assert.Throws<ArgumentException>(() => Clean(Cond("file", "exists", @"C:\Programme\*")));
        Assert.Throws<ArgumentException>(() => Clean(Cond("file", "exists", @"C:\Programme\..\x")));
        Assert.Throws<ArgumentException>(() => Clean(Cond("registry", "exists", @"HKCU\Software\x")));
        Assert.Throws<ArgumentException>(() => Clean(Cond("random", "eq", "120")));
        Assert.Throws<ArgumentException>(() => Clean(Cond("lastUsed", "unused", "Zoom")));
        Assert.Equal(@"C:\Firma\app.exe", Clean(Cond("file", "exists", @"C:\Firma\app.exe")).Value);
        Assert.Equal(MoreConditions.DefaultWait, Clean(Cond("restart", "eq", "true")).Wait);
        Assert.Null(Clean(Cond("restart", "eq", "true", wait: 30), holds: false).Wait);
        Assert.Null(Clean(Cond("ram", "ge", "8", wait: 30)).Wait);
        Assert.Equal("24", Clean(Cond("script", "eq", Guid.NewGuid().ToString())).Version);
    }

    [Fact]
    public void Random_share_is_fixed_and_grows()
    {
        var ids = Enumerable.Range(0, 2000).Select(_ => Guid.NewGuid()).ToList();
        Assert.All(ids, i => Assert.Equal(MoreConditions.Share(i), MoreConditions.Share(i)));
        var (ten, twenty) = (ids.Where(i => MoreConditions.Share(i) < 10).ToHashSet(), ids.Where(i => MoreConditions.Share(i) < 20).ToHashSet());
        Assert.InRange(ten.Count, 130, 270);
        Assert.Subset(twenty, ten);
    }

    [Fact]
    public void Paths_registry_and_last_use()
    {
        var file = Cond("file", "exists", @"C:\Firma\App.exe");
        Assert.True(Match(file, Dev((MoreConditions.KeyOf(file), new Fact(Yes: true)))));
        Assert.False(Match(Cond("file", "notexists", @"c:\firma\app.exe"), Dev((MoreConditions.KeyOf(file), new Fact(Yes: true)))));
        Assert.NotEqual(MoreConditions.KeyOf(Cond("file", "exists", "/etc/App")), MoreConditions.KeyOf(Cond("file", "exists", "/etc/app")));
        var value = Cond("registry", "ge", @"HKLM\SOFTWARE\Firma\\Version", "2.10");
        Assert.True(Match(value, Dev((MoreConditions.KeyOf(value), new Fact(["2.11"], Yes: true)))));
        Assert.False(Match(value, Dev((MoreConditions.KeyOf(value), new Fact(["2.9"], Yes: true)))));
        var used = ("lastUsed", new Fact(Pairs: [KeyValuePair.Create("Zoom Workplace", (double?)120), KeyValuePair.Create("Greenshot", (double?)null)]));
        Assert.True(Match(Cond("lastUsed", "unused", "zoom", "90"), Dev(used)));
        Assert.False(Match(Cond("lastUsed", "used", "zoom", "90"), Dev(used)));
        Assert.False(Match(Cond("lastUsed", "unused", "greenshot", "90"), Dev(used)));
        Assert.False(Match(Cond("lastUsed", "unused", "gibt es nicht", "90"), Dev(used)));
    }

    [Fact]
    public void Results_wait_before_they_count()
    {
        var start = DateTimeOffset.Parse("2026-01-01T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var hold = new ConditionHoldEntity { Value = false, CountedUtc = start };
        Assert.False(ConditionWatch.Next(hold, true, 60, start));
        Assert.False(hold.Value);
        ConditionWatch.Next(hold, true, 60, start.AddMinutes(59));
        Assert.False(hold.Value);
        // Zwischendurch wieder wie vorher: Die Zeit beginnt neu.
        ConditionWatch.Next(hold, false, 60, start.AddMinutes(59.5));
        ConditionWatch.Next(hold, true, 60, start.AddMinutes(60));
        Assert.False(hold.Value);
        ConditionWatch.Next(hold, true, 60, start.AddMinutes(120));
        Assert.True(hold.Value);
        // Am Gerät zählt das bestätigte Ergebnis, nicht das neueste.
        var node = Cond("restart", "eq", "true", wait: 60);
        var device = Dev(("restart", Fact.Of(true))) with { Holds = new Dictionary<string, bool?> { [MoreConditions.HoldOf(node)] = false } };
        Assert.False(Match(node, device));
        Assert.True(Match(Cond("restart", "eq", "true"), device));
    }

    [Fact]
    public void A_loop_is_stopped_for_a_day()
    {
        var at = DateTimeOffset.Parse("2026-01-01T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var hold = new ConditionHoldEntity { Value = false, CountedUtc = at };
        var (value, frozen) = (false, 0);
        // Eine Zuweisung, die den Wartungsmodus setzt und selbst nach ihm fragt, kippt jedes Mal um.
        for (var i = 0; i < 60; i++) { value = !hold.Value!.Value; if (ConditionWatch.Next(hold, value, 0, at = at.AddMinutes(1))) frozen++; }
        Assert.Equal(1, frozen);
        Assert.NotNull(hold.FrozenUtc);
        ConditionWatch.Next(hold, !hold.Value, 0, at.AddDays(2));
        Assert.Null(hold.FrozenUtc);
    }

    [Theory]
    [InlineData(ScriptOutcome.Ok, null, false, true)]
    [InlineData(ScriptOutcome.Warn, null, false, false)]
    [InlineData(ScriptOutcome.Bad, null, true, false)]
    [InlineData(ScriptOutcome.Bad, null, false, null)]
    [InlineData(ScriptOutcome.Ok, "Zeitüberschreitung", false, null)]
    public void A_failed_script_is_unknown(string state, string? problem, bool json, bool? yes)
        => Assert.Equal(yes, ConditionWatch.Result(problem, new(state, "", "", json ? System.Text.Json.JsonSerializer.SerializeToElement(new { a = 1 }) : null)));

    [Theory]
    [InlineData("Windows 11 Pro", "Pro")]
    [InlineData("Microsoft Windows 10 Enterprise LTSC", "Enterprise LTSC")]
    [InlineData("Windows Server 2022 Standard", "Standard")]
    [InlineData("Windows 11", "")]
    public void Edition_comes_from_the_name(string os, string edition) => Assert.Equal(edition, ConditionLoader.Edition(os));
}
