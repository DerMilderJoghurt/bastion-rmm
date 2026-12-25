using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Sensors;

/// <summary>Wie Bastion neue Sensoren sucht und verteilt (Einstellungen → Sensoren & Checks, ab 0.78.0), unabhängig von den Agents.</summary>
/// <param name="Enabled">Regelmäßig suchen. Von Hand geht es immer.</param>
/// <param name="IntervalHours">Abstand der Suche in Stunden.</param>
/// <param name="Rollout">Automatik und Reihenfolge, mit denselben Regeln wie beim Agent.</param>
/// <param name="Skip">Gelöschte Fassungen, damit die nächste Suche sie nicht gleich wieder holt. Siehe <see cref="SensorSchedule.Key"/>.</param>
public sealed record SensorUpdateSettings(bool Enabled = true, int IntervalHours = AgentSourceSettings.DefaultInterval, AgentRolloutSettings? Rollout = null, IReadOnlyList<string>? Skip = null)
{
    private static readonly AgentRolloutSettings Default = new(Decided: true);
    [JsonIgnore] public AgentRolloutSettings Order => Rollout ?? Default;
    [JsonIgnore] public string IntervalLabel => AgentSourceSettings.Label(IntervalHours);

    public bool IsDue(DateTimeOffset? last, DateTimeOffset now) => Enabled && (last is null || now - last >= TimeSpan.FromHours(Math.Max(1, IntervalHours)));
}

/// <summary>Verteilt neue Sensoren von selbst, wenn das eingeschaltet ist, und hält die Reihenfolge ein.</summary>
public sealed class SensorUpdates(SensorCatalog catalog, AgentSource agents, ILogger<SensorUpdates> logger)
{
    private const string Key = "sensor.updates";
    private volatile SensorUpdateSettings _settings = new();
    private HashSet<(Guid Agent, string Sensor)> _waiting = [];

    public SensorUpdateSettings Settings => _settings;
    public SensorSchedule Schedule => catalog.Schedule;
    public AgentStage? StageOf(Guid rule) => Settings.Order.Stages?.FirstOrDefault(s => s.RuleId == rule);

    /// <summary>Beim ersten Start übernimmt Bastion den Suchabstand der Agents, denn der galt bisher für beide.</summary>
    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (json is null) { await SaveAsync(db, new(agents.Settings.Enabled, agents.Settings.IntervalHours), ct); return; }
        try { _settings = JsonSerializer.Deserialize<SensorUpdateSettings>(json) ?? new(); }
        catch (JsonException)
        {
            logger.LogWarning("Einstellung zu den Sensor-Updates ist nicht lesbar, neue Fassungen warten auf die Freigabe");
            _settings = new(Rollout: new(Automatic: false, Decided: true));
        }
        await Schedule.ReloadAsync(db, _settings.Order, ct);
    }

    public async Task SaveAsync(BastionDbContext db, SensorUpdateSettings settings, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new() { Key = Key });
        row.Value = JsonSerializer.Serialize(settings);
        await db.SaveChangesAsync(ct);
        _settings = settings;
        await Schedule.ReloadAsync(db, settings.Order, ct);
        if (catalog.Changed is { } changed) await changed(db, ct);
    }

    /// <summary>Nach einer Änderung an den Zuweisungen.</summary>
    public Task RefreshAsync(BastionDbContext db, CancellationToken ct) => Settings.Order.Stages is { Count: > 0 } ? Schedule.ReloadAsync(db, Settings.Order, ct) : Task.CompletedTask;

    /// <summary>
    /// Was von selbst freigegeben wird: je Sensor nur die neueste Fassung von GitHub, die zu diesem Bastion passt. Hochgeladene nie: Wer eine eigene Datei hochlädt, will sie erst
    /// ausprobieren. Auch zurückgezogene und auf einem Gerät gescheiterte brauchen einen Menschen.
    /// </summary>
    internal static IReadOnlyList<SensorVersion> Next(IEnumerable<SensorVersion> all, Func<SensorVersion, bool> failed)
        => [.. all.Where(v => v.Fits).GroupBy(v => v.Package.Manifest.Id)
            .Select(g => g.OrderByDescending(v => v.Version, Comparer<string>.Create(UpdateSignature.CompareVersions)).TakeWhile(v => !v.Released)
                .FirstOrDefault(v => v.Source == SensorPackageEntity.FromGitHub && v.Stored!.WithdrawnUtc is null && !failed(v))).OfType<SensorVersion>()];

    /// <summary>Was beim Einschalten sofort freigegeben würde.</summary>
    public IReadOnlyList<SensorVersion> Next() => Next(catalog.All, v => Schedule.HasFailed(SensorSchedule.Key(v.Package.Manifest.Id, v.Version)));

    /// <returns>Freigegebene Fassungen, etwa „Ping 1.1.0“.</returns>
    public async Task<IReadOnlyList<string>> ApplyAsync(BastionDbContext db, AuditLog audit, CancellationToken ct)
    {
        if (!Settings.Order.Automatic) return [];
        List<string> released = [];
        foreach (var v in Next())
        {
            if (await catalog.ReleaseAsync(db, v.Stored!.Id, true, agents.Settings.PublicKey, AgentRollout.Automatically, ct) is null) continue;
            await audit.WriteAsAsync(null, "Bastion", "sensor.release", v.Label, AgentRollout.Automatically, ct);
            logger.LogInformation("Sensor {Sensor} automatisch für alle freigegeben", v.Label);
            released.Add(v.Label);
        }
        return released;
    }

    /// <summary>Jede Minute: gibt frei, was ansteht, und schickt Geräten ihre Fassung, sobald sie laut Reihenfolge dran sind.</summary>
    /// <param name="rules">Auch die Zuweisungen neu auswerten.</param>
    public async Task TickAsync(BastionDbContext db, AuditLog audit, bool rules, CancellationToken ct)
    {
        if (rules && Settings.Order.Stages is { Count: > 0 }) await Schedule.ReloadAsync(db, Settings.Order, ct);
        else await Schedule.ReloadFailedAsync(db, ct);
        await ApplyAsync(db, audit, ct);
        if (!Schedule.IsActive && _waiting.Count == 0) return;
        var ids = await db.Agents.AsNoTracking().Select(a => a.Id).ToListAsync(ct);
        var waiting = catalog.All.Where(v => v.Stored is not null).Select(v => v.Package.Manifest.Id).Distinct().SelectMany(s => ids.Where(a => catalog.PlannedFor(s, a) is not null).Select(a => (a, s))).ToHashSet();
        var due = _waiting.Except(waiting).Any();
        _waiting = waiting;
        if (due && catalog.Changed is { } changed) await changed(db, ct);
    }
}
