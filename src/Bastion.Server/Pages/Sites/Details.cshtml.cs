using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Sites;

public sealed class DetailsModel(
    BastionDbContext db,
    SiteTokens tokens,
    AgentConnectionTracker tracker,
    UserAccess userAccess,
    AuditLog audit,
    IOptions<BastionOptions> options,
    OfflineSettings offline,
    RustDesk.RustDeskService rustDesk,
    Agents.InterfaceSettings interfaces, Bastion.Server.Remote.RemoteRules remoteRules) : PageModel
{
    public bool CanEdit { get; private set; }
    public bool CanDelete { get; private set; }
    public bool CanSeeToken { get; private set; }
    public bool CanRenew { get; private set; }
    public bool CanSeeDevices { get; private set; }

    private async Task<(SiteEntity? Site, IActionResult? Denied)> AuthorizeAsync(Guid id, string permission, bool track, CancellationToken ct)
    {
        var site = await (track ? db.Sites : db.Sites.AsNoTracking()).Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (site is null || !access.Has(Permissions.CustomersView, site.CustomerId)) return (null, NotFound());
        if (!access.Has(permission, site.CustomerId)) return (null, Forbid());
        return (site, null);
    }

    public sealed record CustomerOption(Guid Id, string Name);

    public Guid Id { get; private set; }
    public Guid CurrentCustomerId { get; private set; }
    public string CustomerName { get; private set; } = "";
    public string CurrentName { get; private set; } = "";
    public string Token { get; private set; } = "";
    public IReadOnlyList<Customers.DetailsModel.DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<CustomerOption> CustomerOptions { get; private set; } = [];
    public int DeviceCount { get; private set; }

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string Address { get; set; } = "";
    [BindProperty] public string Notes { get; set; } = "";
    [BindProperty] public Guid CustomerId { get; set; }

    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersView, false, ct);
        if (site is null) return denied!;
        Name = site.Name;
        Address = site.Address;
        Notes = site.Notes;
        CustomerId = site.CustomerId;
        await LoadAsync(site, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, true, ct);
        if (site is null) return denied!;
        // Umziehen zu einem anderen Kunden nur, wenn der Benutzer auch dort bearbeiten darf.
        if (!(await userAccess.GetAsync(ct)).Has(Permissions.CustomersEdit, CustomerId)) return Forbid();

        var name = Validation.Clean(Name, 200);
        if (name.Length == 0 || !await db.Customers.AnyAsync(c => c.Id == CustomerId, ct))
        {
            Error = name.Length == 0 ? "Bitte einen Namen angeben." : "Kunde nicht gefunden.";
            await LoadAsync(site, ct);
            return Page();
        }
        site.Name = name;
        site.Address = Validation.Clean(Address, 500);
        site.Notes = Validation.Clean(Notes, 4000);
        if (site.CustomerId != CustomerId) await NetworkDevices.NetworkDeviceService.MoveSiteAsync(db, id, CustomerId, ct);
        site.CustomerId = CustomerId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.update", site, ct: ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public IReadOnlyList<Maintenance.Entry> Maintenances { get; private set; } = [];
    public bool OwnMaintenance { get; private set; }
    public string? MaintenanceNote { get; private set; }
    /// <summary>Eigene Regel für das Agent-Fenster, nur mit dem Recht für die Einstellungen (ab 0.64.0).</summary>
    public Shared.InterfaceDialog? InterfaceDialog { get; private set; }
    public Shared.RemoteDialog? RemoteDialog { get; private set; }
    public bool CanMaintenance { get; private set; }
    [TempData] public bool MessageBad { get; set; }

    /// <summary>Wartungsmodus für den Standort, gilt für alle Geräte darunter (ab 0.46.0).</summary>
    public async Task<IActionResult> OnPostMaintenanceAsync(Guid id, int hours, DateTime? until, string? note, string? back, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.DevicesMaintenance, true, ct);
        if (site is null) return denied!;
        var (details, error) = Maintenance.Set(site, hours, until, note, User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "", DateTimeOffset.UtcNow);
        MessageBad = error is not null;
        if (error is null)
        {
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("site.maintenance", site, details!, ct);
        }
        Message = error ?? (hours == 0 ? "Wartungsmodus beendet." : $"Wartungsmodus für {site.Name} eingeschaltet.");
        return back == "customer" ? RedirectToPage("/Customers/Details", new { id = site.CustomerId, tab = "sites" }) : RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRenewTokenAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.TokensRenew, true, ct);
        if (site is null) return denied!;
        tokens.Assign(site);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.token", site, ct: ct);
        Message = "Neues Token erzeugt. Das alte Token gilt nicht mehr, bereits installierte Geräte bleiben verbunden.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersDelete, true, ct);
        if (site is null) return denied!;
        if (await db.Agents.AnyAsync(a => a.SiteId == id, ct) || await db.NetworkDevices.AnyAsync(d => d.SiteId == id, ct))
        {
            Message = "Am Standort sind noch Geräte. Erst die Geräte einem anderen Standort zuordnen.";
            return RedirectToPage(new { id });
        }
        db.Sites.Remove(site);
        await db.SaveChangesAsync(ct);
        await db.CustomFieldValues.Where(v => v.TargetId == site.Id).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("site.delete", site, ct: ct);
        return RedirectToPage("/Customers/Details", new { id = site.CustomerId, tab = "sites" });
    }

    public Bastion.Server.CustomFields.CustomFieldPanel? Fields { get; private set; }

    private async Task LoadAsync(SiteEntity site, CancellationToken ct)
    {
        // Seite zeigt das Enrollment-Token: nicht zwischenspeichern.
        Response.Headers.CacheControl = "no-store";

        Id = site.Id;
        CurrentName = site.Name;
        CurrentCustomerId = site.CustomerId;
        CustomerName = site.Customer?.Name ?? "";
        var access = await userAccess.GetAsync(ct);
        CanEdit = access.Has(Permissions.CustomersEdit, site.CustomerId);
        CanDelete = access.Has(Permissions.CustomersDelete, site.CustomerId);
        CanSeeToken = access.Has(Permissions.TokensView, site.CustomerId);
        CanRenew = access.Has(Permissions.TokensRenew, site.CustomerId);
        CanSeeDevices = access.Has(Permissions.DevicesView, site.CustomerId);
        Token = CanSeeToken ? tokens.Reveal(site) : "";
        Fields = await HttpContext.RequestServices.GetRequiredService<Bastion.Server.CustomFields.CustomFieldService>()
            .PanelAsync("site", site.Id, site.CustomerId, null, CanEdit, ct);

        Maintenances = Maintenance.For(null, site, site.Customer, DateTimeOffset.UtcNow);
        OwnMaintenance = Maintenance.Active(site, DateTimeOffset.UtcNow);
        MaintenanceNote = site.MaintenanceNote;
        CanMaintenance = access.Has(Permissions.DevicesMaintenance, site.CustomerId);
        if (access.HasGlobal(Permissions.SettingsManage))
            RemoteDialog = new("site", site.Id, site.Name, Bastion.Server.Remote.RemoteRule.Parse(site.RemoteRuleJson), remoteRules.ForSite(site, inherited: true), $"/sites/{site.Id}", remoteRules.SameAsRustDesk);
        if (access.HasGlobal(Permissions.SettingsManage))
            InterfaceDialog = new("site", site.Id, site.Name, Agents.InterfaceRule.Parse(site.AgentInterfaceJson), interfaces.ForSite(site, inherited: true), $"/sites/{site.Id}");
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var agents = CanSeeDevices ? await db.Agents.AsNoTracking().Where(a => a.SiteId == site.Id).ToListAsync(ct) : [];
        List<NetworkDeviceEntity> network = CanSeeDevices ? await NetworkDevices.NetworkDeviceLink.WithDetails(db.NetworkDevices.AsNoTracking()).Where(d => d.SiteId == site.Id).ToListAsync(ct) : [];
        var usable = await rustDesk.UsableAsync(db, ct);
        var bitLocker = await Agents.BitLockerSupport.UsedAsync(db, ct);
        Devices = agents
            .Select(a => Customers.DetailsModel.ToRow(a, "", tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff, DateTimeOffset.UtcNow, Bastion.Server.Pages.IndexModel.ActsFor(access, site.CustomerId, a, usable.Contains(a.Id), Agents.BitLockerSupport.Possible(a, bitLocker)), Maintenances.Count > 0, offline.Current))
            .Concat(network.Select(d => Customers.DetailsModel.ToRow(d, NetworkDevices.NetworkDeviceLink.For(d, access, tracker))))
            .OrderByDescending(d => d.Online).ThenBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToList();
        CustomerOptions = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersEdit).OrderBy(c => c.Name)
            .Select(c => new CustomerOption(c.Id, c.Name)).ToListAsync(ct);
        if (CustomerOptions.All(c => c.Id != site.CustomerId))
            CustomerOptions = [new CustomerOption(site.CustomerId, CustomerName), .. CustomerOptions];
        DeviceCount = await db.Agents.CountAsync(a => a.SiteId == site.Id, ct) + await db.NetworkDevices.CountAsync(d => d.SiteId == site.Id, ct);
    }
}
