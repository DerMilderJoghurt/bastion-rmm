namespace Bastion.Server.Data;

/// <summary>Was sich an einem Gerät geändert hat (ab 0.68.7), aus dem Vergleich zweier Inventare.</summary>
public sealed class DeviceChangeEntity
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>Wann Bastion es bemerkt hat, nicht wann es geschah.</summary>
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>software, hardware, users, ip, os oder bitlocker.</summary>
    public string Area { get; set; } = "";
    /// <summary>add, remove oder change.</summary>
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Before { get; set; }
    public string? After { get; set; }
}

/// <summary>Ergebnis eines Speedtests (ab 0.68.7).</summary>
public sealed class SpeedTestEntity
{
    /// <summary>Vergibt der Agent, damit derselbe Test nicht doppelt gespeichert wird.</summary>
    public string Id { get; set; } = "";
    public Guid AgentId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Siehe <see cref="Bastion.Shared.Contracts.SpeedTestTargets"/>.</summary>
    public string Target { get; set; } = "";
    /// <summary>Verbindungen zugleich, 1 = einzeln, 0 = nicht bekannt (Tests vor 0.68.8).</summary>
    public int Streams { get; set; }
    /// <summary>Bit pro Sekunde.</summary>
    public long? Down { get; set; }
    public long? Up { get; set; }
    public double? LatencyMs { get; set; }
    public long BytesDown { get; set; }
    public long BytesUp { get; set; }
    public string? Place { get; set; }
    public string? Error { get; set; }
    public string? RequestedBy { get; set; }
    /// <summary>In Bastion abgebrochen (ab 0.70.2), dann ohne Messwerte.</summary>
    public bool Cancelled { get; set; }
}
