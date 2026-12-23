namespace Bastion.Extensions;

// Schnittstelle zwischen dem Agent und einer Erweiterung (ab Agent 0.69.0). Erweiterungen sind fertig übersetzt und bleiben über
// viele Versionen von Bastion installiert. Deshalb hier nichts ändern oder ergänzen, auch keine Parameter der Datensätze. Braucht es
// mehr, kommt eine zweite Schnittstelle daneben und ExtensionPackage.Api steigt. ExtensionTests prüft das.

/// <summary>Paket einer Quelle. Available leer = aktuell oder unbekannt.</summary>
public sealed record SourcePackage(string Id, string Name, string Version, string? Available, string? Description);

/// <summary>Installiertes Programm aus der Software-Liste des Geräts.</summary>
/// <param name="AllUsers">Für alle Benutzer installiert.</param>
/// <param name="UpdatedElsewhere">Eine andere Quelle, z. B. winget, hält das Programm schon aktuell.</param>
public sealed record SourceProgram(string Id, string Name, string? Version, string? Publisher, bool AllUsers, bool UpdatedElsewhere);

/// <summary>Programm und das passende Paket der Quelle.</summary>
/// <param name="Program">Kennung aus <see cref="SourceProgram.Id"/>.</param>
/// <param name="Latest">Neueste Version des Pakets, leer = unbekannt.</param>
/// <param name="Sure">Das Paket ist sicher dasselbe Programm.</param>
/// <param name="Newer">Das Paket ist neuer als das Programm.</param>
/// <param name="Managed">Das Programm kam schon über diese Quelle.</param>
public sealed record SourceMatch(string Program, string Package, string Name, string? Installed, string Latest, bool Sure, bool Newer, bool Managed, string? Title);

/// <param name="Note">Hinweis für den Techniker, wenn der Abgleich nicht vollständig war.</param>
public sealed record SourceComparison(IReadOnlyList<SourceMatch> Matches, string? Note);

/// <summary>Aufruf der Paketverwaltung. OkCodes: Exit-Codes, die Erfolg bedeuten.</summary>
public sealed record SourceCommand(string File, IReadOnlyList<string> Arguments, IReadOnlyList<int> OkCodes);

public sealed record SourceResult(int ExitCode, string Output);

/// <summary>Was der Agent einer Paketquelle bereitstellt.</summary>
public interface IPackageHost
{
    /// <summary>Eigener Ordner der Erweiterung auf dem Gerät.</summary>
    string DataDirectory { get; }
    /// <summary>Startet ein Programm. Mit log steht die Ausgabe auch im Reiter „Updates“.</summary>
    Task<SourceResult> RunAsync(string file, IReadOnlyList<string> arguments, TimeSpan timeout, bool log);
    /// <summary>Führt ein Skript in Windows PowerShell aus. Output ist die Ausgabe, bei einem Fehler die Fehlermeldung.</summary>
    Task<SourceResult> PowerShellAsync(string script, TimeSpan timeout);
    /// <summary>Liest die installierten Programme neu ein.</summary>
    IReadOnlyList<SourceProgram> Programs();
    /// <summary>Text neben dem Fortschrittsbalken.</summary>
    void Progress(string text);
    /// <summary>Zeile für die Ausgabe im Reiter „Updates“.</summary>
    void Log(string text);
}

/// <summary>Eine Paketverwaltung, die der Agent über eine Erweiterung nutzt. Die Klasse braucht einen Konstruktor ohne Parameter.</summary>
public interface IPackageSource
{
    /// <summary>Version der Paketverwaltung auf diesem Gerät, null = nicht installiert.</summary>
    string? InstalledVersion { get; }
    /// <summary>Richtet die Paketverwaltung ein. Gibt die Fehlermeldung zurück oder null.</summary>
    Task<string?> SetupAsync(IPackageHost host);
    /// <summary>Installierte Pakete, veraltete mit <see cref="SourcePackage.Available"/>.</summary>
    Task<IReadOnlyList<SourcePackage>> ListAsync(IPackageHost host);
    Task<IReadOnlyList<SourcePackage>> SearchAsync(IPackageHost host, string text);
    Task<IReadOnlyList<string>> VersionsAsync(IPackageHost host, string package);
    /// <param name="verb">install, upgrade oder uninstall.</param>
    /// <param name="version">Bestimmte Version, null = die neueste.</param>
    SourceCommand? Command(string verb, string package, string? version, IReadOnlyList<string> more);
    /// <summary>Vergleicht die Programme des Geräts mit den Paketen der Quelle.</summary>
    Task<SourceComparison> CompareAsync(IPackageHost host, IReadOnlyList<SourcePackage> packages);
    /// <summary>Übernimmt ein vorhandenes Programm in die Paketverwaltung. Gibt die Fehlermeldung zurück oder null.</summary>
    Task<string?> AdoptAsync(IPackageHost host, string package, IReadOnlyList<SourcePackage> packages);
}
