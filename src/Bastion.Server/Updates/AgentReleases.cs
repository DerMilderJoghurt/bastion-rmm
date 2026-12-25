using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Was die Verteilung über eine Version wissen muss.</summary>
/// <param name="Platforms">null = alle.</param>
public sealed record AgentRelease(Guid Id, string Version, bool Stored, IReadOnlySet<string>? Platforms, IReadOnlySet<Guid> TestAgents, bool Released, DateTimeOffset? ReleasedUtc = null)
{
    public bool Has(string? rid) => rid is null || Platforms is null || Platforms.Contains(rid);
}

/// <summary>
/// Versionen des Agents und ihre Freigabe (ab 0.59.0). Eine neue Version geht erst an ausgewählte Testgeräte und nach der Freigabe an alle,
/// egal ob sie mit dem Image kam, von GitHub geholt oder hochgeladen wurde. Gibt es mehrere, gilt die höchste.
/// </summary>
public sealed class AgentReleases(AgentPackageCatalog catalog, IOptions<BastionOptions> options, IOptions<TlsOptions> tls, AgentSchedule schedule)
{
    /// <summary>So lange darf ein Gerät laden, was ihm angeboten wurde, auch wenn es inzwischen nicht mehr dran wäre.</summary>
    private static readonly TimeSpan OfferValid = TimeSpan.FromHours(1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (Guid Release, DateTimeOffset Utc)> _offered = [];
    private volatile IReadOnlyList<AgentRelease> _all = [];
    private volatile IReadOnlyDictionary<Guid, string> _switches = new Dictionary<Guid, string>();

    /// <summary>Alle verfügbaren Versionen, die höchste zuerst.</summary>
    public IReadOnlyList<AgentRelease> All => _all;

    /// <summary>Der Umstieg auf den Go-Agent ist für alle Geräte unter Linux und macOS freigegeben.</summary>
    public bool SwitchForAll { get; private set; }

    /// <summary>Geholte und hochgeladene Pakete liegen im Datenverzeichnis und überstehen damit ein neues Image.</summary>
    public string UploadDirectory => options.Value.AgentUploadsPath is { Length: > 0 } path ? path : Path.Combine(tls.Value.DataDirectory, "agent-packages");
    public string DirectoryOf(string version) => Path.Combine(UploadDirectory, version);

    /// <summary>
    /// Beim Start: die Version aus dem Image eintragen. Auf einem Server ohne Geräte gibt es nichts zu testen, dort ist sie gleich freigegeben.
    /// </summary>
    public async Task InitializeAsync(BastionDbContext db, ILogger logger, CancellationToken ct = default)
    {
        if (!await db.AgentReleases.AnyAsync(r => r.Kind == AgentReleaseEntity.AgentKind && r.Version == AppInfo.AgentVersion, ct))
        {
            var fresh = !await db.Agents.AnyAsync(ct);
            db.AgentReleases.Add(new AgentReleaseEntity
            {
                Id = Guid.CreateVersion7(), Version = AppInfo.AgentVersion, AddedUtc = DateTimeOffset.UtcNow, ReleasedUtc = fresh ? DateTimeOffset.UtcNow : null,
            });
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Agent {Version} aus dem Image {State}", AppInfo.AgentVersion, fresh ? "freigegeben" : "wartet auf Freigabe (Einstellungen → Agent-Version)");
        }
        await ReloadAsync(db, ct);
    }

    public async Task ReloadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        SwitchForAll = await db.Settings.AsNoTracking().Where(s => s.Key == AgentSwitch.Key).Select(s => s.Value).FirstOrDefaultAsync(ct) == AgentSwitch.Go;
        _switches = await db.Agents.AsNoTracking().Where(a => a.AgentSwitch != null).ToDictionaryAsync(a => a.Id, a => a.AgentSwitch!, ct);
        _all = (await db.AgentReleases.AsNoTracking().Where(r => r.Kind == AgentReleaseEntity.AgentKind).ToListAsync(ct))
            .Where(IsAvailable)
            .Select(r => new AgentRelease(r.Id, r.Version, r.Stored,
                r.Stored ? r.Platforms.ToHashSet() : null, r.TestAgents.ToHashSet(), r.ReleasedUtc is not null, r.ReleasedUtc))
            .OrderByDescending(r => r.Version, Comparer<string>.Create(UpdateSignature.CompareVersions)).ToList();
    }

    /// <summary>Hält der Umstieg auf den Go-Agent diese Version bei diesem Gerät auf?</summary>
    private AgentSwitchWait Switch(Guid agentId, string? installed, AgentRelease release, string? rid)
        => AgentSwitch.WaitFor(installed, release.Version, rid, _switches.GetValueOrDefault(agentId), SwitchForAll, release.TestAgents.Contains(agentId));

