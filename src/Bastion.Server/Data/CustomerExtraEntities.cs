namespace Bastion.Server.Data;

/// <summary>Ansprechpartner beim Kunden (ab 0.44.0).</summary>
public sealed class CustomerContactEntity
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    /// <summary>Standort, für den der Ansprechpartner zuständig ist; leer = ganzer Kunde.</summary>
    public Guid? SiteId { get; set; }
    public string Name { get; set; } = "";
    public string Position { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Mobile { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Hauptansprechpartner (höchstens einer je Kunde).</summary>
    public bool IsPrimary { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Was Verknüpfungen von Kunden und Geräten gemeinsam haben, siehe <see cref="Customers.WebLinks"/>.</summary>
public interface ILinkEntity
{
    Guid Id { get; set; }
    string Title { get; set; }
    string Url { get; set; }
    string Description { get; set; }
    DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Verknüpfung eines Geräts zu einer Webseite (ab 0.70.2), mit Agent oder als Netzwerkgerät. Genau eine der beiden Kennungen ist gesetzt.</summary>
public sealed class DeviceLinkEntity : ILinkEntity
{
    public Guid Id { get; set; }
    public Guid? AgentId { get; set; }
    public Guid? NetworkDeviceId { get; set; }
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Verknüpfung des Kunden zu einer Webseite, z. B. Kundenportal oder Dokumentation (ab 0.44.0).</summary>
public sealed class CustomerLinkEntity : ILinkEntity
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Bild des Brandings (ab 0.70.3), höchstens eins je Art.</summary>
public sealed class BrandingImageEntity
{
    /// <summary>Siehe BrandImages.</summary>
    public string Kind { get; set; } = "";
    public string ContentType { get; set; } = "";
    public byte[] Data { get; set; } = [];
    public string Hash { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>Logo des Kunden für Berichte (ab 0.44.0). Eigene Tabelle, damit Kundenabfragen das Bild nicht mitladen.</summary>
public sealed class CustomerLogoEntity
{
    public Guid CustomerId { get; set; }
    public string ContentType { get; set; } = "";
    public byte[] Data { get; set; } = [];
    public DateTimeOffset UpdatedUtc { get; set; }
}
