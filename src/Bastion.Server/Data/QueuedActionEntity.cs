namespace Bastion.Server.Data;

/// <summary>Auftrag, den jemand für ein Gerät erteilt hat, das gerade offline war (ab 0.70.4). Bastion führt ihn aus, sobald sich das Gerät meldet.</summary>
public sealed class QueuedActionEntity
{
    public const string Waiting = "waiting", Running = "running", Done = "done", Failed = "failed", Expired = "expired", Cancelled = "cancelled";

    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>Auftrag an den Agent, siehe <see cref="Shared.Contracts.AgentActions"/>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Parameter, mit Data Protection verschlüsselt, weil darin Kennwörter stehen können. null = erledigt und gelöscht.</summary>
    public string? ArgsProtected { get; set; }
    /// <summary>So sah der Eintrag am Gerät beim Vormerken aus. Hat er sich seitdem geändert, führt Bastion den Auftrag nicht aus.</summary>
    public string? SeenJson { get; set; }
    /// <summary>Aktion und Einzelheiten wie im Activity Feed.</summary>
    public string Action { get; set; } = "";
    public string Details { get; set; } = "";
    /// <summary>Recht, das dafür nötig ist. Es muss auch beim Ausführen noch bestehen.</summary>
    public string Permission { get; set; } = "";
    public Guid? UserId { get; set; }
    /// <summary>Kam der Auftrag über die API, der Key dazu (ab 0.93.0).</summary>
    public Guid? ApiKeyId { get; set; }
    public string UserName { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    public string State { get; set; } = Waiting;
    /// <summary>Ergebnis, oder bei wartenden Aufträgen, warum es noch nicht losging.</summary>
    public string? Message { get; set; }
    /// <summary>Auftrag des Agents, wenn er das Ergebnis erst später meldet.</summary>
    public string? JobId { get; set; }
}
