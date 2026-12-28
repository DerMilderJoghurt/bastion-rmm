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

/// <summary>Computer eines Benutzers, auf dem nur „Bastion Connect“ ist, kein Agent (ab 0.108.0). Das Programm trägt sich nach der Installation selbst ein.</summary>
public sealed class UserConnectEntity
{
    public const int MaxName = 128, MaxVersion = 32;

    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public UserEntity User { get; set; } = null!;
    public string Name { get; set; } = "";
    /// <summary>windows, linux oder macos.</summary>
    public string System { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>SHA-256 des Schlüssels, den sich das Programm bei der Installation ausgedacht hat. Er erlaubt nichts, an ihm erkennt Bastion nur den Computer wieder.</summary>
    public byte[] KeyHash { get; set; } = [];
    /// <summary>Download, mit dem es sich eingetragen hat. Er gilt für einen Computer.</summary>
    public Guid? SetupId { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset LastUsedUtc { get; set; }
}
