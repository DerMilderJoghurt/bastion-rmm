using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Packages;

/// <summary>
/// Kiosk im Agent-Fenster (ab 0.99.0): Benutzer installieren selbst, was eine Konfiguration dort anbietet. Das Fenster ist nicht vertrauenswürdig,
/// deshalb prüft der Server bei jedem Auftrag neu, ob das Programm für dieses Gerät freigegeben ist.
/// </summary>
public sealed class PackageKiosk(PackageService packages, ExtensionCatalog extensions, OwnPackages.OwnOrders own, IServiceScopeFactory scopes, TimeProvider time, ILogger<PackageKiosk> logger)
{
    /// <summary>So lange zeigt der Kiosk, dass etwas schiefging.</summary>
    private static readonly TimeSpan Recent = TimeSpan.FromHours(24);
    // Diese Sätze und die Texte aus InstallCauses übersetzt Bastion Connect am Gerät (kiosk_text.go).
    internal const string NotDone = "Das hat nicht geklappt. Bitte wenden Sie sich an Ihre IT.", TooMany = "Das waren gerade sehr viele Aufträge. Bitte versuchen Sie es später noch einmal.";
    private const int AlreadyThere = unchecked((int)0x8A15002B);
    /// <summary>Mehr Aufträge in kurzer Zeit nimmt er von einem Gerät nicht an.</summary>
    private const int MaxPerHour = 30;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset Since, int Count)> _starts = new();

    public async Task<IReadOnlyList<KioskGroupDto>> ListAsync(BastionDbContext db, Guid agent, CancellationToken ct)
    {
        var configs = packages.Book.Active(agent).Select(h => h.Config).Where(c => c.Kiosk && c.What != PackageRules.All).ToList();
        if (configs.Count == 0) return [];
        var now = time.GetUtcNow();
        var since = now - Recent;
        var stand = (await packages.StandsAsync(db, [agent], ct))[agent];
        packages.Refresh(agent);
        var at = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent && s.Kind == AgentActions.Updates).Select(s => (DateTimeOffset?)s.AtUtc).FirstOrDefaultAsync(ct);
        var jobs = (await db.PackageJobs.AsNoTracking().Where(j => j.AgentId == agent && j.State != PackageJobEntity.Skipped && (j.AtUtc >= since || j.State == PackageJobEntity.Waiting || j.State == PackageJobEntity.Running)).ToListAsync(ct))
            .GroupBy(j => j.PackageId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.OrderByDescending(j => j.CreatedUtc).First(), StringComparer.OrdinalIgnoreCase);
        var ids = configs.SelectMany(PackageRules.Packages).Select(p => p.Id).ToList();
        var bare = ids.Select(PackageRules.Bare).Distinct().ToList();
        var newest = (await db.PackageCatalog.AsNoTracking().Where(p => bare.Contains(p.PackageId)).Select(p => new { Id = p.Manager + ":" + p.PackageId, p.Versions }).ToListAsync(ct)).ToDictionary(p => p.Id, p => p.Versions.FirstOrDefault(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in own.Book.Items) newest[item.Key] = item.Newest?.Version;
        var device = await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => new { Customer = (Guid?)a.Site!.CustomerId, a.SoftwareUtc }).FirstOrDefaultAsync(ct);
        var customer = device?.Customer;
        var excepted = packages.Book.ExceptionsFor(agent, customer).Select(e => e.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Dasselbe Programm steht nur einmal im Kiosk, auch wenn es in zwei Konfigurationen vorkommt.
        HashSet<string> shown = new(StringComparer.OrdinalIgnoreCase);
        return [.. configs.Select(c => new KioskGroupDto(c.Id, c.Name, c.KioskRemove, [.. PackageRules.Packages(c).Where(p => !(OwnPackages.OwnBook.IsOwn(p.Id) && stand.Own.Problem(p) is not null) && shown.Add(p.Id)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => Item(p, PackageRules.Find(extensions, c.Source)?.Label ?? c.Source, stand, jobs.GetValueOrDefault(p.Id), OwnPackages.OwnBook.IsOwn(p.Id) ? device?.SoftwareUtc : at, newest.GetValueOrDefault(p.Id), excepted.Contains(p.Id)))])).Where(g => g.Items.Count > 0)];
    }

    /// <param name="at">Wann das Gerät zuletzt gesagt hat, was installiert ist. Eigene Pakete stehen in der Software-Liste, nicht bei den Updates.</param>
    internal static KioskItemDto Item(ConfigPackage p, string source, PackageStand stand, PackageJobEntity? job, DateTimeOffset? at, string? newest, bool excepted)
    {
        var here = stand.Here(p, newest);
        var (installed, available) = (here?.Version, here?.Available);
        // Seit der letzten Meldung fertig geworden: Der Stand vom Gerät hinkt noch hinterher.
        if (job is { State: PackageJobEntity.Ok or PackageJobEntity.Reboot } && !(at > job.AtUtc))
            (installed, available) = job.Action == PackageRules.Uninstall ? ((string?)null, (string?)null) : (job.Version ?? available ?? newest ?? installed ?? "", null);
        // winget sagt „schon installiert“, der Name in der Programmliste passt aber nicht zum Paket. Ohne das spränge der Knopf wortlos auf „Installieren“ zurück.
        else if (installed is null && job is { State: PackageJobEntity.Ok, Code: AlreadyThere } && job.Action != PackageRules.Uninstall) (installed, available) = (job.Version ?? newest ?? "", null);
        var wanted = p.Version ?? available ?? (installed is null ? newest : installed);
        var state = job?.State switch
        {
            PackageJobEntity.Waiting => KioskStates.Waiting,
            PackageJobEntity.Running => KioskStates.Running,
            PackageJobEntity.Reboot when job.Action != PackageRules.Uninstall => KioskStates.Reboot,
            _ when excepted => KioskStates.Blocked,
            _ when installed is null => KioskStates.None,
            _ when p.Version is { } pinned => PackageRules.Compare(installed, pinned) < 0 ? KioskStates.Update : KioskStates.Current,
            _ => string.IsNullOrEmpty(available) ? KioskStates.Current : KioskStates.Update,
        };
        // Mit einem leeren Feld kann der Benutzer am Gerät nichts anfangen.
        var message = job is { State: PackageJobEntity.Failed or PackageJobEntity.Undelivered or PackageJobEntity.Blocked } ? InstallCauses.All.GetValueOrDefault(job.Cause ?? "") is { Key: not (InstallCauses.Unknown or InstallCauses.Failed or "field") } cause ? cause.Text : NotDone : null;
        return new(p.Id, p.Name, source, installed, wanted, state, message);
    }

    /// <returns>null = angenommen, sonst denied, busy oder ein Text.</returns>
    public async Task<string?> StartAsync(BastionDbContext db, Guid agent, string account, int? session, Guid group, string package, string action, CancellationToken ct)
    {
        var config = packages.Book.Active(agent).Select(h => h.Config).FirstOrDefault(c => c.Id == group && c.Kiosk && c.What != PackageRules.All);
        if (config is null || PackageRules.Packages(config).Find(p => p.Id.Equals(package, StringComparison.OrdinalIgnoreCase)) is not { } wanted || action is not (KioskStates.Install or KioskStates.Upgrade or KioskStates.Uninstall) || action == KioskStates.Uninstall && !config.KioskRemove)
        {
            logger.LogWarning("Kiosk: {Agent} wollte „{Package}“ ({Action}), das ist dort nicht freigegeben", agent, package.ReplaceLineEndings(" "), action.ReplaceLineEndings(" "));
            return "denied";
        }
        var now = time.GetUtcNow();
        var count = _starts.AddOrUpdate(agent, _ => (now, 1), (_, old) => now - old.Since > TimeSpan.FromHours(1) ? (now, 1) : (old.Since, old.Count + 1)).Count;
        if (count > MaxPerHour) return TooMany;
        var (jobs, already) = await packages.QueueAsync(db, [agent], wanted, action, config.Source, config.RunAs, "Kiosk: " + account, ct, PackageRules.Kiosk, config.Id, session);
        if (already > 0 || jobs.Count == 0) return "busy";
        _ = Task.Run(async () =>
        {
            try { await packages.RunAsync(CancellationToken.None); }
            catch (Exception ex) { logger.LogWarning(ex, "Auftrag aus dem Kiosk nicht gleich begonnen"); }
        }, CancellationToken.None);
        return null;
    }

    // ---------- Wer einen Kiosk hat ----------

    private HashSet<Guid>? _offered;

    /// <summary>Sagt den Agents Bescheid, bei denen der Kiosk dazukommt oder wegfällt.</summary>
    public async Task TellAsync(BastionDbContext db, CancellationToken ct)
    {
        var now = packages.Book.Hits.Keys.Where(id => packages.Book.Active(id).Any(h => h.Config.Kiosk)).ToHashSet();
        var before = Interlocked.Exchange(ref _offered, now);
        // Nach einem Start von Bastion bekommt jedes Gerät seine Angaben ohnehin beim Verbinden.
        if (before is null || before.SetEquals(now)) return;
        var changed = before.Except(now).Concat(now.Except(before)).ToList();
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InterfaceSettings>().PushAsync(db, db.Agents.Where(a => changed.Contains(a.Id)), ct);
        logger.LogInformation("Kiosk: {Count} Geräte haben jetzt einen, bei {Changed} hat sich etwas geändert", now.Count, changed.Count);
    }
}
