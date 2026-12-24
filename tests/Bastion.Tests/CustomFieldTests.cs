using Bastion.Server.Customers;
using Bastion.Agent.Platform;
using Bastion.Server.Assignments;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;

namespace Bastion.Tests;

/// <summary>Eigene Felder und die neuen Filterfelder der Zuweisungen (ab 0.29.0).</summary>
public class CustomFieldTests
{
    private static DeviceFacts Dev(string name = "pc-01", bool? laptop = null, string? ou = null, IReadOnlyDictionary<Guid, string>? custom = null)
        => new(Guid.NewGuid(), name, ["Workstation"], "Windows 11 Pro", null, null, "firma.local", [], null, null, null, null, [], [],
            IsLaptop: laptop, AdOu: ou, Custom: custom);

    private static FilterNode Cond(string field, string cmp, string value = "", string? key = null) => new() { Field = field, Cmp = cmp, Value = value, Key = key };
    private static FilterNode Group(params FilterNode[] items) => new() { Op = "and", Items = [.. items] };
    private static RuleDefinition Rule(string name, FilterNode filter) => new(Guid.NewGuid(), name, true, new HashSet<Guid>(), new HashSet<Guid>(), filter);

    [Fact]
    public void Laptop_and_ou_fields()
    {
        var laptop = Rule("L", Group(Cond("laptop", "eq", "true")));
        var ev = new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [laptop.Id] = laptop });
        Assert.True(ev.Matches(laptop, Dev(laptop: true)));
        Assert.False(ev.Matches(laptop, Dev(laptop: false)));
        Assert.False(ev.Matches(laptop, Dev(laptop: null)));

        var ou = Rule("O", Group(Cond("ou", "contains", "ou=clients")));
        ev = new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [ou.Id] = ou });
        Assert.True(ev.Matches(ou, Dev(ou: "OU=Clients,DC=firma,DC=local")));
        Assert.False(ev.Matches(ou, Dev(ou: "OU=Server,DC=firma,DC=local")));
    }

    [Fact]
    public void Rule_name_matches_membership_in_other_rules()
    {
        var servers = Rule("Alle Server", Group(Cond("name", "starts", "srv")));
        var byName = Rule("Per Name", Group(Cond("ruleName", "contains", "server")));
        var notIn = Rule("Nicht drin", Group(Cond("ruleName", "notcontains", "server")));
        var rules = new[] { servers, byName, notIn }.ToDictionary(r => r.Id);
        var ev = new AssignmentEvaluator(rules);
        Assert.True(ev.Matches(byName, Dev("srv-01")));
        Assert.False(ev.Matches(byName, Dev("pc-01")));
        Assert.True(ev.Matches(notIn, Dev("pc-01")));
        Assert.False(ev.Matches(notIn, Dev("srv-01")));
    }

    [Fact]
    public void Custom_fields_compare_by_type()
    {
        Guid text = Guid.NewGuid(), num = Guid.NewGuid(), flag = Guid.NewGuid(), date = Guid.NewGuid(), list = Guid.NewGuid();
        var types = new Dictionary<Guid, string> { [text] = "text", [num] = "number", [flag] = "bool", [date] = "date", [list] = "list" };
        var values = new Dictionary<Guid, string> { [text] = "Backup-NAS", [num] = "12.5", [flag] = "true", [date] = "2026-12-01", [list] = "Gold" };
        bool M(FilterNode c, IReadOnlyDictionary<Guid, string>? v = null)
        {
            var r = Rule("R", Group(c));
            return new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [r.Id] = r }, types).Matches(r, Dev(custom: v ?? values));
        }
        Assert.True(M(Cond("custom", "contains", "nas", text.ToString())));
        Assert.True(M(Cond("custom", "gt", "10", num.ToString())));
        Assert.False(M(Cond("custom", "lt", "10,5", num.ToString())));
        Assert.True(M(Cond("custom", "eq", "true", flag.ToString())));
        Assert.True(M(Cond("custom", "eq", "false", flag.ToString()), new Dictionary<Guid, string>()));   // nicht gesetzt = Nein
        Assert.True(M(Cond("custom", "lt", "2027-01-01", date.ToString())));
        Assert.False(M(Cond("custom", "gt", "2027-01-01", date.ToString())));
        Assert.True(M(Cond("custom", "in", "Silber, Gold", list.ToString())));
        Assert.True(M(Cond("custom", "empty", "", text.ToString()), new Dictionary<Guid, string>()));
        Assert.False(M(Cond("custom", "eq", "x", Guid.NewGuid().ToString())));                            // unbekanntes Feld trifft nie
        var pw = Guid.NewGuid();
        types[pw] = "password";
        Assert.False(M(Cond("custom", "notempty", "", pw.ToString()), new Dictionary<Guid, string> { [pw] = "verschlüsselt" }));
    }

    [Fact]
    public void Sanitize_keeps_custom_key_and_uses_operators_of_its_type()
    {
        var id = Guid.NewGuid();
        var types = new Dictionary<Guid, string> { [id] = "date" };
        var clean = AssignmentFilter.Sanitize(Group(Cond("custom", "gt", "2026-01-01", id.ToString())), types);
        Assert.Equal(id.ToString(), clean.Items![0].Key);
        Assert.Equal("gt", clean.Items[0].Cmp);
        var unknown = AssignmentFilter.Sanitize(Group(Cond("custom", "eq", "x", Guid.NewGuid().ToString())), types);
        Assert.Null(unknown.Items![0].Key);
    }

    [Fact]
    public void Values_are_normalized_by_type_and_mask()
    {
        var number = new CustomFieldEntity { Name = "Zahl", Type = "number" };
        Assert.Equal("12.5", CustomFieldRules.Normalize(number, "12,5"));
        Assert.Throws<ArgumentException>(() => CustomFieldRules.Normalize(number, "zwölf"));
        Assert.Equal("true", CustomFieldRules.Normalize(new CustomFieldEntity { Type = "bool" }, "Ja"));
        Assert.Equal("Gold", CustomFieldRules.Normalize(new CustomFieldEntity { Type = "list", Options = ["Gold", "Silber"] }, "gold"));
        Assert.Throws<ArgumentException>(() => CustomFieldRules.Normalize(new CustomFieldEntity { Type = "list", Options = ["Gold"] }, "Bronze"));
        var date = new CustomFieldEntity { Type = "date" };
        Assert.Equal("2026-12-24", CustomFieldRules.Normalize(date, "24.12.2026"));
        Assert.Equal("24.12.2026", CustomFieldRules.Display(date, "2026-12-24"));
        var plz = new CustomFieldEntity { Type = "text", Mask = "[0-9]{5}" };
        Assert.Equal("12345", CustomFieldRules.Normalize(plz, " 12345 "));
        Assert.Throws<ArgumentException>(() => CustomFieldRules.Normalize(plz, "1234"));
        Assert.Equal("", CustomFieldRules.Normalize(plz, "  "));
        var pw = new CustomFieldEntity { Type = "password", Mask = "x" };
        Assert.Equal(" geheim ", CustomFieldRules.Normalize(pw, " geheim "));   // unverändert, Maske gilt nicht
        Assert.Equal("••••••••", CustomFieldRules.Display(pw, "egal"));
        Assert.NotNull(CustomFieldRules.CheckMask("[0-9"));
        Assert.True(CustomFieldRules.ValidTechName("BackupZiel_2"));
        Assert.False(CustomFieldRules.ValidTechName("2Backup"));
    }

    [Fact]
    public void Targets_decide_where_a_field_applies()
    {
        var clients = new CustomFieldEntity { Targets = ["client", "customer"] };
        Assert.True(CustomFieldRules.SettableAt(clients, "client"));
        Assert.True(CustomFieldRules.SettableAt(clients, "customer"));
        Assert.False(CustomFieldRules.SettableAt(clients, "server"));
        Assert.False(CustomFieldRules.SettableAt(clients, "site"));
        Assert.Equal("Clients, Kunde", CustomFieldRules.TargetText(clients));
        Assert.Equal("Alle Geräte", CustomFieldRules.TargetText(new() { Targets = [.. CustomFieldRules.Targets.Where(t => t.Device).Select(t => t.Key)] }));
        Assert.Equal("mac", CustomFieldRules.KindOf("macos", "Workstation"));
        Assert.Equal("linux", CustomFieldRules.KindOf("linux", "Server"));
        Assert.Equal("server", CustomFieldRules.KindOf("windows", "Server"));
        // Ein Feld nur für Kunden wählt in Zuweisungen alle Geräte dieser Kunden.
        Assert.True(CustomFieldRules.AppliesTo(new() { Targets = ["customer"] }, "linux"));
        Assert.False(CustomFieldRules.AppliesTo(clients, "linux"));
    }

    [Fact]
    public void Ohne_Vererben_ist_jede_Ebene_unabhaengig()
    {
        var f = new CustomFieldEntity { Targets = ["server", "site", "customer"], DefaultValue = "std" };
        Assert.Equal("std", CustomFieldRules.ValueFor(f, "server", null, "vom Standort", "vom Kunden"));
        Assert.Equal("eigen", CustomFieldRules.ValueFor(f, "server", "eigen", "vom Standort", "vom Kunden"));
        // Das Feld gibt es an Clients nicht, ein alter Wert zählt nicht.
        Assert.Equal("std", CustomFieldRules.ValueFor(f, "client", "alt", null, null));
    }

    [Fact]
    public void Vererben_nur_an_die_gewaehlten()
    {
        var f = new CustomFieldEntity { Targets = ["server", "site", "customer"], InheritTo = ["server"], DefaultValue = "std" };
        Assert.Equal("vom Standort", CustomFieldRules.ValueFor(f, "server", null, "vom Standort", "vom Kunden"));
        Assert.Equal("vom Kunden", CustomFieldRules.ValueFor(f, "server", null, null, "vom Kunden"));
        Assert.Equal("eigen", CustomFieldRules.ValueFor(f, "server", "eigen", "vom Standort", "vom Kunden"));
        Assert.Equal("std", CustomFieldRules.ValueFor(f, "client", null, "vom Standort", "vom Kunden"));
        Assert.False(CustomFieldRules.Inherits(f, "site"));
        // Ohne eine Ebene darüber gibt es nichts zu erben, der Standort erbt nur vom Kunden.
        Assert.False(CustomFieldRules.Inherits(new() { Targets = ["server"], InheritTo = ["server"] }, "server"));
        Assert.False(CustomFieldRules.Inherits(new() { Targets = ["site"], InheritTo = ["site"] }, "site"));
        Assert.True(CustomFieldRules.Inherits(new() { Targets = ["customer"], InheritTo = ["mac"] }, "mac"));
    }

    [Fact]
    public void Tags_gelten_hier_vererbt_oder_nur_vererbt()
    {
        var (tags, passing) = TagBox.Parse("Wartung, Intern, wartung", "WARTUNG, Fremd");
        Assert.Equal(["Wartung", "Intern"], tags);
        Assert.Equal(["Wartung", "Fremd"], passing);
        Assert.Equal("Tags: Wartung (vererbt), Intern, Fremd (nur vererbt)", TagBox.Describe(tags, passing));
        Assert.Equal("Tags: –", TagBox.Describe([], []));
        Assert.Equal(["a", "B"], TagInheritance.Join(["a"], null, ["A", "B"]));
        var site = new InheritedTag("Lager", "site", Guid.Empty, "Zentrale");
        Assert.Equal("Vererbt von Standort „Zentrale“", site.Text);
        Assert.Equal($"/sites/{Guid.Empty}", site.Href);
    }

    [Fact]
    public void Werte_neuer_Typen()
    {
        Assert.Equal("https://wiki.example/", CustomFieldRules.Normalize(new() { Type = "link" }, "https://wiki.example/"));
        Assert.Throws<ArgumentException>(() => CustomFieldRules.Normalize(new() { Type = "link" }, "javascript:alert(1)"));
        Assert.Equal("a@b.example", CustomFieldRules.Normalize(new() { Type = "email" }, " a@b.example "));
        Assert.Throws<ArgumentException>(() => CustomFieldRules.Normalize(new() { Type = "email" }, "ohne-at"));
        var list = new CustomFieldEntity { Type = "list", Multiple = true, Options = ["NAS", "Band"] };
        Assert.Equal(["NAS", "Band"], CustomFieldRules.Items(list, "NAS\nBand"));
    }

    [Theory]
    [InlineData("CN=PC-01,OU=Clients,OU=Buero,DC=firma,DC=local", "OU=Clients,OU=Buero,DC=firma,DC=local")]
    [InlineData("CN=Mueller\\, Hans,OU=Clients,DC=firma,DC=local", "OU=Clients,DC=firma,DC=local")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Ou_from_distinguished_name(string? dn, string? expected) => Assert.Equal(expected, PlatformInfoFactory.OuFromDistinguishedName(dn));

    [Theory]
    [InlineData("10", true)]
    [InlineData("9", true)]
    [InlineData("3", false)]
    [InlineData("", null)]
    [InlineData("x", null)]
    public void Laptop_from_chassis_type(string chassis, bool? expected) => Assert.Equal(expected, PlatformInfoFactory.IsLaptopChassis(chassis));
}
