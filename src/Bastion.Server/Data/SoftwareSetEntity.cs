namespace Bastion.Server.Data;

/// <summary>Softwarepaket (ab 0.113.0): mehrere Programme unter einem Namen, auch aus verschiedenen Paketquellen. Konfigurationen, Jobs und Workflows nennen es „set:Kennung“.</summary>
public sealed class SoftwareSetEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Liste von <see cref="Packages.ConfigPackage"/> als JSON, nur mit Kennung und Name.</summary>
    public string ItemsJson { get; set; } = "[]";
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}
