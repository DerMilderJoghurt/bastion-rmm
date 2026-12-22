namespace Bastion.Server.Data;

/// <summary>
/// Zuweisungs-Regel (ab 0.28.0): wählt Geräte aus. Was auf den Geräten passiert, legt das Check-Paket, der Job
/// oder die Richtlinie fest, die die Regel verwendet.
/// </summary>
public sealed class AssignmentRuleEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>0–1000, Standard 100. Bei Konflikten gewinnt die höhere Priorität.</summary>
    public int Priority { get; set; } = 100;
    /// <summary>Schlüssel aus <see cref="Assignments.AssignmentFilter.Types"/>.</summary>
    public string Type { get; set; } = "all";
    public bool Active { get; set; } = true;

    /// <summary>Gilt für alle Kunden (auch Geräte ohne Standort). Sonst nur für <see cref="CustomerIds"/>.</summary>
    public bool AllCustomers { get; set; } = true;
    public List<Guid> CustomerIds { get; set; } = [];
    /// <summary>Nur bei genau einem Kunden: Standorte. Leer = alle Standorte des Kunden.</summary>
    public List<Guid> SiteIds { get; set; } = [];

    /// <summary>Filterbaum als JSON (<see cref="Assignments.FilterNode"/>).</summary>
    public string FilterJson { get; set; } = "{\"op\":\"and\",\"items\":[]}";

    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
}
