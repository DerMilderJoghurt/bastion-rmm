using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>„Topologie“ (ab 0.70.4). Die Daten holt topology.js von /api/topology.</summary>
public sealed class TopologyModel(BastionDbContext db, UserAccess userAccess) : PageModel
{
    public IReadOnlyList<(Guid Id, string Name)> Customers { get; private set; } = [];
    public Guid? Customer { get; private set; }
    public Guid? Site { get; private set; }

    /// <param name="site">Aus der Weltkarte: gleich zu diesem Standort springen.</param>
    public async Task<IActionResult> OnGetAsync(Guid? customer, Guid? site, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesViewTopology)) return Forbid();
        Customers = [.. (await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.DevicesViewTopology).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => (c.Id, c.Name))];
        if (site is { } s && await db.Sites.Where(x => x.Id == s).Select(x => (Guid?)x.CustomerId).FirstOrDefaultAsync(ct) is { } owner && Customers.Any(c => c.Id == owner)) (Customer, Site) = (owner, s);
        else if (customer is { } c && Customers.Any(x => x.Id == c)) Customer = c;
        return Page();
    }
}
