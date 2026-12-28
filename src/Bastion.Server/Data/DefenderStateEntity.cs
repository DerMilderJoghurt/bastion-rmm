namespace Bastion.Server.Data;

/// <summary>Was Bastion einem Gerät an Vorgaben für Microsoft Defender zuletzt geschickt hat und was daraus wurde (ab 0.100.0).</summary>
public sealed class DefenderStateEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Prüfsumme der Vorgaben, die zuletzt geschickt wurden.</summary>
    public string RuleKey { get; set; } = "";
    public DateTimeOffset? AttemptUtc { get; set; }
    /// <summary>Warum der Auftrag nicht ausgeführt wurde, null = ausgeführt.</summary>
    public string? Message { get; set; }
    /// <summary>Liste von <see cref="Bastion.Shared.Contracts.DefenderResultDto"/>, nur was nicht griff.</summary>
    public string? FailedJson { get; set; }
    /// <summary>Ausnahmen „Art|Wert“, die Bastion hier angelegt hat. Nur die nimmt es wieder weg, wenn die Vorgabe entfällt.</summary>
    public string? PlacedJson { get; set; }
}
