using Bastion.Server.Blocks;
using Bastion.Server.Library;
using Bastion.Server.Workflows;
using Xunit;

namespace Bastion.Tests;

/// <summary>Neues in Workflows ab 0.113.0: E-Mail, mehrere Ereignisse zusammen, fertige Aktionen und KI.</summary>
public class WorkflowExtrasTests
{
    private static readonly WorkflowVault Vault = new(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
    private static WorkflowDefinition Clean(WorkflowDefinition d, bool confirm = false) => WorkflowRules.Clean(d, false, null, Vault, new Dictionary<Guid, string>(), confirm);
    private static WorkflowTrigger On(string id, string kind, params (string, string)[] with) => new() { Id = id, Kind = kind, With = with.ToDictionary(w => w.Item1, w => w.Item2) };
    private static WorkflowStep Step(string kind, params (string, string)[] with) => new() { Id = Guid.NewGuid().ToString("N")[..12], Kind = kind, With = with.ToDictionary(w => w.Item1, w => w.Item2) };

    [Theory]
    [InlineData("alarm@firma.de", "alarm@firma.de", true)]
    [InlineData("Alarm@Firma.de", "alarm@firma.de", true)]
    [InlineData("*@firma.de", "egal@firma.de", true)]
    [InlineData("*@firma.de", "egal@boese-firma.de", false)]
    [InlineData("*@firma.de", "egal@firma.de@boese.de", false)]
    [InlineData("*@firma.de", "a@b@firma.de", false)]
    [InlineData("andere@firma.de\nalarm@firma.de", "alarm@firma.de", true)]
    [InlineData("", "alarm@firma.de", false)]
    [InlineData("alarm@firma.de", "", false)]
    public void OnlyNamedSendersCount(string senders, string from, bool allowed) => Assert.Equal(allowed, WorkflowMail.Allows(senders, from));

    [Theory]
    [InlineData("*", false)]
    [InlineData("*@*", false)]
    [InlineData("*@de", false)]
    [InlineData("a*@firma.de", false)]
    [InlineData("*@firma.de", true)]
    [InlineData("a@firma.de, b@firma.de", true)]
    public void SendersMustBeNarrow(string senders, bool fine) => Assert.Equal(fine, WorkflowMail.Problem(senders) is null);

    [Theory]
    [InlineData("mx.firma.de; spf=pass smtp.mailfrom=a@b.de; dmarc=pass header.from=b.de", true)]
    [InlineData("mx.firma.de; spf=pass; dmarc=fail header.from=b.de", false)]
    [InlineData("mx.firma.de; spf=pass smtp.mailfrom=\"x; dmarc=pass \"@boese.de; dmarc=fail", false)]
    [InlineData("mx.firma.de; spf=pass (x; dmarc=pass ) smtp.mailfrom=boese.de; dmarc=none", false)]
    [InlineData("mx.firma.de; none", false)]
    public void SenderIsProvenByOwnServer(string header, bool proven) => Assert.Equal(proven, WorkflowMail.IsProven([("Received", "x"), ("Authentication-Results", header)]));

    [Fact]
    public void OnlyTopmostResultCounts()
        => Assert.False(WorkflowMail.IsProven([("Authentication-Results", "mx.firma.de; dmarc=fail"), ("Authentication-Results", "mx.firma.de; dmarc=pass")]));

    [Fact]
    public void FindsExactlyOneDevice()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        (Guid, string)[] devices = [(a, "PC-01"), (b, "PC-011")];
        Guid? Find(string subject, string text = "") => WorkflowMail.DeviceIn(new("x@firma.de", subject, text, true), devices);
        Assert.Equal(a, Find("Fehler an pc-01."));
        Assert.Equal(b, Find("Backup", "Rechner: PC-011, Status rot"));
        Assert.Null(Find("PC-01 und PC-011"));
        Assert.Null(Find("PC-012"));
    }

