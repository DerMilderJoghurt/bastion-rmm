namespace Bastion.Server.Data;

/// <summary>Zugang zur API (ab 0.93.0). Ein Key darf, was seine Rolle darf.</summary>
public sealed class ApiKeyEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid RoleId { get; set; }
    public RoleEntity? Role { get; set; }
    /// <summary>Anfang des Keys, daran erkennt man ihn in der Liste. Bastion findet ihn darüber.</summary>
    public string Prefix { get; set; } = "";
    /// <summary>SHA-256 des ganzen Keys. Er enthält 256 Bit Zufall, ein Kennwort-Hash wäre unnötig langsam.</summary>
    public byte[] Hash { get; set; } = [];
    /// <summary>Der Key selbst, mit Data Protection verschlüsselt, für „Anzeigen“. Nach dem Widerrufen null.</summary>
    public string? Sealed { get; set; }

    /// <summary>null = unbegrenzt gültig.</summary>
    public DateTimeOffset? ExpiresUtc { get; set; }
    /// <summary>Erlaubte Adressen und Netze, eine je Zeile; leer = von überall.</summary>
    public string AllowedIps { get; set; } = "";
    /// <summary>Sprache der Antworten; null = wie im Aufruf gewünscht, sonst die Vorgabe.</summary>
    public string? Language { get; set; }
    /// <summary>Von Hand ausgeschaltet, lässt sich wieder einschalten.</summary>
    public bool Disabled { get; set; }
    /// <summary>In dieser Zeit gilt der Key nicht. Jede Seite für sich ist möglich.</summary>
    public DateTimeOffset? PauseFromUtc { get; set; }
    public DateTimeOffset? PauseUntilUtc { get; set; }
    /// <summary>Wochentage und Uhrzeiten, zu denen der Key gilt, siehe ApiKeyWindow; null = immer.</summary>
    public string? WindowsJson { get; set; }

    /// <summary>Darf über den MCP-Server einzelne Änderungen ohne Plan ausführen, siehe McpDirect. Die REST-API kennt keine Pläne.</summary>
    public bool DirectChanges { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset? LastUsedUtc { get; set; }
    public string LastIp { get; set; } = "";
    public long Uses { get; set; }
    /// <summary>Endgültig ungültig.</summary>
    public DateTimeOffset? RevokedUtc { get; set; }
    public string RevokedBy { get; set; } = "";
}
