using Bastion.Sensors;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Ausfälle des Anschlusses an einem Standort (ab 0.83.0), zum Beispiel für den Internetanbieter. Der Anschluss war weg, wenn mindestens ein überwachtes Gerät ohne Ankündigung
/// fehlte und in dieser Zeit kein anderes Gerät am Standort verbunden war. Heruntergefahrene Geräte, Wartung und Zeiten ohne laufendes Bastion zählen nicht.
/// </summary>
public sealed record OutageReport(DateTimeOffset From, DateTimeOffset To, IReadOnlyList<OutageReport.Row> Outages, IReadOnlyList<OutageReport.Fault> Faults, int Watched)
{
    /// <param name="End">null = dauert an.</param>
    /// <param name="Devices">So viele überwachte Geräte fehlten.</param>
    /// <param name="Elsewhere">Zur selben Zeit waren auch alle anderen Standorte weg. Dann lag es eher an Bastion, das zählt nicht mit.</param>
    public sealed record Row(DateTimeOffset Start, DateTimeOffset? End, TimeSpan Duration, int Devices, bool Elsewhere);
    /// <summary>Was ein Check für die Leitung vor Ort gemessen hat.</summary>
    public sealed record Fault(DateTimeOffset Start, DateTimeOffset End, string Device, string Check, string Message, bool Error) { public TimeSpan Duration => End - Start; }

    public static readonly TimeSpan Together = TimeSpan.FromMinutes(2);
    public static readonly IReadOnlyList<int> MinMinutes = [1, 5, 15, 60];
    public IEnumerable<Row> Counted => Outages.Where(o => !o.Elsewhere);
    public TimeSpan Total => new(Counted.Sum(o => o.Duration.Ticks));
    public TimeSpan Longest => Counted.Select(o => o.Duration).DefaultIfEmpty().Max();
    /// <summary>Anteil der Zeit, in der der Anschluss lief. null = es gibt kein überwachtes Gerät.</summary>
    public double? Percent => Watched == 0 || To <= From ? null : Math.Round(100 * (1 - Total / (To - From)), 3);

    /// <summary>Verbindungen eines Geräts.</summary>
    public sealed record Device(Guid Id, Guid? Site, bool Watched, DateTimeOffset KnownFrom, IReadOnlyList<(DateTimeOffset Start, DateTimeOffset? End, string? Kind)> Online);
    private readonly record struct Gap(DateTimeOffset Start, DateTimeOffset End);

    public static List<Row> Find(IReadOnlyList<Device> all, Guid site, DateTimeOffset from, DateTimeOffset to, TimeSpan least, IEnumerable<MaintenanceLog.Span> maintenance)
    {
        var (here, there) = (all.Where(d => d.Site == site).ToList(), all.Where(d => d.Site is { } s && s != site && d.Online.Count > 0).ToList());
        var gaps = here.Where(d => d.Watched).ToDictionary(d => d.Id, d => Gaps(d, from, to));
        // Ist auch nur ein Gerät verbunden, geht der Anschluss.
        var up = MaintenanceLog.Merge(here.SelectMany(d => d.Online).Select(o => new MaintenanceLog.Span(o.Start, o.End ?? to)).Concat(maintenance));
        var rows = new List<Row>();
        foreach (var gone in MaintenanceLog.Merge(gaps.Values.SelectMany(g => g).Select(g => new MaintenanceLog.Span(g.Start, g.End))))
        {
            var at = gone.Start;
            foreach (var u in up.Where(u => u.End > gone.Start && u.Start < gone.End).Append(new(gone.End, gone.End)))
            {
                if (u.Start - at >= least)
                {
                    var (start, end) = (at, u.Start);
                    var devices = gaps.Values.Count(g => g.Exists(x => x.Start < end && x.End > start));
                    var others = there.Where(d => d.Online.Any(o => o.Start < start - Together && (o.End ?? to) > start - Together)).ToList();
                    var elsewhere = others.Count > 0 && others.TrueForAll(d => !d.Online.Any(o => o.Start <= start + Together && (o.End ?? to) > start + Together));
                    rows.Add(new(start, end >= to ? null : end, end - start, devices, elsewhere));
                }
                at = u.End > at ? u.End : at;
                if (at >= gone.End) break;
            }
        }
        return rows;
    }

    /// <summary>Zeiten, in denen ein Gerät ohne Ankündigung fehlte.</summary>
    private static List<Gap> Gaps(Device d, DateTimeOffset from, DateTimeOffset to)
    {
        var list = new List<Gap>();
        DateTimeOffset? since = null;
        foreach (var (start, end, kind) in d.Online.OrderBy(o => o.Start))
        {
            if (since is { } s && start > s) Add(s, start);
            // Überlappende Verbindungen: Es zählt die, die zuletzt endet.
            since = end is null ? to : AvailabilityReport.IsPlanned(kind) ? null : since > end ? since : end;
        }
        if (since is { } last && last < to) Add(last, to);
        return list;

        void Add(DateTimeOffset a, DateTimeOffset b)
        {
            if (a < from) a = from;
            if (a < d.KnownFrom) a = d.KnownFrom;
            if (b > to) b = to;
            if (b > a) list.Add(new(a, b));
        }
    }