    [Fact]
    public void EventsWaitForEachOther()
    {
        var d = Clean(new() { Together = 30, Triggers = [On("a", WorkflowCatalog.Alarm, ("level", "any")), On("b", WorkflowCatalog.Admin), On("c", WorkflowCatalog.Hand)], Then = [Step(WorkflowCatalog.End)] });
        Assert.Equal(30, d.Together);
        var (wait, pc, other, now) = (new WorkflowTogether(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
        WorkflowEvent Event(Guid device, string reason) => new("x", device, now, "", reason, new Dictionary<string, string>(), new Dictionary<string, string> { ["Meldung"] = reason }, []);
        Assert.False(WorkflowTogether.Counts(d, d.Triggers[2]));
        Assert.Null(wait.Add(d, d.Triggers[0], Event(pc, "Virus"), now));
        Assert.Null(wait.Add(d, d.Triggers[1], Event(other, "Admin woanders"), now));
        Assert.Null(wait.Add(d, d.Triggers[0], Event(pc, "Virus zwei"), now.AddMinutes(1)));
        var both = wait.Add(d, d.Triggers[1], Event(pc, "Neuer Admin"), now.AddMinutes(20));
        Assert.Equal("Virus zwei und Neuer Admin", both?.Reason);
        Assert.Equal("Neuer Admin", both!.Values["Meldung"]);
        // Danach geht es von vorn los, und zu spät zählt nicht.
        Assert.Null(wait.Add(d, d.Triggers[0], Event(pc, "Virus"), now.AddMinutes(21)));
        Assert.Null(wait.Add(d, d.Triggers[1], Event(pc, "Neuer Admin"), now.AddMinutes(60)));
    }

    [Fact]
    public void TogetherNeedsEvents()
    {
        Assert.Throws<ArgumentException>(() => Clean(new() { Together = 30, Triggers = [On("a", WorkflowCatalog.Schedule, ("plan", new WorkflowSchedule("every", 60).Json()), ("for", "devices")), On("b", WorkflowCatalog.Admin)], Then = [Step(WorkflowCatalog.End)] }));
        Assert.Equal(0, Clean(new() { Together = 30, Triggers = [On("b", WorkflowCatalog.Admin), On("c", WorkflowCatalog.Hand)], Then = [Step(WorkflowCatalog.End)] }).Together);
    }

    [Fact]
    public void EveryReadyActionIsAStep()
    {
        foreach (var b in BlockCatalog.All)
        {
            var kind = WorkflowCatalog.StepOf(WorkflowCatalog.Do + b.Key);
            Assert.NotNull(kind);
            Assert.Equal([b.Right], kind.Rights);
            Assert.Equal(b.Id.ToString(), WorkflowCatalog.ScriptOf(Step(kind.Key)));
        }
    }

    [Fact]
    public void OnlyLookingNeedsNoConfirmation()
    {
        WorkflowStep Isolate(string mode) => Step(WorkflowCatalog.Do + "isolate", ("values", ScriptIndex.Write(new Dictionary<string, ScriptValue> { [BlockModes.Input] = new(ScriptValue.Fixed, mode) })));
        WorkflowDefinition With(WorkflowStep s) => new() { Triggers = [On("t", WorkflowCatalog.Hand)], Then = [s] };
        Clean(With(Isolate(BlockModes.Check)), confirm: true);
        Assert.Throws<ArgumentException>(() => Clean(With(Isolate(BlockModes.Apply)), confirm: true));
    }

    [Fact]
    public void TemplatesFitTheCatalog()
    {
        foreach (var t in WorkflowTemplates.List())
        {
            var d = Clean(t.Definition);
            Assert.All(d.Steps, s => Assert.NotNull(WorkflowCatalog.StepOf(s.Kind)));
            Assert.Equal(t.Definition.Steps.Count(), d.Steps.Count());
            Assert.Equal(t.Definition.Together, d.Together);
        }
    }
}
