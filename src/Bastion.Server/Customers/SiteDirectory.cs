using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Eintrag für Auswahllisten: Standort per ID, Anzeige als „Kunde · Standort“.</summary>
public sealed record SiteOption(Guid SiteId, Guid CustomerId, string CustomerName, string SiteName, bool Main = false)
{
    public string Label => $"{CustomerName} · {SiteName}";

    public static Task<List<SiteOption>> LoadAsync(BastionDbContext db, CancellationToken ct)
        => db.Sites.AsNoTracking()
            .OrderBy(s => s.Customer!.Name).ThenBy(s => s.Name)
            .Select(s => new SiteOption(s.Id, s.CustomerId, s.Customer!.Name, s.Name, s.IsHeadquarters))
            .ToListAsync(ct);
}
