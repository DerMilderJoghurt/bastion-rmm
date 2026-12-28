using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>Was die gemeinsame Ansicht der Schwachstellen braucht (Shared/_Vulnerabilities.cshtml).</summary>
/// <param name="CustomerId">null = alle Kunden, also die Seite „Sicherheit“.</param>
public sealed record VulnerabilityPage(Guid? CustomerId, IReadOnlyList<(Guid Id, string Name)> Customers, IReadOnlyList<string> Tags, bool CanManage);

/// <summary>
/// „Sicherheit“ (ab 0.69.0): bekannte Schwachstellen über alle Geräte. Der Reiter am Kunden und der am Gerät holen ihre Daten ebenfalls hier.
/// </summary>
public sealed class SecurityModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, AgentActionService actions, VulnFeeds feeds, VulnScans scans, ScanPlans plans, ScanFolders folders, VulnDisplays displays, ScheduleZones zones, AuditLog audit, TimeProvider time) : PageModel
{
    public const int MaxCves = 5000, MaxHide = 5000, MaxFix = 200;
    public VulnerabilityPage View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesView)) return Forbid();
        View = await PageAsync(db, access, null, ct);
        return Page();
    }

    public static async Task<VulnerabilityPage> PageAsync(BastionDbContext db, EffectiveAccess access, Guid? customer, CancellationToken ct)
    {
        var agents = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.VulnerabilitiesView).Where(a => a.RemovalRequestedUtc == null && (customer == null || a.Site!.CustomerId == customer));
        var tags = await Bastion.Server.Customers.TagInheritance.NamesAsync(db, agents, null, ct);
        var customers = customer is not null ? [] : (await agents.Where(a => a.Site != null).Select(a => new { a.Site!.CustomerId, a.Site.Customer!.Name }).Distinct().ToListAsync(ct))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c => (c.CustomerId, c.Name)).ToList();
        return new(customer, customers, tags, customer is { } id ? access.Has(Permissions.Any.VulnerabilitiesManage, id) : access.HasAny(Permissions.Any.VulnerabilitiesManage));
    }

    private sealed record Device(Guid Id, string Name, string Platform, string Os, string AgentVersion, Guid? CustomerId, string? Customer, Guid? SiteId, string? Site);

    /// <summary>Geräte, die der Benutzer mit diesem Recht sehen darf, eingegrenzt auf Kunde und Tags.</summary>
    private Task<List<Device>> DevicesAsync(EffectiveAccess access, string permission, Guid? customer, CancellationToken ct, IReadOnlyCollection<Guid>? ids = null)
        => DevicesAsync(access, permission, customer?.ToString(), null, ct, ids);

    /// <summary>Kunde und Tags sind Filter mit drei Zuständen (<see cref="Picked"/>).</summary>
    private async Task<List<Device>> DevicesAsync(EffectiveAccess access, string permission, string? customer, string[]? tags, CancellationToken ct, IReadOnlyCollection<Guid>? ids = null)
    {
        var query = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, permission).Where(a => a.RemovalRequestedUtc == null);
        query = query.Where(Picked.Parse(customer), x => { var wanted = x.Ids(); return a => a.Site != null && wanted.Contains(a.Site.CustomerId); });
        var picked = Picked.Parse(tags);
        foreach (var (names, inside) in new[] { (picked.In, true), (picked.Out, false) })
        {
            if (names.Length == 0) continue;
            var tagged = await Bastion.Server.Customers.TagInheritance.DevicesWithAsync(db, names, ct);
            query = query.Where(a => tagged.Contains(a.Id) == inside);
        }
        if (ids is not null) query = query.Where(a => ids.Contains(a.Id));
        return await query.Select(a => new Device(a.Id, a.Hostname, a.OsPlatform, a.OsDescription, a.AgentVersion, a.Site != null ? a.Site.CustomerId : null, a.Site != null ? a.Site.Customer!.Name : null, a.SiteId, a.Site != null ? a.Site.Name : null)).ToListAsync(ct);
    }

    private static VulnFilter Filter(string? severity, string? kind, bool unfixed, string? q, string? epss)
        => new(Picked.Parse(severity), Picked.Parse(kind), unfixed, q is { Length: > 100 } ? q[..100] : q, Picked.Parse(epss));

    private static object Counts(VulnCounts c) => new { c.Critical, c.High, c.Medium, c.Low, c.None, c.Exploited, c.Overdue, c.Total, c.Findings, c.Conditional, c.Epss };
    private object? Progress(Guid id) => scans.ProgressOf(id) is { } p ? new { p.Percent, p.Step, p.About } : null;

    private async Task<object> FeedStateAsync(CancellationToken ct)
    {
        var rows = await db.VulnFeeds.AsNoTracking().Where(f => f.FetchedUtc != null).Select(f => new { f.Key, f.FetchedUtc }).ToListAsync(ct);
        return new { feeds.Enabled, feeds.Running, updated = rows.Max(r => r.FetchedUtc), complete = rows.Any(r => r.Key == "cve") && rows.Any(r => r.Key == "nvd"), waiting = scans.Waiting };
    }

    // ---- Übersicht ----
    public async Task<IActionResult> OnGetDataAsync(string? customer, string[]? tags, string? severity, string? kind, bool unfixed, string? q, string? epss, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesView)) return Forbid();
        var devices = await DevicesAsync(access, Permissions.VulnerabilitiesView, customer, tags, ct);
        // Wo die Anzeige aus ist, zählt nichts mit. Nur, dass dort Geräte fehlen, steht da.
        var places = devices.Select(d => OffAt(d)).OfType<string>().ToList();
        devices.RemoveAll(d => OffAt(d) is not null);
        var ids = devices.Select(d => d.Id).ToList();
        var filter = Filter(severity, kind, unfixed, q, epss);
        var (total, rows, software) = await VulnView.SummaryAsync(db, ids, filter, ct);
        var programs = await VulnView.ProgramsAsync(db, ids, filter with { Kind = Picked.Parse("installed") }, null, ct);
        var fixes = await VulnView.FixesAsync(db, programs.Select(p => p.Program).ToList(), ct);
        var byGroup = programs.Where(p => fixes.ContainsKey(p.Program.Id)).ToLookup(p => p.Program.Group, p => (p.Program.AgentId, Fix: fixes[p.Program.Id]));
        var state = await db.VulnScans.AsNoTracking().Where(s => ids.Contains(s.AgentId)).Select(s => new { s.AgentId, s.ScannedUtc, s.CheckedUtc, s.RequestedUtc, s.Error }).ToDictionaryAsync(s => s.AgentId, ct);
        var byId = devices.ToDictionary(d => d.Id);
        // Ein Schwung Scans beginnt gemeinsam. Fertig ist davon, was seitdem ein Ergebnis hat.
        var open = state.Values.Where(s => s.RequestedUtc != null && tracker.IsConnected(s.AgentId) || scans.ProgressOf(s.AgentId) is not null).ToList();
        var begin = open.Min(s => s.RequestedUtc);
        var done = begin is null ? 0 : state.Values.Count(s => s.ScannedUtc >= begin && s.RequestedUtc is null && scans.ProgressOf(s.AgentId) is null);
        object Rest(Func<Device, bool> which) => devices.Where(which).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => new { d.Id, d.Name, d.Customer, d.Site, state.GetValueOrDefault(d.Id)?.Error }).ToList();
        return new JsonResult(new
        {
            feeds = await FeedStateAsync(ct),
            devices = devices.Count, off = places.Count, offAt = places.Distinct().Order(StringComparer.CurrentCultureIgnoreCase).Take(20),
            @checked = state.Values.Count(s => s.CheckedUtc != null),
            scanning = open.Count, running = open.Count(s => scans.ProgressOf(s.AgentId) is not null), done,
            // Laufende Scans zählen anteilig, wartende noch gar nicht.
            percent = open.Count == 0 ? (int?)null : (int)((done * 100.0 + open.Sum(s => scans.ProgressOf(s.AgentId)?.Percent ?? 0)) / (done + open.Count)),
            hidden = await HiddenCountAsync(ids, Picked.Parse(customer) is { In: [var one], Out: [] } && Guid.TryParse(one, out var only) ? only : null, access, ct),
            pending = state.Values.Count(s => s.RequestedUtc != null && !tracker.IsConnected(s.AgentId)),
            total = Counts(total),
            everywhere = access.HasGlobal(Permissions.Any.VulnerabilitiesManage),
            rows = rows.Select(r => (Row: r, Device: byId[r.Id], State: state.GetValueOrDefault(r.Id))).Select(x => new
            {
                x.Row.Id, x.Device.Name, x.Device.Customer, x.Device.CustomerId, x.Device.Site, x.Device.SiteId, x.Device.Os, online = tracker.IsConnected(x.Row.Id), counts = Counts(x.Row.Counts), scanned = x.State?.ScannedUtc, @checked = x.State?.CheckedUtc, requested = x.State?.RequestedUtc, progress = Progress(x.Row.Id),
            }),
            // Geräte ohne Lücken stehen nicht in der Liste (ab 0.70.2). Wo noch niemand nachgesehen hat oder der Scan scheiterte, soll das trotzdem auffallen.
            missing = Rest(d => state.GetValueOrDefault(d.Id)?.CheckedUtc is null),
            failed = Rest(d => state.GetValueOrDefault(d.Id) is { CheckedUtc: not null, Error: not null }),
            software = software.Select(s =>
            {
                var fix = s.Kind == "installed" ? byGroup[s.Group].ToList() : [];
                return new
                {
                    s.Group, s.Kind, s.Publisher, s.Versions, s.Devices, counts = Counts(s.Counts),
                    fix = fix.Count == 0 ? null : new { devices = fix.Select(f => f.AgentId).Distinct().Count(), versions = fix.Select(f => f.Fix.Version).Distinct().Take(3), closes = fix.Max(f => f.Fix.Closes) },
                };
            }),
        });
    }

    /// <summary>Ein Programm über alle Geräte: wo es steckt und welche Lücken es hat.</summary>
    public async Task<IActionResult> OnGetSoftwareAsync(string? group, string? kind, string? customer, string[]? tags, string? severity, bool unfixed, string? epss, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(group)) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var devices = (await DevicesAsync(access, Permissions.VulnerabilitiesView, customer, tags, ct)).ToDictionary(d => d.Id);
        var programs = await VulnView.ProgramsAsync(db, devices.Keys, Filter(severity, kind, unfixed, null, epss), group, ct);
        return new JsonResult(new
        {
            devices = programs.OrderBy(p => devices[p.Program.AgentId].Name, StringComparer.OrdinalIgnoreCase).Select(p => new
            {
                id = p.Program.AgentId, devices[p.Program.AgentId].Name, devices[p.Program.AgentId].Customer, p.Program.Version, p.Program.Path, counts = Counts(p.Counts),
            }),
            cves = await CvesAsync(programs.Select(p => p.Program).ToList(), Filter(severity, null, unfixed, null, epss), ct),
        });
    }

    // ---- Lücken ----
    private async Task<object> CvesAsync(IReadOnlyList<VulnProgramEntity> programs, VulnFilter filter, CancellationToken ct)
    {
        var (severity, unfixed) = (filter.Severity, filter.Unfixed);
        var range = filter.Query?.Trim() is { Length: > 0 } query && !programs.Any(p => VulnView.Matches(p, query)) ? CveId.Range(query) : null;
        var ids = programs.Select(p => p.Id).ToArray();
        if (ids.Length == 0) return Array.Empty<object>();
        var kinds = programs.Select(p => p.Kind).ToHashSet();
        var labels = await db.VulnFeeds.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.Key, ct);
        var agents = programs.Select(p => p.AgentId).Distinct().ToArray();
        var places = await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).Select(a => new { a.Id, a.OsPlatform, a.SiteId, CustomerId = a.Site != null ? (Guid?)a.Site.CustomerId : null }).ToDictionaryAsync(a => a.Id, ct);
        var groups = programs.Select(p => p.Group).Distinct().ToArray();
        var hidden = (await db.VulnHidden.AsNoTracking().Where(h => groups.Contains(h.Group)).ToListAsync(ct)).ToLookup(h => (h.Group, h.Cve));
        var byId = programs.ToDictionary(p => p.Id);
        var rows = await (from f in db.VulnFindings.AsNoTracking()
                          join c in db.VulnCves on f.Cve equals c.Id
                          join e in db.VulnExploited on f.Cve equals e.Cve into known
                          from e in known.DefaultIfEmpty()
                          join p in db.VulnEpss on f.Cve equals p.Cve into likely
                          from p in likely.DefaultIfEmpty()
                          join u in db.VulnEuvd on f.Cve equals u.Cve into listed
                          from u in listed.DefaultIfEmpty()
                          where ids.Contains(f.ProgramId) 
                          select new { Finding = f, Cve = c, Exploited = e, Epss = p, Euvd = u == null ? (long?)null : u.Number }).ToListAsync(ct);
        return rows.Where(r => severity.Fits(VulnFilter.LevelsOf(r.Cve.Severity, r.Exploited is not null, r.Finding.Condition is not null))).Where(r => filter.FitsEpss(r.Epss?.Score)).Where(r => range is null || range.Any(x => r.Finding.Cve >= x.From && r.Finding.Cve < x.To)).Where(r => unfixed || r.Finding.Fixed is not null || byId[r.Finding.ProgramId].Kind != "package")
            .Where(r => byId[r.Finding.ProgramId] is var p && !hidden[(p.Group, r.Finding.Cve)].Any(h => Covers(h, p.AgentId, places[p.AgentId].SiteId, places[p.AgentId].CustomerId)))
            .GroupBy(r => r.Finding.Cve).Select(g => (Row: g.OrderBy(x => x.Finding.Condition is not null).First(), Devices: g.Select(x => byId[x.Finding.ProgramId].AgentId).Distinct().Count()))
            .OrderByDescending(x => x.Row.Exploited is not null).ThenByDescending(x => x.Row.Cve.Severity).ThenByDescending(x => x.Row.Cve.Score).ThenByDescending(x => x.Row.Finding.Cve).Take(MaxCves)
            .Select(x => new
            {
                id = CveId.Text(x.Row.Finding.Cve), epss = x.Row.Epss?.Score, above = x.Row.Epss?.Percentile, euvd = x.Row.Euvd is { } eu ? CveId.EuvdText(eu) : null, severity = x.Row.Cve.Severity, x.Row.Cve.Score, x.Row.Cve.Vector, text = x.Row.Cve.Description, published = x.Row.Cve.PublishedUtc, modified = x.Row.Cve.ModifiedUtc,
                x.Row.Finding.Fixed, x.Row.Finding.Last, x.Row.Finding.Note, x.Row.Finding.Condition, link = byId[x.Row.Finding.ProgramId] is var on ? VulnLinks.Of(CveId.Text(x.Row.Finding.Cve), x.Row.Finding.Note, on.Match, labels.GetValueOrDefault(x.Row.Finding.Feed), places[on.AgentId].OsPlatform) : null, since = x.Row.Finding.FirstSeenUtc, source = Source(labels.GetValueOrDefault(x.Row.Finding.Feed)), x.Devices,
                exploited = x.Row.Exploited is { } e ? new { added = e.Added, due = e.Due, overdue = e.Due < DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), e.Ransomware, e.Cisa, e.Eu } : null,
            }).ToList();
    }

    private static string Source(string? key) => key is null ? "" : VulnFeeds.Label(key).Trim();

    internal static bool Covers(VulnHiddenEntity h, Guid agent, Guid? site, Guid? customer)
        => h.AgentId == agent || h.SiteId is not null && h.SiteId == site || h.CustomerId is not null && h.CustomerId == customer || h is { AgentId: null, SiteId: null, CustomerId: null };

    private string? OffAt(Device d) => displays.OffAt(d.SiteId, d.Site, d.CustomerId, d.Customer);

    // ---- Gerät ----
    private async Task<(Device? Device, EffectiveAccess Access)> OneAsync(Guid id, string permission, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        return ((await DevicesAsync(access, permission, (Guid?)null, ct, [id])).FirstOrDefault(), access);
    }

    public async Task<IActionResult> OnGetDeviceAsync(Guid id, bool unfixed, string? severity, string? kind, string? q, string? update, string? epss, CancellationToken ct)
    {
        var (device, access) = await OneAsync(id, Permissions.VulnerabilitiesView, ct);
        if (device is null) return NotFound();
        var off = OffAt(device);
        var (all, hits) = await VulnView.DeviceAsync(db, id, unfixed, ct);
        var fixes = await VulnView.FixesAsync(db, all, ct);
        var picked = VulnView.Pick(all, hits, Filter(severity, kind, unfixed, q, epss), Picked.Parse(update), fixes.ContainsKey);
        static VulnCounts Sum(IReadOnlyList<VulnHit> list) => VulnCounts.Of(list);
        var byProgram = picked.ToLookup(h => h.Program);
        var programs = all.Where(p => byProgram.Contains(p.Id)).Select(p => new VulnProgramRow(p, Sum(byProgram[p.Id].ToList()))).ToList();
        var state = await db.VulnScans.AsNoTracking().Where(s => s.AgentId == id).Select(s => new { s.ScannedUtc, s.CheckedUtc, s.RequestedUtc, s.RequestedBy, s.CancelledUtc, s.Error, s.Unsupported, s.Skipped }).FirstOrDefaultAsync(ct);
        var plan = await plans.ForAsync(db, id, ct);
        var zone = zones.Of(id);
        var supported = AgentFeatures.Supports(device.AgentVersion, AgentFeatures.VulnScanMinVersion);
        var ignored = await folders.CollectAsync(db, id, ct);
        // Lücken ohne Korrektur zählen nicht mit, sollen aber nicht unbemerkt fehlen.
        var open = unfixed || off is not null ? 0 : await db.VulnFindings.CountAsync(f => f.Fixed == null && db.VulnPrograms.Any(p => p.Id == f.ProgramId && p.AgentId == id && p.Kind == "package"), ct);
        return new JsonResult(new
        {
            feeds = await FeedStateAsync(ct), online = tracker.IsConnected(id), running = scans.IsRunning(id), progress = Progress(id), busy = scans.Busy, state, open,
            total = Counts(Sum(hits)), shown = Counts(Sum(picked)), all = all.Count,
            plan = new { plan.Rule.Hours, plan.Rule.Text, plan.From, next = supported ? plan.Rule.Next(VulnScans.Last(state?.ScannedUtc, state?.CancelledUtc), time.GetUtcNow(), tracker.ConnectedSince(id), zone) : null },
            folders = ignored.Select(f => new { f.Folder.Path, f.Folder.Skip }).Distinct(), skipped = state?.Skipped?.Split('\n'), skipping = AgentFeatures.Supports(device.AgentVersion, AgentFeatures.VulnFoldersMinVersion),
            off, hidden = off is not null ? 0 : await HiddenCountAsync([id], null, access, ct, device),
            history = off is not null ? 0 : await db.VulnHistory.CountAsync(h => h.AgentId == id, ct),
            programs = programs.OrderByDescending(p => p.Counts.Exploited > 0).ThenByDescending(p => p.Counts.Critical).ThenByDescending(p => p.Counts.High).ThenByDescending(p => p.Counts.Medium).ThenBy(p => p.Program.Name).Select(p => new
            {
                p.Program.Id, p.Program.Name, p.Program.Group, p.Program.Version, p.Program.Publisher, p.Program.Kind, p.Program.Path, place = VulnMatcher.Place(p.Program.Kind, p.Program.Key), p.Program.Match, p.Program.Certain, check = p.Program.CheckState, steps = p.Program.CheckSteps, checkedUtc = p.Program.CheckedUtc, counts = Counts(p.Counts),
                packages = p.Program.Kind == "package" ? p.Program.Packages : null, copies = p.Program.Kind is "portable" or "setup" ? p.Program.Packages : null, places = p.Program.Places?.Split('\n'),
                fix = fixes.GetValueOrDefault(p.Program.Id) is { } fix ? new { fix.Version, fix.Source, fix.Closes, fix.Package, can = access.Has(fix.Permission, device.CustomerId) } : null,
            }),
        });
    }

    public async Task<IActionResult> OnGetProgramAsync(long program, bool unfixed, string? severity, string? q, string? epss, CancellationToken ct)
    {
        var row = await db.VulnPrograms.AsNoTracking().FirstOrDefaultAsync(p => p.Id == program, ct);
        if (row is null || (await OneAsync(row.AgentId, Permissions.VulnerabilitiesView, ct)).Device is not { } device) return NotFound();
        if (OffAt(device) is not null) return new JsonResult(Array.Empty<object>());
        return new JsonResult(await CvesAsync([row], Filter(severity, null, unfixed, q, epss), ct));
    }

    /// <summary>Lücken, die das Gerät einmal hatte.</summary>
    public async Task<IActionResult> OnGetHistoryAsync(Guid id, CancellationToken ct)
    {
        if ((await OneAsync(id, Permissions.VulnerabilitiesView, ct)).Device is not { } device) return NotFound();
        if (OffAt(device) is not null) return new JsonResult(Array.Empty<object>());
        var rows = await (from h in db.VulnHistory.AsNoTracking()
                          join c in db.VulnCves on h.Cve equals c.Id into known
                          from c in known.DefaultIfEmpty()
                          where h.AgentId == id
                          orderby h.GoneUtc descending, h.Id descending
                          select new { h.Cve, h.Name, h.Version, h.NewVersion, h.Outcome, h.FirstSeenUtc, h.GoneUtc, Severity = c == null ? (short)0 : c.Severity, Score = c == null ? null : c.Score }).Take(MaxCves).ToListAsync(ct);
        return new JsonResult(rows.Select(h => new { id = CveId.Text(h.Cve), h.Name, h.Version, h.NewVersion, h.Outcome, since = h.FirstSeenUtc, gone = h.GoneUtc, h.Severity, h.Score }));
    }

    // ---- Ignorieren und Fehlalarme ----
    private async Task<List<VulnHiddenEntity>> HiddenAsync(Guid? agent, Guid? site, Guid? customer, CancellationToken ct)
        => await db.VulnHidden.AsNoTracking().Where(h => h.AgentId == null && h.SiteId == null && h.CustomerId == null || agent != null && h.AgentId == agent || site != null && h.SiteId == site || customer != null && h.CustomerId == customer).ToListAsync(ct);

    /// <summary>Alles Ausgeblendete eines Kunden oder aller, ohne die Stellen, an denen die Anzeige ganz aus ist.</summary>
    private IQueryable<VulnHiddenEntity> HiddenOf(BastionDbContext db, Guid? customer)
    {
        var agents = db.Agents.Where(displays.Visible()).Select(a => a.Id);
        var (customers, sites) = (displays.Off(VulnDisplays.Customer), displays.SitesShown(db.Sites).Select(s => s.Id));
        return db.VulnHidden.AsNoTracking().Where(h => customer == null || h.AgentId == null && h.SiteId == null && h.CustomerId == null || h.CustomerId == customer || db.Sites.Any(s => s.Id == h.SiteId && s.CustomerId == customer) || db.Agents.Any(a => a.Id == h.AgentId && a.Site!.CustomerId == customer))
            .Where(h => (h.AgentId == null || agents.Contains(h.AgentId.Value)) && (h.SiteId == null || sites.Contains(h.SiteId.Value)) && (h.CustomerId == null || !customers.Contains(h.CustomerId.Value)));
    }

    /// <summary>So viele Zeilen hat „Ausgeblendet“: von Hand ausgeblendete und Funde aus ignorierten Ordnern.</summary>
    private async Task<int> HiddenCountAsync(IReadOnlyCollection<Guid> agents, Guid? customer, EffectiveAccess access, CancellationToken ct, Device? one = null)
        => await FolderHits(agents).CountAsync(ct) + (one is not null ? (await HiddenAsync(one.Id, one.SiteId, one.CustomerId, ct)).Count
            : (await HiddenOf(db, customer).Select(h => h.CustomerId ?? db.Sites.Where(s => s.Id == h.SiteId).Select(s => (Guid?)s.CustomerId).FirstOrDefault() ?? db.Agents.Where(a => a.Id == h.AgentId).Select(a => (Guid?)a.Site!.CustomerId).FirstOrDefault()).ToListAsync(ct)).Count(c => c is null || access.Has(Permissions.VulnerabilitiesView, c)));

    private IQueryable<VulnFindingEntity> FolderHits(IReadOnlyCollection<Guid> agents) => db.VulnFindings.AsNoTracking().Where(f => db.VulnPrograms.Any(p => p.Id == f.ProgramId && p.IgnoredBy != null && agents.Contains(p.AgentId)));

    /// <summary>Name einer Ebene, wie er am Fund und in den Vorgaben steht.</summary>
    private async Task<Dictionary<string, string>> ScopeNamesAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var split = keys.Distinct().Select(k => k.Split(':')).Where(k => k.Length == 2 && Guid.TryParse(k[1], out _)).ToLookup(k => k[0], k => Guid.Parse(k[1]));
        Guid[] Of(string scope) => split[scope].ToArray();
        var (devices, sites, customers, rules) = (Of(ScanFolders.Device), Of(ScanFolders.Site), Of(ScanFolders.Customer), Of(ScanFolders.Assignment));
        var names = new Dictionary<string, string> { [$"{ScanFolders.GlobalScope}:{Guid.Empty}"] = "Alle Kunden" };
        foreach (var x in await db.Agents.Where(a => devices.Contains(a.Id)).Select(a => new { a.Id, a.Hostname }).ToListAsync(ct)) names[$"{ScanFolders.Device}:{x.Id}"] = $"Gerät „{x.Hostname}“";
        foreach (var x in await db.Sites.Where(a => sites.Contains(a.Id)).Select(a => new { a.Id, a.Name, Customer = a.Customer!.Name }).ToListAsync(ct)) names[$"{ScanFolders.Site}:{x.Id}"] = $"Standort „{x.Customer}, {x.Name}“";
        foreach (var x in await db.Customers.Where(a => customers.Contains(a.Id)).Select(a => new { a.Id, a.Name }).ToListAsync(ct)) names[$"{ScanFolders.Customer}:{x.Id}"] = $"Kunde „{x.Name}“";
        foreach (var x in rules.Length == 0 ? [] : (await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct)).Where(a => rules.Contains(a.Id))) names[$"{ScanFolders.Assignment}:{x.Id}"] = $"Zuweisung „{x.Name}“";
        return names;
    }

    private async Task<bool> MayAsync(EffectiveAccess access, string permission, VulnHiddenEntity h, CancellationToken ct)
    {
        if (h is { AgentId: null, SiteId: null, CustomerId: null }) return access.HasGlobal(permission);
        var customer = h.CustomerId ?? (h.SiteId is { } s ? await db.Sites.Where(x => x.Id == s).Select(x => (Guid?)x.CustomerId).FirstOrDefaultAsync(ct)
            : await db.Agents.Where(a => a.Id == h.AgentId).Select(a => a.Site != null ? (Guid?)a.Site.CustomerId : null).FirstOrDefaultAsync(ct));
        return access.Has(permission, customer);
    }

    /// <summary>Alles Ausgeblendete, das ein Gerät, einen Kunden oder alle betrifft.</summary>
    public async Task<IActionResult> OnGetHiddenAsync(Guid? agent, Guid? customer, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesView)) return Forbid();
        List<VulnHiddenEntity> rows;
        var ids = (await DevicesAsync(access, Permissions.VulnerabilitiesView, customer, ct, agent is { } only ? [only] : null)).Where(d => OffAt(d) is null).ToDictionary(d => d.Id);
        if (agent is { } id)
        {
            if ((await OneAsync(id, Permissions.VulnerabilitiesView, ct)).Device is not { } device) return NotFound();
            rows = OffAt(device) is not null ? [] : await HiddenAsync(id, device.SiteId, device.CustomerId, ct);
        }
        else rows = await HiddenOf(db, customer).ToListAsync(ct);
        var allowed = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.VulnerabilitiesView);
        var (agentIds, siteIds, customerIds) = (rows.Select(r => r.AgentId).OfType<Guid>().Distinct().ToList(), rows.Select(r => r.SiteId).OfType<Guid>().Distinct().ToList(), rows.Select(r => r.CustomerId).OfType<Guid>().Distinct().ToList());
        var agents = await allowed.Where(a => agentIds.Contains(a.Id)).Select(a => new { a.Id, a.Hostname, Customer = a.Site != null ? (Guid?)a.Site.CustomerId : null }).ToDictionaryAsync(a => a.Id, ct);
        var sites = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).Select(s => new { s.Id, s.Name, s.CustomerId, Customer = s.Customer!.Name }).ToDictionaryAsync(s => s.Id, ct);
        var customers = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id)).Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, ct);
        object? Row(VulnHiddenEntity h)
        {
            string scope; string level; Guid? owner;
            if (h.AgentId is { } a) { if (!agents.TryGetValue(a, out var x)) return null; (scope, level, owner) = (x.Hostname, "device", x.Customer); }
            else if (h.SiteId is { } s) { if (!sites.TryGetValue(s, out var x) || !access.Has(Permissions.VulnerabilitiesView, x.CustomerId)) return null; (scope, level, owner) = ($"{x.Customer}, {x.Name}", "site", x.CustomerId); }
            else if (h.CustomerId is { } c) { if (!customers.TryGetValue(c, out var x) || !access.Has(Permissions.VulnerabilitiesView, c)) return null; (scope, level, owner) = (x.Name, "customer", c); }
            else (scope, level, owner) = ("Alle Kunden", "all", null);
            return new { h.Id, cve = CveId.Text(h.Cve), h.Group, h.FalsePositive, h.Reason, by = h.CreatedBy, at = h.CreatedUtc, scope, level, can = access.Has(Permissions.VulnerabilitiesManageHide, owner) };
        }
        // Funde aus ignorierten Ordnern stehen in derselben Liste, der Grund ist der Ordner.
        var agentList = ids.Keys.ToArray();
        var found = await (from f in FolderHits(agentList)
                           join p in db.VulnPrograms on f.ProgramId equals p.Id
                           join c in db.VulnCves on f.Cve equals c.Id
                           orderby c.Severity descending, f.Cve descending
                           select new { f.Cve, p.AgentId, p.Name, p.Version, p.Path, p.IgnoredBy, p.IgnoredScope }).Take(MaxCves).ToListAsync(ct);
        var names = await ScopeNamesAsync(found.Select(f => f.IgnoredScope!).ToHashSet(), ct);
        var entries = found.Select(f => f.IgnoredScope!).Distinct().Select(k => k.Split(':')).SelectMany(k => (folders.Own(k[0], Guid.Parse(k[1]))?.Folders ?? []).Select(x => (Key: $"{k[0]}:{k[1]}", Folder: x))).ToDictionary(x => (x.Key, x.Folder.Path), x => x.Folder);
        return new JsonResult(rows.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(Row).Where(r => r is not null).Concat(found.Select(f => (Fund: f, Rule: entries.GetValueOrDefault((f.IgnoredScope!, f.IgnoredBy!)))).Select(x => (object)new
        {
            id = 0L, cve = CveId.Text(x.Fund.Cve), group = $"{x.Fund.Name} {x.Fund.Version}", x.Fund.Path, device = agent is null ? ids[x.Fund.AgentId].Name : null, falsePositive = false, folder = x.Fund.IgnoredBy, reason = $"Ordner ignoriert: {x.Fund.IgnoredBy}",
            by = x.Rule?.By ?? "", at = x.Rule?.At, scope = names.GetValueOrDefault(x.Fund.IgnoredScope!, ""), rule = Level(x.Fund.IgnoredScope!), can = access.HasAny(Permissions.VulnerabilitiesManageRules),
        })).Take(MaxCves));
    }

    public async Task<IActionResult> OnPostHideAsync(string? group, string? cves, string? level, Guid? target, bool falsePositive, string? reason, CancellationToken ct)
    {
        var list = (cves ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(CveId.Parse).OfType<long>().Distinct().ToList();
        reason = reason?.Trim() ?? "";
        if (string.IsNullOrEmpty(group) || group.Length > 300 || list.Count is 0 or > MaxHide || reason.Length > 500 || level is not ("device" or "site" or "customer" or "all") || level != "all" && target is null) return BadRequest();
        if (reason.Length == 0) return new JsonResult(new { ok = false, message = "Bitte eine Begründung angeben." });
        var access = await userAccess.GetAsync(ct);
        VulnHiddenEntity Row(long cve) => new()
        {
            AgentId = level == "device" ? target : null, SiteId = level == "site" ? target : null, CustomerId = level == "customer" ? target : null, Cve = cve, Group = group, FalsePositive = falsePositive, Reason = reason, CreatedBy = Clip(User.Identity?.Name ?? "", 64), CreatedUtc = time.GetUtcNow(),
        };
        if (level switch { "device" => !await db.Agents.AnyAsync(a => a.Id == target, ct), "site" => !await db.Sites.AnyAsync(s => s.Id == target, ct), "customer" => !await db.Customers.AnyAsync(c => c.Id == target, ct), _ => false }) return NotFound();
        if (!await MayAsync(access, Permissions.VulnerabilitiesManageHide, Row(0), ct)) return Forbid();
        // Dieselbe Stelle noch einmal: Der neue Eintrag ersetzt den alten.
        await db.VulnHidden.Where(h => h.Group == group && list.Contains(h.Cve) && h.AgentId == (level == "device" ? target : null) && h.SiteId == (level == "site" ? target : null) && h.CustomerId == (level == "customer" ? target : null)).ExecuteDeleteAsync(ct);
        db.VulnHidden.AddRange(list.Select(Row));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(falsePositive ? "vuln.falsepositive" : "vuln.ignore", await TargetAsync(level, target, ct), $"{group}: {Names(list)}{(level == "all" ? ", alle Kunden" : "")}. {reason}", ct);
        return new JsonResult(new { ok = true, message = (list.Count == 1 ? "Schwachstelle" : $"{list.Count} Schwachstellen") + (falsePositive ? " als Fehlalarm markiert." : list.Count == 1 ? " wird ignoriert." : " werden ignoriert.") });
    }

    public async Task<IActionResult> OnPostShowAsync(long[]? ids, CancellationToken ct)
    {
        if (ids is not { Length: > 0 and <= MaxHide }) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var rows = await db.VulnHidden.Where(h => ids.Contains(h.Id)).ToListAsync(ct);
        foreach (var h in rows.DistinctBy(h => (h.AgentId, h.SiteId, h.CustomerId)))
            if (!await MayAsync(access, Permissions.VulnerabilitiesManageHide, h, ct)) return Forbid();
        db.VulnHidden.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        foreach (var g in rows.GroupBy(h => (h.AgentId, h.SiteId, h.CustomerId, h.Group)))
        {
            var level = g.Key.AgentId is not null ? "device" : g.Key.SiteId is not null ? "site" : g.Key.CustomerId is not null ? "customer" : "all";
            await audit.WriteAsync("vuln.show", await TargetAsync(level, g.Key.AgentId ?? g.Key.SiteId ?? g.Key.CustomerId, ct), $"{g.Key.Group}: {Names(g.Select(h => h.Cve).ToList())}", ct);
        }
        return new JsonResult(new { ok = true, message = "Zählt wieder mit." });
    }

    private static string Names(IReadOnlyList<long> cves) => string.Join(", ", cves.Take(5).Select(CveId.Text)) + (cves.Count > 5 ? $" und {cves.Count - 5} weitere" : "");
    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;

    private async Task<AuditTarget?> TargetAsync(string level, Guid? id, CancellationToken ct) => level switch
    {
        "device" when await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } a => a,
        "site" when await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is { } s => s,
        "customer" when await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c => c,
        _ => null,
    };

    // ---- Vorgaben: wie oft, wann und welche Ordner nicht ----
    private static readonly Dictionary<string, string> Scopes = new() { ["all"] = ScanPlans.GlobalScope, ["customer"] = ScanPlans.Customer, ["site"] = ScanPlans.Site, ["device"] = ScanPlans.Device, ["rule"] = ScanPlans.Assignment };
    /// <summary>„assignment:…“ → „rule:…“, wie die Auswahl im Browser heißt.</summary>
    private static string Level(string key) => key.Split(':') is [var scope, var id] ? $"{Scopes.FirstOrDefault(s => s.Value == scope).Key}:{(scope == ScanPlans.GlobalScope ? "" : id)}" : "";

    /// <summary>Darf der Benutzer die Vorgabe dieser Ebene sehen oder ändern? null: Die Ebene gibt es nicht.</summary>
    private async Task<bool?> MayRuleAsync(EffectiveAccess access, string? level, Guid? target, CancellationToken ct)
    {
        if (level is null || !Scopes.ContainsKey(level) || level != "all" && target is null) return null;
        if (level == "all") return access.HasGlobal(Permissions.VulnerabilitiesManageRules);
        if (level == "rule") return await Bastion.Server.Assignments.AssignmentTargets.FindAsync(db, target, ct) is not null ? access.HasGlobal(Permissions.VulnerabilitiesManageRules) && access.HasGlobal(Permissions.AssignmentsView) : null;
        if (level == "device") return (await OneAsync(target!.Value, Permissions.VulnerabilitiesManageRules, ct)).Device is not null ? true : null;
        var customer = level == "customer" ? await db.Customers.Where(c => c.Id == target).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct) : await db.Sites.Where(s => s.Id == target).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct);
        return customer is null ? null : access.Has(Permissions.VulnerabilitiesManageRules, customer);
    }

    public async Task<IActionResult> OnGetRulesAsync(string? level, Guid? target, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await MayRuleAsync(access, level, target, ct) is not { } may) return NotFound();
        if (!may) return Forbid();
        var (scope, id) = (Scopes[level!], target ?? Guid.Empty);
        ScopedRule<ScanPlan>? inherited = null;
        var above = new List<ScopedFolder>();
        void Add(string s, Guid t) => above.AddRange((folders.Own(s, t)?.Folders ?? []).Select(f => new ScopedFolder(s, t, f)));
        if (level == "device")
        {
            inherited = await plans.ForAsync(db, id, ct, inherited: true);
            above.AddRange((await folders.CollectAsync(db, id, ct)).Where(f => f.Scope != ScanFolders.Device));
        }
        else if (level == "site")
        {
            var site = await db.Sites.Where(s => s.Id == id).Select(s => new { s.Name, s.CustomerId, Customer = s.Customer!.Name }).FirstAsync(ct);
            inherited = plans.ForSite(id, site.Name, site.CustomerId, site.Customer, inherited: true);
            Add(ScanFolders.Customer, site.CustomerId); Add(ScanFolders.GlobalScope, Guid.Empty);
        }
        else if (level is "customer" or "rule") { inherited = new(plans.Global, "globaler Standard"); Add(ScanFolders.GlobalScope, Guid.Empty); }
        var own = plans.Own(scope, id) ?? (level == "all" ? plans.Global : null);
        // Beim globalen Standard steht dabei, wo es sonst noch etwas Eigenes gibt.
        var others = level != "all" ? [] : (await db.ScopeRules.AsNoTracking().Where(r => (r.Kind == "vuln.plan" || r.Kind == "vuln.folders") && r.Scope != ScanPlans.GlobalScope).Select(r => new { r.Scope, r.Target }).Distinct().ToListAsync(ct)).Select(r => $"{r.Scope}:{r.Target}").ToList();
        var names = await ScopeNamesAsync([.. above.Select(f => f.Key), .. others], ct);
        return new JsonResult(new
        {
            plan = own is null ? null : new { own.Hours, own.From, own.To, at = own.At is { } minute ? Bastion.Server.Assignments.FixedTime.Text(minute) : null, own.CatchUp }, choices = ScanPlan.Choices.Select(h => new { hours = h, text = ScanPlan.HoursText(h) }), max = ScanPlan.MaxHours,
            inherited = inherited is null ? null : new { inherited.Rule.Text, inherited.From },
            folders = (folders.Own(scope, id)?.Folders ?? []).Select(f => new { f.Path, f.Skip, f.By, at = f.At == default ? (DateTimeOffset?)null : f.At }),
            above = above.Select(f => new { f.Folder.Path, f.Folder.Skip, scope = names.GetValueOrDefault(f.Key, "") }),
            others = others.Where(names.ContainsKey).Select(k => new { key = Level(k), name = names[k] }).OrderBy(x => x.name, StringComparer.CurrentCultureIgnoreCase),
        });
    }

    private async Task<string> WhereAsync(string level, Guid? target, CancellationToken ct) => level switch
    {
        "all" => "Alle Kunden", "rule" => $"Zuweisung „{(await Bastion.Server.Assignments.AssignmentTargets.FindAsync(db, target, ct))?.Name}“", _ => "",
    };

    /// <param name="hours">null: wie die Ebene darüber.</param>
    public async Task<IActionResult> OnPostPlanAsync(string? level, Guid? target, int? hours, string? when, int from, int to, string? at, bool catchUp, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await MayRuleAsync(access, level, target, ct) is not { } may) return NotFound();
        if (!may) return Forbid();
        var plan = hours is { } h ? ScanPlan.Read(h, when, from, to, at, catchUp) : null;
        if (hours is null ? level == "all" : plan is null) return BadRequest();
        if (await plans.SaveAsync(db, Scopes[level!], target ?? Guid.Empty, plan, ct))
            await audit.WriteAsync("vuln.plan", await TargetAsync(level!, target, ct), string.Join(": ", new[] { await WhereAsync(level!, target, ct), plan?.Text ?? "wie die Ebene darüber" }.Where(t => t.Length > 0)), ct);
        return new JsonResult(new { ok = true, message = "Gespeichert." });
    }

    /// <summary>Geräte, auf denen sich ein Ordner auswählen lässt. Dafür braucht es zusätzlich das Recht, Dateien anzusehen.</summary>
    public async Task<IActionResult> OnGetFolderDevicesAsync(string? level, Guid? target, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await MayRuleAsync(access, level, target, ct) is not { } may) return NotFound();
        if (!may) return Forbid();
        var customer = level == "customer" ? target : level == "site" ? await db.Sites.Where(s => s.Id == target).Select(s => (Guid?)s.CustomerId).FirstAsync(ct) : null;
        var ids = level == "device" ? [target!.Value] : (Guid[]?)null;
        var list = (await DevicesAsync(access, Permissions.VulnerabilitiesManageRules, customer, ct, ids)).Where(d => (level != "site" || d.SiteId == target) && access.Has(Permissions.FilesView, d.CustomerId));
        return new JsonResult(list.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new { d.Id, d.Name, d.Customer, d.Site, d.Platform, online = tracker.IsConnected(d.Id), old = !AgentFeatures.Supports(d.AgentVersion, AgentFeatures.FoldersMinVersion) }));
    }

    /// <summary>Ordner auf dem Gerät, live. Ins Protokoll kommt nur der Anfang, nicht jeder Schritt.</summary>
    /// <param name="first">Das Fenster wurde gerade geöffnet.</param>
    public async Task<IActionResult> OnPostFoldersAsync(Guid id, string? path, bool first, CancellationToken ct)
    {
        var (device, access) = await OneAsync(id, Permissions.VulnerabilitiesManageRules, ct);
        if (device is null || !access.Has(Permissions.FilesView, device.CustomerId)) return NotFound();
        if (path is { Length: > 1000 }) return BadRequest();
        if (await HttpContext.RequestServices.GetRequiredService<RemoteGate>().DenyAsync(await db.Agents.AsNoTracking().FirstAsync(a => a.Id == id, ct), ct, RemoteFunctions.Files) is { } locked) return new JsonResult(new { ok = false, message = locked });
        var result = await actions.RunAsync(id, AgentActions.Folders, new Dictionary<string, string> { ["path"] = path ?? "" }, User.Identity?.Name ?? "?", ct);
        if (first) await audit.WriteAsync("vuln.browse", AuditTarget.Device(device.Id, device.Name, device.SiteId), "", ct, result.Ok ? null : result.Message);
        FolderListDto? list = null;
        try { if (result.Ok && result.Output is { } text) list = JsonSerializer.Deserialize<FolderListDto>(text, JsonSerializerOptions.Web); } catch (JsonException) { }
        return new JsonResult(new { ok = list is not null, message = list is null && result.Ok ? "Das Gerät hat unverständlich geantwortet." : result.Message, list });
    }

    /// <param name="old">Eintrag, der ersetzt oder gelöscht wird.</param>
    /// <param name="path">Neuer Eintrag, leer = nur löschen.</param>
    /// <param name="sure">Der Benutzer hat die Warnung vor einem sehr weiten Eintrag gelesen.</param>
    public async Task<IActionResult> OnPostFolderAsync(string? level, Guid? target, string? old, string? path, bool skip, bool sure, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await MayRuleAsync(access, level, target, ct) is not { } may) return NotFound();
        if (!may) return Forbid();
        var (scope, id) = (Scopes[level!], target ?? Guid.Empty);
        var list = (folders.Own(scope, id)?.Folders ?? []).ToList();
        var detail = "";
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (FolderPattern.Read(path, out var error, out var warning) is not { } clean) return new JsonResult(new { ok = false, message = error });
            var before = list.FirstOrDefault(f => f.Path == clean);
            if (warning is not null && !sure && before is null) return new JsonResult(new { ok = false, warning });
            if (before is not null && before.Skip == skip && clean != old) return new JsonResult(new { ok = false, message = "Dieser Ordner steht schon in der Liste." });
            if (before is null && list.Count >= ScanFolderList.Max) return new JsonResult(new { ok = false, message = $"Mehr als {ScanFolderList.Max} Ordner gehen auf einer Ebene nicht." });
            var entry = new ScanFolder(clean, skip, Clip(User.Identity?.Name ?? "", 64), time.GetUtcNow());
            if (before is not null) list[list.IndexOf(before)] = entry; else list.Add(entry);
            detail = $"{clean} {(before is not null ? "geändert" : "ignoriert")} ({(skip ? "gar nicht durchsuchen" : "Funde ausblenden")})";
            if (old is not null && old != clean) list.RemoveAll(f => f.Path == old);
        }
        else if (list.RemoveAll(f => f.Path == old) > 0) detail = $"{old} zählt wieder";
        else return new JsonResult(new { ok = false, message = "Diesen Eintrag gibt es nicht mehr." });
        await folders.SaveAsync(db, scope, id, list.Count == 0 ? null : new ScanFolderList { Folders = list }, ct);
        await audit.WriteAsync("vuln.folders", await TargetAsync(level!, target, ct), string.Join(": ", new[] { await WhereAsync(level!, target, ct), detail }.Where(t => t.Length > 0)), ct);
        scans.Compare(level switch
        {
            "device" => [id], "site" => await db.Agents.Where(a => a.SiteId == id).Select(a => a.Id).ToListAsync(ct), "customer" => await db.Agents.Where(a => a.Site!.CustomerId == id).Select(a => a.Id).ToListAsync(ct), _ => null,
        });
        return new JsonResult(new { ok = true, message = string.IsNullOrWhiteSpace(path) ? "Der Ordner zählt wieder mit." : skip ? "Der nächste Scan lässt den Ordner aus." : "Funde aus diesem Ordner stehen jetzt unter „Ausgeblendet“." });
    }

    // ---- Scannen ----
    /// <summary>Kunden, Standorte und Zuweisungen, für die sich ein Scan starten oder etwas ausblenden lässt.</summary>
    public async Task<IActionResult> OnGetTargetsAsync(Guid? customer, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.Any.VulnerabilitiesManage)) return Forbid();
        var devices = (await DevicesAsync(access, Permissions.Any.VulnerabilitiesManage, customer, ct)).ToLookup(d => d.SiteId);
        var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.Any.VulnerabilitiesManage).Where(c => customer == null || c.Id == customer);
        var sites = await db.Sites.AsNoTracking().Where(s => customers.Any(c => c.Id == s.CustomerId)).Select(s => new { s.Id, s.Name, s.CustomerId, Customer = s.Customer!.Name }).ToListAsync(ct);
        var entities = access.HasGlobal(Permissions.AssignmentsView) ? await db.AssignmentRules.AsNoTracking().Where(r => r.Active && r.PilotOf == null).OrderBy(r => r.Name).ToListAsync(ct) : [];
        var rules = entities.Select(r => new { r.Id, r.Name });
        // Häufigkeit und Ordner gelten je Regel, dazu für „Sonst“.
        var parts = Bastion.Server.Assignments.AssignmentTargets.Of(entities).Select(t => new { t.Id, t.Name });
        return new JsonResult(new
        {
            all = access.HasGlobal(Permissions.Any.VulnerabilitiesManage), devices = devices.Sum(g => g.Count()),
            customers = sites.GroupBy(s => (s.CustomerId, s.Customer)).OrderBy(g => g.Key.Customer, StringComparer.CurrentCultureIgnoreCase).Select(g => new
            {
                id = g.Key.CustomerId, name = g.Key.Customer, devices = g.Sum(s => devices[s.Id].Count()), sites = g.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => new { s.Id, s.Name, devices = devices[s.Id].Count() }),
            }),
            rules, parts,
        });
    }

    public async Task<IActionResult> OnPostScanAsync(string? level, Guid? target, Guid? customer, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesManageScan)) return Forbid();
        if (level is not ("device" or "site" or "customer" or "rule" or "all") || level != "all" && target is null) return BadRequest();
        var devices = await DevicesAsync(access, Permissions.VulnerabilitiesManageScan, level == "customer" ? target : customer, ct, level == "device" ? [target!.Value] : null);
        if (level == "site") devices = devices.Where(d => d.SiteId == target).ToList();
        var name = "";
        if (level == "rule")
        {
            if (!access.HasGlobal(Permissions.AssignmentsView)) return Forbid();
            var rules = await AssignmentLoader.RulesAsync(db, ct);
            if (!rules.TryGetValue(target!.Value, out var rule)) return NotFound();
            var ids = devices.Select(d => d.Id).ToList();
            var facts = await AssignmentLoader.DevicesAsync(db, db.Agents.Where(a => ids.Contains(a.Id)), AssignmentLoader.UsedFields(await db.AssignmentRules.AsNoTracking().ToListAsync(ct)), ct);
            var evaluator = new AssignmentEvaluator(rules, await AssignmentLoader.CustomTypesAsync(db, ct), globals: await GlobalExceptions.LoadAsync(db, ct));
            var hits = facts.Where(f => evaluator.Matches(rule, f)).Select(f => f.Id).ToHashSet();
            devices = devices.Where(d => hits.Contains(d.Id)).ToList();
            name = $", Zuweisung „{rule.Name}“";
        }
        if (devices.Count == 0) return new JsonResult(new { ok = false, message = "Dort gibt es kein Gerät, das du scannen darfst." });
        await scans.RequestAsync(db, devices.Select(d => d.Id).ToList(), User.Identity?.Name ?? "", ct);
        var offline = devices.Count(d => !tracker.IsConnected(d.Id));
        await audit.WriteAsync("vuln.scan", level == "rule" ? null : await TargetAsync(level, target, ct), $"{devices.Count} {(devices.Count == 1 ? "Gerät" : "Geräte")}{name}", ct);
        return new JsonResult(new
        {
            ok = true,
            message = devices.Count == 1 ? offline == 1 ? "Das Gerät ist offline. Der Scan startet, sobald es sich wieder meldet." : scans.Busy ? "Der Scan startet, sobald ein anderer fertig ist." : "Der Scan startet gleich."
                : $"Scan für {devices.Count} Geräte vorgemerkt." + (offline > 0 ? $" {offline} davon {(offline == 1 ? "ist" : "sind")} offline und kommen dran, sobald sie sich melden." : ""),
        });
    }

    /// <summary>Bricht laufende und vorgemerkte Scans ab, an einem Gerät oder überall in der Ansicht.</summary>
    public async Task<IActionResult> OnPostCancelAsync(Guid? device, string? customer, string[]? tags, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesManageScan)) return Forbid();
        var devices = await DevicesAsync(access, Permissions.VulnerabilitiesManageScan, customer, tags, ct, device is { } id ? [id] : null);
        if (device is not null && devices.Count == 0) return NotFound();
        var hits = await scans.CancelAsync(db, devices.Select(d => d.Id).ToList(), ct);
        if (hits.Count == 0) return new JsonResult(new { ok = false, message = "Es läuft gerade kein Scan." });
        await audit.WriteAsync("vuln.scan.cancel", device is not null ? await TargetAsync("device", device, ct) : Guid.TryParse(customer, out var only) ? await TargetAsync("customer", only, ct) : null, hits.Count == 1 ? "1 Gerät" : $"{hits.Count} Geräte", ct);
        return new JsonResult(new { ok = true, message = hits.Count == 1 ? "Scan abgebrochen." : $"{hits.Count} Scans abgebrochen." });
    }

    // ---- Beheben ----
    private async Task<List<(Device Device, VulnProgramEntity Program, VulnFix Fix)>> PlanAsync(EffectiveAccess access, string group, string? customer, string[]? tags, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        var devices = (await DevicesAsync(access, Permissions.VulnerabilitiesView, customer, tags, ct, ids)).ToDictionary(d => d.Id);
        var programs = (await VulnView.ProgramsAsync(db, devices.Keys, new VulnFilter(Kind: Picked.Parse("installed"), Unfixed: true), group, ct)).Select(p => p.Program).ToList();
        var fixes = await VulnView.FixesAsync(db, programs, ct);
        // Zwei Fassungen desselben Programms (32 und 64 Bit) hat oft dasselbe Update: nur einmal starten.
        return programs.Where(p => fixes.ContainsKey(p.Id)).Select(p => (devices[p.AgentId], p, fixes[p.Id])).DistinctBy(x => (x.p.AgentId, x.Item3.Args.GetValueOrDefault("id") ?? x.Item3.Args.GetValueOrDefault("ids")))
            .OrderBy(x => x.Item1.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IActionResult> OnGetFixAsync(string? group, string? customer, string[]? tags, Guid? device, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(group)) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var plan = await PlanAsync(access, group, customer, tags, device is { } d ? [d] : null, ct);
        var ids = plan.Select(p => p.Device.Id).ToList();
        var waiting = (await db.VulnFixes.AsNoTracking().Where(f => ids.Contains(f.AgentId) && f.Name == group).Select(f => f.AgentId).ToListAsync(ct)).ToHashSet();
        return new JsonResult(plan.Select(p => new
        {
            p.Device.Id, p.Device.Name, p.Device.Customer, p.Program.Version, to = p.Fix.Version, p.Fix.Source, p.Fix.Closes, p.Fix.Package, online = tracker.IsConnected(p.Device.Id), waiting = waiting.Contains(p.Device.Id), can = access.Has(p.Fix.Permission, p.Device.CustomerId),
        }));
    }

    public async Task<IActionResult> OnPostFixAsync(string? group, Guid[]? ids, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(group) || ids is not { Length: > 0 and <= MaxFix }) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var plan = (await PlanAsync(access, group, null, null, ids, ct)).Where(p => access.Has(p.Fix.Permission, p.Device.CustomerId)).ToList();
        if (plan.Count == 0) return new JsonResult(new { ok = false, message = "Für diese Geräte gibt es kein Update mehr, oder dir fehlt das Recht dazu." });
        var user = User.Identity?.Name ?? "unbekannt";
        var now = time.GetUtcNow();
        var results = await Task.WhenAll(plan.Select(async p => (p.Device, p.Program, p.Fix, Result: tracker.IsConnected(p.Device.Id) ? await actions.RunAsync(p.Device.Id, AgentActions.UpdateAction, p.Fix.Args, user, ct) : null)));
        foreach (var r in results)
        {
            if (r.Result is not null)
            {
                await audit.WriteAsync(r.Fix.Action, AuditTarget.Device(r.Device.Id, r.Device.Name, r.Device.SiteId), $"{r.Program.Name} auf {r.Fix.Version}, über Schwachstellen", CancellationToken.None, r.Result.Failure(), r.Result.JobId());
                await HttpContext.RequestServices.GetRequiredService<Packages.PackageService>().RecordAsync(db, audit, r.Device.Id, AgentActions.UpdateAction, r.Fix.Args, user, r.Result.JobId(), CancellationToken.None);
                continue;
            }
            var name = Clip(group, 200);
            await db.VulnFixes.Where(f => f.AgentId == r.Device.Id && f.Name == name).ExecuteDeleteAsync(CancellationToken.None);
            db.VulnFixes.Add(new VulnFixEntity { AgentId = r.Device.Id, Name = name, ArgsJson = System.Text.Json.JsonSerializer.Serialize(r.Fix.Args), RequestedBy = Clip(user, 64), CreatedUtc = now });
            await audit.WriteAsync("vuln.fix.wait", AuditTarget.Device(r.Device.Id, r.Device.Name, r.Device.SiteId), $"{r.Program.Name} auf {r.Fix.Version}", CancellationToken.None);
        }
        await db.SaveChangesAsync(CancellationToken.None);
        return new JsonResult(new { ok = true, results = results.Select(r => new { r.Device.Id, r.Device.Name, state = r.Result is null ? "waiting" : r.Result.Ok ? "started" : "failed", message = r.Result?.Message }) });
    }
}
