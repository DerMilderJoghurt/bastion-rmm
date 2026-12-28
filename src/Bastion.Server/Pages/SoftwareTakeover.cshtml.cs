using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>
/// Programme, die sich in eine Paketverwaltung übernehmen lassen, über alle Geräte, die der Benutzer sehen darf (ab 0.68.6). Die Aufträge
/// arbeitet <see cref="PackageTakeovers"/> nacheinander ab.
/// </summary>
public sealed class SoftwareTakeoverModel(BastionDbContext db, AgentConnectionTracker tracker, UserAccess userAccess, ExtensionCatalog extensions, PackageTakeovers takeovers, AuditLog audit) : PageModel
{
    /// <param name="Status">Stand des letzten Auftrags, null = keiner.</param>
    /// <param name="Elsewhere">Quelle, die das Programm hier schon aktuell hält.</param>
    public sealed record Device(Guid Id, string Name, string? Customer, Guid? CustomerId, string? Site, string? Installed, string? Elsewhere, bool Online, bool CanInstall, string? Status, string? Message, Guid? Job);

    /// <param name="Key">Name ohne Version, daran hängt die gemerkte Entscheidung.</param>
    /// <param name="State">sure, confirmed, unsure oder rejected.</param>
    public sealed record Row(string Source, string SourceName, string Key, string Package, string Name, string? Title, string Latest, string State, IReadOnlyList<Device> Devices);

    public sealed record View(IReadOnlyList<Row> Rows, IReadOnlyList<Customer> Customers, bool CanDecide);
    public sealed record Customer(Guid Id, string Name);

