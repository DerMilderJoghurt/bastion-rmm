namespace Bastion.Server.Workflows;

/// <summary>Merkt sich, welche Ereignisse eines Workflows an einem Gerät schon da waren, bis alle zusammen sind (ab 0.113.0).</summary>
public sealed class WorkflowTogether
{
    /// <param name="Trigger">Kennung des Auslösers.</param>
    public sealed record Seen(string Trigger, Guid Device, DateTimeOffset At, string Reason, Dictionary<string, string> Values, List<string> Alarms, string? Group);

    public List<Seen> Open { get; set; } = [];

    public static bool Counts(WorkflowDefinition d, WorkflowTrigger t) => d.Together > 0 && !WorkflowCatalog.Direct.Contains(t.Kind);

    /// <returns>Das zusammengesetzte Ereignis, sobald das letzte fehlende da ist.</returns>
    public WorkflowEvent? Add(WorkflowDefinition d, WorkflowTrigger t, WorkflowEvent e, DateTimeOffset at)
    {
        Trim(d, at);
        Open.RemoveAll(s => s.Device == e.Device && s.Trigger == t.Id);
        Open.Add(new(t.Id, e.Device, at, e.Reason, e.Values.ToDictionary(), [.. e.Alarms ?? []], e.Group));
        var here = Open.Where(s => s.Device == e.Device).OrderBy(s => s.At).ToList();
        if (!d.Triggers.Where(x => Counts(d, x)).All(x => here.Exists(s => s.Trigger == x.Id))) return null;
        Open.RemoveAll(s => s.Device == e.Device);
        // Bei gleichen Platzhaltern gilt das letzte Ereignis.
        Dictionary<string, string> values = [];
        foreach (var s in here) foreach (var (key, value) in s.Values) values[key] = value;
        return e with { Reason = WorkflowText.Clip(string.Join(" und ", here.Select(s => s.Reason)), 500), Values = values, Alarms = [.. here.SelectMany(s => s.Alarms).Distinct()], Group = here.Select(s => s.Group).LastOrDefault(g => g is not null) };
    }

    /// <summary>Wirft weg, was zu alt ist oder zu einem Auslöser gehört, den es nicht mehr gibt.</summary>
    public void Trim(WorkflowDefinition d, DateTimeOffset now)
    {
        Open.RemoveAll(s => s.At < now.AddMinutes(-d.Together) || !d.Triggers.Exists(t => t.Id == s.Trigger));
        if (Open.Count > 5000) Open.RemoveRange(0, Open.Count - 5000);
    }
}
