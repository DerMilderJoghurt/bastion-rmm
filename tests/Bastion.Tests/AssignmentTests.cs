using Bastion.Server.Assignments;
using Bastion.Server.Data;

namespace Bastion.Tests;

/// <summary>Zuweisungs-Regeln (ab 0.28.0): Filterbaum, Vergleiche, Kundenbereich und „Mitglied von Regel“.</summary>
public class AssignmentTests
{
    private static readonly Guid CustA = Guid.NewGuid(), CustB = Guid.NewGuid(), SiteA1 = Guid.NewGuid(), SiteA2 = Guid.NewGuid();

    private static DeviceFacts Dev(string name, string cls = "Workstation", Guid? cust = null, Guid? site = null, string[]? tags = null,
        (string, string?)[]? software = null, string? manufacturer = null, string? model = null)
        => new(Guid.NewGuid(), name, cls.Split('+'), "Windows 11 Pro", manufacturer, model, "WORKGROUP", tags ?? [], cust, cust is null ? null : "Kunde",
            site, site is null ? null : "Standort", software ?? [], ["Spooler", "Druckwarteschlange"]);

    private static FilterNode Cond(string field, string cmp, string value = "", string? version = null) => new() { Field = field, Cmp = cmp, Value = value, Version = version };
    private static FilterNode Group(string op, params FilterNode[] items) => new() { Op = op, Items = [.. items] };

    private static RuleDefinition Rule(FilterNode filter, bool all = true, Guid[]? customers = null, Guid[]? sites = null, Guid? id = null)
        => new(id ?? Guid.NewGuid(), "Regel", all, (customers ?? []).ToHashSet(), (sites ?? []).ToHashSet(), filter);

    private static bool Match(RuleDefinition r, DeviceFacts d, params RuleDefinition[] others)
        => new AssignmentEvaluator(others.Append(r).ToDictionary(x => x.Id)).Matches(r, d);

    [Fact]
    public void Empty_rule_matches_every_device_and_empty_groups_are_neutral()
    {
        Assert.True(Match(Rule(Group("and")), Dev("pc1")));
        Assert.True(Match(Rule(Group("or", Group("and"), Group("or"))), Dev("pc1")));
        Assert.True(Match(Rule(Group("and", Group("or"), Cond("name", "starts", "pc"))), Dev("pc1")));
        Assert.False(Match(Rule(Group("and", Group("or"), Cond("name", "starts", "srv"))), Dev("pc1")));
    }

    [Fact]
    public void Nested_and_or_groups()
    {
        // Server ODER (Workstation UND Tag Backup)
        var r = Rule(Group("or", Cond("class", "eq", "Server"), Group("and", Cond("class", "eq", "Workstation"), Cond("tags", "contains", "backup"))));
        Assert.True(Match(r, Dev("srv", "Server")));
        Assert.True(Match(r, Dev("pc", tags: ["Backup"])));
        Assert.False(Match(r, Dev("pc", tags: ["Test"])));
    }

    [Theory]
    [InlineData("eq", "PC-01", true)]
    [InlineData("neq", "pc-01", false)]
    [InlineData("in", "srv, pc-01", true)]
    [InlineData("notin", "srv;pc-02", true)]
    [InlineData("contains", "c-0", true)]
    [InlineData("notcontains", "c-0", false)]
    [InlineData("starts", "PC", true)]
    [InlineData("notstarts", "PC", false)]
    [InlineData("ends", "01", true)]
    [InlineData("notends", "02", true)]
    [InlineData("empty", "", false)]
    [InlineData("notempty", "", true)]
    public void Text_operators_ignore_case(string cmp, string value, bool expected)
        => Assert.Equal(expected, Match(Rule(Group("and", Cond("name", cmp, value))), Dev("pc-01")));

    [Fact]
    public void List_fields_match_any_entry_and_negations_mean_none()
    {
        var d = Dev("pc", software: [("Mozilla Firefox", "128.0.1"), ("7-Zip", "24.08")]);
        Assert.True(Match(Rule(Group("and", Cond("software", "contains", "firefox"))), d));
        Assert.False(Match(Rule(Group("and", Cond("software", "notcontains", "zip"))), d));
        Assert.True(Match(Rule(Group("and", Cond("service", "eq", "spooler"))), d));
        Assert.True(Match(Rule(Group("and", Cond("software", "notempty"))), d));
    }

    [Theory]
    [InlineData("ge", "128", true)]
    [InlineData("gt", "128.0.1", false)]
    [InlineData("lt", "129", true)]
    [InlineData("eq", "128.0.1.0", true)]
    [InlineData("le", "9", false)]
    [InlineData("any", "", true)]
    public void Software_with_version(string cmp, string version, bool expected)
    {
        var d = Dev("pc", software: [("Mozilla Firefox (x64 de)", "128.0.1")]);
        Assert.Equal(expected, Match(Rule(Group("and", Cond("softwareVersion", cmp, "firefox", version))), d));
    }

