using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Microsoft365;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.M365;

/// <summary>„Microsoft 365“ in der Seitenleiste (ab 0.116.0): alle verbundenen Microsoft 365 im Vergleich, und von hier aus lässt sich eins bei einem Kunden verbinden. Gezeichnet in m365-all.js.</summary>
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AuditLog audit, M365Tenants clouds, DemoMode demo) : PageModel
{
    public bool CanConnect { get; private set; }
    public bool CanCreate { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.M365View)) return Forbid();
        (CanConnect, CanCreate) = (access.HasAny(Permissions.M365Connect), access.HasGlobal(Permissions.M365Connect) && access.HasGlobal(Permissions.CustomersCreate));
        return Page();
    }

    /// <summary>Alle Microsoft 365 mit den Zahlen für den Vergleich.</summary>
    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.M365View)) return Forbid();
        return new JsonResult(new { ok = true, rows = await M365Views.CompareAsync(db, access, clouds.Reading, null, DateTimeOffset.UtcNow, ct) }, Texts.Web);
    }

    /// <summary>Kunden, bei denen man verbinden darf.</summary>
    public async Task<IActionResult> OnGetCustomersAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.M365Connect)) return Forbid();
        var query = UserAccess.FilterCustomers(UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView), access, Permissions.M365Connect).Where(c => c.DeletionRequestedUtc == null);
        var rows = await query.OrderBy(c => c.Name).Select(c => new { id = c.Id, name = c.Name, count = db.M365Tenants.Count(t => t.CustomerId == c.Id) }).ToListAsync(ct);
        return new JsonResult(new { ok = true, rows }, Texts.Web);
    }

    /// <summary>Legt einen Kunden an, um gleich danach sein Microsoft 365 zu verbinden. Den Rest trägt man beim Kunden nach.</summary>
    public async Task<IActionResult> OnPostCustomerAsync(string? name, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.CustomersCreate) || !access.HasGlobal(Permissions.M365Connect)) return Forbid();
        if (demo.Enabled) return new JsonResult(new { ok = false, message = DemoMode.Refused });
        var now = DateTimeOffset.UtcNow;
        CustomerEntity customer = new() { Id = Guid.CreateVersion7(), CreatedUtc = now, UpdatedUtc = now };
        if (new CustomerInput { Name = name ?? "" }.Apply(customer) is { } error) return new JsonResult(new { ok = false, message = error });
        if (await db.Customers.AnyAsync(c => c.Name.ToLower() == customer.Name.ToLower(), ct)) return new JsonResult(new { ok = false, message = "Diesen Kunden gibt es schon. Wähle ihn oben aus." });
        db.Customers.Add(customer);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.create", customer, ct: ct);
        return new JsonResult(new { ok = true, id = customer.Id, message = "Kunde angelegt." });
    }
}