    /// <summary>Fasst aufeinanderfolgende schlechte Messungen zusammen.</summary>
    public static List<(DateTimeOffset Start, DateTimeOffset End, string Message, bool Error)> Runs(IEnumerable<(DateTimeOffset At, short Status, string Message)> bad, TimeSpan every)
    {
        var list = new List<(DateTimeOffset Start, DateTimeOffset End, string Message, bool Error)>();
        foreach (var (at, status, message) in bad.OrderBy(b => b.At))
        {
            var error = status == (short)SensorStatus.Error;
            if (list.Count > 0 && at <= list[^1].End + every / 2 + TimeSpan.FromSeconds(30)) list[^1] = (list[^1].Start, at + every, error && !list[^1].Error ? message : list[^1].Message, error || list[^1].Error);
            else list.Add((at, at + every, message, error));
        }
        return list;
    }

    public static async Task<OutageReport> LoadAsync(BastionDbContext db, SiteEntity site, DateTimeOffset from, DateTimeOffset to, int minutes, DateTimeOffset? kept, CancellationToken ct)
    {
        if (kept is { } k && k > from) from = k;
        var agents = await db.Agents.AsNoTracking().Select(a => new { a.Id, a.Hostname, a.SiteId, a.CreatedUtc, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.OfflineMonitoring }).ToListAsync(ct);
        var online = (await AvailabilityLog.Since(db, from).Where(a => a.StartUtc < to).Select(a => new { a.AgentId, a.StartUtc, a.EndUtc, a.EndKind }).ToListAsync(ct)).ToLookup(a => a.AgentId, a => (a.StartUtc, a.EndUtc, a.EndKind));
        var devices = agents.ConvertAll(a => new Device(a.Id, a.SiteId, new AgentEntity { OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, OfflineMonitoring = a.OfflineMonitoring }.Watched, a.CreatedUtc, [.. online[a.Id]]));
        var care = await db.MaintenancePeriods.AsNoTracking().Where(p => p.EndUtc > from && p.EndUtc > p.StartUtc && (p.SiteId == site.Id || p.CustomerId == site.CustomerId)).Select(p => new { p.StartUtc, p.EndUtc }).ToListAsync(ct);
        // Vor dem ersten Gerät war noch nichts zu sehen.
        var watched = devices.Where(d => d.Site == site.Id && d.Watched).ToList();
        if (watched.Count > 0 && watched.Min(d => d.KnownFrom) is var first && first > from) from = first < to ? first : to;
        var rows = Find(devices, site.Id, from, to, TimeSpan.FromMinutes(minutes), care.Select(p => new MaintenanceLog.Span(p.StartUtc, p.EndUtc)));

        var names = agents.Where(a => a.SiteId == site.Id).ToDictionary(a => a.Id, a => a.Hostname);
        foreach (var d in await db.NetworkDevices.AsNoTracking().Where(d => d.SiteId == site.Id || d.SiteId == null && d.Monitor!.SiteId == site.Id).Select(d => new { d.Id, d.Name }).ToListAsync(ct)) names[d.Id] = d.Name;
        var checks = await db.Checks.AsNoTracking().Where(c => c.Sensor == "line" || c.Sensor == "internet").Select(c => new { c.Id, c.Name, c.Sensor, c.IntervalSeconds }).ToDictionaryAsync(c => c.Id, ct);
        var (ids, places) = (checks.Keys.ToList(), names.Keys.ToList());
        // Beim Internetzugang ist auch eine neue Adresse eine Warnung. Eine Störung ist das nicht.
        var bad = ids.Count == 0 ? [] : (await db.CheckResults.AsNoTracking().Where(r => ids.Contains(r.CheckId) && places.Contains(r.DeviceId) && r.AtUtc >= from && r.AtUtc < to && (r.Status == (short)SensorStatus.Error || r.Status == (short)SensorStatus.Warning))
            .Select(r => new { r.CheckId, r.DeviceId, r.AtUtc, r.Status, r.Message }).ToListAsync(ct)).Where(r => r.Status == (short)SensorStatus.Error || checks[r.CheckId].Sensor == "line").ToList();
        var faults = bad.GroupBy(r => (r.CheckId, r.DeviceId)).SelectMany(g => Runs(g.Select(r => (r.AtUtc, r.Status, r.Message)), TimeSpan.FromSeconds(Math.Clamp(checks[g.Key.CheckId].IntervalSeconds, 10, 3600)))
            .Select(r => new Fault(r.Start, r.End < to ? r.End : to, names[g.Key.DeviceId], checks[g.Key.CheckId].Name, r.Message, r.Error))).Where(f => f.Duration >= TimeSpan.FromMinutes(minutes)).OrderByDescending(f => f.Start).ToList();
        return new(from, to, [.. rows.OrderByDescending(r => r.Start)], faults, watched.Count);
    }

    public static string Text(TimeSpan time) => (time.TotalMinutes >= 1 ? TimeSpan.FromMinutes(Math.Round(time.TotalMinutes)) : time) is var t && t.TotalDays >= 1 ? $"{(int)t.TotalDays} {((int)t.TotalDays == 1 ? "Tag" : "Tage")} {t.Hours} Std" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} Std {t.Minutes} Min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} Min" : $"{Math.Max(0, (int)t.TotalSeconds)} Sek";
}