    public View Data { get; private set; } = new([], [], false);
    public IReadOnlyList<SourceInfo> Sources => extensions.Sources;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareView)) return Forbid();
        Data = await LoadAsync(access, ct);
        return Page();
    }

    /// <summary>Für die laufende Aktualisierung der offenen Seite.</summary>
    public async Task<IActionResult> OnGetStateAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        return access.HasAny(Permissions.SoftwareView) ? new JsonResult(await LoadAsync(access, ct)) : Forbid();
    }

    private async Task<View> LoadAsync(EffectiveAccess access, CancellationToken ct)
    {
        if (extensions.Sources.Count == 0) return new([], [], false);
        var installIds = access.CustomerIds(Permissions.SoftwareInstallSource);
        var agents = (await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.SoftwareView).Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname, Site = a.Site == null ? null : a.Site.Name, CustomerId = a.Site == null ? null : (Guid?)a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name })
            .ToListAsync(ct)).ToDictionary(a => a.Id);
        var matches = await PackageTakeovers.MatchesAsync(db, agents.Keys, ct);
        var jobs = (await db.PackageTakeovers.AsNoTracking().Where(t => agents.Keys.Contains(t.AgentId) && t.Package != "").ToListAsync(ct))
            .GroupBy(t => (t.AgentId, t.Source, t.Package)).ToDictionary(g => g.Key, g => g.MaxBy(t => t.CreatedUtc)!);

        Device Entry(Guid id, string? installed, string? elsewhere, PackageTakeoverEntity? job)
        {
            var a = agents[id];
            // Ein abgebrochener Auftrag zählt nicht mehr, ein geklappter nur, bis das Gerät neu verglichen hat.
            if (job is { Status: PackageTakeoverEntity.Cancelled } || job is { Status: PackageTakeoverEntity.Ok } && job.FinishedUtc < DateTimeOffset.UtcNow.AddDays(-1)) job = null;
            return new Device(id, a.Hostname, a.Customer, a.CustomerId, a.Site, installed, elsewhere, tracker.IsConnected(id), installIds is null || a.CustomerId is { } c && installIds.Contains(c), job?.Status, job?.Message, job?.Id);
        }

        var hits = new List<(PackageMatchDto Match, Device Device)>();
        foreach (var (id, list) in matches)
            foreach (var m in list.Where(m => extensions.IsSource(m.Source)))
            {
                jobs.Remove((id, m.Source, m.Package), out var job);
                if (!m.Managed) hits.Add((m, Entry(id, m.Installed, m.Elsewhere, job)));
            }
        // Aufträge, zu denen das Gerät gerade keinen Vergleich meldet, sollen trotzdem sichtbar und abbrechbar bleiben.
        foreach (var job in jobs.Values.Where(j => extensions.IsSource(j.Source) && j.Status is PackageTakeoverEntity.Waiting or PackageTakeoverEntity.Running))
            hits.Add((new PackageMatchDto(job.Source, "", job.Package, job.Name, null, "", true, false), Entry(job.AgentId, null, null, job)));

        var rows = hits.GroupBy(h => (h.Match.Source, Key: PackageTakeovers.KeyOf(h.Match.Name), h.Match.Package)).Select(g =>
        {
            var newest = g.Select(h => h.Match).Aggregate((a, b) => LooseVersion.IsNewer(b.Version, a.Version) || a.Version.Length == 0 ? b : a);
            var state = takeovers.Decision(newest) switch { true => "confirmed", false => "rejected", _ => g.All(h => h.Match.Sure) ? "sure" : "unsure" };
            return new Row(g.Key.Source, extensions.Label(g.Key.Source), g.Key.Key, g.Key.Package, newest.Name, newest.Title, newest.Version, state,
                g.Select(h => h.Device).DistinctBy(d => d.Id).OrderBy(d => d.Customer ?? "\uffff", StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList());
        }).OrderByDescending(r => r.Devices.Count).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var customers = rows.SelectMany(r => r.Devices).Where(d => d.CustomerId is not null).Select(d => new Customer(d.CustomerId!.Value, d.Customer ?? "")).Distinct().OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new View(rows, customers, access.HasGlobal(Permissions.SoftwareInstallSource));
    }

    /// <param name="Devices">Nur diese Geräte.</param>
    public sealed record Wanted(string? Source, string? Key, string? Package, Guid[]? Devices);

    /// <summary>Legt Aufträge an. Was der Browser schickt, gilt nur, soweit es die Geräte wirklich gemeldet haben.</summary>
    public async Task<IActionResult> OnPostTakeoverAsync([FromBody] Wanted[]? wanted, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareInstallSource)) return Forbid();
        if (wanted is not { Length: > 0 and <= 500 }) return BadRequest();
        var view = await LoadAsync(access, ct);
        var user = CurrentUser;
        var now = DateTimeOffset.UtcNow;
        var (added, skipped) = (0, 0);
        foreach (var w in wanted)
        {
            var ids = (w?.Devices ?? []).ToHashSet();
            if (view.Rows.FirstOrDefault(r => r.Source == w!.Source && r.Key == w.Key && r.Package == w.Package) is not { State: "sure" or "confirmed" } row) { skipped += ids.Count; continue; }
            var targets = row.Devices.Where(d => ids.Contains(d.Id) && d is { CanInstall: true, Status: not (PackageTakeoverEntity.Waiting or PackageTakeoverEntity.Running) }).ToList();
            skipped += ids.Count - targets.Count;
            if (targets.Count == 0) continue;
            var entries = targets.Select(d => new PackageTakeoverEntity { Id = Guid.NewGuid(), AgentId = d.Id, Source = row.Source, Package = row.Package, Name = Clip(row.Name, 200), RequestedBy = Clip(user, 64), CreatedUtc = now }).ToList();
            db.PackageTakeovers.AddRange(entries);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // Jemand anderes hat dasselbe gerade beauftragt.
                foreach (var e in entries) db.Entry(e).State = EntityState.Detached;
                skipped += entries.Count;
                continue;
            }
            added += entries.Count;
            await audit.WriteAsync("packages.takeover", row.Name, $"{row.SourceName}: {row.Package}, {entries.Count} {(entries.Count == 1 ? "Gerät" : "Geräte")}", ct);
        }
        return new JsonResult(new { added, skipped, view = await LoadAsync(access, ct) });
    }

    public async Task<IActionResult> OnPostCancelAsync([FromBody] Guid[]? jobs, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.SoftwareInstallSource)) return Forbid();
        if (jobs is not { Length: > 0 and <= 5000 }) return BadRequest();
        var allowed = UserAccess.FilterDevices(db.Agents, access, Permissions.SoftwareInstallSource).Select(a => a.Id);
        var now = DateTimeOffset.UtcNow;
        var cancelled = await db.PackageTakeovers.Where(t => jobs.Contains(t.Id) && t.Status == PackageTakeoverEntity.Waiting && allowed.Contains(t.AgentId))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, PackageTakeoverEntity.Cancelled).SetProperty(t => t.FinishedUtc, now), ct);
        if (cancelled > 0) await audit.WriteAsync("packages.cancel", null, $"{cancelled} {(cancelled == 1 ? "Gerät" : "Geräte")}", ct);
        return new JsonResult(new { cancelled, view = await LoadAsync(access, ct) });
    }

    public sealed record Mapping(string? Source, string? Key, string? Package, bool? Fits);

    /// <summary>Die Entscheidung gilt für alle Kunden, deshalb braucht sie das Recht ohne Einschränkung.</summary>
    public async Task<IActionResult> OnPostMappingAsync([FromBody] Mapping? mapping, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.SoftwareInstallSource)) return Forbid();
        var view = await LoadAsync(access, ct);
        if (mapping is null || view.Rows.FirstOrDefault(r => r.Source == mapping.Source && r.Key == mapping.Key && r.Package == mapping.Package) is not { } row) return BadRequest();
        await takeovers.DecideAsync(db, row.Source, row.Key, row.Package, mapping.Fits, CurrentUser, ct);
        await audit.WriteAsync("packages.mapping", row.Name, $"{row.Package}: {mapping.Fits switch { true => "passt", false => "passt nicht", _ => "Entscheidung zurückgenommen" }}", ct);
        return new JsonResult(new { view = await LoadAsync(access, ct) });
    }

    private string CurrentUser => User.Identity?.Name ?? "unbekannt";
    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];
}
