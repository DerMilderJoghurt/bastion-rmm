namespace Bastion.Server.Data;

/// <summary>
/// Gespeicherter Stand eines Reiters der Geräteseite (Hyper-V, Terminalserver, Docker, Proxmox, Updates; ab 0.46.0),
/// je Gerät und Art eine Zeile. Kommt mit der Inventarisierung oder aus der letzten Live-Abfrage.
/// </summary>
public sealed class AgentSnapshotEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Kennung der Abfrage aus <see cref="Bastion.Shared.Contracts.AgentActions"/>, z. B. "docker.list".</summary>
    public string Kind { get; set; } = "";
    public string DataJson { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
}
