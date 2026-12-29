using Bastion.Server.Assignments;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Microsoft.AspNetCore.DataProtection;
using Xunit;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Tests;

public class WorkflowTests
{
    private static readonly WorkflowVault Vault = new(new EphemeralDataProtectionProvider());
    private static WorkflowStep Step(string kind, params (string Key, string Value)[] with) => new() { Id = Guid.NewGuid().ToString("N")[..12], Kind = kind, With = with.ToDictionary(w => w.Key, w => w.Value) };
    private static WorkflowDefinition Clean(WorkflowDefinition d, bool confirm = false, WorkflowDefinition? before = null) => WorkflowRules.Clean(d, block: false, before, Vault, new Dictionary<Guid, string>(), confirm);

    [Fact]
    public void TemplatesAreValid()
    {
        foreach (var t in WorkflowTemplates.List())
        {
            var clean = Clean(WorkflowDefinition.Parse(t.Definition.Json()));
            Assert.NotEmpty(clean.Steps);
            Assert.All(clean.Steps, s => Assert.NotNull(WorkflowCatalog.StepOf(s.Kind)));
        }
    }

    /// <summary>Jeder Schritt und jeder Auslöser nennt nur Rechte, die es gibt.</summary>
    [Fact]
    public void StepsNameKnownRights()
    {
        foreach (var k in WorkflowCatalog.Steps.Concat(WorkflowCatalog.Triggers))
            Assert.All(k.Rights ?? [], r => Assert.NotNull(P.Find(r)));
        Assert.All(WorkflowCatalog.Steps, k => Assert.All(WorkflowRules.Rights(new() { Then = [Step(k.Key)] }, _ => null), r => Assert.NotNull(P.Find(r.Right))));
    }

    [Fact]
    public void DisturbingStepsNeedConfirmation()
    {
        var d = new WorkflowDefinition { Then = [Step("power", ("op", "restart"))] };
        d.Triggers = [new() { Id = "t", Kind = WorkflowCatalog.Hand }];
        Assert.Contains("bestätig", Assert.Throws<ArgumentException>(() => Clean(d, confirm: true)).Message, StringComparison.OrdinalIgnoreCase);
        Clean(d); // ausgeschaltet darf er so bleiben
        Assert.False(WorkflowRules.Disturbs(WorkflowCatalog.StepOf("power")!, new Dictionary<string, string> { ["op"] = "wake" }));
        Assert.True(WorkflowRules.Disturbs(WorkflowCatalog.StepOf(WorkflowCatalog.Remove)!, new Dictionary<string, string>()));
    }

    [Fact]
    public void RightsIncludeBranchesAndBlocks()
    {
        var branch = Step(WorkflowCatalog.Branch);
        branch.Else = [Step("power", ("op", "shutdown"))];
        var block = new WorkflowDefinition { Then = [Step(WorkflowCatalog.Remove)] };
        var rights = WorkflowRules.Rights(new() { Then = [branch, Step(WorkflowCatalog.Block, ("block", "b1"))] }, id => id == "b1" ? block : null).Select(r => r.Right).ToList();
        Assert.Contains(P.DevicesPowerShutdown, rights);
        Assert.Contains(P.AgentsUninstall, rights);
    }

    /// <summary>Ein Baustein, der sich selbst einsetzt, darf weder beim Prüfen noch beim Planen hängen bleiben.</summary>
    [Fact]
    public void BlocksDoNotLoop()
    {
        var self = new WorkflowDefinition { Then = [Step(WorkflowCatalog.Block, ("block", "b1"))] };
        WorkflowRules.Rights(self, _ => self);
        Assert.True(WorkflowPlan.Of(self.Then, _ => self).Count < 10);
    }

    [Fact]
    public void BranchesBecomeJumps()
    {
        var branch = Step(WorkflowCatalog.Branch);
        (branch.Then, branch.Else) = ([Step("tag")], [Step("notify")]);
        var plan = WorkflowPlan.Of([branch, Step("inventory")], _ => null);
        Assert.Equal([PlanItem.If, PlanItem.Do, PlanItem.Goto, PlanItem.Do, PlanItem.Do], plan.Select(p => p.Op));
        Assert.Equal((3, 4), (plan[0].Jump, plan[2].Jump));
        Assert.Equal(["1", "1.1", "1", "1b.1", "2"], plan.Select(p => p.Number));
    }

    [Fact]
    public void SecretsStayOnServer()
    {
        var kind = WorkflowCatalog.Steps.First(k => k.Fields.Any(f => f.Type == "secret" && f.If.Length == 0));
        var field = kind.Fields.First(f => f.Type == "secret" && f.If.Length == 0).Key;
        var step = Step(kind.Key, (field, "streng-geheim"));
        var saved = Clean(new() { Then = [step] });
        Assert.DoesNotContain("streng-geheim", saved.Json());
        Assert.Equal("streng-geheim", Vault.Open(saved.Then[0].With[field]));
        var shown = WorkflowRules.Masked(saved);
        Assert.Equal(WorkflowVault.Stars, shown.Then[0].With[field]);
        // Sterne behalten den bisherigen Wert, ein fremder verschlüsselter Wert wird nicht angenommen.
        Assert.Equal("streng-geheim", Vault.Open(Clean(shown, before: saved).Then[0].With[field]));
        Assert.DoesNotContain(field, Clean(WorkflowDefinition.Parse(saved.Json())).Then[0].With.Keys);
    }

    [Theory]
    [InlineData("https://{{geraet.name}}.example.com/x")]
    [InlineData("ftp://example.com")]
    [InlineData("https://name:geheim@example.com/")]
    public void WebAddressIsFixed(string url)
    {
        var kind = WorkflowCatalog.Steps.First(k => k.Fields.Any(f => f.Key == "url"));
        var d = new WorkflowDefinition { Triggers = [new() { Id = "t", Kind = WorkflowCatalog.Hand }], Then = [Step(kind.Key, ("url", url))] };
        Assert.Contains("Webadresse Server Platzhalter".Split(' '), word => Assert.Throws<ArgumentException>(() => Clean(d, confirm: true)).Message.Contains(word));
    }

    [Fact]
    public void OtherFunctionsExcludeAccessAndSecrets()
    {
        var offered = Bastion.Server.Api.Operations.Rest.Where(WorkflowRules.Offers).Select(o => o.Path).ToList();
        Assert.NotEmpty(offered);
        Assert.DoesNotContain(offered, p => p.StartsWith("/users") || p.StartsWith("/roles") || p.StartsWith("/api-keys") || p.StartsWith("/settings") || p.StartsWith("/community") || p.StartsWith("/workflows") || p.Contains("password"));
    }

    [Theory]
    [InlineData("""{"mode":"every","minutes":60}""", null)]
    [InlineData("""{"mode":"every","minutes":1}""", "Abstand")]
    [InlineData("""{"mode":"times","times":["07:00"]}""", null)]
    [InlineData("""{"mode":"times","times":[]}""", "Uhrzeit")]
    [InlineData("""{"mode":"month","day":31,"times":["07:00"]}""", "Tag im Monat")]
    public void ChecksSchedules(string json, string? problem)
    {
        var found = WorkflowSchedule.Parse(json)!.Problem;
        if (problem is null) Assert.Null(found); else Assert.Contains(problem, found);
    }
}
