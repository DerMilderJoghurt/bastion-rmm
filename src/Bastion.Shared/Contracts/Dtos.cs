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
    string AgentVersion);
