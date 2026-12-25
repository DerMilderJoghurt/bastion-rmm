using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>
/// Arbeitet Übernahmen in eine Paketverwaltung ab (ab 0.68.6): je Gerät eine nach der anderen und höchstens <see cref="Parallel"/> Geräte
/// zugleich, damit die Paketquelle nicht alle auf einmal bedienen muss. Was offline ist, kommt an die Reihe, sobald es sich verbindet.
/// </summary>
public sealed partial class PackageTakeovers(IServiceScopeFactory scopes, AgentConnectionTracker tracker, ExtensionCatalog extensions, InstallQueues installs, TimeProvider time, ILogger<PackageTakeovers> logger) : BackgroundService
{
    public const int Parallel = 5;
    /// <summary>So lange darf eine Übernahme dauern, der Agent selbst bricht nach einer Stunde ab.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(90), Keep = TimeSpan.FromDays(30);

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]|(?<=^|\s)(v?\d+(\.\d+)+\S*|v?\d+|x64|x86|amd64|arm64|(32|64)[- ]?bit|version|[a-z]{2}-[a-z]{2})(?=\s|$)", RegexOptions.IgnoreCase)] private static partial Regex Noise();

    /// <summary>Derselbe Name für alle Fassungen eines Programms: „KeePass Password Safe 2.57 (x64)“ → „keepass password safe“</summary>
    public static string KeyOf(string name)
    {
        var text = Regex.Replace(Noise().Replace(name, " "), @"\s+", " ").Trim(' ', '-', ',', '.').ToLowerInvariant();
        return text.Length == 0 ? name.Trim().ToLowerInvariant() : text.Length > 200 ? text[..200] : text;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), time);
        var cleaned = DateTimeOffset.MinValue;
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                var now = time.GetUtcNow();
                if (now - cleaned > TimeSpan.FromHours(1))
                {
                    var old = now - Keep;
                    await db.PackageTakeovers.Where(t => t.FinishedUtc != null && t.FinishedUtc < old).ExecuteDeleteAsync(ct);
                    cleaned = now;
                }
                await StepAsync(db, scope.ServiceProvider.GetRequiredService<AgentActionService>(), scope.ServiceProvider.GetRequiredService<AuditLog>(), now, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Übernahmen nicht abgearbeitet"); }
        }
    }

    private async Task StepAsync(BastionDbContext db, AgentActionService actions, AuditLog audit, DateTimeOffset now, CancellationToken ct)
    {
        var open = await db.PackageTakeovers.Where(t => t.Status == PackageTakeoverEntity.Waiting || t.Status == PackageTakeoverEntity.Running).OrderBy(t => t.CreatedUtc).ToListAsync(ct);
        if (open.Count == 0) return;
        foreach (var lost in open.Where(t => t.Status == PackageTakeoverEntity.Running && now - t.StartedUtc > Limit && !installs.Pending(t.AgentId, t.JobId)))
            (lost.Status, lost.Message, lost.FinishedUtc) = (PackageTakeoverEntity.Failed, "Keine Rückmeldung vom Gerät, vermutlich wurde es neu gestartet.", now);
        await db.SaveChangesAsync(ct);

        foreach (var next in Next(open, tracker.IsConnected, now))
        {
            var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == next.AgentId, ct);
            if (agent is null) continue;
            AgentActionResult result;
            try { result = await actions.RunAsync(next.AgentId, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = next.Package.Length == 0 ? "sourceinstall" : "extra", ["id"] = next.Package.Length == 0 ? next.Source : $"takeover:{next.Source}/{next.Package}" }, next.RequestedBy, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { result = new AgentActionResult(false, ex.Message); }
            if (result.Ok && result.JobId() is { } job)
            {
                (next.Status, next.JobId, next.StartedUtc, next.Message) = (PackageTakeoverEntity.Running, job, now, null);
                await audit.WriteAsAsync(null, next.RequestedBy, next.Package.Length == 0 ? "apps.sourceinstall" : "updates.extra", agent, next.Package.Length == 0 ? next.Name : $"{next.Name} (takeover:{next.Source}/{next.Package})", ct: ct, jobId: job);
            }
            // Das Gerät ist beschäftigt oder gerade weg: Es bleibt an der Reihe, die Meldung steht bis dahin in der Liste.
            else if (IsLater(result.Message)) (next.Message, next.StartedUtc) = (Clip(result.Message), now);
            else (next.Status, next.Message, next.FinishedUtc) = (PackageTakeoverEntity.Failed, Clip(result.Message), now);
            await db.SaveChangesAsync(ct);
            // Sehr kurze Aufträge sind schon fertig, bevor ihre Nummer gespeichert ist.
            if (next.JobId is { } done && _early.TryRemove(done, out var early)) await FinishAsync(db, next.AgentId, done, early.Ok, early.Message);
        }
    }

    /// <summary>Was jetzt an der Reihe ist. Ein abgewiesener Versuch wartet eine Minute.</summary>
    internal static List<PackageTakeoverEntity> Next(IReadOnlyList<PackageTakeoverEntity> open, Func<Guid, bool> online, DateTimeOffset now)
    {
        var busy = open.Where(t => t.Status == PackageTakeoverEntity.Running).Select(t => t.AgentId).ToHashSet();
        return open.Where(t => t.Status == PackageTakeoverEntity.Waiting && !busy.Contains(t.AgentId) && online(t.AgentId) && !(now - t.StartedUtc < TimeSpan.FromMinutes(1)))
            .DistinctBy(t => t.AgentId).Take(Math.Max(0, Parallel - busy.Count)).ToList();
    }

    /// <summary>Lohnt ein späterer Versuch? Alles andere lehnt der Agent auch beim nächsten Mal ab.</summary>
    internal static bool IsLater(string message) => message.StartsWith("Es läuft ", StringComparison.Ordinal) || message.StartsWith("Es wird ", StringComparison.Ordinal) || message.StartsWith("Es werden ", StringComparison.Ordinal)
        || message is "Das Gerät ist offline." or "Das Gerät hat nicht rechtzeitig geantwortet.";

    private static readonly ConcurrentDictionary<string, (bool Ok, string Message)> _early = new();

    /// <summary>Der Agent meldet das Ende eines Auftrags.</summary>
    public static async Task FinishAsync(BastionDbContext db, Guid agent, string job, bool ok, string message)
    {
        var (status, text, now) = (ok ? PackageTakeoverEntity.Ok : PackageTakeoverEntity.Failed, ok ? null : Clip(message), DateTimeOffset.UtcNow);
        var found = await db.PackageTakeovers.Where(t => t.AgentId == agent && t.JobId == job && t.Status == PackageTakeoverEntity.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, status).SetProperty(t => t.Message, text).SetProperty(t => t.FinishedUtc, now));
        if (found > 0 || !await db.PackageTakeovers.AnyAsync(t => t.AgentId == agent && t.Status == PackageTakeoverEntity.Waiting)) return;
        if (_early.Count > 500) _early.Clear();
        _early[job] = (ok, message);
    }

    private static string Clip(string text) => text.Length > 500 ? text[..500] : text;

    // ---------- Zuordnungen ----------

    private volatile IReadOnlyDictionary<(string Source, string Program, string Package), bool> _mappings = new Dictionary<(string, string, string), bool>();

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        _mappings = (await db.PackageMappings.AsNoTracking().ToListAsync(ct)).ToDictionary(m => (m.Source, m.Program, m.Package), m => m.Fits);
        extensions.Mapped = Apply;
    }

    /// <summary>Entscheidung zu dieser Zuordnung: true = passt, false = passt nicht, null = noch keine.</summary>
    public bool? Decision(PackageMatchDto match) => _mappings.TryGetValue((match.Source, KeyOf(match.Name), match.Package), out var fits) ? fits : null;

    private PackageMatchDto? Apply(PackageMatchDto match) => match.Managed || match.Sure && Decision(match) is not false ? match
        : Decision(match) switch { true => match with { Sure = true, Newer = LooseVersion.IsNewer(match.Version, match.Installed) }, false => null, _ => match };

    /// <param name="fits">null nimmt die Entscheidung zurück.</param>
    public async Task DecideAsync(BastionDbContext db, string source, string program, string package, bool? fits, string user, CancellationToken ct)
    {
        var row = await db.PackageMappings.FirstOrDefaultAsync(m => m.Source == source && m.Program == program && m.Package == package, ct);
        if (fits is not { } value) { if (row is not null) db.PackageMappings.Remove(row); }
        else
        {
            if (row is null) db.PackageMappings.Add(row = new PackageMappingEntity { Source = source, Program = program, Package = package });
            (row.Fits, row.DecidedBy, row.DecidedUtc) = (value, user, time.GetUtcNow());
        }
        await db.SaveChangesAsync(ct);
        await LoadAsync(db, ct);
    }

    // ---------- Übersicht ----------

    /// <summary>Vergleich der Programme auf einem Gerät, aus dem letzten gemeldeten Stand im Reiter „Updates“.</summary>
    public static async Task<Dictionary<Guid, List<PackageMatchDto>>> MatchesAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, CancellationToken ct)
    {
        // Nur den einen Teil laden: Mit Verlauf und Updates sind die Stände vieler Geräte sonst mehrere Megabyte.
        var rows = await db.Database.SqlQuery<MatchRow>($"""
            SELECT agent_id, (data_json->'matches')::text AS matches FROM agent_snapshots
            WHERE kind = {AgentActions.Updates} AND agent_id = ANY({agents.ToArray()}) AND jsonb_typeof(data_json->'matches') = 'array'
            """).ToListAsync(ct);
        var result = new Dictionary<Guid, List<PackageMatchDto>>();
        foreach (var row in rows)
            try { result[row.AgentId] = JsonSerializer.Deserialize<List<PackageMatchDto>>(row.Matches, JsonSerializerOptions.Web) ?? []; }
            catch (JsonException) { }
        return result;
    }

    private sealed record MatchRow(Guid AgentId, string Matches);
}