    [Fact]
    public void Versions_compare_numerically()
    {
        Assert.True(AssignmentEvaluator.CompareVersions("10.0.2", "9.12") > 0);
        Assert.Equal(0, AssignmentEvaluator.CompareVersions("v1.2", "1.2.0"));
        Assert.True(AssignmentEvaluator.CompareVersions("1.2-beta", "1.2-rc") < 0);
    }

    [Fact]
    public void Customer_and_site_scope()
    {
        var a1 = Dev("a1", cust: CustA, site: SiteA1);
        var a2 = Dev("a2", cust: CustA, site: SiteA2);
        var b = Dev("b", cust: CustB, site: Guid.NewGuid());
        var none = Dev("frei");
        var onlyA = Rule(Group("and"), all: false, customers: [CustA]);
        Assert.True(Match(onlyA, a1));
        Assert.True(Match(onlyA, a2));
        Assert.False(Match(onlyA, b));
        Assert.False(Match(onlyA, none));
        var siteA1 = Rule(Group("and"), all: false, customers: [CustA], sites: [SiteA1]);
        Assert.True(Match(siteA1, a1));
        Assert.False(Match(siteA1, a2));
        Assert.True(Match(Rule(Group("and")), none));
    }

    [Fact]
    public void Rule_membership_and_cycles()
    {
        var servers = Rule(Group("and", Cond("class", "eq", "Server")));
        var notServers = Rule(Group("and", Cond("rule", "neq", servers.Id.ToString())));
        Assert.True(Match(notServers, Dev("pc"), servers));
        Assert.False(Match(notServers, Dev("srv", "Server"), servers));

        // A verweist auf B, B auf A: Ring zählt als „nicht Mitglied“, statt endlos zu laufen.
        var idA = Guid.NewGuid();
        var idB = Guid.NewGuid();
        var a = Rule(Group("and", Cond("rule", "eq", idB.ToString())), id: idA);
        var b = Rule(Group("and", Cond("rule", "eq", idA.ToString())), id: idB);
        Assert.False(Match(a, Dev("pc"), b));
    }

    [Fact]
    public void Virtual_machines_are_detected_from_manufacturer_and_model()
    {
        Assert.True(Bastion.Server.Virtual.MachineKind.Of(null, "Microsoft Corporation", "Virtual Machine").IsVirtual);
        Assert.True(Bastion.Server.Virtual.MachineKind.Of(null, "QEMU", "Standard PC (Q35 + ICH9, 2009)").IsVirtual);
        Assert.True(Bastion.Server.Virtual.MachineKind.Of(null, "VMware, Inc.", "VMware20,1").IsVirtual);
        Assert.False(Bastion.Server.Virtual.MachineKind.Of(null, "Dell Inc.", "OptiPlex 7090").IsVirtual);
        var r = Rule(Group("and", Cond("vm", "eq", "false")));
        Assert.True(Match(r, Dev("pc", manufacturer: "Dell Inc.", model: "OptiPlex")));
        Assert.False(Match(r, Dev("vm", manufacturer: "QEMU", model: "pc")));
        // Ein Container zählt als virtuell, auch wenn er die Hardware des Hosts meldet (ab 0.80.0).
        var lxc = Dev("ct", manufacturer: "Dell Inc.", model: "PowerEdge") with { Virtualization = Bastion.Shared.Contracts.VirtualKinds.Lxc };
        Assert.False(Match(r, lxc));
        var container = Rule(Group("and", Cond("container", "eq", "true")));
        Assert.True(Match(container, lxc));
        Assert.False(Match(container, Dev("vm", manufacturer: "QEMU", model: "pc")));
    }

    [Fact]
    public void Sanitize_rejects_unknown_fields_and_deep_trees()
    {
        Assert.Throws<ArgumentException>(() => AssignmentFilter.Sanitize(Group("and", Cond("passwort", "eq", "x"))));
        Assert.Throws<ArgumentException>(() => AssignmentFilter.Sanitize(Group("and", Cond("tags", "starts", "x"))));
        var deep = Group("and");
        var cur = deep;
        for (var i = 0; i < AssignmentFilter.MaxDepth + 1; i++) { var g = Group("and"); cur.Items!.Add(g); cur = g; }
        Assert.Throws<ArgumentException>(() => AssignmentFilter.Sanitize(deep));
        // Wurzel ohne Items wird zur Gruppe, Werte werden getrimmt, „ist leer“ verliert den Wert.
        var clean = AssignmentFilter.Sanitize(new FilterNode { Op = "xor", Items = [Cond("name", "eq", "  pc "), Cond("name", "empty", "egal")] });
        Assert.Equal("and", clean.Op);
        Assert.Equal("pc", clean.Items![0].Value);
        Assert.Null(clean.Items[1].Value);
        Assert.Equal(clean.Op, AssignmentFilter.Parse(AssignmentFilter.Serialize(clean)).Op);
    }

