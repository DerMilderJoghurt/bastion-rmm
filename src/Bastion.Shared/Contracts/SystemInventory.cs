namespace Bastion.Shared.Contracts;

/// <summary>
/// Abgleich des Inventars (Agent ab 0.78.0, Server ab 0.70.4): Der Agent schickt zuerst nur Prüfsummen je Bereich
/// (<see cref="IAgentHubServer.CompareInventory"/>). Der Server nennt die Bereiche, die er braucht, weil sie sich geändert haben, ihm fehlen
/// oder der volle Abgleich fällig ist. Nur die stehen danach im Inventar, die übrigen sind unverändert. Am Gerät muss dafür nichts gespeichert sein.
/// </summary>
/// <param name="Sums">Prüfsumme je Bereich.</param>
/// <param name="Reason">Siehe <see cref="InventoryReasons"/>.</param>
public sealed record InventorySyncDto(IReadOnlyDictionary<string, string> Sums, string Reason);

/// <summary>Bereiche des Inventars außerhalb von <see cref="InventoryDto.Snapshots"/>. Die übrigen heißen wie ihr Auftrag.</summary>
public static class InventorySections
{
    public const string Drives = "drives", Network = "network", Hardware = "hardware";
    /// <summary>Nur für <see cref="InventoryDto.Incomplete"/>: Grunddaten samt <see cref="InventoryDto.Details"/> und der Virenschutz im Zustand.</summary>
    public const string Details = "details", Security = "security";
}

/// <summary>
/// Teile der Karten am Gerät, die sich einzeln live abfragen lassen (Agent ab 0.84.0, <see cref="AgentActions.InventorySection"/>). Der Agent schickt nur diesen
/// Teil als Inventar mit <see cref="InventoryReasons.Section"/>, bevor er den Auftrag beantwortet. Alles andere bleibt am Server, wie es ist.
/// </summary>
public static class LiveSections
{
    public const string General = "general", Network = "network", Hardware = "hardware", Memory = "memory", Monitors = "monitors", Drives = "drives";
    /// <summary>Zustand: Neustart nötig, Virenschutz, fehlgeschlagene Dienste und Probleme des Agents (Agent ab 0.97.0).</summary>
    public const string Status = "status";
    public static readonly IReadOnlyList<string> All = [General, Network, Hardware, Memory, Monitors, Drives, Status];
}

/// <summary>Anlass eines Inventars.</summary>
public static class InventoryReasons
{
    public const string Start = "start", Connect = "connect", Schedule = "schedule", Request = "request", Updates = "updates", Shutdown = "shutdown", Section = "section";
}

/// <param name="Level">ok, warn, bad oder null = nur eine Angabe.</param>
public sealed record SystemFactDto(string Name, string Value, string? Level = null);
public sealed record RouteDto(string Target, string? Gateway, string? Interface, int? Metric);
public sealed record HostEntryDto(string Address, string Names);
public sealed record SystemNetworkDto(IReadOnlyList<string> Dns, IReadOnlyList<string> Suffixes, string? Proxy, IReadOnlyList<RouteDto> Routes, IReadOnlyList<HostEntryDto> Hosts);
/// <param name="Address">„Alle“ bei 0.0.0.0 und ::.</param>
/// <param name="Local">Nur vom Gerät selbst zu erreichen.</param>
public sealed record OpenPortDto(string Protocol, int Port, string Address, bool Local, string? Process);
/// <param name="Type">SMB, NFS oder AFP.</param>
public sealed record ShareDto(string Name, string? Path, string Type, string? Description, bool Hidden);
/// <param name="DefaultFor">Benutzer, für die er der Standarddrucker ist (ab 0.79.0). Windows merkt sich das je Benutzer.</param>
/// <param name="Address">IP-Adresse oder Name des Druckers im Netz (ab 0.79.0).</param>
/// <param name="Jobs">Aufträge in der Warteschlange (ab 0.79.0).</param>
/// <param name="Locked">Warum sich der Drucker nicht ändern lässt (ab 0.79.0).</param>
public sealed record PrinterDto(string Name, string? Driver, string? Port, bool Default, bool Shared, string? Status, string? DefaultFor = null, string? ShareName = null, string? Address = null,
    string? Location = null, string? Comment = null, int? Jobs = null, bool? Paused = null, string? Locked = null);
public sealed record DriverDto(string Name, string? Provider, string? Version, string? Date, string? Class);
/// <summary>Nur das öffentliche Zertifikat, nie der private Schlüssel.</summary>
/// <param name="HasKey">Der private Schlüssel liegt auf dem Gerät. null = unbekannt.</param>
/// <param name="Uses">Wer es gerade benutzt, zum Beispiel „IIS: Shop“ (ab 0.104.0). null = das Gerät weiß es nicht, leer = niemand.</param>
/// <param name="Renew"><see cref="CertificateRenew"/>, null = jemand muss es von Hand erneuern oder es ist unbekannt.</param>
/// <param name="RenewNote">Warum die Erneuerung scheitert.</param>
/// <param name="Ca">Zertifikat einer Zertifizierungsstelle, an ihm hängen andere.</param>
/// <param name="Key">Art und Länge des Schlüssels, zum Beispiel „RSA 2048“.</param>
public sealed record CertificateDto(string Subject, string Issuer, DateTimeOffset From, DateTimeOffset To, string Thumbprint, string Store, bool? HasKey, string? Names,
    IReadOnlyList<string>? Uses = null, string? Renew = null, string? RenewNote = null, bool? Ca = null, string? Key = null);

/// <summary>Zertifikate, die sich selbst erneuern (certbot, Caddy, win-acme, Remotedesktop).</summary>
public static class CertificateRenew
{
    public const string Auto = "auto", Failed = "failed";
}
/// <summary>Gleiche Meldungen zusammengefasst, mit Anzahl und dem letzten Zeitpunkt.</summary>
/// <param name="Level">critical, error oder warning.</param>
public sealed record SystemEventDto(DateTimeOffset Last, string Level, string Log, string Source, string? Id, string Message, int Count);
