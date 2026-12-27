namespace Bastion.Server.Data;

/// <summary>Ein KI-Programm, das sich selbst angemeldet hat (OAuth, RFC 7591, ab 0.95.0). Rechte hat es damit noch keine, die gibt erst <see cref="McpConnectionEntity"/>.</summary>
public sealed class McpClientEntity
{
    public Guid Id { get; set; }
    public string ClientId { get; set; } = "";
    /// <summary>So nennt sich das Programm selbst, geprüft ist das nicht.</summary>
    public string Name { get; set; } = "";
    /// <summary>Wohin es nach der Zustimmung zurückgeht, eine Adresse je Zeile.</summary>
    public string RedirectUris { get; set; } = "";
    /// <summary>SHA-256 des Geheimnisses, wenn das Programm eines wollte.</summary>
    public byte[]? SecretHash { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Ein verbundenes KI-Programm (ab 0.95.0). Es darf, was seine Rolle darf, aber nie mehr als der Benutzer, der zugestimmt hat.</summary>
public sealed class McpConnectionEntity
{
    public Guid Id { get; set; }
    /// <summary>Vergibt der Benutzer (ab 0.95.2). Steht im Activity Feed, deshalb eindeutig.</summary>
    public string Name { get; set; } = "";
    /// <summary>So nennt sich das Programm selbst (ab 0.95.2). Leer, wenn es vorher verbunden wurde und nicht mehr feststeht.</summary>
    public string Program { get; set; } = "";
    public string ClientId { get; set; } = "";
    /// <summary>Rechner, zu dem die Zustimmung zurückging, etwa claude.ai.</summary>
    public string Target { get; set; } = "";
    public Guid UserId { get; set; }
    public UserEntity? User { get; set; }
    public Guid RoleId { get; set; }
    public RoleEntity? Role { get; set; }
    /// <summary>Darf einzelne Änderungen ohne Plan ausführen, siehe McpDirect.</summary>
    public bool DirectChanges { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }
    public string LastIp { get; set; } = "";
    public long Uses { get; set; }
    public List<McpTokenEntity> Tokens { get; set; } = [];
}

/// <summary>Zugangs- oder Erneuerungs-Token einer Verbindung.</summary>
public sealed class McpTokenEntity
{
    public Guid Id { get; set; }
    public Guid ConnectionId { get; set; }
    public McpConnectionEntity? Connection { get; set; }
    /// <summary>true = damit holt sich das Programm neue Tokens, false = damit fragt es an.</summary>
    public bool Refresh { get; set; }
    /// <summary>SHA-256 des ganzen Tokens.</summary>
    public byte[] Hash { get; set; } = [];
    public DateTimeOffset ExpiresUtc { get; set; }
    /// <summary>Wann ein Erneuerungs-Token eingelöst wurde. Kommt es viel später noch einmal, hat es jemand kopiert.</summary>
    public DateTimeOffset? UsedUtc { get; set; }
}
