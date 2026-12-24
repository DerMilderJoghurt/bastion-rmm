namespace Bastion.Shared.Contracts;

/// <summary>Datensicherung (ab 0.79.0): Aufträge mit letztem Lauf und der Verlauf aller Läufe, den Bastion länger behält als das Programm selbst.</summary>
public static class BackupAreas
{
    public const string Jobs = "sys.backup", Runs = "sys.backupruns";
    /// <summary>So viele Läufe je Auftrag schickt der Agent, so lange und so viele behält der Server.</summary>
    public const int RunsPerJob = 50, KeepDays = 400, KeepRuns = 4000;
    public const string VeeamServer = "Veeam Backup & Replication", VeeamAgent = "Veeam Agent", Windows = "Windows-Sicherung";

    /// <summary>Arten zu starten: normal (inkrementell nach Plan), aktives Vollbackup, eigenständiges Vollbackup außerhalb der Kette.</summary>
    public static string? Mode(string mode) => mode switch { "normal" => "Normale Sicherung", "full" => "Aktives Vollbackup", "standalone" => "Eigenständiges Vollbackup", _ => null };
}

/// <summary>Eine Sicherung von Hand starten.</summary>
/// <param name="Type">Art des Auftrags in der Verwaltung des Programms, wie ihn der Agent gemeldet hat.</param>
public sealed record BackupStart(string Product, string? Id, string Name, string Mode, string? Type = null);

/// <summary>Läuft gerade. <paramref name="Percent"/> ist null, solange das Programm noch vorbereitet.</summary>
public sealed record BackupProgress(string Product, string? Id, string Name, int? Percent);
/// <param name="Loading">Die Verwaltung von Veeam antwortet noch nicht, gleich noch einmal fragen.</param>
public sealed record BackupProgressList(IReadOnlyList<BackupProgress> Jobs, bool Loading, string? Error = null);
