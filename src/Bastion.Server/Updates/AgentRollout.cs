using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>Wie sich neue Agent-Versionen verteilen (Einstellungen → Agent-Version). Regeln, wer wann dran ist, kommen später hier dazu.</summary>
/// <param name="Automatic">Neue Versionen ohne Freigabe von Hand an alle Geräte verteilen.</param>
public sealed record AgentRolloutSettings(bool Automatic = false);

/// <summary>Gibt neue Agent-Versionen von selbst frei, wenn das eingeschaltet ist (ab 0.60.0).</summary>
public sealed class AgentRollout(AgentReleases releases, AgentUpdateOffers offers, ILogger<AgentRollout> logger)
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
        try { _settings = JsonSerializer.Deserialize<AgentRolloutSettings>(json) ?? new(); }
        catch (JsonException) { logger.LogWarning("Einstellung zur Verteilung der Agents ist nicht lesbar, neue Versionen warten auf die Freigabe"); }
    }

    public async Task SaveAsync(BastionDbContext db, AgentRolloutSettings settings, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(settings);
        await db.SaveChangesAsync(ct);
        _settings = settings;
    }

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
        offers.PushInBackground(await db.Agents.AsNoTracking().ToListAsync(ct), logger);
        return release.Version;
    }
}
