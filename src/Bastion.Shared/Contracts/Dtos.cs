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
    string? RuntimeIdentifier = null,
    SystemDetailsDto? Details = null,
    IReadOnlyList<DriveDto>? Drives = null);

/// <summary>Weitere Angaben zum Gerät. Alles optional, je nach Plattform und Rechten.</summary>
/// <param name="DeviceType">"Server", "Workstation" oder "Laptop".</param>
/// <param name="LastUser">Aktuell angemeldeter Benutzer an der Konsole, leer wenn niemand.</param>
public sealed record SystemDetailsDto(
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    string? Domain,
    string? DeviceType,
    string? LastUser,
    DateTimeOffset? BootTimeUtc,
    string? OsBuild,
    string? OsDisplayVersion,
    string? TimeZone);

/// <summary>Ein festes Laufwerk bzw. Dateisystem.</summary>
public sealed record DriveDto(string Name, string? Label, string? Format, long TotalBytes, long FreeBytes, bool IsSystem);

/// <summary>Eckdaten des Servers, die der Agent beim Verbinden erhält.</summary>
/// <param name="UpdatePublicKey">Öffentlicher Ed25519-Schlüssel (Base64), mit dem der Server Updates signiert.</param>
public sealed record ServerInfoDto(string ServerVersion, string UpdatePublicKey);

/// <summary>Auftrag, eine Fernwartungssitzung über das Relay aufzubauen.</summary>
public sealed record RemoteDesktopRequest(Guid SessionId, string RequestedBy);

/// <summary>Angebot einer neuen Agent-Version. Die Signatur deckt Plattform, Version und SHA-256 des Pakets ab.</summary>
public sealed record UpdateOfferDto(string Version, string RuntimeIdentifier, string Sha256, long SizeBytes, string Signature);
