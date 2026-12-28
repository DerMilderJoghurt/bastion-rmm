using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Wie oft ein Gerät sein Inventar vollständig schickt statt nur die Änderungen (ab 0.70.4). Gilt für alle Geräte.</summary>
/// <param name="At">Uhrzeit als Minute des Tages, null = keine feste. Siehe <see cref="FixedTime"/>.</param>
public sealed record FullInventoryPlan(int Hours = FullInventoryPlan.DefaultHours, int? At = null, bool CatchUp = true)
{
    public const int DefaultHours = 168, MaxHours = 365 * 24;
    public static readonly int[] Choices = [1, 4, 8, 12, 24, 168, 336, 720];

    public FixedTime? Fixed => At is { } at && Hours >= FixedTime.MinHours ? new(at, CatchUp) : null;
    public FullInventoryPlan Clean() => this with { Hours = Math.Clamp(Hours, 1, MaxHours), At = Hours >= FixedTime.MinHours && At is >= 0 and < 1440 ? At : null };

    public static string HoursText(int hours) => hours switch { 1 => "Stündlich", 24 => "Täglich", 168 => "Wöchentlich", _ => hours % 24 == 0 ? $"Alle {hours / 24} Tage" : $"Alle {hours} Stunden" };
    public string Text => HoursText(Hours) + (Fixed is { } f ? $" um {FixedTime.Text(f.Minute)} Uhr, {(f.CatchUp ? "wird nachgeholt" : "ohne Nachholen")}" : "");

    public DateTimeOffset Next(DateTimeOffset? last, DateTimeOffset now, TimeZoneInfo zone, TimeSpan offset)
        => last is not { } at ? now : Fixed is { } f ? f.Next(at, Hours, now, zone, offset) : at.AddHours(Hours);
}

/// <summary>
/// Abgleich des Inventars über Prüfsummen, siehe <see cref="InventorySyncDto"/>. Je Gerät merkt sich der Server die Prüfsummen der Bereiche, die er
/// wirklich gespeichert hat. Eine Live-Abfrage überschreibt den gespeicherten Stand und nimmt dessen Prüfsumme heraus.
/// </summary>
public sealed class InventorySync(IServiceScopeFactory scopes, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, ScheduleZones zones, TimeProvider time, ILogger<InventorySync> logger) : BackgroundService
{
    private const string Key = "inventory.full";
    /// <summary>Mit welcher Agent- und Server-Version gespeichert wurde. Nach einem Update liest oder speichert Bastion manches anders.</summary>
    public const string AgentMark = "~agent", ServerMark = "~server";
    private const int PerRound = 20;

