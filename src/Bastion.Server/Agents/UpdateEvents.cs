using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Schreibt installierte System-Updates aus dem Verlauf der Geräte mit (ab 0.55.0). Schweregrad und Datum der Veröffentlichung stehen
/// nicht im Verlauf, sie kommen aus der zuvor gemeldeten Liste der ausstehenden Updates.
/// </summary>
public static class UpdateEvents
{
    /// <summary>Virensignaturen kommen mehrmals am Tag und würden jede Zahl überdecken.</summary>
    internal static bool IsSignature(UpdateDto u) => IsSignature(u.Kb, u.Title);
    internal static bool IsSignature(string? kb, string title) => kb is "KB2267602" or "KB915597" || title.Contains("KB2267602", StringComparison.OrdinalIgnoreCase);

    /// <summary>Store-Apps heißen im Verlauf von Windows wie „9WZDNCRFJBMP-MICROSOFT.WINDOWSSTORE“.</summary>
    internal static bool IsStoreApp(UpdateDto u) => u.Title.Length > 13 && u.Title[0] == '9' && u.Title[12] == '-' && u.Title.Take(12).All(char.IsAsciiLetterOrDigit);

    internal static string? SourceOf(string platform, string? scanSource) => platform switch
    {
        "windows" => "windows",
        "macos" or "osx" => "macos",
        "linux" when scanSource is "apt" or "dnf" => scanSource,
        _ => null,
    };

    internal static List<UpdateEventEntity> From(Guid agentId, string platform, UpdateStateDto state, IReadOnlyList<UpdateDto>? pendingBefore, DateTimeOffset now, DateTimeOffset? oldest = null)
    {
        if (SourceOf(platform, state.Source) is not { } source) return [];
        var before = (pendingBefore ?? []).GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return (state.History ?? []).Where(h => h.Status is "installed" or "failed" && h.Date > (oldest ?? DateTimeOffset.UnixEpoch) && h.Date <= now.AddDays(1) && h.Id is { Length: > 0 })
            .Select(h =>
            {
                var known = before.GetValueOrDefault(h.Id);
                return new UpdateEventEntity
                {
                    AgentId = agentId, Source = source, UpdateId = Clip(h.Id, 128), AtUtc = h.Date!.Value.ToUniversalTime(), Title = Clip(h.Title, 300), Ok = h.Status == "installed",
                    NewPackage = h.Category == "Installation", Severity = known?.Severity is { Length: > 0 } s ? Clip(s, 32) : null, ReleasedUtc = known?.Date?.ToUniversalTime(),
                    Kb = h.Kb is { Length: > 0 } kb ? Clip(kb, 32) : null, Client = h.Client is { Length: > 0 } client ? Clip(client, 200) : null, Reason = h.Reason is { Length: > 0 } reason ? Clip(reason, 64) : null, Minor = IsSignature(h) || IsStoreApp(h),
                };
            }).DistinctBy(e => (e.UpdateId, e.AtUtc)).Take(300).ToList();
    }

    public static async Task RecordAsync(BastionDbContext db, Guid agentId, string platform, string updatesJson, IReadOnlyList<UpdateDto>? pendingBefore, DateTimeOffset now, DateTimeOffset? oldest, CancellationToken ct = default)
    {
        if (JsonSerializer.Deserialize<UpdateStateDto>(updatesJson, JsonSerializerOptions.Web) is not { } state) return;
        var events = From(agentId, platform, state, pendingBefore, now, oldest);
        if (events.Count == 0) return;
        var since = events.Min(e => e.AtUtc).Add(-MaxOffset).AddMilliseconds(-1);
        var stored = await db.UpdateEvents.AsNoTracking().Where(e => e.AgentId == agentId && e.AtUtc >= since).ToListAsync(ct);
        var known = stored.Select(e => (e.UpdateId, e.AtUtc)).ToHashSet();
        var fresh = events.Where(e => !known.Contains((e.UpdateId, Stored(e.AtUtc)))).ToList();
        db.UpdateEvents.RemoveRange(Moved(events, fresh, stored));
        db.UpdateEvents.AddRange(fresh);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>PostgreSQL speichert nur Mikrosekunden. Genauer verglichen, gälte ein gespeichertes Update als neu.</summary>
    private static DateTimeOffset Stored(DateTimeOffset at) => at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMicrosecond));

    private static readonly TimeSpan MaxOffset = TimeSpan.FromHours(14), Quarter = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Bis Agent 0.94.2 stand jede Installation unter Windows um die Zeitzone verschoben im Verlauf. Meldet ein neuer Agent dieselbe mit der richtigen Zeit, ersetzt sie den alten
    /// Eintrag, sonst stünde sie doppelt da. Der Schweregrad kommt vom alten, denn das Update steht nicht mehr aus.
    /// </summary>
    /// <param name="reported">Alles, was das Gerät gerade meldet.</param>
    /// <param name="fresh">Davon das, was noch nicht gespeichert ist.</param>
    /// <returns>Die alten Einträge, die wegfallen.</returns>
    internal static List<UpdateEventEntity> Moved(IReadOnlyList<UpdateEventEntity> reported, IReadOnlyList<UpdateEventEntity> fresh, IReadOnlyList<UpdateEventEntity> stored)
    {
        var current = reported.Select(e => (e.UpdateId, Stored(e.AtUtc))).ToHashSet();
        var gone = stored.Where(e => e.Source == "windows" && !current.Contains((e.UpdateId, e.AtUtc))).ToLookup(e => e.UpdateId, StringComparer.OrdinalIgnoreCase);
        List<UpdateEventEntity> moved = [];
        foreach (var e in fresh.Where(e => e.Source == "windows"))
        {
            var old = gone[e.UpdateId].Where(o => o.Ok == e.Ok && !moved.Contains(o) && (e.AtUtc - o.AtUtc).Duration() is var by && by <= MaxOffset && by >= Quarter && (Stored(e.AtUtc) - o.AtUtc).Ticks % Quarter.Ticks == 0)
                .MinBy(o => (e.AtUtc - o.AtUtc).Duration());
            if (old is null) continue;
            (e.Severity, e.ReleasedUtc, e.Client) = (e.Severity ?? old.Severity, e.ReleasedUtc ?? old.ReleasedUtc, e.Client ?? old.Client);
            moved.Add(old);
        }
        return moved;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}
