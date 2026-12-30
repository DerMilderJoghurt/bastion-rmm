namespace Bastion.Server.Data;

/// <summary>Kunde. Alle Bezüge laufen über <see cref="Id"/>, der Name ist nur Anzeige und darf sich ändern.</summary>
public sealed class CustomerEntity : Customers.IMaintainable, Customers.ICommissioned
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Was die KI bei diesem Kunden beachten soll (ab 0.113.0). Ein Hinweis, kein Schutz.</summary>
    public string AiNotes { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    /// <summary>Zuletzt geändert (ab 0.40.0).</summary>
    public DateTimeOffset? UpdatedUtc { get; set; }

    // Stammdaten (ab 0.40.0). Leer = nicht angegeben.
    public string Number { get; set; } = "";
    public string Matchcode { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Website { get; set; } = "";
    public string Street { get; set; } = "";
    public string Zip { get; set; } = "";
    public string City { get; set; } = "";
    public string Country { get; set; } = "";
    /// <summary>Kunden-Tags, gelten für alle Geräte des Kunden (Filterfeld „Kunden-Tags“ in den Zuweisungen).</summary>
    public string[] Tags { get; set; } = [];
    /// <summary>Tags, die an Standorten und Geräten stehen (ab 0.71.0 auch solche, die nicht in Tags stehen: „Nur vererben“), siehe <see cref="Customers.TagInheritance"/> (ab 0.70.2).</summary>
    public string[] InheritedTags { get; set; } = [];
    /// <summary>Firmendaten (Firmierung, Impressum, Register und Steuern) als JSON, siehe <see cref="Customers.CompanyData"/>.</summary>
    public string CompanyJson { get; set; } = "";

    /// <summary>Wartungsmodus bis zu diesem Zeitpunkt (null = aus), gilt auch für alles darunter (ab 0.46.0).</summary>
    public DateTimeOffset? MaintenanceUntilUtc { get; set; }
    public string? MaintenanceNote { get; set; }
    public string? MaintenanceBy { get; set; }
    public DateTimeOffset? MaintenanceSetUtc { get; set; }
    /// <summary>Checks laufen in dieser Wartung nicht (ab 0.97.2).</summary>
    public bool MaintenancePaused { get; set; }
    /// <summary>Fenster, aus dem die Wartung kommt (ab 0.97.2).</summary>
    public Guid? MaintenanceWindowId { get; set; }

    /// <summary>Inbetriebnahme (ab 0.80.0), siehe <see cref="Customers.Commissioning"/>.</summary>
    public bool InSetup { get; set; }
    public DateTimeOffset? SetupUtc { get; set; }
    public string? SetupBy { get; set; }

    /// <summary>Wird gelöscht, sobald alle Agents darin weg sind (ab 0.98.0), siehe <see cref="Customers.PlaceDeletion"/>. null = nein.</summary>
    public DateTimeOffset? DeletionRequestedUtc { get; set; }
    public string? DeletionBy { get; set; }

    /// <summary>Eigene Regel für das Agent-Fenster als JSON (<see cref="Agents.InterfaceRule"/>; ab 0.54.0), null = erbt global.</summary>
    public string? AgentInterfaceJson { get; set; }
    /// <summary>Eigene Regel für die Fernwartung als JSON (<see cref="Remote.RemoteRule"/>; ab 0.65.0), null = erbt.</summary>
    public string? RemoteRuleJson { get; set; }
    /// <summary>Eigene Vorgaben für Microsoft Defender (ab 0.100.0), siehe <see cref="Bastion.Server.Defender.DefenderRule"/>. null = erbt alles.</summary>
    public string? DefenderRuleJson { get; set; }
    /// <summary>Eigene Regel für RustDesk als JSON (<see cref="RustDesk.RustDeskRule"/>; ab 0.62.0), null = erbt global.</summary>
    public string? RustDeskJson { get; set; }
    public List<SiteEntity> Sites { get; set; } = [];
}
