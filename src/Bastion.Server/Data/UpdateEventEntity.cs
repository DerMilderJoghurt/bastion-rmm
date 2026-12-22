namespace Bastion.Server.Data;

/// <summary>Installiertes oder fehlgeschlagenes System-Update (ab 0.55.0), Grundlage für die Kacheln im Cockpit.</summary>
public sealed class UpdateEventEntity
{
    public Guid AgentId { get; set; }
    /// <summary>windows, macos, apt oder dnf.</summary>
    public string Source { get; set; } = "";
    public string UpdateId { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
    public string Title { get; set; } = "";
    public bool Ok { get; set; }
    /// <summary>Neu installiertes Paket statt Update (nur apt).</summary>
    public bool NewPackage { get; set; }
    /// <summary>Aus der Liste der ausstehenden Updates vor der Installation, sonst null.</summary>
    public string? Severity { get; set; }
    public DateTimeOffset? ReleasedUtc { get; set; }
}
