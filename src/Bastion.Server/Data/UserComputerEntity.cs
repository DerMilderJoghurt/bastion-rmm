namespace Bastion.Server.Data;

/// <summary>PC mit Agent, den ein Benutzer als eigenen verknüpft und dort bestätigt hat (ab 0.49.0). Von ihm aus gehen SSH, RDP und VPN.</summary>
public sealed class UserComputerEntity
{
    public Guid UserId { get; set; }
    public UserEntity User { get; set; } = null!;
    public Guid AgentId { get; set; }
    public AgentEntity Agent { get; set; } = null!;
    /// <summary>Windows-Konto, das am PC zugestimmt hat.</summary>
    public string Account { get; set; } = "";
    public DateTimeOffset ConfirmedUtc { get; set; }
}
