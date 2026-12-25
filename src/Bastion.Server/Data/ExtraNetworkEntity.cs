namespace Bastion.Server.Data;

/// <summary>
/// Weiteres Netz, das die Geräte eines Kunden oder Standorts oder ein einzelnes Gerät erreichen (ab 0.80.0), siehe <see cref="Remote.ExtraNets"/>.
/// Genau eine der drei Kennungen ist gesetzt.
/// </summary>
public sealed class ExtraNetworkEntity
{
    public Guid Id { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? SiteId { get; set; }
    public Guid? AgentId { get; set; }
    /// <summary>Zum Beispiel 10.20.0.0/24.</summary>
    public string Net { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Kein eigener Eintrag, sondern: Dieses geerbte Netz gilt hier und darunter nicht.</summary>
    public bool Off { get; set; }
    public string By { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}