    private volatile FullInventoryPlan _plan = new();
    public FullInventoryPlan Plan => _plan;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { if (json is not null) _plan = (JsonSerializer.Deserialize<FullInventoryPlan>(json) ?? new()).Clean(); }
        catch (JsonException) { }
    }

    public async Task SaveAsync(BastionDbContext db, FullInventoryPlan plan, CancellationToken ct)
    {
        plan = plan.Clean();
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(new { plan.Hours, plan.At, plan.CatchUp });
        await db.SaveChangesAsync(ct);
        _plan = plan;
    }

    public static Dictionary<string, string> Parse(string? json)
    {
        try { return json is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    public async Task<IReadOnlyList<string>> CompareAsync(BastionDbContext db, Guid id, InventorySyncDto sync, CancellationToken ct)
    {
        var row = await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.InventorySumsJson, a.FullInventoryUtc }).FirstOrDefaultAsync(ct);
        var known = Parse(row?.InventorySumsJson);
        var now = time.GetUtcNow();
        // Von Hand angefordert ist immer vollständig.
        if (sync.Reason == InventoryReasons.Request || known.GetValueOrDefault(ServerMark) != AppInfo.Version || _plan.Next(row?.FullInventoryUtc, now, zones.Of(id), FixedTime.Offset(id)) <= now) return [.. sync.Sums.Keys];
        return Needed(known, sync.Sums);
    }

    internal static List<string> Needed(Dictionary<string, string> known, IReadOnlyDictionary<string, string> sums) => sums.Where(s => known.GetValueOrDefault(s.Key) != s.Value).Select(s => s.Key).ToList();

    /// <summary>Nach dem Speichern: unveränderte Bereiche gelten wieder als aktuell, für die neuen merkt sich der Server die Prüfsumme.</summary>
    /// <param name="stored">Bereiche, die mitkamen und gespeichert sind.</param>
    public async Task StoredAsync(BastionDbContext db, Guid id, string agentVersion, InventorySyncDto sync, IReadOnlySet<string> stored, DateTimeOffset now, CancellationToken ct)
    {
        var known = Parse(await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.InventorySumsJson).FirstOrDefaultAsync(ct));
        var next = sync.Sums.Where(s => s.Key.Length <= 32 && !s.Key.StartsWith('~') && (stored.Contains(s.Key) || known.GetValueOrDefault(s.Key) == s.Value)).Take(128).ToDictionary(s => s.Key, s => s.Value.Length > 64 ? s.Value[..64] : s.Value);
        var same = next.Keys.Where(k => !stored.Contains(k)).ToArray();
        var full = sync.Sums.Count > 0 && same.Length == 0 && next.Count == sync.Sums.Count;
        (next[AgentMark], next[ServerMark]) = (agentVersion, AppInfo.Version);
        var json = JsonSerializer.Serialize(next);
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.InventorySumsJson, json)
            .SetProperty(a => a.FullInventoryUtc, a => full ? now : a.FullInventoryUtc), ct);
        if (same.Length == 0) return;
        var (software, services, users, roles, hardware) = (same.Contains(AgentActions.Software), same.Contains(AgentActions.Services), same.Contains(AgentActions.LocalUsers), same.Contains(AgentActions.Roles), same.Contains(InventorySections.Hardware));
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.SoftwareUtc, a => software ? now : a.SoftwareUtc)
            .SetProperty(a => a.ServicesUtc, a => services ? now : a.ServicesUtc)
            .SetProperty(a => a.UsersUtc, a => users ? now : a.UsersUtc)
            .SetProperty(a => a.RolesUtc, a => roles ? now : a.RolesUtc)
            .SetProperty(a => a.HardwareUtc, a => hardware ? now : a.HardwareUtc), ct);
        await db.AgentSnapshots.Where(s => s.AgentId == id && same.Contains(s.Kind)).ExecuteUpdateAsync(s => s.SetProperty(x => x.AtUtc, now), ct);
    }

    /// <summary>Nach einer Live-Abfrage einzelner Teile: Was gespeichert ist, passt nicht mehr zur gemerkten Prüfsumme und kommt mit dem nächsten Inventar wieder mit.</summary>
    public async Task ForgetAsync(BastionDbContext db, Guid id, IReadOnlySet<string> stored, CancellationToken ct)
    {
        var known = Parse(await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.InventorySumsJson).FirstOrDefaultAsync(ct));
        if (stored.Count(known.Remove) == 0) return;
        var json = JsonSerializer.Serialize(known);
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.InventorySumsJson, json), ct);
    }

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _asked = new();

    /// <summary>Fordert fällige volle Abgleiche an. Ohne feste Uhrzeit reicht meist das nächste Inventar von selbst.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                try { await RoundAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { logger.LogWarning(ex, "Voller Inventar-Abgleich nicht angefordert"); }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var (now, plan) = (time.GetUtcNow(), _plan);
        var rows = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.InventorySumsJson != null).Select(a => new { a.Id, a.AgentVersion, a.FullInventoryUtc }).ToListAsync(ct);
        // Kurz nach dem Verbinden meldet sich der Agent von selbst.
        foreach (var a in rows.Where(a => tracker.IsConnected(a.Id) && now - tracker.ConnectedSince(a.Id) > InventorySettings.AfterConnect && tracker.InventoryPhaseOf(a.Id, now) == InventoryPhase.None
            && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.SystemMinVersion) && plan.Next(a.FullInventoryUtc, now, zones.Of(a.Id), FixedTime.Offset(a.Id)) <= now
            && !(_asked.TryGetValue(a.Id, out var asked) && now - asked < TimeSpan.FromMinutes(60))).Take(PerRound))
        {
            _asked[a.Id] = now;
            await hub.RequestInventoryAsync(tracker, a.Id);
        }
    }
}
