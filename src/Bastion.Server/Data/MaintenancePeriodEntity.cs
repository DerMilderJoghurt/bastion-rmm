namespace Bastion.Server.Data;

/// <summary>Ein Zeitraum im Wartungsmodus (ab 0.76.0). Genau eins von Gerät, Standort und Kunde ist gesetzt. An den drei selbst steht nur die aktuelle Wartung.</summary>
public sealed class MaintenancePeriodEntity
{
    public long Id { get; set; }
    public Guid? AgentId { get; set; }
    /// <summary>Ab 0.83.0.</summary>
    public Guid? NetworkDeviceId { get; set; }
    public Guid? SiteId { get; set; }
    public Guid? CustomerId { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    /// <summary>Geplantes Ende, nach dem Beenden von Hand das tatsächliche.</summary>
    public DateTimeOffset EndUtc { get; set; }
}
