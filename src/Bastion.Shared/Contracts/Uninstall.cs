namespace Bastion.Shared.Contracts;

/// <summary>
/// Einmaliger Beleg für eine begonnene Deinstallation (ab Agent 0.95.0). Mit ihm meldet das Gerät am Ende, dass der Agent weg ist oder was
/// geblieben ist. Zugangsdaten braucht es dafür nicht mehr, die sind dann schon gelöscht.
/// </summary>
public sealed record UninstallTicketDto(string Ticket);

/// <summary>Was nach der Deinstallation noch da ist oder sie verhindert hat.</summary>
public static class UninstallLeft
{
    /// <summary>Dienst oder Eintrag, der den Agent startet.</summary>
    public const string Service = "service";
    /// <summary>Der Agent selbst läuft noch.</summary>
    public const string Process = "process";
    public const string Program = "program";
    public const string Data = "data";
    /// <summary>Die Deinstallation hat gar nicht erst begonnen.</summary>
    public const string Start = "start";
    public const string Other = "other";
}

/// <param name="Detail">Pfad, Name oder Fehlertext dazu.</param>
public sealed record UninstallLeftDto(string Kind, string? Detail);

/// <summary>Ergebnis der Deinstallation, siehe <see cref="AgentProtocol.UninstalledPath"/>.</summary>
/// <param name="Ok">Der Agent ist weg und kann nicht mehr starten.</param>
/// <param name="Left">Was geblieben ist, auch bei Erfolg möglich, etwa ein Dienst, der erst mit dem nächsten Neustart verschwindet.</param>
/// <param name="Code">Womit das Skript geendet hat.</param>
/// <param name="Log">Ausgabe des Skripts und was beim Nachsehen auffiel.</param>
/// <param name="AtRestart">Den Rest der Ordner löscht Windows beim nächsten Neustart (ab Agent 0.95.1).</param>
public sealed record UninstallReportDto(Guid AgentId, string Ticket, bool Ok, IReadOnlyList<UninstallLeftDto>? Left = null, int? Code = null, string? Log = null, bool AtRestart = false);