    [Fact]
    public void Roles_from_inventory_match_name_or_display_name()
    {
        var roles = AssignmentLoader.ParseRoles("""[{"name":"Hyper-V","displayName":"Hyper-V","type":"role"},{"name":"AD-Domain-Services","displayName":"Active Directory-Domänendienste","type":"role"}]""");
        var d = Dev("srv", "Server") with { Roles = roles };
        Assert.True(Match(Rule(Group("and", Cond("role", "eq", "ad-domain-services"))), d));
        Assert.True(Match(Rule(Group("and", Cond("role", "contains", "Domänendienste"))), d));
        Assert.False(Match(Rule(Group("and", Cond("role", "neq", "Hyper-V"))), d));
        Assert.True(Match(Rule(Group("and", Cond("role", "empty"))), Dev("pc")));
    }

    /// <summary>Linux-Geräte haben zwei Klassen, ein Mac nur eine (ab 0.59.0).</summary>
    [Fact]
    public void Linux_laesst_sich_mit_Server_und_Workstation_verbinden()
    {
        DeviceFacts srv = Dev("lx-srv", "Linux+Server"), pc = Dev("lx-pc", "Linux+Workstation"), win = Dev("win-srv", "Server"), mac = Dev("mac", "Mac");
        string Hits(string op, params string[] classes)
        {
            var rule = Rule(Group(op, [.. classes.Select(c => Cond("class", "eq", c))]));
            return string.Join(',', new[] { srv, pc, win, mac }.Where(d => Match(rule, d)).Select(d => d.Name));
        }
        Assert.Equal("lx-srv", Hits("and", "Linux", "Server"));
        Assert.Equal("lx-pc", Hits("and", "Linux", "Workstation"));
        Assert.Equal("lx-srv,lx-pc", Hits("and", "Linux"));
        Assert.Equal("lx-srv,win-srv", Hits("and", "Server"));
        Assert.Equal("mac", Hits("and", "Mac"));
        Assert.Equal("", Hits("and", "Mac", "Workstation"));
    }

    [Fact]
    public void References_find_members_and_names_but_not_the_rule_itself()
    {
        static AssignmentRuleEntity Entity(string name, params FilterNode[] items) => new() { Id = Guid.NewGuid(), Name = name, FilterJson = AssignmentFilter.Serialize(Group("and", items)) };
        var target = Entity("Ohne Überwachung", Cond("ruleName", "contains", "Überwachung"));
        AssignmentRuleEntity[] rules =
        [
            target,
            Entity("A", Group("or", Cond("rule", "neq", target.Id.ToString()), Cond("rule", "eq", Guid.NewGuid().ToString()))),
            Entity("B", Cond("ruleName", "notcontains", "überwachung")),
            Entity("C", Cond("ruleName", "notin", "Andere, Ohne Überwachung"), Cond("ruleName", "empty")),
            Entity("D", Cond("ruleName", "empty")),
            Entity("E", Cond("ruleName", "eq", "Ohne"), Cond("name", "eq", "Ohne Überwachung")),
        ];
        var uses = AssignmentUsage.References(rules).Where(u => u.Target == target.Id).ToList();
        Assert.Equal(["A", "B", "C", "D"], uses.Select(u => u.Name));
        Assert.Equal(["D"], uses.Where(u => u.Loose).Select(u => u.Name));
        Assert.Equal("ist nicht Mitglied von", uses[0].Note);
        Assert.Equal("Name der Zuweisung enthält nicht „überwachung“", uses[1].Note);
        Assert.Equal($"/assignments/{rules[1].Id}", uses[0].Href);

        // Andere Richtung, auch aus einer verschachtelten Gruppe.
        var used = Assert.Single(AssignmentUsage.UsedBy(rules, rules[1].Id));
        Assert.Equal((target.Name, $"/assignments/{target.Id}", "ist nicht Mitglied von"), (used.Name, used.Href, used.Note));
        Assert.Empty(AssignmentUsage.UsedBy(rules, target.Id));
        Assert.All(AssignmentUsage.UsedBy(rules, rules[4].Id), u => Assert.True(u.Loose));
    }

    [Fact]
    public void Verwendungen_stehen_nach_Art_getrennt_und_jede_nur_einmal()
    {
        var id = Guid.NewGuid();
        AssignmentUse[] uses =
        [
            new(id, "B", "ist Mitglied von", "/assignments/b", "all"),
            new(id, "Irgendeine", "", "/assignments/c", "all", Loose: true),
            new(id, "Check-Pakete", "Regel 1: Server, Netz", "/check-packages", Group: "Check-Pakete", Places: [new("Server", "/check-packages/1", "Regel 1"), new("Netz", "/check-packages/2", "Regel 1")]),
            new(id, "Check-Pakete", "Sonst: Server", "/check-packages", Group: "Check-Pakete", Places: [new("Server", "/check-packages/1", "Sonst")]),
        ];
        var groups = AssignmentUsage.Grouped(uses);
        Assert.Equal(["Check-Pakete", AssignmentUse.Assignments], groups.Select(g => g.Label));
        Assert.Equal([("Server", "Regel 1, Sonst"), ("Netz", "Regel 1")], groups[0].Places.Select(p => (p.Name, p.Note)));
        Assert.Equal(("B", "/assignments/b", "all"), (groups[1].Places[0].Name, groups[1].Places[0].Href, groups[1].Places[0].Type));
        Assert.Empty(AssignmentUsage.Grouped([]));
    }
}
