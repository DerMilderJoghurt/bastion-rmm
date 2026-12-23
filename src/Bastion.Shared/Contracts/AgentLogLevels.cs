namespace Bastion.Shared.Contracts;

/// <summary>Schwere der Zeilen im Agent-Log: „2026-12-24 08:15:00 WARN  Quelle: Text“. Der Filter gilt ab Agent 0.72.0 schon am Gerät.</summary>
public static class AgentLogLevels
{
    public const string Debug = "debug", Info = "info", Warning = "warn", Error = "error";
    public static readonly IReadOnlyList<(string Value, string Label)> All = [(Debug, "Alles mit Einzelheiten"), (Info, "Normal"), (Warning, "Warnungen und Fehler"), (Error, "Nur Fehler")];

    /// <summary>0 = Einzelheit bis 4 = kritisch; null, wenn hier keine Meldung beginnt.</summary>
    public static int? LevelOf(string line)
        => line.Length < 25 || !char.IsAsciiDigit(line[0]) || line[4] != '-' || line[13] != ':' ? null
            : line.AsSpan(20, 5).TrimEnd() switch { "TRACE" or "DEBUG" => 0, "INFO" => 1, "WARN" => 2, "ERROR" => 3, "CRIT" => 4, _ => null };

    public static bool Includes(string? level, string line)
        => LevelOf(line) is not { } rank || rank >= level switch { Debug or null => 0, Warning => 2, Error => 3, _ => 1 };
}

/// <summary>Teil des Agent-Logs (ab Agent 0.74.0), älteste Zeile zuerst.</summary>
/// <param name="Cursor">Damit geht es beim nächsten Teil weiter zurück; null: Das war der Anfang.</param>
public sealed record AgentLogPage(IReadOnlyList<string> Lines, string? Cursor)
{
    /// <summary>Stelle vor der ersten Zeile eines Tages. Je Tag gibt es eigene Dateien, die erste mit der Nummer 001.</summary>
    public static string Before(DateOnly day) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"agent-{day:yyyy-MM-dd}-000.log:0");
}
