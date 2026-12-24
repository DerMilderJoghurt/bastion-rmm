using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Ein Stück des Agent-Logs für den Server (ab Agent 0.80.0). So lässt es sich auch lesen, wenn das Gerät aus ist.</summary>
/// <param name="From">Stelle, ab der es weitergeht („Datei:Byte“), wie sie der Server zuletzt genannt hat; null = der Server hat noch nichts.</param>
/// <param name="To">Stelle dahinter.</param>
/// <param name="Data">Ganze Zeilen in UTF-8, mit GZip gepackt.</param>
public sealed partial record AgentLogPart(string? From, string To, byte[] Data)
{
    /// <summary>So viel Text steht höchstens in einem Stück.</summary>
    public const int MaxText = 256 * 1024;

    /// <summary>Tag aus dem Namen der Datei, null = keine gültige Stelle.</summary>
    public static DateOnly? DayOf(string? position)
        => position is not null && Place().IsMatch(position) && DateOnly.TryParseExact(position.AsSpan(6, 10), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : null;

    [GeneratedRegex(@"\Aagent-\d{4}-\d{2}-\d{2}-\d{3}\.log:\d{1,12}\z", RegexOptions.CultureInvariant)] private static partial Regex Place();
}

/// <param name="On">false = der Server will keine Logs.</param>
/// <param name="Position">Bis hierher hat er alles.</param>
public sealed record AgentLogReply(bool On, string? Position);

/// <summary>
/// Kennwörter und Tokens gehören nicht ins Log, der Agent schreibt sie auch nicht hinein. Fremde Fehlermeldungen können trotzdem welche nennen: Die macht er hier
/// unkenntlich, bevor eine Zeile gespeichert wird.
/// </summary>
public static partial class LogSecrets
{
    public const string Hidden = "•••";

    public static string Mask(string line)
    {
        if (line.Contains('=') || line.Contains("\":", StringComparison.Ordinal)) line = Named().Replace(line, "$1" + Hidden);
        if (line.Contains("://", StringComparison.Ordinal)) line = Address().Replace(line, "$1" + Hidden + "@");
        return line.Contains("Bearer ", StringComparison.OrdinalIgnoreCase) || line.Contains("Basic ", StringComparison.OrdinalIgnoreCase) ? Header().Replace(line, "$1" + Hidden) : line;
    }

    [GeneratedRegex("""((?:password|passwort|kennwort|passwd|pwd|secret|token|api[-_]?key|access[-_]?key|client[-_]?secret)"?\s*(?:=|":)\s*"?)[^\s"'&;,|]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Named();
    [GeneratedRegex(@"(\b[a-z][a-z0-9+.\-]*://[^\s/:@]*:)[^\s/@]+@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Address();
    [GeneratedRegex(@"(\b(?:Bearer|Basic)\s+)[A-Za-z0-9+/=._~\-]{12,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Header();
}
