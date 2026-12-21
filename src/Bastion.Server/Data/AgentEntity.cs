namespace Bastion.Server.Data;

public sealed class AgentEntity
{
    public Guid Id { get; set; }

    /// <summary>SHA-256 des Agent-Geheimnisses. Das Geheimnis selbst wird nie gespeichert.</summary>
    public byte[] SecretHash { get; set; } = [];

    /// <summary>Standort des Geräts (und damit der Kunde). Leer: noch nicht zugeordnet.</summary>
    public Guid? SiteId { get; set; }
    public SiteEntity? Site { get; set; }

    public string Hostname { get; set; } = "";
    public string OsPlatform { get; set; } = "";
    public string OsDescription { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string Architecture { get; set; } = "";
    public string CpuModel { get; set; } = "";
    public int CpuCores { get; set; }
    public long TotalMemoryBytes { get; set; }
    public string AgentVersion { get; set; } = "";

    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastSeenUtc { get; set; }
    public DateTimeOffset? LastInventoryUtc { get; set; }
    public string? LastRemoteIp { get; set; }

    /// <summary>
    /// Gesetzt, wenn das Gerät entfernt und der Agent deinstalliert werden soll. Der Agent bekommt den
    /// Auftrag beim nächsten Verbinden; meldet er sich nicht, löscht der Server den Eintrag nach der Frist.
    /// </summary>
    public DateTimeOffset? RemovalRequestedUtc { get; set; }

    // ---- Erweitertes Inventar (ab 0.6.0) ----
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }
    public string? Domain { get; set; }
    /// <summary>"Server", "Workstation" oder "Laptop".</summary>
    public string? DeviceType { get; set; }
    /// <summary>Zuletzt an der Konsole angemeldeter Benutzer (bleibt stehen, wenn sich niemand mehr anmeldet).</summary>
    public string? LastUser { get; set; }
    public DateTimeOffset? LastUserSeenUtc { get; set; }
    public DateTimeOffset? BootTimeUtc { get; set; }
    public string? OsBuild { get; set; }
    public string? OsDisplayVersion { get; set; }
    public string? TimeZone { get; set; }
    /// <summary>Laufwerke als JSON (Liste von DriveDto).</summary>
    public string? DrivesJson { get; set; }

    // ---- Vom Admin gepflegt ----
    public string Notes { get; set; } = "";
    public List<string> Tags { get; set; } = [];
}
