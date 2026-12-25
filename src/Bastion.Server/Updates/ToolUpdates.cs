using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>Wie Bastion PowerShell 7 und ffmpeg sucht und verteilt (Einstellungen → Agent-Version → Zusatzprogramme, ab 0.80.0).</summary>
/// <param name="Enabled">Regelmäßig nach neuen Versionen suchen. Von Hand geht es immer.</param>
/// <param name="IntervalHours">Abstand der Suche in Stunden.</param>
/// <param name="Rollout">Automatik und Reihenfolge, mit denselben Regeln wie beim Agent.</param>
/// <param name="Skip">Gelöschte Versionen, damit die nächste Suche sie nicht gleich wieder holt. Siehe <see cref="ToolSchedule.Key"/>.</param>
/// <param name="Internet">Geräte laden zuerst beim Herausgeber und nur sonst vom Webservice.</param>
public sealed record ToolUpdateSettings(bool Enabled = true, int IntervalHours = AgentSourceSettings.DefaultInterval, AgentRolloutSettings? Rollout = null, IReadOnlyList<string>? Skip = null, bool Internet = true)
{
    private static readonly AgentRolloutSettings Default = new(Decided: true);
    [JsonIgnore] public AgentRolloutSettings Order => Rollout ?? Default;

    public bool IsDue(DateTimeOffset? last, DateTimeOffset now) => Enabled && (last is null || now - last >= TimeSpan.FromHours(Math.Max(1, IntervalHours)));
}

/// <summary>Gibt neue Versionen von PowerShell 7 und ffmpeg frei, wenn das eingeschaltet ist, und schickt sie den Geräten in der eingestellten Reihenfolge.</summary>
public sealed class ToolUpdates(ToolReleases releases, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, IServiceScopeFactory scopes, ILogger<ToolUpdates> logger)
{
    private const string Key = "tool.updates";
    private volatile ToolUpdateSettings _settings = new();
    private HashSet<(Guid Agent, string Tool)> _waiting = [];

