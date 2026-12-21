namespace Bastion.Server.Data;

/// <summary>Kunde. Alle Bezüge laufen über <see cref="Id"/>, der Name ist nur Anzeige und darf sich ändern.</summary>
public sealed class CustomerEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }

    public List<SiteEntity> Sites { get; set; } = [];
}
