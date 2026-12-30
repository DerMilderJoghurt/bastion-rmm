using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Favorites;
using Bastion.Server.Jobs;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

/// <summary>Eigene Favoriten (ab 0.76.1), je Art ein Bereich. Leere Bereiche fehlen, Gelöschtes und Unsichtbares ebenso.</summary>
public sealed class FavoritesModel(BastionDbContext db, UserAccess userAccess, FavoriteStars favorites, AgentConnectionTracker tracker, IOptions<BastionOptions> options, OfflineSettings offline,
    RustDesk.RustDeskService rustDesk, Remote.RemoteRules remoteRules, AlarmBoard board, CheckService checks, AssignmentReview review, JobService jobs) : PageModel
{
    /// <summary>Offene Alarme, um die sich noch niemand kümmert.</summary>
    public sealed record Alarms(int Bad, int Warn)
    {
        public int Total => Bad + Warn;
    }
    public sealed record CustomerRow(Guid Id, string Name, string Number, string City, int Devices, int Online, bool Maintenance, Alarms Alarms);
    public sealed record DeviceRow(Customers.DetailsModel.DeviceRow Device, string? Customer, Alarms Alarms);
    public sealed record RuleRow(Guid Id, string Name, bool Active, int Rules, int Devices);
    public sealed record PackageRow(Guid Id, string Name, string Description, bool Active, int Checks, int Devices);

    public sealed record JobRow(Guid Id, string Name, string Kind, string Plan, int Devices, bool Enabled);

    public IReadOnlyList<CustomerRow> CustomerRows { get; private set; } = [];
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<RuleRow> Rules { get; private set; } = [];
    public IReadOnlyList<PackageRow> Packages { get; private set; } = [];
    public IReadOnlyList<JobRow> Jobs { get; private set; } = [];
    public IReadOnlyList<WorkflowEntity> Workflows { get; private set; } = [];
    public bool CanAlarms { get; private set; }
    public bool Empty => CustomerRows.Count + Devices.Count + Rules.Count + Packages.Count + Jobs.Count + Workflows.Count == 0;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView) && !access.HasAny(Permissions.CustomersView)) return Forbid();
        CanAlarms = access.HasAny(Permissions.ChecksView);
        await LoadAsync(access, ct);
        return Page();
    }

    private async Task LoadAsync(EffectiveAccess access, CancellationToken ct)
    {
        var (customerIds, deviceIds, networkIds) = (await favorites.IdsAsync(FavoriteKinds.Customer, ct), await favorites.IdsAsync(FavoriteKinds.Device, ct), await favorites.IdsAsync(FavoriteKinds.Network, ct));
        var alarms = CanAlarms && customerIds.Count + deviceIds.Count + networkIds.Count > 0
            ? (await board.RowsAsync(db, UserAccess.FilterDevices(db.Agents, access, Permissions.ChecksView), NetworkDeviceService.Filter(db.NetworkDevices, access, Permissions.ChecksView), _ => false, ct, Bastion.Server.Microsoft365.M365Tenants.Filter(db.M365Tenants, access, Permissions.ChecksView))).Where(r => r.Situation == "open").ToList()
            : [];
        Alarms Count(Func<AlarmRow, bool> of) => new(alarms.Count(r => of(r) && r.Severity == "bad"), alarms.Count(r => of(r) && r.Severity == "warn"));
        var now = DateTimeOffset.UtcNow;
        var cutoff = now - options.Value.OfflineAfter;
        var inherited = await Maintenance.SitesAsync(db, now, ct);
        var setup = await Commissioning.SitesAsync(db, ct);
        bool Online(Guid id, DateTimeOffset? seen) => tracker.IsConnected(id) && seen >= cutoff;

        if (customerIds.Count > 0)
        {
            var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView).Where(c => customerIds.Contains(c.Id)).OrderBy(c => c.Name).ToListAsync(ct);
            var agents = (await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Where(a => a.Site != null && customerIds.Contains(a.Site.CustomerId))
                .Select(a => new { a.Id, a.LastSeenUtc, a.Site!.CustomerId }).ToListAsync(ct)).ToLookup(a => a.CustomerId);
            var network = (await NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access).Where(d => customerIds.Contains(d.CustomerId)).Select(d => new { d.CustomerId, d.Online }).ToListAsync(ct)).ToLookup(d => d.CustomerId);
            CustomerRows = [.. customers.Select(c => new CustomerRow(c.Id, c.Name, c.Number, c.City, agents[c.Id].Count() + network[c.Id].Count(), agents[c.Id].Count(a => Online(a.Id, a.LastSeenUtc)) + network[c.Id].Count(d => d.Online == true),
                Maintenance.For(null, null, c, now).Count > 0, Count(r => r.CustomerId == c.Id)))];
        }

        var devices = deviceIds.Count == 0 ? [] : await UserAccess.FilterDevices(db.Agents.AsNoTracking().Include(a => a.Site!.Customer), access, Permissions.DevicesView).Where(a => deviceIds.Contains(a.Id)).WithoutInventory().ToListAsync(ct);
        var networkDevices = networkIds.Count == 0 ? [] : await NetworkDeviceLink.WithDetails(NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access)).Where(d => networkIds.Contains(d.Id)).ToListAsync(ct);
        var usable = devices.Count == 0 ? new HashSet<Guid>() : await rustDesk.UsableAsync(db, ct);
        var locks = await remoteRules.ResolveAsync(db, devices, ct);
        var networkLocks = await remoteRules.NetworkLocksAsync(db, networkDevices, ct);
        Devices = [.. devices.Select(a => new DeviceRow(Customers.DetailsModel.ToRow(a, a.Site?.Name ?? "", Online(a.Id, a.LastSeenUtc), now, IndexModel.ActsFor(access, a.Site?.CustomerId, a, locks[a.Id], usable.Contains(a.Id)),
                a.SiteId is { } site && inherited.Contains(site), offline.Current, a.SiteId is { } at && setup.Contains(at)), a.Site?.Customer?.Name, Count(r => r.Agent == a.Id)))
            .Concat(networkDevices.Select(d => new DeviceRow(Customers.DetailsModel.ToRow(d, NetworkDeviceLink.For(d, access, tracker, networkLocks[d.Id])), d.Customer?.Name, Count(r => r.Agent == d.Id))))
            .OrderBy(d => d.Device.Hostname, StringComparer.OrdinalIgnoreCase)];

        if (access.HasAny(Permissions.JobsView) && await favorites.IdsAsync(FavoriteKinds.Job, ct) is { Count: > 0 } jobIds)
        {
            var book = jobs.Book;
            var all = access.HasGlobal(Permissions.JobsView);
            Jobs = [.. jobIds.Where(book.Jobs.ContainsKey).Select(id => (Job: book.Jobs[id], Devices: book.Of(id).Keys.Count(d => book.Devices.TryGetValue(d, out var at) && access.Has(Permissions.JobsView, at.Customer))))
                .Where(j => all || j.Devices > 0).OrderBy(j => j.Job.Name, StringComparer.OrdinalIgnoreCase)
                .Select(j => new JobRow(j.Job.Id, j.Job.Name, JobRules.KindText(j.Job), JobPlan.Text(j.Job), j.Devices, j.Job.Enabled))];
        }
        if (access.HasGlobal(Permissions.WorkflowsView) && await favorites.IdsAsync(FavoriteKinds.Workflow, ct) is { Count: > 0 } workflowIds)
            Workflows = await db.Workflows.AsNoTracking().Where(w => workflowIds.Contains(w.Id) && w.Kind == WorkflowEntity.Whole).OrderBy(w => w.Name).ToListAsync(ct);
        if (access.HasAny(Permissions.AssignmentsView) && await favorites.IdsAsync(FavoriteKinds.Assignment, ct) is { Count: > 0 } ruleIds)
        {
            var counts = await review.CountsAsync(ct);
            Rules = [.. (await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null && ruleIds.Contains(r.Id)).OrderBy(r => r.Name).ToListAsync(ct))
                .Select(r => new RuleRow(r.Id, r.Name, r.Active, AssignmentBranches.Of(r).Rules.Count, counts.GetValueOrDefault(r.Id)))];
        }
        if (access.HasGlobal(Permissions.ChecksView) && await favorites.IdsAsync(FavoriteKinds.Package, ct) is { Count: > 0 } packageIds)
        {
            var chosen = checks.Packages.Where(p => packageIds.Contains(p.Id)).ToList();
            var inside = (await db.Checks.AsNoTracking().Where(c => c.PackageId != null && packageIds.Contains(c.PackageId.Value)).ToListAsync(ct)).ToLookup(c => c.PackageId);
            var overrides = (await db.CheckOverrides.AsNoTracking().ToListAsync(ct)).ToLookup(o => o.AgentId);
            var places = (await checks.PlaceAllAsync(db, chosen, ct)).SelectMany(d => d.Value.Select(p => (Device: d.Key, At: p))).ToLookup(p => p.At.Package.Id);
            Packages = [.. chosen.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => new PackageRow(p.Id, p.Name, p.Description, p.Enabled, inside[p.Id].Count(), p.Enabled ? checks.Reach(places[p.Id], [.. inside[p.Id]], overrides).Devices : 0))];
        }
    }
}
