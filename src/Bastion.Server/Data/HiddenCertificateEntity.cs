namespace Bastion.Server.Data;

/// <summary>Zertifikat, das jemand auf einem Gerät ausgeblendet hat (ab 0.104.0). Es zählt nirgends mehr mit, bis es wieder eingeblendet wird. Ein neues hat einen anderen Fingerabdruck.</summary>
public sealed class HiddenCertificateEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Fingerabdruck in Großbuchstaben.</summary>
    public string Thumbprint { get; set; } = "";
    public string Reason { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}
