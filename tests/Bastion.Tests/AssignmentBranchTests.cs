using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;

namespace Bastion.Tests;

/// <summary>Zuweisungen ab 0.70.2: mehrere Regeln, „Sonst“, Ausnahmen, Zeitfenster, Testphase und vererbte Tags.</summary>
public class AssignmentBranchTests
{
    private static readonly Guid Customer = Guid.NewGuid(), Site = Guid.NewGuid();
    private static FilterNode Cond(string field, string cmp, string value = "", string? join = null) => new() { Field = field, Cmp = cmp, Value = value, Join = join };
    private static FilterNode Name(string start) => new() { Op = "and", Items = [Cond("name", "starts", start)] };
    private static DeviceFacts Dev(string name, string[]? tags = null, bool inventoried = true, params string[] software)
        => new(Guid.NewGuid(), name, ["Workstation"], "Windows 11 Pro", null, null, null, tags ?? [], Customer, "Kunde", Site, "Standort", [.. software.Select(s => (s, (string?)null))], [], Inventoried: inventoried);

    private static AssignmentRuleEntity Entity(string name, AssignmentBranches branches, int priority = 100, params AssignmentException[] except)
    {
        var rule = new AssignmentRuleEntity { Id = Guid.NewGuid(), Name = name, Priority = priority, Active = true, AllCustomers = true, ExceptionsJson = AssignmentException.Serialize(except) };
        branches.Store(rule);
        return rule;
    }
    private static AssignmentBranch Branch(FilterNode filter, bool off = false, DateOnly? until = null) => new(Guid.NewGuid(), null, filter, off, until);
    private static AssignmentEvaluator Evaluator(IEnumerable<AssignmentRuleEntity> rules, IReadOnlyList<AssignmentException>? globals = null, DateTime? now = null)
        => new(rules.ToDictionary(r => r.Id, RuleDefinition.From), null, now, globals);
    private static List<Guid> Hits(AssignmentRuleEntity rule, DeviceFacts d, AssignmentEvaluator? evaluator = null)
        => AssignmentTargets.Of(rule).Where(t => (evaluator ?? Evaluator([rule])).Matches(t, d)).Select(t => t.Id).ToList();

    [Fact]
    public void Und_bindet_staerker_als_Oder()
    {
        // A und B oder C
        var filter = new FilterNode { Op = FilterNode.Mix, Items = [Cond("name", "starts", "a"), Cond("name", "ends", "b", "and"), Cond("name", "contains", "c", "or")] };
        var rule = Entity("Mix", new([Branch(filter)]));
        Assert.Single(Hits(rule, Dev("a-b")));
        Assert.Single(Hits(rule, Dev("xcx")));
        Assert.Empty(Hits(rule, Dev("a-x")));
        Assert.Empty(Hits(rule, Dev("x-b")));
    }

    [Fact]
    public void Alle_passenden_Regeln_gelten_und_Sonst_nur_ohne_Treffer()
    {
        var (first, second, other) = (Branch(Name("pc")), Branch(Name("pc-0")), Guid.NewGuid());
        var rule = Entity("Drei", new([first, second], other));
        Assert.Equal([first.Id, second.Id], Hits(rule, Dev("pc-01")));
        Assert.Equal([first.Id], Hits(rule, Dev("pc-9")));
        Assert.Equal([other], Hits(rule, Dev("nb")));
        // „Sonst“ macht ein Gerät nicht zum Mitglied.
        var evaluator = Evaluator([rule]);
        Assert.True(evaluator.IsMember(rule.Id, Dev("pc-9")));
        Assert.False(evaluator.IsMember(rule.Id, Dev("nb")));
    }

    [Fact]
    public void Bei_Widerspruch_gewinnt_die_obere_Regel_dann_die_Prioritaet()
    {
        var (first, second) = (Branch(Name("pc")), Branch(Name("pc-0")));
        var low = Entity("Niedrig", new([first, second]), 100);
        var high = Entity("Hoch", new([Branch(Name("pc-02"))]), 200);
        var target = AssignmentTargets.Of(high).Single().Id;
        DeviceFacts a = Dev("pc-01"), b = Dev("pc-02");
        AssignmentRuleEntity[] rules = [low, high];
        var picked = AssignmentPick.Pick([a, b], rules, [(second.Id, 2), (first.Id, 1), (target, 3)], _ => false, Evaluator(rules));
        Assert.Equal(first.Id, picked[a.Id]);
        Assert.Equal(target, picked[b.Id]);
    }

