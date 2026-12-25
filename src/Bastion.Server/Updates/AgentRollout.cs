using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>Wie sich neue Agent-Versionen verteilen (Einstellungen → Agent-Version). <see cref="AgentSchedule"/> wertet die Stufen aus.</summary>
/// <param name="Automatic">Neue Versionen ohne Freigabe von Hand an alle Geräte verteilen. Ab Werk an (seit 0.78.0).</param>
/// <param name="Stages">Gruppen mit eigener Wartezeit oder Uhrzeit (ab 0.63.0).</param>
/// <param name="Others">Geräte, auf die keine Zuweisung zutrifft. null = sofort.</param>
/// <param name="HoldOnFailure">Scheitert eine Version auf einem Gerät, bekommen Gruppen mit Wartezeit sie vorerst nicht.</param>
/// <param name="Decided">Ob <paramref name="Automatic"/> schon nach der neuen Vorgabe gesetzt ist, siehe <see cref="AgentRollout.AdoptAsync"/>.</param>
public sealed record AgentRolloutSettings(bool Automatic = true, IReadOnlyList<AgentStage>? Stages = null, AgentStage? Others = null, bool HoldOnFailure = true, bool Decided = false)
{
    /// <summary>Längste Wartezeit. So lange müssen auch ältere Pakete noch da sein.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int MaxDays => Math.Max(0, (Stages ?? []).Append(Others ?? new()).Max(s => s.Days));
}

/// <summary>Gibt neue Agent-Versionen von selbst frei, wenn das eingeschaltet ist (ab 0.60.0).</summary>
public sealed class AgentRollout(AgentReleases releases, AgentUpdateOffers offers, AgentSchedule schedule, ILogger<AgentRollout> logger)
{
    private const string Key = "agent.rollout";
    /// <summary>Steht als Benutzer an der Freigabe.</summary>
    public const string Automatically = "automatisch";

    private volatile AgentRolloutSettings _settings = new();
    public AgentRolloutSettings Settings => _settings;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (json is null) return;
        try
        {
            _settings = JsonSerializer.Deserialize<AgentRolloutSettings>(json) ?? new();
            await schedule.ReloadAsync(db, _settings, ct);
        }
        catch (JsonException)
        {
            logger.LogWarning("Einstellung zur Verteilung der Agents ist nicht lesbar, neue Versionen warten auf die Freigabe");
            _settings = new(Automatic: false, Decided: true);
        }
    }

    /// <summary>
    /// Bis 0.77.0 war das automatische Verteilen ab Werk aus, jetzt ist es an. Einmal nach dem Update schaltet Bastion es deshalb ein, außer jemand hat es selbst ausgeschaltet.
    /// Das steht nur im Verlauf, denn gespeichert war in beiden Fällen dasselbe.
    /// </summary>
    public async Task AdoptAsync(BastionDbContext db, AuditLog audit, CancellationToken ct)
    {
        if (Settings.Decided) return;
        var was = await db.Settings.AnyAsync(s => s.Key == Key, ct) && Settings.Automatic;
        var last = was ? null : await db.AuditLog.AsNoTracking().Where(a => a.Action == "agentversion.auto").OrderByDescending(a => a.TimeUtc).Select(a => a.Details).FirstOrDefaultAsync(ct);
        await SaveAsync(db, Settings with { Automatic = last != "aus", Decided = true }, ct);
        if (!was && Settings.Automatic && await db.Agents.AnyAsync(ct)) await audit.WriteAsAsync(null, "Bastion", "agentversion.auto", null, "ein, Vorgabe seit Bastion 0.78.0", ct);
    }

    public async Task SaveAsync(BastionDbContext db, AgentRolloutSettings settings, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(settings);
        await db.SaveChangesAsync(ct);
        _settings = settings;
        await schedule.ReloadAsync(db, settings, ct);
    }

    /// <summary>Nach einer Änderung an den Zuweisungen.</summary>
    public Task RefreshAsync(BastionDbContext db, CancellationToken ct) => Settings.Stages is { Count: > 0 } ? schedule.ReloadAsync(db, Settings, ct) : Task.CompletedTask;

    /// <summary>Stufe, die diese Zuweisung verwendet.</summary>
    public AgentStage? StageOf(Guid rule) => Settings.Stages?.FirstOrDefault(s => s.RuleId == rule);

    /// <summary>
    /// Welche Version von selbst freigegeben wird. Hochgeladene nie: Wer ein eigenes Paket hochlädt, will es erst ausprobieren.
    /// Auch zurückgezogene und auf einem Gerät gescheiterte Versionen brauchen einen Menschen.
    /// </summary>
    internal static AgentReleaseEntity? Next(IEnumerable<AgentReleaseEntity> available, IReadOnlySet<string> failed)
    {
        var newest = available.OrderByDescending(r => r.Version, Comparer<string>.Create(UpdateSignature.CompareVersions))
            .TakeWhile(r => r.ReleasedUtc is null);
        return newest.FirstOrDefault(r => r.Source != AgentReleaseEntity.FromUpload && r.WithdrawnUtc is null && !failed.Contains(r.Version));
    }

    /// <summary>Version, die beim Einschalten sofort freigegeben würde.</summary>
    public async Task<AgentReleaseEntity?> NextAsync(BastionDbContext db, CancellationToken ct)
    {
        var all = (await db.AgentReleases.Where(r => r.Kind == AgentReleaseEntity.AgentKind).ToListAsync(ct)).Where(releases.IsAvailable);
        var failed = (await db.Agents.Where(a => a.AgentUpdateJson != null).Select(a => a.AgentUpdateJson).ToListAsync(ct))
            .Select(AgentUpdateStatus.Parse).Where(s => s is { Failed: true }).Select(s => s!.Version).ToHashSet();
        return Next(all, failed);
    }

    /// <summary>Gibt die neueste Version frei, wenn es eingeschaltet ist. Liefert ihre Nummer, sonst null.</summary>
    public async Task<string?> ApplyAsync(BastionDbContext db, AuditLog audit, CancellationToken ct)
    {
        if (!Settings.Automatic) return null;
        if (await NextAsync(db, ct) is not { } release) return null;

        (release.ReleasedUtc, release.ReleasedBy) = (DateTimeOffset.UtcNow, Automatically);
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        await audit.WriteAsAsync(null, "Bastion", "agentversion.release", release.Version, Automatically, ct);
        logger.LogInformation("Agent {Version} automatisch für alle freigegeben", release.Version);
        offers.PushInBackground(await db.Agents.AsNoTracking().WithoutInventory().ToListAsync(ct), logger);
        return release.Version;
    }
}
