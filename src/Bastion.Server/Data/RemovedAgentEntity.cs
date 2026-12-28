namespace Bastion.Server.Data;

/// <summary>
/// Ein Gerät, das mit seinem Kunden oder Standort gelöscht wurde, bevor sich der Agent deinstalliert hat (ab 0.98.0). Meldet sich der Agent
/// noch einmal, bekommt er den Auftrag dazu. Nur wer hier steht, bekommt ihn: Einen Agent, den Bastion nicht kennt, weist es wie immer nur ab.
/// Siehe <see cref="Agents.RemovedAgents"/>.
/// </summary>
public sealed class RemovedAgentEntity
{
    /// <summary>Id des gelöschten Geräts.</summary>
    public Guid Id { get; set; }
    public byte[] SecretHash { get; set; } = [];
    public string Hostname { get; set; } = "";
    /// <summary>„Kunde · Standort“, wie sie beim Löschen hießen.</summary>
    public string Place { get; set; } = "";
    public string RemovedBy { get; set; } = "";
    public DateTimeOffset RemovedUtc { get; set; }

    public DateTimeOffset? UninstallStartedUtc { get; set; }
    /// <summary>SHA-256 des Belegs, mit dem das Gerät das Ergebnis meldet.</summary>
    public byte[]? UninstallTicketHash { get; set; }
    public int UninstallTries { get; set; }
}
