namespace Bastion.Server.Data;

/// <summary>Standort eines Kunden. Geräte hängen über <see cref="AgentEntity.SiteId"/> an einem Standort.</summary>
public sealed class SiteEntity : Customers.IMaintainable, Customers.ICommissioned
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public CustomerEntity? Customer { get; set; }

    public string Name { get; set; } = "";
    /// <summary>Ganze Anschrift in einer Zeile für Karte, Suche und Listen, entsteht seit 0.76.0 beim Speichern aus den einzelnen Angaben.</summary>
    public string Address { get; set; } = "";
    public string Street { get; set; } = "";
    /// <summary>Adresszusatz, zum Beispiel Gebäude oder Etage.</summary>
    public string AddressExtra { get; set; } = "";
    public string Zip { get; set; } = "";
    public string City { get; set; } = "";
    public string Country { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Eigene Tags des Standorts (ab 0.70.2).</summary>
    public string[] Tags { get; set; } = [];
    /// <summary>Tags, die an den Geräten stehen (ab 0.71.0 auch solche, die nicht in Tags stehen: „Nur vererben“), siehe <see cref="Customers.TagInheritance"/>.</summary>
    public string[] InheritedTags { get; set; } = [];
    /// <summary>Hauptsitz des Kunden (ab 0.40.0, höchstens einer je Kunde).</summary>
    public bool IsHeadquarters { get; set; }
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

    /// <summary>Eigene Regel für das Agent-Fenster als JSON (InterfaceRule; ab 0.64.0), null = erbt.</summary>
    public string? AgentInterfaceJson { get; set; }
    /// <summary>Eigene Regel für die Fernwartung als JSON (<see cref="Remote.RemoteRule"/>; ab 0.65.0), null = erbt.</summary>
    public string? RemoteRuleJson { get; set; }
    /// <summary>Eigene Vorgaben für Microsoft Defender (ab 0.100.0), siehe <see cref="Bastion.Server.Defender.DefenderRule"/>. null = erbt alles.</summary>
    public string? DefenderRuleJson { get; set; }

    /// <summary>SHA-256 des Enrollment-Tokens dieses Standorts, zum Nachschlagen bei der Registrierung.</summary>
    public byte[] EnrollmentTokenHash { get; set; } = [];

    /// <summary>Token verschlüsselt (Data Protection), damit die Weboberfläche den Installationsbefehl erneut anzeigen kann.</summary>
    public string EnrollmentTokenProtected { get; set; } = "";

    public DateTimeOffset CreatedUtc { get; set; }

    public List<AgentEntity> Agents { get; set; } = [];
}
