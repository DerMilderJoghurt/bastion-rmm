using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Customers;

public sealed class DetailsModel(BastionDbContext db, SiteTokens tokens, UserAccess userAccess, AuditLog audit) : PageModel
{
    public bool CanEdit { get; private set; }
    public bool CanDelete { get; private set; }
    public bool CanInstall { get; private set; }
    public bool CanSeeDevices { get; private set; }

    /// <summary>Kunde laden, wenn der Benutzer ihn sehen darf (sonst 404) und das verlangte Recht hat (sonst 403).</summary>
    private async Task<(CustomerEntity? Customer, IActionResult? Denied)> AuthorizeAsync(Guid id, string permission, bool track, CancellationToken ct)
    {
        var customer = await (track ? db.Customers : db.Customers.AsNoTracking()).FirstOrDefaultAsync(c => c.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (customer is null || !access.Has(Permissions.CustomersView, id)) return (null, NotFound());
        if (!access.Has(permission, id)) return (null, Forbid());
        return (customer, null);
    }

    public sealed record SiteRow(Guid Id, string Name, string Address, int Devices);

    public Guid Id { get; private set; }
    public string CurrentName { get; private set; } = "";
    public DateTimeOffset CreatedUtc { get; private set; }
    public IReadOnlyList<SiteRow> Sites { get; private set; } = [];

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string Notes { get; set; } = "";
    [BindProperty] public string SiteName { get; set; } = "";
    [BindProperty] public string SiteAddress { get; set; } = "";

    public string? Error { get; private set; }
    public string? SiteError { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersView, false, ct);
        if (customer is null) return denied!;
        Name = customer.Name;
        Notes = customer.Notes;
        await LoadAsync(customer, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, true, ct);
        if (customer is null) return denied!;

        var name = Validation.Clean(Name, 200);
        if (name.Length == 0)
        {
            Error = "Bitte einen Namen angeben.";
            await LoadAsync(customer, ct);
            return Page();
        }
        customer.Name = name;
        customer.Notes = Validation.Clean(Notes, 4000);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.update", customer.Name, ct: ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAddSiteAsync(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, true, ct);
        if (customer is null) return denied!;

        var name = Validation.Clean(SiteName, 200);
        if (name.Length == 0)
        {
            SiteError = "Bitte einen Namen für den Standort angeben.";
            Name = customer.Name;
            Notes = customer.Notes;
            await LoadAsync(customer, ct);
            return Page();
        }

        var site = new SiteEntity
        {
            Id = Guid.CreateVersion7(),
            CustomerId = customer.Id,
            Name = name,
            Address = Validation.Clean(SiteAddress, 500),
            CreatedUtc = DateTimeOffset.UtcNow,
        };
        tokens.Assign(site);
        db.Sites.Add(site);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.create", $"{customer.Name} · {site.Name}", ct: ct);
        return RedirectToPage("/Sites/Details", new { id = site.Id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersDelete, true, ct);
        if (customer is null) return denied!;
        if (await db.Sites.AnyAsync(s => s.CustomerId == id, ct))
        {
            Message = "Der Kunde hat noch Standorte. Erst die Standorte löschen.";
            return RedirectToPage(new { id });
        }
        db.Customers.Remove(customer);
        await db.SaveChangesAsync(ct);
        await db.CustomFieldValues.Where(v => v.TargetId == customer.Id).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("customer.delete", customer.Name, ct: ct);
        return RedirectToPage("/Customers/Index");
    }

    public Bastion.Server.CustomFields.CustomFieldPanel? Fields { get; private set; }

    private async Task LoadAsync(CustomerEntity customer, CancellationToken ct)
    {
        Id = customer.Id;
        CurrentName = customer.Name;
        var access = await userAccess.GetAsync(ct);
        CanEdit = access.Has(Permissions.CustomersEdit, customer.Id);
        CanDelete = access.Has(Permissions.CustomersDelete, customer.Id);
        CanInstall = access.Has(Permissions.TokensView, customer.Id);
        CanSeeDevices = access.Has(Permissions.DevicesView, customer.Id);
        CreatedUtc = customer.CreatedUtc;
        Fields = await HttpContext.RequestServices.GetRequiredService<Bastion.Server.CustomFields.CustomFieldService>()
            .PanelAsync("customer", customer.Id, null, null, CanEdit, ct);
        Sites = await db.Sites.AsNoTracking()
            .Where(s => s.CustomerId == customer.Id)
            .OrderBy(s => s.Name)
            .Select(s => new SiteRow(s.Id, s.Name, s.Address, s.Agents.Count))
            .ToListAsync(ct);
    }
}
