using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

public sealed class IndexModel(BastionDbContext db, AgentConnectionTracker tracker, IOptions<BastionOptions> options, CertificateProvider certificates, UserAccess userAccess) : PageModel
{
    public bool SelfSigned => certificates.IsSelfSigned;
    public string Thumbprint => certificates.Thumbprint;

    public sealed record DeviceRow(
        Guid Id, string Hostname, string OsDescription, string Architecture, string CpuModel,
        int CpuCores, long TotalMemoryBytes, string AgentVersion, DateTimeOffset? LastSeenUtc, bool Online,
        SiteOption? Site, bool RemovalPending = false);

    [Microsoft.AspNetCore.Mvc.TempData] public string? Message { get; set; }

    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<SiteOption> SiteOptions { get; private set; } = [];

    /// <summary>Filter: Wert des Auswahlfelds („c:&lt;id&gt;“, „s:&lt;id&gt;“, „none“ oder leer).</summary>
    public string Filter { get; private set; } = "";
    public string? FilterLabel { get; private set; }

    public bool CanSeeUnassigned { get; private set; }

    public async Task<Microsoft.AspNetCore.Mvc.IActionResult> OnGetAsync(Guid? customer, string? site, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView))
        {
            // Startseite ohne Geräterecht: zur ersten Seite, die der Benutzer sehen darf.
            var target = access.HasAny(Permissions.CustomersView) ? "/customers"
                : access.HasGlobal(Permissions.UsersView) ? "/users"
                : access.HasGlobal(Permissions.AuditView) ? "/audit" : "/account";
            return Redirect(target);
        }
        CanSeeUnassigned = access.HasGlobal(Permissions.DevicesView);
        var allowed = access.CustomerIds(Permissions.DevicesView);
        SiteOptions = (await SiteOption.LoadAsync(db, ct)).Where(s => allowed is null || allowed.Contains(s.CustomerId)).ToList();
        var sitesById = SiteOptions.ToDictionary(s => s.SiteId);

        var query = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        if (site == "none")
        {
            query = query.Where(a => a.SiteId == null);
            Filter = "none";
            FilterLabel = "Nicht zugeordnet";
        }
        else if (Guid.TryParse(site, out var siteId))
        {
            query = query.Where(a => a.SiteId == siteId);
            Filter = $"s:{siteId}";
            FilterLabel = sitesById.TryGetValue(siteId, out var s) ? s.Label : "Unbekannter Standort";
        }
        else if (customer is { } customerId)
        {
            query = query.Where(a => a.Site != null && a.Site.CustomerId == customerId);
            Filter = $"c:{customerId}";
            FilterLabel = SiteOptions.FirstOrDefault(s => s.CustomerId == customerId)?.CustomerName
                          ?? await db.Customers.Where(c => c.Id == customerId).Select(c => c.Name).FirstOrDefaultAsync(ct)
                          ?? "Unbekannter Kunde";
        }

        var agents = await query.ToListAsync(ct);
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;

        Devices = agents
            .Select(a => new DeviceRow(
                a.Id, a.Hostname, a.OsDescription, a.Architecture, a.CpuModel, a.CpuCores,
                a.TotalMemoryBytes, a.AgentVersion, a.LastSeenUtc,
                Online: tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff,
                Site: a.SiteId is { } sid ? sitesById.GetValueOrDefault(sid) : null,
                RemovalPending: a.RemovalRequestedUtc != null))
            .OrderByDescending(d => d.Online).ThenBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Page();
    }

    public static string FormatBytes(long bytes)
        => bytes <= 0 ? "–" : $"{bytes / 1024d / 1024 / 1024:0.#} GB";
}
