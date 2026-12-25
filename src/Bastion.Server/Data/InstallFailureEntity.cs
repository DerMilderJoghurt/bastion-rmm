namespace Bastion.Server.Data;

/// <summary>Fehlgeschlagene Installation, Aktualisierung oder Deinstallation, die Bastion gestartet hat (ab 0.76.1).</summary>
public sealed class InstallFailureEntity
{
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Siehe <see cref="Shared.Contracts.InstallActions"/>.</summary>
    public string Action { get; set; } = "";
    /// <summary>Kennung des Pakets oder Eintrags, damit sich derselbe Schritt wiederholen lässt.</summary>
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Source { get; set; } = "";
    public string? Version { get; set; }
    public int? Code { get; set; }
    /// <summary>Exit-Code des Installationsprogramms, das winget gestartet hat.</summary>
    public int? Inner { get; set; }
    public string? Message { get; set; }
    /// <summary>Siehe <see cref="Shared.Contracts.InstallCauses"/>.</summary>
    public string Cause { get; set; } = "";
    /// <summary>Zeile aus dem Protokoll, die den Fehler nennt.</summary>
    public string? Detail { get; set; }
    /// <summary>Ausgabe und Protokoll, mit GZip gepackt.</summary>
    public byte[]? Log { get; set; }
    public string? JobId { get; set; }
    public bool AsUser { get; set; }
    /// <summary>Mit eigenen Parametern gestartet, die Bastion nicht aufhebt. Wiederholen geht dann nur am Gerät.</summary>
    public bool Custom { get; set; }
    /// <summary>Das Update stand damals in der Liste der offenen Updates. Fehlt es dort später, ist der Fall erledigt.</summary>
    public bool Listed { get; set; }
    public DateTimeOffset? FixedUtc { get; set; }
}
