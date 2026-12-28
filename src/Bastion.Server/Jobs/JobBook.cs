using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Jobs;

/// <summary>Angaben zu einem Gerät, die ein Job braucht.</summary>
/// <param name="Boot">Letzter Start, null = unbekannt.</param>
public sealed record JobDevice(Guid Id, [property: AsIs] string Name, string Platform, string Type, Guid? Site, [property: AsIs] string SiteName, Guid? Customer, [property: AsIs] string CustomerName, TimeZoneInfo Zone, string Agent, bool Small, DateTimeOffset? Boot, DateTimeOffset? LastSeen);

/// <summary>Zuweisung, über die ein Job ein Gerät trifft.</summary>
public sealed record JobSource([property: AsIs] string Name, string Href);

/// <summary>Alle Jobs zu einem Zeitpunkt, und auf welchen Geräten sie laufen.</summary>
public sealed class JobBook
{
    private static readonly IReadOnlyDictionary<Guid, IReadOnlyList<JobSource>> Nobody = new Dictionary<Guid, IReadOnlyList<JobSource>>();
    public IReadOnlyDictionary<Guid, JobEntity> Jobs { get; init; } = new Dictionary<Guid, JobEntity>();
    public IReadOnlyDictionary<Guid, JobDevice> Devices { get; init; } = new Dictionary<Guid, JobDevice>();
    /// <summary>Je Job die Geräte und warum sie dabei sind. Ohne Zuweisung sind sie einzeln gewählt.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, IReadOnlyList<JobSource>>> Hits { get; init; } = new Dictionary<Guid, IReadOnlyDictionary<Guid, IReadOnlyList<JobSource>>>();
    /// <summary>Getroffene Geräte, auf denen diese Art nicht geht.</summary>
    public IReadOnlyDictionary<Guid, int> Unfit { get; init; } = new Dictionary<Guid, int>();

    public IReadOnlyDictionary<Guid, IReadOnlyList<JobSource>> Of(Guid job) => Hits.GetValueOrDefault(job) ?? Nobody;
    public IEnumerable<JobEntity> For(Guid agent) => Jobs.Values.Where(j => Of(j.Id).ContainsKey(agent));

    public static async Task<Dictionary<Guid, JobDevice>> DevicesAsync(BastionDbContext db, ScheduleZones zones, IQueryable<AgentEntity> agents, CancellationToken ct)
        => (await agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new
        {
            a.Id, a.Hostname, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.SiteId, SiteName = a.Site!.Name, Customer = (Guid?)a.Site.CustomerId, CustomerName = a.Site.Customer!.Name, a.TimeZone, a.AgentVersion, Small = a.SmallJson != null, a.StartedUtc, a.BootTimeUtc, a.LastSeenUtc,
        }).ToListAsync(ct)).ToDictionary(a => a.Id, a => new JobDevice(a.Id, a.Hostname, a.OsPlatform ?? "", AgentEntity.TypeOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride) ?? "–", a.SiteId, a.SiteName ?? "", a.Customer, a.CustomerName ?? "",
            zones.For(a.Id, a.SiteId, null, a.Customer, null, a.TimeZone).Zone, a.AgentVersion, a.Small, a.StartedUtc ?? a.BootTimeUtc, a.LastSeenUtc));

    /// <summary>Wertet aus, welche Geräte die Jobs treffen. Auch für die Vorschau im Formular mit einem Job, den es noch nicht gibt.</summary>
    public static async Task<JobBook> BuildAsync(BastionDbContext db, ScheduleZones zones, IReadOnlyList<JobEntity> jobs, CancellationToken ct)
    {
        if (jobs.Count == 0) return new();
        var devices = await DevicesAsync(db, zones, db.Agents, ct);
        var pairs = jobs.SelectMany(j => j.Rules.Distinct().Select(r => (Rule: r, Job: j))).ToLookup(x => x.Rule, x => x.Job);
        var hits = jobs.ToDictionary(j => j.Id, _ => new Dictionary<Guid, IReadOnlyList<JobSource>>());
        if (pairs.Count > 0)
        {
            var (entities, evaluator, facts) = await AssignmentPick.LoadAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), ct);
            // Alle zutreffenden gelten zusammen, eine Rangfolge gibt es nicht.
            foreach (var (agent, found) in AssignmentPick.Hits(facts, entities, [.. pairs.Select(p => (p.Key, p.ToList()))], _ => 0, evaluator))
                foreach (var (target, list) in found)
                    foreach (var job in list)
                        hits[job.Id][agent] = [.. hits[job.Id].GetValueOrDefault(agent) ?? [], new(target.Name, target.Href)];
        }
        Dictionary<Guid, int> unfit = [];
        foreach (var job in jobs)
        {
            var (mine, options) = (hits[job.Id], JobRules.Options(job));
            foreach (var id in job.Devices) mine.TryAdd(id, []);
            foreach (var id in mine.Keys.Where(id => !devices.ContainsKey(id)).ToList()) mine.Remove(id);
            var wrong = mine.Keys.Where(id => JobRules.Unfit(job, options, devices[id].Platform) is not null).ToList();
            foreach (var id in wrong) mine.Remove(id);
            unfit[job.Id] = wrong.Count;
        }
        return new() { Jobs = jobs.ToDictionary(j => j.Id), Devices = devices, Hits = hits.ToDictionary(h => h.Key, h => (IReadOnlyDictionary<Guid, IReadOnlyList<JobSource>>)h.Value), Unfit = unfit };
    }
}
