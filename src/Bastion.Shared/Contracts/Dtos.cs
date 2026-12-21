namespace Bastion.Shared.Contracts;

public sealed record RegisterRequest(
    string EnrollmentToken,
    string Hostname,
    string OsPlatform,
    string AgentVersion,
    int ProtocolVersion);

public sealed record RegisterResponse(Guid AgentId, string AgentSecret);

public sealed record HeartbeatDto(DateTimeOffset AgentTimeUtc, TimeSpan Uptime);

public sealed record InventoryDto(
    string Hostname,
    string OsPlatform,
    string OsDescription,
    string OsVersion,
    string Architecture,
    string CpuModel,
    int CpuCores,
    long TotalMemoryBytes,
    string AgentVersion,
    string? RuntimeIdentifier = null);

/// <summary>Eckdaten des Servers, die der Agent beim Verbinden erhält.</summary>
/// <param name="UpdatePublicKey">Öffentlicher Ed25519-Schlüssel (Base64), mit dem der Server Updates signiert.</param>
public sealed record ServerInfoDto(string ServerVersion, string UpdatePublicKey);

/// <summary>Auftrag, eine Fernwartungssitzung über das Relay aufzubauen.</summary>
public sealed record RemoteDesktopRequest(Guid SessionId, string RequestedBy);

/// <summary>Angebot einer neuen Agent-Version. Die Signatur deckt Plattform, Version und SHA-256 des Pakets ab.</summary>
public sealed record UpdateOfferDto(string Version, string RuntimeIdentifier, string Sha256, long SizeBytes, string Signature);
