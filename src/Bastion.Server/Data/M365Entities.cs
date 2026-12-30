namespace Bastion.Server.Data;

/// <summary>Ein Microsoft 365, das mit einem Kunden verbunden ist (ab 0.115.0). Ein Kunde darf mehrere haben. Bastion liest nur, siehe <see cref="Microsoft365.M365Reader"/>.</summary>
public sealed class M365TenantEntity
{
    public const int DefaultHours = 6;

    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public CustomerEntity? Customer { get; set; }
    /// <summary>Eigener Name in Bastion. Am Anfang der Name der Organisation.</summary>
    public string Name { get; set; } = "";
    /// <summary>Kennung des Verzeichnisses bei Microsoft. Jedes gibt es in Bastion nur einmal.</summary>
    public string Directory { get; set; } = "";
    public string Organization { get; set; } = "";
    /// <summary>Standarddomain, z. B. example.com.</summary>
    public string Domain { get; set; } = "";
    /// <summary>Anwendung, mit der sich Bastion dort anmeldet, und ihr Dienstprinzipal. Ohne Dienstprinzipal hat sie jemand von Hand angelegt.</summary>
    public string App { get; set; } = "";
    public string Service { get; set; } = "";
    /// <summary>Verschlüsselt: Zertifikat mit Schlüssel oder ein Geheimnis von Hand. Geht nie nach außen.</summary>
    public string Secret { get; set; } = "";
    public DateOnly? SecretUntil { get; set; }
    /// <summary>Auch Weiterleitungen lesen, die direkt am Postfach stehen. Das geht nur über Exchange.</summary>
    public bool Exchange { get; set; }
    public int IntervalHours { get; set; } = DefaultHours;
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    /// <summary>Zuletzt verbunden oder erneuert, und welches Konto dabei bei Microsoft angemeldet war.</summary>
    public DateTimeOffset ConnectedUtc { get; set; }
    public string ConnectedAs { get; set; } = "";
    /// <summary>Zuletzt versucht zu lesen. null = noch nie.</summary>
    public DateTimeOffset? ReadUtc { get; set; }
    /// <summary>Die Anmeldung geht nicht mehr. null = alles gut.</summary>
    public string? Error { get; set; }
    public DateTimeOffset? ErrorSinceUtc { get; set; }
}

/// <summary>Letzter Stand eines Bereichs, siehe <see cref="Microsoft365.M365Areas"/>.</summary>
public sealed class M365AreaEntity
{
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = "";
    public string DataJson { get; set; } = "{}";
    /// <summary>Von wann die Daten sind. null = noch nie gelesen.</summary>
    public DateTimeOffset? AtUtc { get; set; }
    public DateTimeOffset TriedUtc { get; set; }
    /// <summary>Warum der letzte Versuch nicht ging. Die Daten darunter bleiben dann stehen.</summary>
    public string? Problem { get; set; }
}