    [Fact]
    public void Sonst_wartet_auf_die_Inventarisierung()
    {
        var office = Branch(new() { Op = "and", Items = [Cond("software", "contains", "Office")] });
        var rule = Entity("Office", new([office], Guid.NewGuid()));
        Assert.Empty(Hits(rule, Dev("neu", inventoried: false)));
        Assert.True(Evaluator([rule]).Undecided(RuleDefinition.From(rule), Dev("neu", inventoried: false)));
        Assert.Equal([office.Id], Hits(rule, Dev("pc", null, true, "Office 2024")));
        Assert.NotEqual([office.Id], Hits(rule, Dev("pc")));
    }

    [Fact]
    public void Ausgeschaltete_und_abgelaufene_Regeln_zaehlen_nicht()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var rule = Entity("Aus", new([Branch(Name("a"), off: true), Branch(Name("b"), until: today.AddDays(-1)), Branch(Name("c"), until: today)]));
        Assert.Empty(Hits(rule, Dev("a")));
        Assert.Empty(Hits(rule, Dev("b")));
        Assert.Single(Hits(rule, Dev("c")));
        Assert.False(Evaluator([rule]).IsMember(rule.Id, Dev("b")));
        // Sind alle aus, trifft die Zuweisung niemanden statt alle.
        Assert.False(Evaluator([Entity("Ganz aus", new([Branch(Name("a"), off: true)]))]).Matches(RuleDefinition.From(Entity("x", new([Branch(FilterNode.EmptyGroup(), off: true)]))), Dev("a")));
    }

    [Fact]
    public void Ausnahmen_gehen_allem_vor()
    {
        var d = Dev("pc", ["Labor"]);
        AssignmentException[] kinds = [new(d.Id), new(Customer, Kind: "customer"), new(Site, Kind: "site"), new(Kind: "tag", Tag: "labor")];
        foreach (var e in kinds)
        {
            var rule = Entity("Alle", new([Branch(FilterNode.EmptyGroup())], Guid.NewGuid()), 100, e);
            Assert.Empty(Hits(rule, d));
            Assert.Equal(e.Key, Evaluator([rule]).Exempt(RuleDefinition.From(rule), d)!.Key);
        }
        var open = Entity("Alle", new([Branch(FilterNode.EmptyGroup())]));
        Assert.Single(Hits(open, d));
        Assert.Empty(Hits(open, d, Evaluator([open], [new(Kind: "tag", Tag: "Labor")])));
        open.SkipGlobals = true;
        Assert.Single(Hits(open, d, Evaluator([open], [new(Kind: "tag", Tag: "Labor")])));
    }

    [Fact]
    public void Ausnahme_durch_eine_andere_Zuweisung()
    {
        var labs = Entity("Labore", new([Branch(Name("lab"))]));
        var all = Entity("Alle", new([Branch(FilterNode.EmptyGroup())]), 100, new AssignmentException(labs.Id, Kind: "rule"));
        Assert.Empty(Hits(all, Dev("lab-1"), Evaluator([labs, all])));
        Assert.Single(Hits(all, Dev("pc-1"), Evaluator([labs, all])));
        labs.Active = false;
        Assert.Single(Hits(all, Dev("lab-1"), Evaluator([labs, all])));
        // Als globale Ausnahme nimmt sie sich ihre eigenen Geräte nicht weg.
        labs.Active = true;
        Assert.Single(Hits(labs, Dev("lab-1"), Evaluator([labs, all], [new(labs.Id, Kind: "rule")])));
    }

    /// <summary>Ein Check-Paket prüft seine Ausnahmen wie CheckService.PlaceAsync mit einer Regel ohne Bedingungen.</summary>
    private static RuleDefinition Package(bool skip = false, params AssignmentException[] own)
        => new(Guid.NewGuid(), "", AllCustomers: true, new HashSet<Guid>(), new HashSet<Guid>(), AssignmentBranches.Nothing, own, SkipGlobals: skip, Package: true);

    [Theory]
    [InlineData(null, null, true, true)]
    [InlineData(true, true, true, true)]
    [InlineData(null, false, true, false)]
    [InlineData(false, null, false, true)]
    [InlineData(false, false, false, false)]
    public void Globale_Ausnahme_gilt_nur_wofuer_ihr_Schalter_an_ist(bool? forRules, bool? forPackages, bool rules, bool packages)
    {
        var d = Dev("pc", ["Labor"]);
        var all = Entity("Alle", new([Branch(FilterNode.EmptyGroup())]));
        var labs = Entity("Labore", new([Branch(Name("pc"))]));
        AssignmentException[] kinds = [new(d.Id), new(Customer, Kind: "customer"), new(Site, Kind: "site"), new(Kind: "tag", Tag: "labor"), new(labs.Id, Kind: "rule")];
        foreach (var kind in kinds)
        {
            var evaluator = Evaluator([all, labs], [kind with { ForRules = forRules, ForPackages = forPackages, Global = true }]);
            Assert.Equal(rules, Hits(all, d, evaluator).Count == 0);
            Assert.Equal(packages, evaluator.Exempt(Package(), d) is not null);
            // Das Paket oder die Zuweisung selbst kann die globalen weiter abschalten.
            Assert.Null(evaluator.Exempt(Package(skip: true), d));
        }
    }

    [Fact]
    public void Schalter_fuer_Zuweisungen_aendert_nichts_an_Check_Paketen()
    {
        // Das Gerät gehört zu „Labore“ und ist zugleich bei den Zuweisungen ausgenommen. „Labore“ nimmt es trotzdem weiter aus den Paketen.
        var d = Dev("lab-1", ["Labor"]);
        var labs = Entity("Labore", new([Branch(Name("lab"))]));
        foreach (bool? forRules in new bool?[] { null, false })
        {
            var evaluator = Evaluator([labs], [new(labs.Id, Kind: "rule", ForRules: forRules), new(Kind: "tag", Tag: "Labor", ForPackages: false)]);
            Assert.NotNull(evaluator.Exempt(Package(), d));
        }
        // Mit beiden Schaltern aus ist sie eine Zuweisung wie jede andere.
        Assert.Empty(Hits(labs, d, Evaluator([labs], [new(labs.Id, Kind: "rule", ForRules: false, ForPackages: false), new(Kind: "tag", Tag: "Labor")])));
    }

    [Fact]
    public void Eigene_Ausnahmen_kennen_die_Schalter_nicht()
    {
        var d = Dev("pc");
        var rule = Entity("Alle", new([Branch(FilterNode.EmptyGroup())]), 100, new AssignmentException(d.Id, ForRules: false));
        Assert.Empty(Hits(rule, d));
        Assert.NotNull(Evaluator([]).Exempt(Package(own: new AssignmentException(d.Id, ForPackages: false)), d));
    }

    [Fact]
    public void Schalter_bleiben_beim_Speichern_und_fehlen_bei_alten_Ausnahmen()
    {
        var id = Guid.NewGuid();
        var old = Assert.Single(AssignmentException.Parse($$"""[{"id":"{{id}}","kind":"customer","note":"Alt"}]"""));
        Assert.True(old is { InRules: true, InPackages: true });
        Assert.DoesNotContain("for", AssignmentException.Serialize([old])!);
        var kept = Assert.Single(AssignmentException.Parse(AssignmentException.Serialize([old with { ForPackages = false }])));
        Assert.True(kept is { InRules: true, InPackages: false });
        Assert.Equal("gilt für alle Zuweisungen", GlobalExceptions.Reach(kept));
    }

    [Fact]
    public void Testphase_gilt_nur_auf_den_Testgeraeten()
    {
        var pilot = Dev("pc-1");
        var rule = Entity("Alt", new([Branch(Name("pc"))]));
        var next = Entity("Neu", new([Branch(FilterNode.EmptyGroup())]));
        next.PilotOf = rule.Id;
        rule.PilotDevices = [pilot.Id]; next.PilotDevices = [pilot.Id];
        var evaluator = Evaluator([rule, next]);
        Assert.Empty(Hits(rule, pilot, evaluator));
        Assert.Single(Hits(next, pilot, evaluator));
        Assert.Single(Hits(rule, Dev("pc-2"), evaluator));
        Assert.Empty(Hits(next, Dev("pc-2"), evaluator));
    }

    [Fact]
    public void Vererbte_Tags_zaehlen_in_anderen_Zuweisungen()
    {
        var giver = Entity("Gibt", new([Branch(Name("pc"))]));
        giver.Tags = ["Büro", "Still"]; giver.InheritedTags = ["Büro"];
        FilterNode Tag(string t) => new() { Op = "and", Items = [Cond("tags", "contains", t)] };
        var user = Entity("Nutzt", new([Branch(Tag("büro"))]));
        var silent = Entity("Nutzt nicht", new([Branch(Tag("still"))]));
        var evaluator = Evaluator([giver, user, silent]);
        Assert.Single(Hits(user, Dev("pc-1"), evaluator));
        Assert.Empty(Hits(user, Dev("nb-1"), evaluator));
        Assert.Empty(Hits(silent, Dev("pc-1"), evaluator));
        Assert.Equal(["Gibt"], evaluator.GivingTo(Dev("pc-1")).Select(r => r.Name));
        // Zwei, die sich gegenseitig brauchen, laufen nicht endlos.
        var a = Entity("A", new([Branch(Tag("b"))])); a.Tags = a.InheritedTags = ["a"];
        var b = Entity("B", new([Branch(Tag("a"))])); b.Tags = b.InheritedTags = ["b"];
        Assert.Empty(Hits(a, Dev("pc"), Evaluator([a, b])));
        Assert.Single(Hits(a, Dev("pc", ["b"]), Evaluator([a, b])));
    }

    [Fact]
    public void Feld_mit_Nur_bei_zaehlt_nur_dort()
    {
        var field = Guid.NewGuid();
        DeviceFacts With(string name, params string[] tags) => Dev(name, tags) with { Custom = new Dictionary<Guid, string> { [field] = "Ja" } };
        var rule = Entity("Feld", new([Branch(new() { Op = "and", Items = [new() { Field = "custom", Key = field.ToString(), Cmp = "eq", Value = "Ja" }] })]));
        var limits = new Dictionary<Guid, FieldLimit> { [field] = new([new(Kind: "tag", Tag: "Labor")], true, false) };
        var evaluator = new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [rule.Id] = RuleDefinition.From(rule) }, new Dictionary<Guid, string> { [field] = "text" }, limits: limits);
        Assert.Single(Hits(rule, With("pc", "labor"), evaluator));
        Assert.Empty(Hits(rule, With("pc"), evaluator));
    }

    [Theory]
    [InlineData("12345|22:00|06:00", "2026-12-24 23:00", true)]    // Donnerstag
    [InlineData("12345|22:00|06:00", "2026-12-26 05:59", true)]    // gehört noch zum Freitag
    [InlineData("12345|22:00|06:00", "2026-12-27 01:00", false)]   // gehört zum Samstag
    [InlineData("12345|22:00|06:00", "2026-12-24 21:59", false)]
    [InlineData("67|08:00|08:00", "2026-12-26 03:00", true)]
    [InlineData("4|08:00|17:00", "2026-12-24 17:00", false)]
    public void Zeitfenster(string window, string now, bool inside)
    {
        var time = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(inside, TimeWindow.Parse(window)!.Contains(time));
        var rule = Entity("Zeit", new([Branch(new() { Op = "and", Items = [Cond("time", "eq", window)] })]));
        Assert.Equal(inside, Evaluator([rule], now: time).IsMember(rule.Id, Dev("pc")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("|08:00|09:00")]
    [InlineData("1|8|9")]
    public void Zeitfenster_kaputt(string text) => Assert.Null(TimeWindow.Parse(text));

    [Fact]
    public void Alte_Zuweisungen_bleiben_wie_sie_waren()
    {
        var rule = new AssignmentRuleEntity { Id = Guid.NewGuid(), Name = "Alt", Active = true, AllCustomers = true, FilterJson = AssignmentFilter.Serialize(Name("pc")) };
        var target = AssignmentTargets.Of(rule).Single();
        Assert.Equal(rule.Id, target.Id);
        Assert.Equal("Alt", target.Name);
        AssignmentBranches.Of(rule).Store(rule);
        Assert.Null(rule.RulesJson);
    }

    [Fact]
    public void Stand_uebersteht_Speichern_und_Lesen()
    {
        var state = new AssignmentState("Test", 5, "all", true, true, [], [], [new(Guid.NewGuid(), "Eins", Name("pc"), Actions: new() { ["remote"] = new("{}") })],
            new(Guid.NewGuid()), [new(Kind: "tag", Tag: "Labor", Note: "wegen Test")], ["Büro", "Still"], true, ["Büro", "Fremd"]);
        var back = AssignmentState.Parse(state.ToJson())!;
        Assert.Equal(state.ToJson(), back.ToJson());
        var rule = AssignmentStore.Apply(new() { Id = Guid.NewGuid() }, back);
        Assert.Equal(["Büro", "Fremd"], rule.InheritedTags);
        Assert.Equal("wegen Test", AssignmentException.Parse(rule.ExceptionsJson).Single().Note);
        Assert.Equal(2, AssignmentTargets.Of(rule).Count());
        Assert.Null(AssignmentState.Parse("kaputt"));
    }

    [Fact]
    public void Datei_wird_geprueft()
    {
        Assert.NotNull(AssignmentTransfer.Parse("{}").Problem);
        Assert.NotNull(AssignmentTransfer.Parse("kaputt").Problem);
        Assert.Contains("neueren", AssignmentTransfer.Parse("""{"format":"bastion-assignments","version":9,"items":[{"name":"x","rules":[{}]}]}""").Problem);
        Assert.Null(AssignmentTransfer.Parse("""{"format":"bastion-assignments","version":1,"items":[{"name":"x","priority":1,"rules":[{"off":false}]}]}""").Problem);
    }
}
