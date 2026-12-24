namespace Bastion.Shared.Contracts;

/// <summary>Datensicherung (ab 0.79.0): Aufträge mit letztem Lauf und der Verlauf aller Läufe, den Bastion länger behält als das Programm selbst.</summary>
public static class BackupAreas
{
    public const string Jobs = "sys.backup", Runs = "sys.backupruns", Space = "sys.veeam";
    /// <summary>So viele Läufe je Auftrag schickt der Agent, so lange und so viele behält der Server.</summary>
    public const int RunsPerJob = 50, KeepDays = 400, KeepRuns = 4000;
    /// <summary>Ausführliche Angaben eines Laufs (ab 0.80.0): die einzelnen Maschinen und das Protokoll. Sie gehen nur auf Klick an die Seite.</summary>
    public const string Objects = "objects", Log = "log";
    /// <summary>So viele Läufe je Auftrag bekommen sie bei jeder Abfrage, und so viele Läufe je Gerät behält sie der Server.</summary>
    public const int DetailedPerJob = 3, KeepDetailed = 1000;
    public const string VeeamServer = "Veeam Backup & Replication", VeeamAgent = "Veeam Agent", Windows = "Windows-Sicherung";

    /// <summary>Arten zu starten: normal (inkrementell nach Plan), aktives Vollbackup, eigenständiges Vollbackup außerhalb der Kette.</summary>
    public static string? Mode(string mode) => mode switch { "normal" => "Normale Sicherung", "full" => "Aktives Vollbackup", "standalone" => "Eigenständiges Vollbackup", _ => null };
}

/// <summary>Eine Sicherung von Hand starten.</summary>
/// <param name="Type">Art des Auftrags in der Verwaltung des Programms, wie ihn der Agent gemeldet hat.</param>
public sealed record BackupStart(string Product, string? Id, string Name, string Mode, string? Type = null);

/// <summary>Läuft gerade. <paramref name="Percent"/> ist null, solange das Programm noch vorbereitet.</summary>
public sealed record BackupProgress(string Product, string? Id, string Name, int? Percent);

/// <summary>
/// Ab wann der Veeam Agent für Windows selbst vor wenig Platz warnt (ab 0.80.0). Beides sind Werte in der Registrierung, eine Oberfläche gibt es dafür bei Veeam nicht:
/// die Grenze am Sicherungsziel in Prozent und ein Schalter für die gesicherten Laufwerke. Dort warnt Veeam fest unter 2 GB. https://www.veeam.com/kb3123
/// </summary>
/// <param name="Target">Die Grenze am Ziel soll sich ändern.</param>
/// <param name="Percent">Neue Grenze, null = Vorgabe von Veeam.</param>
/// <param name="Disks">Warnung für die gesicherten Laufwerke an oder aus, null = bleibt.</param>
public sealed record VeeamSpaceOrder(bool Target, int? Percent, bool? Disks)
{
    /// <summary>Vorgabe von Veeam: https://helpcenter.veeam.com/docs/agentforwindows/userguide/viewing_events.html</summary>
    public const int Default = 10;
    /// <summary>Einen Schalter für das Ziel hat Veeam nicht. Als kleinste Grenze nennt der Hersteller 1 %, das steht hier für „aus“.</summary>
    public const int Min = 1, Max = 99;

    [System.Text.Json.Serialization.JsonIgnore] public string? Error => !Target && Disks is null ? "Du hast nichts geändert." : Target && Percent is < Min or > Max ? $"Möglich sind {Min} bis {Max} Prozent." : null;
    public static string TargetText(int? percent) => percent <= Min ? "Praktisch aus (unter 1 % frei)" : percent is { } p ? $"Unter {p} % frei" : $"Unter {Default} % frei (Vorgabe)";
    public static string DisksText(bool on) => on ? "An" : "Aus";
    public string Describe() => string.Join(" · ", new[] { Target ? $"Sicherungsziel: {TargetText(Percent)}" : null, Disks is { } on ? $"Gesicherte Laufwerke: {DisksText(on)}" : null }.OfType<string>());
}

/// <param name="Loading">Die Verwaltung von Veeam antwortet noch nicht, gleich noch einmal fragen.</param>
public sealed record BackupProgressList(IReadOnlyList<BackupProgress> Jobs, bool Loading, string? Error = null);
