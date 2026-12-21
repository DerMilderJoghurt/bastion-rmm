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
    IReadOnlyList<DriveDto>? Drives = null,
    IReadOnlyList<NetworkAdapterDto>? Network = null);

/// <summary>Netzwerkkarte mit MAC-Adresse (für Wake-on-LAN) und IPv4-Adressen.</summary>
public sealed record NetworkAdapterDto(string Name, string Mac, IReadOnlyList<string> IPv4, bool Up);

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

/// <summary>
/// Auftrag an den Agent aus dem „…“-Menü der Geräteseite. Der Agent antwortet mit <see cref="AgentActionResult"/>.
/// </summary>
/// <param name="Kind">Siehe <see cref="AgentActions"/>.</param>
/// <param name="Args">Parameter je nach Auftrag (z. B. "delay", "message", "timezone", "macs", "lines").</param>
public sealed record AgentActionRequest(string Kind, IReadOnlyDictionary<string, string> Args, string RequestedBy);

/// <param name="Output">Optionaler Text, z. B. das Agent-Log.</param>
public sealed record AgentActionResult(bool Ok, string Message, string? Output = null);

public static class AgentActions
{
    /// <summary>Neustart: Args delay (Sekunden), message (optional).</summary>
    public const string Restart = "restart";
    /// <summary>Herunterfahren: Args wie <see cref="Restart"/>.</summary>
    public const string Shutdown = "shutdown";
    /// <summary>Benachrichtigung an angemeldete Benutzer: Args title, message, timeout (Sekunden).</summary>
    public const string Message = "message";
    /// <summary>Zeitzone setzen: Args timezone (IANA-ID, z. B. Europe/Berlin).</summary>
    public const string TimeZone = "timezone";
    /// <summary>Wake-on-LAN-Paket ins lokale Netz senden: Args macs (kommagetrennt).</summary>
    public const string WakeOnLan = "wol";
    /// <summary>Letzte Zeilen des Agent-Logs: Args lines.</summary>
    public const string Log = "log";
}
