using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Customers;

[RequirePermission(Permissions.CustomersView)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AuditLog audit) : PageModel
{
    public bool CanCreate { get; private set; }

    public sealed record Row(Guid Id, string Name, int Sites, int Devices, DateTimeOffset CreatedUtc);

    public IReadOnlyList<Row> Customers { get; private set; } = [];
    public int UnassignedDevices { get; private set; }

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string Notes { get; set; } = "";
    public string? Error { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => await LoadAsync(ct);

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.CustomersCreate)) return Forbid();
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
        await audit.WriteAsync("customer.create", customer.Name, ct: ct);
        return RedirectToPage("/Customers/Details", new { id = customer.Id });
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        CanCreate = access.HasGlobal(Permissions.CustomersCreate);
        Customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView)
            .OrderBy(c => c.Name)
            .Select(c => new Row(c.Id, c.Name, c.Sites.Count, c.Sites.SelectMany(s => s.Agents).Count(), c.CreatedUtc))
            .ToListAsync(ct);
        UnassignedDevices = access.HasGlobal(Permissions.DevicesView) ? await db.Agents.CountAsync(a => a.SiteId == null, ct) : 0;
    }
}
