namespace Bastion.Server.Data;

/// <summary>Standort eines Kunden. Geräte hängen über <see cref="AgentEntity.SiteId"/> an einem Standort.</summary>
public sealed class SiteEntity
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public CustomerEntity? Customer { get; set; }

    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Hauptsitz des Kunden (ab 0.40.0, höchstens einer je Kunde).</summary>
    public bool IsHeadquarters { get; set; }

    /// <summary>SHA-256 des Enrollment-Tokens dieses Standorts, zum Nachschlagen bei der Registrierung.</summary>
    public byte[] EnrollmentTokenHash { get; set; } = [];

    /// <summary>Token verschlüsselt (Data Protection), damit die Weboberfläche den Installationsbefehl erneut anzeigen kann.</summary>
    public string EnrollmentTokenProtected { get; set; } = "";

    public DateTimeOffset CreatedUtc { get; set; }

    public List<AgentEntity> Agents { get; set; } = [];
}
