using Bastion.Server.Customers;
using Bastion.Server.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Customers;

public sealed class IndexModel(BastionDbContext db) : PageModel
{
    public sealed record Row(Guid Id, string Name, int Sites, int Devices, DateTimeOffset CreatedUtc);

    public IReadOnlyList<Row> Customers { get; private set; } = [];
    public int UnassignedDevices { get; private set; }

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string Notes { get; set; } = "";
    public string? Error { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => await LoadAsync(ct);

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var name = Validation.Clean(Name, 200);
        if (name.Length == 0)
        {
            Error = "Bitte einen Namen angeben.";
            await LoadAsync(ct);
            return Page();
        }

        var customer = new CustomerEntity
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            Notes = Validation.Clean(Notes, 4000),
            CreatedUtc = DateTimeOffset.UtcNow,
        };
        db.Customers.Add(customer);
        await db.SaveChangesAsync(ct);
        return RedirectToPage("/Customers/Details", new { id = customer.Id });
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        Customers = await db.Customers.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new Row(c.Id, c.Name, c.Sites.Count, c.Sites.SelectMany(s => s.Agents).Count(), c.CreatedUtc))
            .ToListAsync(ct);
        UnassignedDevices = await db.Agents.CountAsync(a => a.SiteId == null, ct);
    }
}
