namespace Bastion.Server.Data;

/// <summary>Auftrag an mehrere Geräte, siehe NetworkDevices.WaveRuns.</summary>
public abstract class RunEntity
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Was zu tun ist, etwa update.</summary>
    public string Kind { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTimeOffset? StartUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    /// <summary>waiting, running, paused, done, failed oder stopped.</summary>
    public string State { get; set; } = "waiting";
    /// <summary>NetworkDevices.RunPlan als JSON.</summary>
    public string PlanJson { get; set; } = "";
}
