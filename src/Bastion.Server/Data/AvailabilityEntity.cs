namespace Bastion.Server.Data;

/// <summary>Ein Zeitraum, in dem ein Agent verbunden war. Offene Zeiträume haben kein Ende.</summary>
public sealed class AvailabilityEntity
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset? EndUtc { get; set; }
}
