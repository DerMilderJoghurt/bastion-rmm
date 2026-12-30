using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Assignments;
using Bastion.Server.Languages;

namespace Bastion.Server.Workflows;

/// <summary>Ein Auslöser. Was in <see cref="With"/> steht, sagt der <see cref="WorkflowCatalog"/>.</summary>
public sealed class WorkflowTrigger
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    [AsIs] public Dictionary<string, string> With { get; set; } = [];
}

/// <summary>Ein Schritt. Verzweigung, „für jedes Gerät“ und der Weg bei Fehlern haben selbst wieder Schritte.</summary>
public sealed class WorkflowStep
{
    /// <summary>Was nach einem Fehler geschieht: anhalten, weitermachen oder <see cref="Failed"/>. Leer = wie beim Workflow eingestellt.</summary>
    public const string Stop = "stop", Continue = "continue", Other = "steps";
    /// <summary>Wann der Schritt läuft: sofort, in der nächsten Wartung (ohne geplante sofort) oder nur in einer Wartung.</summary>
    public const string Now = "now", Window = "window", Strict = "strict";

    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    [AsIs] public Dictionary<string, string> With { get; set; } = [];
    /// <summary>Bei einer Verzweigung die Bedingungen, bei „für jedes Gerät“ die Auswahl.</summary>
    public FilterNode? If { get; set; }
    public List<WorkflowStep>? Then { get; set; }
    public List<WorkflowStep>? Else { get; set; }
    public List<WorkflowStep>? Failed { get; set; }
    public int Retries { get; set; }
    public int RetryMinutes { get; set; } = 5;
    public string OnError { get; set; } = "";
    public string When { get; set; } = Now;
    /// <summary>Unter diesem Namen steht das Ergebnis späteren Schritten zur Verfügung.</summary>
    [AsIs] public string Save { get; set; } = "";
    /// <summary>Der Benutzer hat bestätigt, dass dieser Schritt Geräte stört oder etwas löscht.</summary>
    public bool Confirmed { get; set; }

    /// <summary>Dieser Schritt und alle darin.</summary>
    public IEnumerable<WorkflowStep> All() => new[] { this }.Concat(WorkflowDefinition.Every(Then)).Concat(WorkflowDefinition.Every(Else)).Concat(WorkflowDefinition.Every(Failed));
}

/// <summary>Wert, den mehrere Schritte benutzen, auf Wunsch je Kunde anders.</summary>
public sealed class WorkflowVariable
{
    [AsIs] public string Name { get; set; } = "";
    [AsIs] public string Value { get; set; } = "";
    [AsIs] public Dictionary<Guid, string> Customers { get; set; } = [];
}

/// <summary>Frage beim Start von Hand.</summary>
public sealed class WorkflowQuestion
{
    public const string Text = "text", Number = "number", Choice = "choice", Switch = "switch", Date = "date", Password = "password";
    public static readonly string[] Types = [Text, Number, Choice, Switch, Date, Password];
    [AsIs] public string Key { get; set; } = "";
    [AsIs] public string Label { get; set; } = "";
    public string Type { get; set; } = Text;
    [AsIs] public List<string> Choices { get; set; } = [];
    [AsIs] public string Usual { get; set; } = "";
    public bool Required { get; set; } = true;
}

/// <summary>Alles, was einen Workflow ausmacht, siehe <see cref="Data.WorkflowEntity"/>.</summary>
public sealed class WorkflowDefinition
{
    public List<WorkflowTrigger> Triggers { get; set; } = [];
    public FilterNode? If { get; set; }
    public List<WorkflowStep> Then { get; set; } = [];
    public List<WorkflowStep> Else { get; set; } = [];
    /// <summary>Höchstens so viele Geräte je Auslöser. Sind es mehr, läuft nichts, und Bastion meldet sich.</summary>
    public int MaxDevices { get; set; } = 25;
    /// <summary>Dasselbe Gerät frühestens nach so vielen Minuten wieder, 0 = immer.</summary>
    public int PauseMinutes { get; set; } = 60;
    /// <summary>0 = jeder Auslöser startet für sich. Sonst müssen alle am selben Gerät innerhalb dieser Minuten zusammenkommen (ab 0.113.0).</summary>
    public int Together { get; set; }
    public string OnError { get; set; } = WorkflowStep.Stop;
    public bool ReportErrors { get; set; } = true;
    public List<WorkflowVariable> Variables { get; set; } = [];
    public List<WorkflowQuestion> Questions { get; set; } = [];