    /// <summary>Jemand hat das Gerät auf den bisherigen Agent zurückgestellt.</summary>
    public bool IsHeld(Guid agentId) => _switches.GetValueOrDefault(agentId) == AgentSwitch.Old;

    /// <summary>Worauf der Umstieg dieses Geräts wartet, sonst <see cref="AgentSwitchWait.None"/>.</summary>
    public AgentSwitchWait SwitchWait(Guid agentId, string? installed, string? rid)
        => _switches.GetValueOrDefault(agentId) == AgentSwitch.Old && AgentSwitch.IsOld(installed, rid) ? AgentSwitchWait.Old
            : _all.Where(r => r.Released && r.Has(rid)).Select(r => Switch(agentId, installed, r, rid)).FirstOrDefault(w => w != AgentSwitchWait.None);

    /// <summary>Pakete eines früheren Images sind mit ihm verschwunden.</summary>
    public bool IsAvailable(AgentReleaseEntity release)
        => release.Stored ? Directory.Exists(DirectoryOf(release.Version)) : release.Version == AppInfo.AgentVersion;

    /// <summary>Höchste Version, die dieses Gerät bekommen darf.</summary>
    public AgentRelease? For(Guid agentId, string? rid) => Pick(_all, agentId, rid, schedule);

    internal static AgentRelease? Pick(IReadOnlyList<AgentRelease> newestFirst, Guid agentId, string? rid, AgentSchedule? schedule = null)
        => newestFirst.FirstOrDefault(r => r.Has(rid) && (r.TestAgents.Contains(agentId) || r.Released && schedule?.WaitFor(agentId, r.Version, r.ReleasedUtc) is null));

    /// <summary>Freigegebene Version, auf die das Gerät laut Reihenfolge noch wartet. null, wenn es nichts zu warten gibt oder gerade schon eine andere dran ist.</summary>
    public (AgentRelease Release, AgentWait Wait)? PlannedFor(Guid agentId, string? installed, string? rid)
    {
        if (!schedule.IsActive || !UpdateSignature.IsValidVersion(installed) || PendingFor(agentId, installed, rid) is not null || SwitchWait(agentId, installed, rid) != AgentSwitchWait.None) return null;
        foreach (var r in _all.Where(r => r.Released && r.Has(rid) && !r.TestAgents.Contains(agentId) && UpdateSignature.CompareVersions(r.Version, installed!) > 0))
            if (schedule.WaitFor(agentId, r.Version, r.ReleasedUtc) is { } wait) return (r, wait);
        return null;
    }

    public void Offered(Guid agentId, AgentRelease release) => _offered[agentId] = (release.Id, DateTimeOffset.UtcNow);

    /// <summary>Version zum Laden: die zuletzt angebotene, solange sie nicht zurückgezogen wurde.</summary>
    public AgentRelease? ForDownload(Guid agentId, string? rid)
        => _offered.TryGetValue(agentId, out var last) && DateTimeOffset.UtcNow - last.Utc < OfferValid
            && _all.FirstOrDefault(r => r.Id == last.Release) is { } release && (release.Released || release.TestAgents.Contains(agentId)) ? release : For(agentId, rid);

    /// <summary>Angebotene Version, wenn sie neuer ist als die installierte, sonst null.</summary>
    public string? PendingFor(Guid agentId, string? installed, string? rid)
        => UpdateSignature.IsValidVersion(installed) && For(agentId, rid) is { } release && UpdateSignature.CompareVersions(release.Version, installed!) > 0
            && Switch(agentId, installed, release, rid) == AgentSwitchWait.None ? release.Version : null;

    /// <summary>Neueste Version, die noch auf ihre Freigabe wartet (nur wenn sie neuer ist als die freigegebene).</summary>
    public string? Waiting => _all.FirstOrDefault() is { Released: false } newest ? newest.Version : null;

    public long SizeOf(AgentReleaseEntity release) => catalog.SizeOf(release.Stored ? DirectoryOf(release.Version) : null);

    public AgentPackage? Package(AgentRelease release, AgentPlatform platform)
        => release.Has(platform.Rid) ? catalog.Find(platform, release.Stored ? DirectoryOf(release.Version) : null) : null;

    /// <summary>Paket für neue Installationen: die höchste freigegebene Version, ohne eine solche die aus dem Image.</summary>
    public AgentPackage? InstallPackage(AgentPlatform platform)
        => _all.Where(r => r.Released).Select(r => Package(r, platform)).FirstOrDefault(p => p is not null) ?? catalog.Find(platform);
}
