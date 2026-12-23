namespace Bastion.Server.Data;

/// <summary>Auftrag für viele Geräte: Übernahme eines Programms in eine Paketverwaltung auf einem Gerät (ab 0.68.6). Offline-Geräte holen sie nach.</summary>
public sealed class PackageTakeoverEntity
{
    public const string Waiting = "waiting", Running = "running", Ok = "ok", Failed = "failed", Cancelled = "cancelled";

    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>Kurzname der Paketverwaltung.</summary>
    public string Source { get; set; } = "";
    /// <summary>Leer = die Paketverwaltung selbst einrichten.</summary>
    public string Package { get; set; } = "";
    /// <summary>Name des Programms, wie es auf dem Gerät heißt.</summary>
    public string Name { get; set; } = "";
    public string Status { get; set; } = Waiting;
    public string? Message { get; set; }
    /// <summary>Auftrag des Agents, mit dem er das Ergebnis meldet.</summary>
    public string? JobId { get; set; }
    public string RequestedBy { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
}

/// <summary>Entscheidung, ob ein Paket zu einem Programm gehört. Gilt für alle Geräte.</summary>
public sealed class PackageMappingEntity
{
    public string Source { get; set; } = "";
    /// <summary>Name des Programms ohne Version, siehe <see cref="Updates.PackageTakeovers.KeyOf"/>.</summary>
    public string Program { get; set; } = "";
    public string Package { get; set; } = "";
    /// <summary>true = passt, false = passt nicht.</summary>
    public bool Fits { get; set; }
    public string DecidedBy { get; set; } = "";
    public DateTimeOffset DecidedUtc { get; set; }
}
