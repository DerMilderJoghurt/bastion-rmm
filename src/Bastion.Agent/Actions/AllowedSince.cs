using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Seit wann eine Schadsoftware aus Bastion heraus bei Defender als zugelassen eingetragen ist (ab 0.106.0). Findet Defender sie danach trotzdem, hält er sich nicht an den Eintrag.
/// Windows selbst merkt sich nur die Nummer.
/// </summary>
internal static class AllowedSince
{
    private static readonly Lock Gate = new();
    private static string Default => Path.Combine(AgentPaths.DefaultDataDirectory(), "defender-allowed.json");

    public static Dictionary<string, DateTimeOffset> Read(string? file = null)
    {
        try { return File.Exists(file ??= Default) ? JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// <param name="allow">Eintragen, aber einen früheren Zeitpunkt behalten, oder vergessen.</param>
    public static void Set(string threat, bool allow, DateTimeOffset? now = null, string? file = null)
    {
        lock (Gate)
        {
            var all = Read(file);
            if (allow ? !all.TryAdd(threat, now ?? DateTimeOffset.UtcNow) : !all.Remove(threat)) return;
            try { File.WriteAllText(file ?? Default, JsonSerializer.Serialize(all)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AntivirusActions.Log?.Invoke($"Defender: Zeitpunkt des Zulassens nicht gemerkt: {ex.Message}"); }
        }
    }

    /// <summary>Kennzeichnet Funde, deren Schadsoftware zugelassen ist, und ob Defender sie trotzdem weiter sperrt.</summary>
    /// <param name="allowed">Nummern, die bei Defender als zugelassen eingetragen sind.</param>
    public static List<AvThreatDto> Mark(IReadOnlyList<AvThreatDto> threats, IReadOnlySet<string> allowed, IReadOnlyDictionary<string, DateTimeOffset> since)
    {
        // Defender nennt den Zeitpunkt auf die Sekunde genau, deshalb etwas Luft.
        var ignored = threats.Where(t => allowed.Contains(t.Threat) && t.State != "allowed" && since.TryGetValue(t.Threat, out var at) && t.FoundUtc > at.AddSeconds(2)).Select(t => t.Threat).ToHashSet(StringComparer.Ordinal);
        return [.. threats.Select(t => allowed.Contains(t.Threat) ? t with { Allow = ignored.Contains(t.Threat) ? AvThreatDto.Ignored : AvThreatDto.Listed } : t)];
    }
}
