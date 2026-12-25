namespace Bastion.Server.Data;

/// <summary>Gesicherte Einstellungen einer OPNsense oder pfSense (ab 0.81.0), siehe <see cref="Agents.ConfigBackups"/>.</summary>
public sealed class ConfigBackupEntity
{
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>Wann Bastion den Stand geholt hat.</summary>
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Wann, von wem und womit die Einstellungen zuletzt geändert wurden, laut Firewall.</summary>
    public DateTimeOffset? ChangedUtc { get; set; }
    public string Title { get; set; } = "";
    public string? Account { get; set; }
    /// <summary>Version der Firewall zu diesem Zeitpunkt.</summary>
    public string? Version { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>Wer sie gesichert hat, null = Bastion von selbst.</summary>
    public string? CreatedBy { get; set; }
    /// <summary>config.xml, gepackt und verschlüsselt. Sie enthält Kennwörter und private Schlüssel.</summary>
    public byte[] Secret { get; set; } = [];
}
