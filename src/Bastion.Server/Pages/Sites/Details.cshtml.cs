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
    IOptions<BastionOptions> options) : PageModel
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

    public sealed record DeviceRow(Guid Id, string Hostname, string OsDescription, DateTimeOffset? LastSeenUtc, bool Online);
    public sealed record CustomerOption(Guid Id, string Name);

    public Guid Id { get; private set; }
    public Guid CurrentCustomerId { get; private set; }
    public string CustomerName { get; private set; } = "";
    public string CurrentName { get; private set; } = "";
    public string Token { get; private set; } = "";
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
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
        site.CustomerId = CustomerId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.update", site.Name, ct: ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRenewTokenAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.TokensRenew, true, ct);
        if (site is null) return denied!;
        tokens.Assign(site);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.token", $"{site.Customer?.Name} · {site.Name}", ct: ct);
        Message = "Neues Token erzeugt. Das alte Token gilt nicht mehr, bereits installierte Geräte bleiben verbunden.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersDelete, true, ct);
        if (site is null) return denied!;
        if (await db.Agents.AnyAsync(a => a.SiteId == id, ct))
        {
            Message = "Am Standort sind noch Geräte. Erst die Geräte einem anderen Standort zuordnen.";
            return RedirectToPage(new { id });
        }
        db.Sites.Remove(site);
        await db.SaveChangesAsync(ct);
        await db.CustomFieldValues.Where(v => v.TargetId == site.Id).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("site.delete", $"{site.Customer?.Name} · {site.Name}", ct: ct);
        return RedirectToPage("/Customers/Details", new { id = site.CustomerId });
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

        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var agents = CanSeeDevices ? await db.Agents.AsNoTracking().Where(a => a.SiteId == site.Id).ToListAsync(ct) : [];
        Devices = agents
            .Select(a => new DeviceRow(a.Id, a.Hostname, a.OsDescription, a.LastSeenUtc,
                tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff))
            .OrderByDescending(d => d.Online).ThenBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToList();
        CustomerOptions = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersEdit).OrderBy(c => c.Name)
            .Select(c => new CustomerOption(c.Id, c.Name)).ToListAsync(ct);
        if (CustomerOptions.All(c => c.Id != site.CustomerId))
            CustomerOptions = [new CustomerOption(site.CustomerId, CustomerName), .. CustomerOptions];
        DeviceCount = await db.Agents.CountAsync(a => a.SiteId == site.Id, ct);
    }
}
