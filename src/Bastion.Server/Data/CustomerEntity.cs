namespace Bastion.Server.Data;

/// <summary>Kunde. Alle Bezüge laufen über <see cref="Id"/>, der Name ist nur Anzeige und darf sich ändern.</summary>
public sealed class CustomerEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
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
    /// <summary>Firmendaten (Firmierung, Impressum, Register und Steuern) als JSON, siehe <see cref="Customers.CompanyData"/>.</summary>
    public string CompanyJson { get; set; } = "";

    public List<SiteEntity> Sites { get; set; } = [];
}
