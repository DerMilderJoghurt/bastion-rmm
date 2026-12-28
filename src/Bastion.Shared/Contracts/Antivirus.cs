using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Reiter „Virenscanner“ (ab 0.100.0): alle erkannten Virenscanner, dazu alles zu Microsoft Defender.</summary>
/// <param name="Searched">Wo der Agent gesucht hat und was er dort fand, für „Kein Virenscanner erkannt“.</param>
/// <param name="Server">Windows Server: Dort gibt es kein Sicherheitscenter.</param>
/// <param name="Doubled">Zwei Virenscanner prüfen gleichzeitig: Name des anderen neben Defender.</param>
public sealed record AntivirusStateDto(IReadOnlyList<AvProductDto> Products, DefenderStateDto? Defender = null, IReadOnlyList<AvThreatDto>? Threats = null, IReadOnlyList<string>? Searched = null, bool Server = false, string? Doubled = null, AvScanDto? Scan = null);

/// <summary>Ein Virenscanner.</summary>
/// <param name="State">active, running (Dienst und Treiber laufen, mehr ist nicht bekannt), passive, off, demand (prüft nur auf Anfrage), rest (Eintrag ohne Programm) oder missing (nicht installiert).</param>
/// <param name="Realtime">Echtzeitschutz, null = nicht bekannt.</param>
/// <param name="Source">Woher die Angaben kommen.</param>
/// <param name="Why">Erklärung zum Zustand.</param>
/// <param name="Can">Was sich aus Bastion starten lässt: scan, update.</param>
/// <param name="Facts">Weitere Angaben, Bezeichnung und Wert.</param>
public sealed record AvProductDto(string Id, string Name, string? Maker, string? Version, string State, bool? Realtime = null, string? Definitions = null, DateTimeOffset? DefinitionsUtc = null, bool? Outdated = null, string? Source = null, string? Why = null,
    IReadOnlyList<string>? Can = null, IReadOnlyList<AvFactDto>? Facts = null);

public sealed record AvFactDto(string Label, string Value);

/// <summary>Microsoft Defender Antivirus.</summary>
/// <param name="Mode">Normal, Passive Mode, EDR Block Mode, SxS Passive Mode oder Not running.</param>
/// <param name="Values">Schlüssel aus <see cref="DefenderSettings"/> → Wert. Was es auf diesem Gerät nicht gibt, fehlt.</param>
/// <param name="Locks">Schlüssel → policy, intune oder tamper: Hier lässt sich der Wert nicht (oder nicht abschwächen) ändern.</param>
/// <param name="PausedUntil">Echtzeitschutz ist auf Zeit aus und kommt dann von selbst wieder.</param>
/// <param name="Exclusions">Eigene Ausnahmen am Gerät als „Art|Wert“, ohne die aus einer Richtlinie.</param>
public sealed record DefenderStateDto(bool Enabled, string? Mode, bool? Tamper, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string>? Locks = null, DateTimeOffset? QuickUtc = null, DateTimeOffset? FullUtc = null,
    DateTimeOffset? PausedUntil = null, bool Restart = false, IReadOnlyList<string>? Exclusions = null, string? CentralOnly = null);

/// <param name="Id">Kennung des Funds am Gerät.</param>
/// <param name="Threat">Nummer der Schadsoftware bei Microsoft.</param>
/// <param name="Severity">1 niedrig, 2 mittel, 4 hoch, 5 schwerwiegend, 0 unbekannt.</param>
/// <param name="State">open, quarantine, removed, cleaned, blocked, allowed oder gone (Defender sagt nur, dass die Bedrohung nicht mehr aktiv ist, ab Agent 0.103.2).</param>
/// <param name="Files">Dateien, ohne Herkunft. Siehe <see cref="Tidy"/>.</param>
/// <param name="By">Wodurch gefunden.</param>
/// <param name="Error">Fehlercode, wenn die letzte Aktion scheiterte.</param>
/// <param name="Allow">listed = bei Defender als zugelassen eingetragen, ignored = eingetragen, aber Defender hat sie danach trotzdem gesperrt, null = nicht zugelassen (ab Agent 0.103.1).</param>
/// <param name="Origin">Von dieser Adresse kam die Datei, ohne Abfrage und Anmeldung (ab 0.106.0).</param>
public sealed partial record AvThreatDto(string Id, string Threat, string Name, int Severity, DateTimeOffset? FoundUtc, string State, IReadOnlyList<string> Files, string? User = null, string? Process = null, string? By = null, string? Error = null, DateTimeOffset? ChangedUtc = null, string? Allow = null, string? Origin = null)
{
    public const string Listed = "listed", Ignored = "ignored";

