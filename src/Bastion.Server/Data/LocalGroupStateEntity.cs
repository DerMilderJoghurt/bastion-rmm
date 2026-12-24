namespace Bastion.Server.Data;

/// <summary>Letzter gemeldeter Stand der Gruppen „Administratoren“ und „Benutzer“ eines Windows-Geräts (ab 0.70.1).</summary>
public sealed class LocalGroupStateEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Siehe <see cref="Bastion.Shared.Contracts.GroupStates"/>.</summary>
    public string State { get; set; } = "";
    public string? Message { get; set; }
    /// <summary>Liste von <see cref="Bastion.Shared.Contracts.LocalGroupDto"/>.</summary>
    public string? GroupsJson { get; set; }
    /// <summary>Liste von <see cref="Bastion.Shared.Contracts.GroupStep"/>, das Ergebnis der letzten Prüfung.</summary>
    public string? StepsJson { get; set; }
    /// <summary>Mit welcher Regel zuletzt gefragt wurde.</summary>
    public string RuleKey { get; set; } = "";
    public DateTimeOffset? AttemptUtc { get; set; }
    public DateTimeOffset? CheckedUtc { get; set; }
}
