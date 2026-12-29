using Bastion.Agent.Channels;
using Bastion.Agent.Interface;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Pages.Shared;

namespace Bastion.Tests;

/// <summary>Agent-Oberfläche je Kunde, Standort, Gerät und Zuweisung (ab 0.64.0) und die Teile für den Mac.</summary>
public sealed class InterfaceLevelTests
{
    private static readonly Guid Pc = Guid.NewGuid(), Server = Guid.NewGuid();
    private static readonly string On = new InterfaceRule { Enabled = true }.ToJson(), Off = new InterfaceRule { Enabled = false }.ToJson();

    private static AssignmentRuleEntity Rule(string name, int priority, string deviceClass, bool active = true) => new()
    {
        Id = Guid.NewGuid(), Name = name, Priority = priority, Active = active,
        FilterJson = AssignmentFilter.Serialize(new FilterNode { Op = "and", Items = [new FilterNode { Field = "class", Cmp = "eq", Value = deviceClass }] }),
    };
    private static DeviceFacts Device(Guid id, params string[] classes) => new(id, "PC-01", classes, "", null, null, null, [], null, null, null, null, [], []);

    [Fact]
    public void Higher_priority_wins_and_off_wins_a_tie()
    {
        AssignmentRuleEntity low = Rule("Niedrig", 100, "Server"), high = Rule("Hoch", 200, "Server"), quiet = Rule("Still", 200, "Server"), idle = Rule("Inaktiv", 900, "Server", active: false);
        AssignmentRuleEntity[] rules = [low, high, quiet, idle];
        Guid? Hit(params (AssignmentRuleEntity Rule, bool Enabled)[] use)
        {
            var all = InterfaceSettings.Assign([Device(Server, "Server"), Device(Pc, "Workstation")], rules,
                use.Select(u => new InterfaceAssignment(u.Rule.Id, new InterfaceRule { Enabled = u.Enabled })).ToList(), new AssignmentEvaluator(rules.ToDictionary(r => r.Id, RuleDefinition.From)));
            Assert.DoesNotContain(Pc, all.Keys);
            return all.TryGetValue(Server, out var id) ? id : null;
        }
        Assert.Equal(high.Id, Hit((low, false), (high, true)));
        Assert.Equal(quiet.Id, Hit((high, true), (quiet, false)));
        Assert.Null(Hit((idle, true)));
        Assert.Null(Hit());
    }

    [Fact]
    public void Site_wins_over_customer()
    {
        var settings = new InterfaceSettings(null!, null!, null!, new RebootRules(), null!, null!, null!);
        var customer = new CustomerEntity { Name = "Beispiel GmbH" };
        var site = new SiteEntity { Name = "Zentrale", Customer = customer };
        Assert.Equal("globaler Standard", settings.ForSite(site).From);
        customer.AgentInterfaceJson = On;
        Assert.True(settings.ForSite(site) is { Rule.Enabled: true, From: "Kunde „Beispiel GmbH“" });
        site.AgentInterfaceJson = Off;
        Assert.True(settings.ForSite(site) is { Rule.Enabled: false, From: "Standort „Zentrale“" });
        Assert.Equal("Kunde „Beispiel GmbH“", settings.ForSite(site, inherited: true).From);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kaputt")]
    [InlineData("[{\"ruleId\":\"00000000-0000-0000-0000-000000000001\"}]")]
    public void Broken_assignments_are_ignored(string? json) => Assert.Empty(InterfaceSettings.ParseAssignments(json));

    [Theory]
    [InlineData("macos", "arm64", "0.59.0", "Agent 0.60.0")]
    [InlineData("windows", "arm64", "0.60.0", "Windows (x64), Mac und Linux")]
    [InlineData("macos", "arm64", "0.60.0", null)]
    public void Dialog_says_when_the_device_cannot_show_the_window(string os, string arch, string version, string? expected)
    {
        var hint = InterfaceDialog.ForDevice(new AgentEntity { OsPlatform = os, Architecture = arch, AgentVersion = version }, new(new InterfaceRule(), "globaler Standard")).Hint;
        if (expected is null) Assert.Null(hint); else Assert.Contains(expected, hint);
    }

    [Theory]
    [InlineData("501\n", 501u)]
    [InlineData("0\n", null)] // Anmeldefenster gehört root
    [InlineData("88", null)]
    [InlineData("", null)]
    public void Only_a_real_user_at_the_mac(string output, uint? expected) => Assert.Equal(expected, MacConsole.ParseUser(output));

    [Fact]
    public void Version_of_the_mac_app()
    {
        Assert.Equal(new Version(1, 5, 0), UnixLinks.VersionOf("<dict><key>CFBundleShortVersionString</key>\n  <string>1.5.0</string></dict>"));
        Assert.Null(UnixLinks.VersionOf("<dict></dict>"));
    }
}
