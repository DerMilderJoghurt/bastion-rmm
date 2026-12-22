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
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    /// <summary>Virensignaturen kommen mehrmals am Tag und würden jede Zahl überdecken.</summary>
    internal static bool IsSignature(UpdateDto u) => u.Kb is "KB2267602" or "KB915597" || u.Title.Contains("KB2267602", StringComparison.OrdinalIgnoreCase);

    internal static string? SourceOf(string platform, string? scanSource) => platform switch
    {
        "windows" => "windows",
        "macos" or "osx" => "macos",
        "linux" when scanSource is "apt" or "dnf" => scanSource,
        _ => null,
    };

    internal static List<UpdateEventEntity> From(Guid agentId, string platform, UpdateStateDto state, IReadOnlyList<UpdateDto>? pendingBefore, DateTimeOffset now)
    {
        if (SourceOf(platform, state.Source) is not { } source) return [];
        var before = (pendingBefore ?? []).GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return (state.History ?? []).Where(h => h.Status is "installed" or "failed" && h.Date > now - Retention && h.Date <= now.AddDays(1) && h.Id is { Length: > 0 } && !IsSignature(h))
            .Select(h =>
            {
                var known = before.GetValueOrDefault(h.Id);
                return new UpdateEventEntity
                {
                    AgentId = agentId, Source = source, UpdateId = Clip(h.Id, 128), AtUtc = h.Date!.Value.ToUniversalTime(), Title = Clip(h.Title, 300), Ok = h.Status == "installed",
                    NewPackage = h.Category == "Installation", Severity = known?.Severity is { Length: > 0 } s ? Clip(s, 32) : null, ReleasedUtc = known?.Date?.ToUniversalTime(),
                };
            }).DistinctBy(e => (e.UpdateId, e.AtUtc)).Take(300).ToList();
    }

    public static async Task RecordAsync(BastionDbContext db, Guid agentId, string platform, string updatesJson, IReadOnlyList<UpdateDto>? pendingBefore, DateTimeOffset now, CancellationToken ct = default)
    {
        if (JsonSerializer.Deserialize<UpdateStateDto>(updatesJson, JsonSerializerOptions.Web) is not { } state) return;
        var events = From(agentId, platform, state, pendingBefore, now);
        if (events.Count == 0) return;
        var since = events.Min(e => e.AtUtc).AddMilliseconds(-1);
        var known = (await db.UpdateEvents.AsNoTracking().Where(e => e.AgentId == agentId && e.AtUtc >= since).Select(e => new { e.UpdateId, e.AtUtc }).ToListAsync(ct))
            .Select(e => (e.UpdateId, e.AtUtc)).ToHashSet();
        // PostgreSQL speichert nur Mikrosekunden. Genauer verglichen, gälte ein gespeichertes Update als neu.
        db.UpdateEvents.AddRange(events.Where(e => !known.Contains((e.UpdateId, e.AtUtc.AddTicks(-(e.AtUtc.Ticks % TimeSpan.TicksPerMicrosecond))))));
        await db.SaveChangesAsync(ct);
    }

    public static Task<int> PruneAsync(BastionDbContext db, DateTimeOffset now)
        => db.UpdateEvents.Where(e => e.AtUtc < now - Retention).ExecuteDeleteAsync();

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}