    public ToolUpdateSettings Settings => _settings;
    public ToolSchedule Schedule => releases.Schedule;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { _settings = json is null ? new() : JsonSerializer.Deserialize<ToolUpdateSettings>(json) ?? new(); }
        catch (JsonException)
        {
            logger.LogWarning("Einstellung zu PowerShell 7 und ffmpeg ist nicht lesbar, neue Versionen warten auf die Freigabe");
            _settings = new(Rollout: new(Automatic: false, Decided: true));
        }
        releases.Internet = _settings.Internet;
        await releases.ReloadAsync(db, ct);
        await Schedule.ReloadAsync(db, _settings.Order, ct);
    }

    public async Task SaveAsync(BastionDbContext db, ToolUpdateSettings settings, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new() { Key = Key });
        row.Value = JsonSerializer.Serialize(settings);
        await db.SaveChangesAsync(ct);
        (_settings, releases.Internet) = (settings, settings.Internet);
        await Schedule.ReloadAsync(db, settings.Order, ct);
    }

    /// <summary>Nach einer Änderung an den Zuweisungen.</summary>
    public Task RefreshAsync(BastionDbContext db, CancellationToken ct) => Settings.Order.Stages is { Count: > 0 } ? Schedule.ReloadAsync(db, Settings.Order, ct) : Task.CompletedTask;

    /// <summary>
    /// Was von selbst freigegeben wird: je Programm nur die neueste Version. Zurückgezogene und auf einem Gerät gescheiterte brauchen einen Menschen.
    /// </summary>
    internal static IReadOnlyList<ToolReleaseEntity> Next(IEnumerable<ToolReleaseEntity> stored, IReadOnlyList<ToolRelease> usable, Func<string, bool> failed)
    {
        var ids = usable.Where(r => r.Files.Count > 0).Select(r => r.Id).ToHashSet();
        return [.. stored.Where(r => ids.Contains(r.Id)).GroupBy(r => r.Tool)
            .Select(g => g.OrderByDescending(r => r.Version, ToolReleases.Order).TakeWhile(r => r.ReleasedUtc is null && !usable.Any(u => u.Id is null && u.Tool == r.Tool && ToolReleases.Order.Compare(u.Version, r.Version) >= 0))
                .FirstOrDefault(r => r.WithdrawnUtc is null && !failed(ToolSchedule.Key(r.Tool, r.Version)))).OfType<ToolReleaseEntity>()];
    }

    /// <summary>Was beim Einschalten sofort freigegeben würde.</summary>
    public async Task<IReadOnlyList<ToolReleaseEntity>> NextAsync(BastionDbContext db, CancellationToken ct) => Next(await db.ToolReleases.ToListAsync(ct), releases.All, Schedule.HasFailed);

    /// <returns>Freigegebene Versionen, etwa „PowerShell 7.6.12“.</returns>
    public async Task<IReadOnlyList<string>> ApplyAsync(BastionDbContext db, AuditLog audit, CancellationToken ct)
    {
        if (!Settings.Order.Automatic) return [];
        if (await NextAsync(db, ct) is not { Count: > 0 } next) return [];
        foreach (var r in next) (r.ReleasedUtc, r.ReleasedBy) = (DateTimeOffset.UtcNow, AgentRollout.Automatically);
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        List<string> labels = [.. next.Select(LabelOf)];
        foreach (var label in labels)
        {
            await audit.WriteAsAsync(null, "Bastion", "tools.release", label, AgentRollout.Automatically, ct);
            logger.LogInformation("{Label} automatisch für alle freigegeben", label);
        }
        PushInBackground();
        return labels;
    }

    public static string LabelOf(ToolReleaseEntity r) => $"{ToolReleases.NameOf(r.Tool)} {r.Version}";

    /// <summary>Jede Minute: gibt frei, was ansteht, und schickt Geräten ihre Version, sobald sie laut Reihenfolge dran sind.</summary>
    /// <param name="rules">Auch die Zuweisungen neu auswerten.</param>
    public async Task TickAsync(BastionDbContext db, AuditLog audit, bool rules, CancellationToken ct)
    {
        if (rules && Settings.Order.Stages is { Count: > 0 }) await Schedule.ReloadAsync(db, Settings.Order, ct);
        else await Schedule.ReloadFailedAsync(db, ct);
        await ApplyAsync(db, audit, ct);
        if (!Schedule.IsActive && _waiting.Count == 0) return;
        var agents = await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows").Select(a => new { a.Id, a.OsPlatform, a.Architecture, a.AgentRid }).ToListAsync(ct);
        var waiting = ToolReleases.Tools.SelectMany(t => agents.Where(a => releases.PlannedFor(a.Id, AgentPackageCatalog.RidOf(a.OsPlatform, a.Architecture, a.AgentRid), t) is not null).Select(a => (Agent: a.Id, Tool: t))).ToHashSet();
        var due = _waiting.Except(waiting).Select(w => w.Agent).ToHashSet();
        _waiting = waiting;
        if (due.Count > 0) PushInBackground(due);
    }

    /// <summary>Bietet verbundenen Geräten an, was sie noch nicht haben, nacheinander. Wer offline ist, bekommt es beim nächsten Verbinden.</summary>
    /// <param name="only">Nur diese Geräte, null = alle.</param>
    /// <param name="now">Von Hand angestoßen: Auch wer damit gerade gescheitert ist, versucht es sofort wieder.</param>
    public void PushInBackground(IReadOnlyCollection<Guid>? only = null, bool now = false) => _ = Task.Run(async () =>
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var agents = await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows").Select(a => new { a.Id, a.AgentVersion, a.OsPlatform, a.Architecture, a.AgentRid, a.CreatedUtc }).ToListAsync();
            var states = (await db.DeviceTools.AsNoTracking().ToListAsync()).ToDictionary(t => (t.AgentId, t.Tool));
            foreach (var a in agents)
            {
                if (only?.Contains(a.Id) == false || !tracker.IsConnected(a.Id)) continue;
                var offers = releases.Offers(a.Id, a.AgentVersion, AgentPackageCatalog.RidOf(a.OsPlatform, a.Architecture, a.AgentRid), a.CreatedUtc, now)
                    .Where(o => states.GetValueOrDefault((a.Id, o.Name)) is not { } s || s.Own is null && s.Version != o.Version).ToList();
                if (offers.Count == 0) continue;
                await hub.Clients.Group(AgentHub.GroupFor(a.Id)).OfferTools(offers);
                await Task.Delay(500);
            }
        }
        catch (Exception ex) { logger.LogWarning("PowerShell 7 und ffmpeg nicht angeboten: {Message}", ex.Message); }
    });
}
