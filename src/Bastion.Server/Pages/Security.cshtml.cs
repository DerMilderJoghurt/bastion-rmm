using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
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
public sealed class SecurityModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, AgentActionService actions, VulnFeeds feeds, VulnScans scans, AuditLog audit, TimeProvider time) : PageModel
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
        var tags = (await agents.Select(a => a.Tags).ToListAsync(ct)).SelectMany(t => t).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var customers = customer is not null ? [] : (await agents.Where(a => a.Site != null).Select(a => new { a.Site!.CustomerId, a.Site.Customer!.Name }).Distinct().ToListAsync(ct))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c => (c.CustomerId, c.Name)).ToList();
        return new(customer, customers, tags, customer is { } id ? access.Has(Permissions.VulnerabilitiesManage, id) : access.HasAny(Permissions.VulnerabilitiesManage));
    }

    private sealed record Device(Guid Id, string Name, string Platform, string Os, string AgentVersion, Guid? CustomerId, string? Customer, Guid? SiteId, string? Site);

    /// <summary>Geräte, die der Benutzer mit diesem Recht sehen darf, eingegrenzt auf Kunde und Tags.</summary>
    private async Task<List<Device>> DevicesAsync(EffectiveAccess access, string permission, Guid? customer, string[]? tags, CancellationToken ct, IReadOnlyCollection<Guid>? ids = null)
    {
        var query = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, permission).Where(a => a.RemovalRequestedUtc == null);
        if (customer is not null) query = query.Where(a => a.Site != null && a.Site.CustomerId == customer);
        if (tags is { Length: > 0 }) query = query.Where(a => a.Tags.Any(t => tags.Contains(t)));
        if (ids is not null) query = query.Where(a => ids.Contains(a.Id));
        return await query.Select(a => new Device(a.Id, a.Hostname, a.OsPlatform, a.OsDescription, a.AgentVersion, a.Site != null ? a.Site.CustomerId : null, a.Site != null ? a.Site.Customer!.Name : null, a.SiteId, a.Site != null ? a.Site.Name : null)).ToListAsync(ct);
    }

    private static VulnFilter Filter(int? severity, string? kind, bool unfixed, string? q)
        => new(severity is >= 0 and <= 4 or VulnFilter.Exploited ? severity : null, kind is "installed" or "portable" or "setup" ? kind : null, unfixed, q is { Length: > 100 } ? q[..100] : q);

    private static object Counts(VulnCounts c) => new { c.Critical, c.High, c.Medium, c.Low, c.None, c.Exploited, c.Overdue, c.Total };

    private async Task<object> FeedStateAsync(CancellationToken ct)
    {
        var rows = await db.VulnFeeds.AsNoTracking().Where(f => f.FetchedUtc != null).Select(f => new { f.Key, f.FetchedUtc }).ToListAsync(ct);
        return new { feeds.Enabled, feeds.Running, updated = rows.Max(r => r.FetchedUtc), complete = rows.Any(r => r.Key == "cve") && rows.Any(r => r.Key == "nvd"), waiting = scans.Waiting };
    }

    // ---- Übersicht ----
    public async Task<IActionResult> OnGetDataAsync(Guid? customer, string[]? tags, int? severity, string? kind, bool unfixed, string? q, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesView)) return Forbid();
        var devices = await DevicesAsync(access, Permissions.VulnerabilitiesView, customer, tags, ct);
        var ids = devices.Select(d => d.Id).ToList();
        var filter = Filter(severity, kind, unfixed, q);
        var (total, rows, software) = await VulnView.SummaryAsync(db, ids, filter, ct);
        var programs = await VulnView.ProgramsAsync(db, ids, filter with { Kind = "installed" }, null, ct);
        var fixes = await VulnView.FixesAsync(db, programs.Select(p => p.Program).ToList(), ct);
        var byGroup = programs.Where(p => fixes.ContainsKey(p.Program.Id)).ToLookup(p => p.Program.Group, p => (p.Program.AgentId, Fix: fixes[p.Program.Id]));
        var state = await db.VulnScans.AsNoTracking().Where(s => ids.Contains(s.AgentId)).Select(s => new { s.AgentId, s.ScannedUtc, s.CheckedUtc, s.RequestedUtc }).ToDictionaryAsync(s => s.AgentId, ct);
        var byId = devices.ToDictionary(d => d.Id);
        return new JsonResult(new
        {
            feeds = await FeedStateAsync(ct),
            devices = devices.Count,
            @checked = state.Values.Count(s => s.CheckedUtc != null),
            scanning = state.Values.Count(s => s.RequestedUtc != null && tracker.IsConnected(s.AgentId)),
            pending = state.Values.Count(s => s.RequestedUtc != null && !tracker.IsConnected(s.AgentId)),
            total = Counts(total),
            everywhere = access.HasGlobal(Permissions.VulnerabilitiesManage),
            rows = rows.Select(r => (Row: r, Device: byId[r.Id], State: state.GetValueOrDefault(r.Id))).Select(x => new
            {
                x.Row.Id, x.Device.Name, x.Device.Customer, x.Device.CustomerId, x.Device.Site, x.Device.SiteId, x.Device.Os, online = tracker.IsConnected(x.Row.Id), counts = Counts(x.Row.Counts), scanned = x.State?.ScannedUtc, @checked = x.State?.CheckedUtc,
            }),
            // Beim Kunden stehen auch die übrigen Geräte, sonst bleibt offen, ob dort nichts ist oder noch niemand nachgesehen hat.
            others = customer is null || filter is not { Severity: null, Kind: null } || !string.IsNullOrWhiteSpace(filter.Query) ? [] : devices.ExceptBy(rows.Select(r => r.Id), d => d.Id).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => (Device: d, State: state.GetValueOrDefault(d.Id))).Select(x => new { x.Device.Id, x.Device.Name, x.Device.Site, x.Device.Os, online = tracker.IsConnected(x.Device.Id), scanned = x.State?.ScannedUtc, @checked = x.State?.CheckedUtc, requested = x.State?.RequestedUtc }),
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
    public async Task<IActionResult> OnGetSoftwareAsync(string? group, string? kind, Guid? customer, string[]? tags, int? severity, bool unfixed, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(group)) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var devices = (await DevicesAsync(access, Permissions.VulnerabilitiesView, customer, tags, ct)).ToDictionary(d => d.Id);
        var programs = await VulnView.ProgramsAsync(db, devices.Keys, Filter(severity, kind, unfixed, null), group, ct);
        return new JsonResult(new
        {
            devices = programs.OrderBy(p => devices[p.Program.AgentId].Name, StringComparer.OrdinalIgnoreCase).Select(p => new
            {
                id = p.Program.AgentId, devices[p.Program.AgentId].Name, devices[p.Program.AgentId].Customer, p.Program.Version, p.Program.Path, counts = Counts(p.Counts),
            }),
            cves = await CvesAsync(programs.Select(p => p.Program).ToList(), Filter(severity, null, unfixed, null), ct),
        });
    }

    // ---- Lücken ----
    private async Task<object> CvesAsync(IReadOnlyList<VulnProgramEntity> programs, VulnFilter filter, CancellationToken ct)
    {
        var (severity, unfixed, cve) = (filter.Severity, filter.Unfixed, CveId.Parse(filter.Query?.Trim()));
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
                          where ids.Contains(f.ProgramId) && (cve == null || f.Cve == cve) && (severity == null || severity == VulnFilter.Exploited || c.Severity >= severity) && (severity != VulnFilter.Exploited || e != null)
                          select new { Finding = f, Cve = c, Exploited = e }).ToListAsync(ct);
        return rows.Where(r => unfixed || r.Finding.Fixed is not null || byId[r.Finding.ProgramId].Kind != "package")
            .Where(r => byId[r.Finding.ProgramId] is var p && !hidden[(p.Group, r.Finding.Cve)].Any(h => Covers(h, p.AgentId, places[p.AgentId].SiteId, places[p.AgentId].CustomerId)))
            .GroupBy(r => r.Finding.Cve).Select(g => (Row: g.First(), Devices: g.Select(x => byId[x.Finding.ProgramId].AgentId).Distinct().Count()))
            .OrderByDescending(x => x.Row.Exploited is not null).ThenByDescending(x => x.Row.Cve.Severity).ThenByDescending(x => x.Row.Cve.Score).ThenByDescending(x => x.Row.Finding.Cve).Take(MaxCves)
            .Select(x => new
            {
                id = CveId.Text(x.Row.Finding.Cve), severity = x.Row.Cve.Severity, x.Row.Cve.Score, x.Row.Cve.Vector, text = x.Row.Cve.Description, published = x.Row.Cve.PublishedUtc, modified = x.Row.Cve.ModifiedUtc,
                x.Row.Finding.Fixed, x.Row.Finding.Last, x.Row.Finding.Note, link = byId[x.Row.Finding.ProgramId] is var on ? VulnLinks.Of(CveId.Text(x.Row.Finding.Cve), x.Row.Finding.Note, on.Match, labels.GetValueOrDefault(x.Row.Finding.Feed), places[on.AgentId].OsPlatform) : null, since = x.Row.Finding.FirstSeenUtc, source = Source(labels.GetValueOrDefault(x.Row.Finding.Feed)), x.Devices,
                exploited = x.Row.Exploited is { } e ? new { added = e.Added, due = e.Due, overdue = e.Due < DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), e.Ransomware } : null,
            }).ToList();
    }

    private static string Source(string? key) => key is null ? "" : VulnFeeds.Label(key).Trim();

    internal static bool Covers(VulnHiddenEntity h, Guid agent, Guid? site, Guid? customer)
        => h.AgentId == agent || h.SiteId is not null && h.SiteId == site || h.CustomerId is not null && h.CustomerId == customer || h is { AgentId: null, SiteId: null, CustomerId: null };

    // ---- Gerät ----
    private async Task<(Device? Device, EffectiveAccess Access)> OneAsync(Guid id, string permission, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        return ((await DevicesAsync(access, permission, null, null, ct, [id])).FirstOrDefault(), access);
    }

    public async Task<IActionResult> OnGetDeviceAsync(Guid id, bool unfixed, int? severity, string? kind, string? q, CancellationToken ct)
    {
        var (device, access) = await OneAsync(id, Permissions.VulnerabilitiesView, ct);
        if (device is null) return NotFound();
        var programs = await VulnView.ProgramsAsync(db, [id], Filter(severity, kind, unfixed, q), null, ct);
        var fixes = await VulnView.FixesAsync(db, programs.Select(p => p.Program).ToList(), ct);
        var state = await db.VulnScans.AsNoTracking().Where(s => s.AgentId == id).Select(s => new { s.ScannedUtc, s.CheckedUtc, s.RequestedUtc, s.RequestedBy, s.Error, s.Unsupported }).FirstOrDefaultAsync(ct);
        // Lücken ohne Korrektur zählen nicht mit, sollen aber nicht unbemerkt fehlen.
        var open = unfixed ? 0 : await db.VulnFindings.CountAsync(f => f.Fixed == null && db.VulnPrograms.Any(p => p.Id == f.ProgramId && p.AgentId == id && p.Kind == "package"), ct);
        return new JsonResult(new
        {
            feeds = await FeedStateAsync(ct), online = tracker.IsConnected(id), running = scans.IsRunning(id), files = scans.FilesOf(id), busy = scans.Busy, state, open,
            hidden = (await HiddenAsync(id, device.SiteId, device.CustomerId, ct)).Count,
            history = await db.VulnHistory.CountAsync(h => h.AgentId == id, ct),
            programs = programs.OrderByDescending(p => p.Counts.Exploited > 0).ThenByDescending(p => p.Counts.Critical).ThenByDescending(p => p.Counts.High).ThenByDescending(p => p.Counts.Medium).ThenBy(p => p.Program.Name).Select(p => new
            {
                p.Program.Id, p.Program.Name, p.Program.Group, p.Program.Version, p.Program.Publisher, p.Program.Kind, p.Program.Path, place = VulnMatcher.Place(p.Program.Kind, p.Program.Key), p.Program.Match, p.Program.Certain, check = p.Program.CheckState, steps = p.Program.CheckSteps, checkedUtc = p.Program.CheckedUtc, counts = Counts(p.Counts),
                packages = p.Program.Kind == "package" ? p.Program.Packages : null, copies = p.Program.Kind is "portable" or "setup" ? p.Program.Packages : null,
                fix = fixes.GetValueOrDefault(p.Program.Id) is { } fix ? new { fix.Version, fix.Source, fix.Closes, can = access.Has(fix.Permission, device.CustomerId) } : null,
            }),
        });
    }

    public async Task<IActionResult> OnGetProgramAsync(long program, bool unfixed, int? severity, string? q, CancellationToken ct)
    {
        var row = await db.VulnPrograms.AsNoTracking().FirstOrDefaultAsync(p => p.Id == program, ct);
        if (row is null || (await OneAsync(row.AgentId, Permissions.VulnerabilitiesView, ct)).Device is null) return NotFound();
        return new JsonResult(await CvesAsync([row], Filter(severity, null, unfixed, q), ct));
    }

    /// <summary>Lücken, die das Gerät einmal hatte.</summary>
    public async Task<IActionResult> OnGetHistoryAsync(Guid id, CancellationToken ct)
    {
        if ((await OneAsync(id, Permissions.VulnerabilitiesView, ct)).Device is null) return NotFound();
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
        if (agent is { } id)
        {
            if ((await OneAsync(id, Permissions.VulnerabilitiesView, ct)).Device is not { } device) return NotFound();
            rows = await HiddenAsync(id, device.SiteId, device.CustomerId, ct);
        }
        else rows = await db.VulnHidden.AsNoTracking().Where(h => customer == null || h.AgentId == null && h.SiteId == null && h.CustomerId == null || h.CustomerId == customer || db.Sites.Any(s => s.Id == h.SiteId && s.CustomerId == customer) || db.Agents.Any(a => a.Id == h.AgentId && a.Site!.CustomerId == customer)).ToListAsync(ct);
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
            return new { h.Id, cve = CveId.Text(h.Cve), h.Group, h.FalsePositive, h.Reason, by = h.CreatedBy, at = h.CreatedUtc, scope, level, can = access.Has(Permissions.VulnerabilitiesManage, owner) };
        }
        return new JsonResult(rows.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(Row).Where(r => r is not null).Take(MaxCves));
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
        if (!await MayAsync(access, Permissions.VulnerabilitiesManage, Row(0), ct)) return Forbid();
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
            if (!await MayAsync(access, Permissions.VulnerabilitiesManage, h, ct)) return Forbid();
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

    // ---- Scannen ----
    /// <summary>Kunden, Standorte und Zuweisungen, für die sich ein Scan starten oder etwas ausblenden lässt.</summary>
    public async Task<IActionResult> OnGetTargetsAsync(Guid? customer, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesManage)) return Forbid();
        var devices = (await DevicesAsync(access, Permissions.VulnerabilitiesManage, customer, null, ct)).ToLookup(d => d.SiteId);
        var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.VulnerabilitiesManage).Where(c => customer == null || c.Id == customer);
        var sites = await db.Sites.AsNoTracking().Where(s => customers.Any(c => c.Id == s.CustomerId)).Select(s => new { s.Id, s.Name, s.CustomerId, Customer = s.Customer!.Name }).ToListAsync(ct);
        var rules = access.HasGlobal(Permissions.AssignmentsView) ? await db.AssignmentRules.AsNoTracking().Where(r => r.Active).OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct) : [];
        return new JsonResult(new
        {
            all = access.HasGlobal(Permissions.VulnerabilitiesManage), devices = devices.Sum(g => g.Count()),
            customers = sites.GroupBy(s => (s.CustomerId, s.Customer)).OrderBy(g => g.Key.Customer, StringComparer.CurrentCultureIgnoreCase).Select(g => new
            {
                id = g.Key.CustomerId, name = g.Key.Customer, devices = g.Sum(s => devices[s.Id].Count()), sites = g.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => new { s.Id, s.Name, devices = devices[s.Id].Count() }),
            }),
            rules,
        });
    }

    public async Task<IActionResult> OnPostScanAsync(string? level, Guid? target, Guid? customer, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesManage)) return Forbid();
        if (level is not ("device" or "site" or "customer" or "rule" or "all") || level != "all" && target is null) return BadRequest();
        var devices = await DevicesAsync(access, Permissions.VulnerabilitiesManage, level == "customer" ? target : customer, null, ct, level == "device" ? [target!.Value] : null);
        if (level == "site") devices = devices.Where(d => d.SiteId == target).ToList();
        var name = "";
        if (level == "rule")
        {
            if (!access.HasGlobal(Permissions.AssignmentsView)) return Forbid();
            var rules = await AssignmentLoader.RulesAsync(db, ct);
            if (!rules.TryGetValue(target!.Value, out var rule)) return NotFound();
            var ids = devices.Select(d => d.Id).ToList();
            var facts = await AssignmentLoader.DevicesAsync(db, db.Agents.Where(a => ids.Contains(a.Id)), AssignmentLoader.UsedFields(rules.Values), ct);
            var evaluator = new AssignmentEvaluator(rules, await AssignmentLoader.CustomTypesAsync(db, ct));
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
    public async Task<IActionResult> OnPostCancelAsync(Guid? device, Guid? customer, string[]? tags, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.VulnerabilitiesManage)) return Forbid();
        var devices = await DevicesAsync(access, Permissions.VulnerabilitiesManage, customer, tags, ct, device is { } id ? [id] : null);
        if (device is not null && devices.Count == 0) return NotFound();
        var hits = await scans.CancelAsync(db, devices.Select(d => d.Id).ToList(), ct);
        if (hits.Count == 0) return new JsonResult(new { ok = false, message = "Es läuft gerade kein Scan." });
        await audit.WriteAsync("vuln.scan.cancel", device is not null ? await TargetAsync("device", device, ct) : customer is not null ? await TargetAsync("customer", customer, ct) : null, hits.Count == 1 ? "1 Gerät" : $"{hits.Count} Geräte", ct);
        return new JsonResult(new { ok = true, message = hits.Count == 1 ? "Scan abgebrochen." : $"{hits.Count} Scans abgebrochen." });
    }

    // ---- Beheben ----
    private async Task<List<(Device Device, VulnProgramEntity Program, VulnFix Fix)>> PlanAsync(EffectiveAccess access, string group, Guid? customer, string[]? tags, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        var devices = (await DevicesAsync(access, Permissions.VulnerabilitiesView, customer, tags, ct, ids)).ToDictionary(d => d.Id);
        var programs = (await VulnView.ProgramsAsync(db, devices.Keys, new VulnFilter(Kind: "installed", Unfixed: true), group, ct)).Select(p => p.Program).ToList();
        var fixes = await VulnView.FixesAsync(db, programs, ct);
        // Zwei Fassungen desselben Programms (32 und 64 Bit) hat oft dasselbe Update: nur einmal starten.
        return programs.Where(p => fixes.ContainsKey(p.Id)).Select(p => (devices[p.AgentId], p, fixes[p.Id])).DistinctBy(x => (x.p.AgentId, x.Item3.Args.GetValueOrDefault("id") ?? x.Item3.Args.GetValueOrDefault("ids")))
            .OrderBy(x => x.Item1.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IActionResult> OnGetFixAsync(string? group, Guid? customer, string[]? tags, Guid? device, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(group)) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var plan = await PlanAsync(access, group, customer, tags, device is { } d ? [d] : null, ct);
        var ids = plan.Select(p => p.Device.Id).ToList();
        var waiting = (await db.VulnFixes.AsNoTracking().Where(f => ids.Contains(f.AgentId) && f.Name == group).Select(f => f.AgentId).ToListAsync(ct)).ToHashSet();
        return new JsonResult(plan.Select(p => new
        {
            p.Device.Id, p.Device.Name, p.Device.Customer, p.Program.Version, to = p.Fix.Version, p.Fix.Source, p.Fix.Closes, online = tracker.IsConnected(p.Device.Id), waiting = waiting.Contains(p.Device.Id), can = access.Has(p.Fix.Permission, p.Device.CustomerId),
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
