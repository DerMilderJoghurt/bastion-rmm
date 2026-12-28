using Bastion.Server.Data;
using Bastion.Server.Geo;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>„Weltkarte“ (ab 0.70.4): wo die Geräte stehen. Die Daten holt worldmap.js von /api/map.</summary>
public sealed class MapModel(BastionDbContext db, UserAccess userAccess, GeoData geo) : PageModel
{
    public bool Streets => geo.Rules.Streets;
    public IReadOnlyList<(Guid Id, string Name)> Customers { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesViewMap)) return Forbid();
        Customers = [.. (await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.DevicesViewMap).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => (c.Id, c.Name))];
        return Page();
    }
}
