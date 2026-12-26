namespace Bastion.Server.Data;

/// <summary>Wartungsfenster (ab 0.83.0): Der Wartungsmodus geht zu festen Zeiten von selbst an. Genau eines der vier Ziele ist gesetzt.</summary>
public sealed class MaintenanceWindowEntity
{
    public Guid Id { get; set; }
    public Guid? AgentId { get; set; }
    public Guid? NetworkDeviceId { get; set; }
    public Guid? SiteId { get; set; }
    public Guid? CustomerId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Bit 0 = Montag bis Bit 6 = Sonntag. Es zählt der Tag, an dem das Fenster beginnt.</summary>
    public int Days { get; set; }
    /// <summary>Beginn in Minuten ab Mitternacht, in der Zeitzone des Ziels.</summary>
    public int StartMinute { get; set; }
    public int Minutes { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Beginn des Fensters, das zuletzt eingeschaltet wurde. Wer die Wartung von Hand beendet, bekommt sie so nicht gleich wieder.</summary>
    public DateTimeOffset? LastStartUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}
