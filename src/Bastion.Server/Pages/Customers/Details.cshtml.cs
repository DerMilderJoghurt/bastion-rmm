using Bastion.Server.Customers;
using Bastion.Server.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Customers;

public sealed class DetailsModel(BastionDbContext db, SiteTokens tokens) : PageModel
{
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
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return NotFound();
        Name = customer.Name;
        Notes = customer.Notes;
        await LoadAsync(customer, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return NotFound();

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
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAddSiteAsync(Guid id, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return NotFound();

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
        return RedirectToPage("/Sites/Details", new { id = site.Id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return NotFound();
        if (await db.Sites.AnyAsync(s => s.CustomerId == id, ct))
        {
            Message = "Der Kunde hat noch Standorte. Erst die Standorte löschen.";
            return RedirectToPage(new { id });
        }
        db.Customers.Remove(customer);
        await db.SaveChangesAsync(ct);
        return RedirectToPage("/Customers/Index");
    }

    private async Task LoadAsync(CustomerEntity customer, CancellationToken ct)
    {
        Id = customer.Id;
        CurrentName = customer.Name;
        CreatedUtc = customer.CreatedUtc;
        Sites = await db.Sites.AsNoTracking()
            .Where(s => s.CustomerId == customer.Id)
            .OrderBy(s => s.Name)
            .Select(s => new SiteRow(s.Id, s.Name, s.Address, s.Agents.Count))
            .ToListAsync(ct);
    }
}
