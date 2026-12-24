namespace Bastion.Server.Data;

/// <summary>Ein Stück des Agent-Logs (ab 0.74.0), siehe <see cref="Agents.AgentLogs"/>.</summary>
public sealed class AgentLogEntity
{
    public long Id { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>Tag nach der Uhr des Geräts, wie im Namen seiner Datei.</summary>
    public DateOnly Day { get; set; }
    /// <summary>Wann die letzte Zeile ankam, bei nachgereichten Tagen das Ende des Tages.</summary>
    public DateTimeOffset AtUtc { get; set; }
    public int Lines { get; set; }
    /// <summary>Zeichen im ausgepackten Text.</summary>
    public int Size { get; set; }
    /// <summary>Größe von <see cref="Data"/>.</summary>
    public int Bytes { get; set; }
    /// <summary>UTF-8, mit GZip gepackt.</summary>
    public byte[] Data { get; set; } = [];
}