    /// <summary>
    /// Bei Downloads nennt Defender „Pfad|Adresse|Einzelheiten“. In der Abfrage der Adresse stehen oft Signatur und Token, die niemand speichern darf. Übrig bleiben Pfad und Adresse ohne Abfrage.
    /// Der Agent räumt vor dem Senden auf, der Server noch einmal, weil ältere Agents alles schicken.
    /// </summary>
    public AvThreatDto Tidy()
    {
        List<string> files = [];
        var origin = Origin;
        foreach (var file in Files ?? [])
        {
            var at = file.IndexOf('|', StringComparison.Ordinal);
            // Unter Linux darf ein Dateiname den Strich enthalten.
            var split = at >= 0 && (file.Contains("://", StringComparison.Ordinal) || file[(at + 1)..].StartsWith("pid:", StringComparison.Ordinal));
            if (split && file[(at + 1)..].Split('|').FirstOrDefault(p => p.Contains("://", StringComparison.Ordinal)) is { } url) origin ??= url;
            files.Add(Plain(split ? file[..at] : file));
        }
        return this with { Files = [.. files.Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(20)], Origin = origin is null ? null : Plain(origin) };
    }

    /// <summary>Kürzt jede Adresse im Text um Anmeldung, Abfrage und Sprungmarke.</summary>
    public static string Plain(string text) => Address().Replace(text, "$1$2");

