using System.Text.Json;

namespace Bastion.Agent.Interface;

/// <summary>
/// „Bitte nicht stören“ (ab 0.108.0), je Benutzer und nur auf Zeit. Solange es läuft, geht keine Meldung zum Chat und keine Nachricht auf, die nicht dringend ist,
/// und verschiebbare Fragen nach dem Neustart gelten als verschoben. Fernwartung und erzwungene Neustarts fragen hier nicht nach.
/// </summary>
internal static class QuietTimes
{
    internal static readonly int[] Choices = [60, 120, 240, 480];
    private static readonly Lock Gate = new();
    private static Dictionary<string, DateTimeOffset>? _until;
    internal static string FilePath { get; set; } = Path.Combine(AgentPaths.DefaultDataDirectory(), "quiet.json");

    private static Dictionary<string, DateTimeOffset> Load()
    {
        if (_until is not null) return _until;
        try { _until = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(FilePath)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return _until ??= [];
    }

    /// <returns>null = es läuft nichts.</returns>
    public static DateTimeOffset? Until(string account)
    {
        lock (Gate) return Load().TryGetValue(account.ToLowerInvariant(), out var until) && until > DateTimeOffset.UtcNow && until < DateTimeOffset.UtcNow.AddHours(9) ? until : null;
    }

    /// <param name="minutes">0 = beenden.</param>
    public static void Set(string account, int minutes)
    {
        lock (Gate)
        {
            var list = Load().Where(e => e.Value > DateTimeOffset.UtcNow).ToDictionary(e => e.Key, e => e.Value);
            list.Remove(account.ToLowerInvariant());
            if (minutes > 0) list[account.ToLowerInvariant()] = DateTimeOffset.UtcNow.AddMinutes(minutes);
            _until = list;
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(list)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Es gilt trotzdem, nur nicht über einen Neustart des Agents hinweg.
        }
    }
}