    [JsonIgnore] public IEnumerable<WorkflowStep> Steps => Every(Then).Concat(Every(Else));
    public static IEnumerable<WorkflowStep> Every(IEnumerable<WorkflowStep>? list) => (list ?? []).SelectMany(s => s.All());

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public string Json() => JsonSerializer.Serialize(this, Options);

    public static WorkflowDefinition Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? new() : JsonSerializer.Deserialize<WorkflowDefinition>(json, Options) ?? new(); }
        catch (JsonException) { return new(); }
    }
}

/// <summary>Ein Befehl des Plans. Aus den verschachtelten Schritten wird eine Liste mit Sprüngen, so genügt einem wartenden Lauf eine Zahl, um weiterzumachen.</summary>
/// <param name="Jump">Wohin es geht: bei „if“, wenn die Bedingung nicht zutrifft, bei „goto“ immer, bei „step“ nach einem Fehler (-1 = kein eigener Weg).</param>
public sealed record PlanItem(string Op, string Number, WorkflowStep? Step = null, int Jump = -1)
{
    public const string Do = "step", If = "if", Goto = "goto";
}

public static class WorkflowPlan
{
    /// <param name="blocks">Bausteine, sie werden hier eingesetzt.</param>
    public static List<PlanItem> Of(IReadOnlyList<WorkflowStep> steps, Func<string, WorkflowDefinition?> blocks)
    {
        List<PlanItem> plan = [];
        void Add(IReadOnlyList<WorkflowStep> list, string prefix, int depth)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var (s, number) = (list[i], $"{prefix}{i + 1}");
                if (s.Kind == WorkflowCatalog.Branch)
                {
                    var at = plan.Count;
                    plan.Add(new(PlanItem.If, number, Bare(s)));
                    Add(s.Then ?? [], number + ".", depth);
                    var end = plan.Count;
                    if (s.Else is { Count: > 0 } other) { plan.Add(new(PlanItem.Goto, number)); Add(other, number + "b.", depth); plan[end] = plan[end] with { Jump = plan.Count }; end++; }
                    plan[at] = plan[at] with { Jump = end };
                }
                else if (s.Kind == WorkflowCatalog.Block && depth < WorkflowRules.MaxDepth && blocks(s.With.GetValueOrDefault("block") ?? "") is { } block) Add(block.Then, number + ".", depth + 1);
                else
                {
                    var at = plan.Count;
                    // „Für jedes Gerät“ startet eigene Läufe und braucht seine Schritte dafür noch.
                    plan.Add(new(PlanItem.Do, number, s.Kind == WorkflowCatalog.Each ? s : Bare(s)));
                    if (s is not { OnError: WorkflowStep.Other, Failed: { Count: > 0 } way }) continue;
                    var skip = plan.Count;
                    plan.Add(new(PlanItem.Goto, number));
                    plan[at] = plan[at] with { Jump = plan.Count };
                    Add(way, number + "f.", depth);
                    plan[skip] = plan[skip] with { Jump = plan.Count };
                }
            }
        }
        Add(steps, "", 0);
        return plan;
    }

    private static WorkflowStep Bare(WorkflowStep s) => new() { Id = s.Id, Kind = s.Kind, With = s.With, If = s.If, Retries = s.Retries, RetryMinutes = s.RetryMinutes, OnError = s.OnError, When = s.When, Save = s.Save, Confirmed = s.Confirmed };
}
