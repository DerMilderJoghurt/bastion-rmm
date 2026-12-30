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
    /// <summary>Danach schaltet Bastion die Zuweisung aus (ab 0.113.0), null = ohne Ende.</summary>
    public DateTimeOffset? EndsUtc { get; set; }

    /// <summary>Gilt für alle Kunden (auch Geräte ohne Standort). Sonst nur für <see cref="CustomerIds"/>.</summary>
    public bool AllCustomers { get; set; } = true;
    public List<Guid> CustomerIds { get; set; } = [];
    /// <summary>Nur bei genau einem Kunden: Standorte. Leer = alle Standorte des Kunden.</summary>
    public List<Guid> SiteIds { get; set; } = [];

    /// <summary>Filterbaum als JSON (<see cref="Assignments.FilterNode"/>).</summary>
    public string FilterJson { get; set; } = "{\"op\":\"and\",\"items\":[]}";
    /// <summary>
    /// Mehrere Regeln und „Sonst“ als JSON (<see cref="Assignments.AssignmentBranches"/>, ab 0.70.2). null = eine Regel mit dem Filter oben. Sonst
    /// fasst der Filter alle Regeln zusammen und wird beim Speichern neu berechnet.
    /// </summary>
    public string? RulesJson { get; set; }
    /// <summary>Tags der Zuweisung selbst, zum Ordnen der Liste (ab 0.70.2).</summary>
    public List<string> Tags { get; set; } = [];
    /// <summary>Tags, die alle betroffenen Geräte bekommen (ab 0.71.0 auch solche, die nicht in Tags stehen: „Nur vererben“), siehe <see cref="Customers.TagInheritance"/>.</summary>
    public List<string> InheritedTags { get; set; } = [];
    /// <summary>Ausnahmen als JSON (<see cref="Assignments.AssignmentException"/>, ab 0.70.2).</summary>
    public string? ExceptionsJson { get; set; }

    /// <summary>Die globalen Ausnahmen aus den Einstellungen gelten hier nicht (ab 0.70.2).</summary>
    public bool SkipGlobals { get; set; }

    /// <summary>Gesetzt = das ist die neue Fassung dieser Zuweisung, die erst auf Testgeräten gilt (ab 0.70.2). Sie steht in keiner Liste.</summary>
    public Guid? PilotOf { get; set; }
    /// <summary>Die Testgeräte, an der neuen und an der bisherigen Fassung. Auf ihnen gilt nur die neue, auf allen anderen nur die bisherige.</summary>
    public List<Guid> PilotDevices { get; set; } = [];
    /// <summary>An der neuen Fassung: Beginn, Dauer und wer es war (<see cref="Assignments.AssignmentPilot"/>).</summary>
    public string? PilotJson { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>Frühere Fassung einer Zuweisung (ab 0.70.2), damit sich eine Änderung zurückholen lässt.</summary>
public sealed class AssignmentVersionEntity
{
    public long Id { get; set; }
    public Guid AssignmentId { get; set; }
    public DateTimeOffset SavedUtc { get; set; }
    public string SavedBy { get; set; } = "";
    /// <summary>Was sich gegenüber der Fassung davor geändert hat.</summary>
    public string Summary { get; set; } = "";
    /// <summary>Stand des Editors nach dem Speichern, samt Aktionen.</summary>
    public string Json { get; set; } = "";
}
