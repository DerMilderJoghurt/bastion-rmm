namespace Bastion.Server.Data;

/// <summary>
/// Eine Wartung (ab 0.83.0 zu festen Zeiten, seit 0.97.2 jede): Mit <see cref="CustomerId"/> oder <see cref="SiteId"/> gilt sie für alle Geräte dort, auch für später hinzugefügte.
/// Ohne beide gilt sie nur für die in <see cref="Devices"/>.
/// </summary>
public sealed class MaintenanceWindowEntity
{
    public Guid Id { get; set; }
    public Guid? SiteId { get; set; }
    public Guid? CustomerId { get; set; }
    /// <summary>Aus einer Zuweisung: Kennung der Regel, die Geräte trägt Bastion selbst ein.</summary>
    public Guid? RuleId { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Siehe <see cref="Customers.MaintenanceWindows.Kinds"/>.</summary>
    public string Kind { get; set; } = Customers.MaintenanceWindows.Weekly;
    /// <summary>Siehe <see cref="Customers.MaintenanceWindows.Origins"/>.</summary>
    public string Origin { get; set; } = Customers.MaintenanceWindows.Manual;
    /// <summary>Nur einmalig und Hot Standby.</summary>
    public DateTimeOffset? StartUtc { get; set; }
    /// <summary>Nur einmalig, null = bis auf Weiteres.</summary>
    public DateTimeOffset? EndUtc { get; set; }
    /// <summary>Nur wöchentlich: Bit 0 = Montag bis Bit 6 = Sonntag. Es zählt der Tag, an dem das Fenster beginnt.</summary>
    public int Days { get; set; }
    /// <summary>Nur monatlich, 1 bis 28.</summary>
    public int MonthDay { get; set; }
    /// <summary>Beginn in Minuten ab Mitternacht, in der Zeitzone für Zeitpläne des Geräts.</summary>
    public int StartMinute { get; set; }
    public int Minutes { get; set; }
    /// <summary>Checks laufen gar nicht. Sonst laufen sie weiter und lösen nur nichts aus.</summary>
    public bool PauseChecks { get; set; }
    /// <summary>Jedes Gerät verlässt die Wartung, sobald es wieder da ist, spätestens zum Ende.</summary>
    public bool UntilBack { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Wer ein wiederkehrendes Fenster vorzeitig beendet, bekommt es erst beim nächsten Mal wieder.</summary>
    public DateTimeOffset? SkipUntilUtc { get; set; }
    /// <summary>Vor der Zeit beendet, oder alle Geräte sind wieder da.</summary>
    public DateTimeOffset? EndedUtc { get; set; }
    /// <summary>Beginn des Fensters, das zuletzt im Activity Feed stand.</summary>
    public DateTimeOffset? LastStartUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
    public List<MaintenanceWindowDeviceEntity> Devices { get; set; } = [];
}

/// <summary>Ein Gerät in einer Wartung (ab 0.97.2). Gilt sie für einen ganzen Kunden oder Standort, stehen hier nur Geräte, für die etwas anderes gilt. Genau eins von beiden ist gesetzt.</summary>
public sealed class MaintenanceWindowDeviceEntity
{
    public long Id { get; set; }
    public Guid WindowId { get; set; }
    public Guid? AgentId { get; set; }
    public Guid? NetworkDeviceId { get; set; }
    /// <summary>Seitdem gehört es nicht mehr dazu.</summary>
    public DateTimeOffset? LeftUtc { get; set; }
    /// <summary>Wer es herausgenommen hat, null = es war wieder online.</summary>
    public string? LeftBy { get; set; }
    /// <summary>Wie am Fenster, aber nur für dieses Gerät.</summary>
    public DateTimeOffset? SkipUntilUtc { get; set; }
    /// <summary>Seitdem fehlt es.</summary>
    public DateTimeOffset? AwayUtc { get; set; }
    /// <summary>Seitdem ist es wieder da.</summary>
    public DateTimeOffset? BackUtc { get; set; }

    public Guid Device => (AgentId ?? NetworkDeviceId)!.Value;
}