    [GeneratedRegex("""(\b[a-z][a-z0-9+.-]*://)(?:[^/\s|?#"']*@)?([^\s|?#"']*)(?:[?#][^\s|"']*?(?=[,;]?(?:[\s|"']|$)))?""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Address();
}

/// <summary>Laufende oder zuletzt aus Bastion gestartete Prüfung.</summary>
/// <param name="Kind">quick, full, path, update oder offline (Prüfung beim Neustart, ab Agent 0.103.2, steht erst danach da).</param>
/// <param name="Result">Antwort in Worten, null = läuft noch.</param>
public sealed record AvScanDto(string Product, string Kind, DateTimeOffset StartedUtc, string? Path = null, DateTimeOffset? EndedUtc = null, string? Result = null, bool Ok = true);

/// <summary>Auftrag „Prüfung starten“ oder „Definitionen aktualisieren“.</summary>
/// <param name="Product">Kennung aus <see cref="AvProductDto.Id"/>, leer = Defender bzw. der einzige mit dieser Aktion.</param>
public sealed record AvScanOrder(string? Kind = null, string? Path = null, string? Product = null);

/// <summary>Echtzeitschutz auf Zeit ausschalten.</summary>
public sealed record AvPauseOrder(int Minutes, string? Reason = null);

/// <param name="File">Datei aus dem Fund, für „Wiederherstellen“.</param>
public sealed record AvThreatOrder(string? Id = null, string? Threat = null, string? File = null, string? Name = null, string? Reason = null);

/// <summary>Einstellungen und Ausnahmen setzen. Der Server prüft vorher Recht und Grund.</summary>
/// <param name="Values">Schlüssel → Wert.</param>
/// <param name="Add">Ausnahmen, die da sein sollen.</param>
/// <param name="Drop">Ausnahmen, die weg sollen.</param>
public sealed record DefenderApplyOrder(IReadOnlyDictionary<string, string>? Values = null, IReadOnlyList<DefenderOrder>? Add = null, IReadOnlyList<DefenderOrder>? Drop = null);

/// <summary>Was aus jedem Wert geworden ist, vom Gerät zurückgelesen.</summary>
/// <param name="Key">Schlüssel der Einstellung oder „Art|Wert“ einer Ausnahme.</param>
/// <param name="Why">Warum er nicht griff: policy, intune, tamper, missing (gibt es dort nicht) oder ein Text von Windows.</param>
/// <param name="Had">War vorher schon so, der Agent hat nichts geändert.</param>
public sealed record DefenderResultDto(string Key, bool Ok, string? Why = null, bool Had = false);

/// <summary>Bereich und Aktionen, für Server und Agent gleich.</summary>
public static class AvArea
{
    /// <summary>Microsoft Defender Offline gibt es laut Microsoft nicht für Windows Server und nicht für ARM (learn.microsoft.com, „microsoft-defender-offline“).</summary>
    /// <returns>null = die Prüfung beim Neustart geht hier.</returns>
    public static string? NoOffline(bool server, bool arm)
        => server ? "Microsoft bietet die Prüfung beim Neustart für Windows Server nicht an. Nimm stattdessen die vollständige Prüfung."
            : arm ? "Microsoft bietet die Prüfung beim Neustart für Geräte mit ARM-Prozessor nicht an. Nimm stattdessen die vollständige Prüfung." : null;

    /// <summary>Stand als <see cref="AntivirusStateDto"/>, Aufträge über <see cref="AgentActions.SystemAction"/>.</summary>
    public const string Area = "sys.antivirus";
    /// <summary>Antwort neben dem neuen Stand: Liste von <see cref="DefenderResultDto"/>.</summary>
    public const string Results = "results";
    public const string Scan = "scan", Cancel = "cancel", Update = "update", Offline = "offline", Pause = "pause", Resume = "resume", Remove = "remove", Restore = "restore", Allow = "allow", Unallow = "unallow", Apply = "apply";
    public const string Quick = "quick", Full = "full", Path = "path", Defender = "defender";
    /// <summary>So lange lässt sich der Echtzeitschutz höchstens auf Zeit ausschalten.</summary>
    public const int MaxPause = 24 * 60;
    public const int MaxThreats = 300, MaxExclusions = 500;

    /// <summary>Antwort auf „Zulassen“: Defender führt manche Datei unter mehreren Nummern und sperrt sie nach dem Zulassen der einen unter der anderen (ab 0.106.0).</summary>
    public const string AllowText = "Bei Defender als zugelassen eingetragen. Das gilt nur für diese Bedrohung: Meldet Defender dieselbe Datei unter einem anderen Namen, lass auch diesen zu oder trag eine Ausnahme für die Datei oder den Ordner ein.";

    /// <summary>Unbekannte Prüfarten lehnen Server und Agent ab, statt still schnell zu prüfen (ab 0.106.0). Leer = Schnellprüfung.</summary>
    public static string? KindError(string? kind) => string.IsNullOrEmpty(kind) || kind is Quick or Full or Path ? null : "Diese Prüfart gibt es nicht. Möglich sind quick (Schnellprüfung), full (vollständig) und path (ein Ordner oder eine Datei).";

    public static string ScanLabel(string? kind) => kind switch { Full => "Vollständige Prüfung", Path => "Prüfung eines Ordners", Update => "Aktualisierung der Definitionen", Offline => "Prüfung beim Neustart", _ => "Schnellprüfung" };

    /// <summary>„15 Minuten“, „1 Stunde“.</summary>
    public static string Span(int minutes) => minutes % 60 == 0 && minutes > 0 ? minutes == 60 ? "1 Stunde" : $"{minutes / 60} Stunden" : $"{minutes} Minuten";

    /// <summary>Warum sich ein Pfad nicht prüfen lässt, null = in Ordnung.</summary>
    public static string? PathError(string? path, bool windows)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Der Ordner oder die Datei fehlt.";
        if (path.Length > 1000 || path.Any(c => char.IsControl(c) || c == '"' || windows && c is '<' or '>' or '|' or '*' or '?')) return "Dieser Pfad enthält Zeichen, die nicht gehen.";
        var full = windows ? path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' || path.StartsWith(@"\\", StringComparison.Ordinal) && path.Length > 4 : path[0] == '/';
        return full ? path.Split('\\', '/').Contains("..") ? "Der Pfad darf kein „..“ enthalten." : null : windows ? @"Bitte den ganzen Pfad angeben, zum Beispiel „D:\Daten“." : "Bitte den ganzen Pfad angeben, zum Beispiel „/srv/daten“.";
    }
}
