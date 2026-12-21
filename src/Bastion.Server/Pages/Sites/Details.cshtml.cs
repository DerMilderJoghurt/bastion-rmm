using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Sites;

public sealed class DetailsModel(
    BastionDbContext db,
    SiteTokens tokens,
    AgentConnectionTracker tracker,
    IOptions<BastionOptions> options) : PageModel
{
    public sealed record DeviceRow(Guid Id, string Hostname, string OsDescription, DateTimeOffset? LastSeenUtc, bool Online);
    public sealed record CustomerOption(Guid Id, string Name);

    public Guid Id { get; private set; }
    public Guid CurrentCustomerId { get; private set; }
    public string CustomerName { get; private set; } = "";
    public string CurrentName { get; private set; } = "";
    public string Token { get; private set; } = "";
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<CustomerOption> CustomerOptions { get; private set; } = [];

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string Address { get; set; } = "";
    [BindProperty] public string Notes { get; set; } = "";
    [BindProperty] public Guid CustomerId { get; set; }

    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var site = await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (site is null) return NotFound();
        Name = site.Name;
        Address = site.Address;
        Notes = site.Notes;
        CustomerId = site.CustomerId;
        await LoadAsync(site, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct)
    {
        var site = await db.Sites.Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (site is null) return NotFound();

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
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRenewTokenAsync(Guid id, CancellationToken ct)
    {
        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (site is null) return NotFound();
        tokens.Assign(site);
        await db.SaveChangesAsync(ct);
        Message = "Neues Token erzeugt. Das alte Token gilt nicht mehr, bereits installierte Geräte bleiben verbunden.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (site is null) return NotFound();
        if (await db.Agents.AnyAsync(a => a.SiteId == id, ct))
        {
            Message = "Am Standort sind noch Geräte. Erst die Geräte einem anderen Standort zuordnen.";
            return RedirectToPage(new { id });
        }
        db.Sites.Remove(site);
        await db.SaveChangesAsync(ct);
        return RedirectToPage("/Customers/Details", new { id = site.CustomerId });
    }

    private async Task LoadAsync(SiteEntity site, CancellationToken ct)
    {
        // Seite zeigt das Enrollment-Token: nicht zwischenspeichern.
        Response.Headers.CacheControl = "no-store";

        Id = site.Id;
        CurrentName = site.Name;
        CurrentCustomerId = site.CustomerId;
        CustomerName = site.Customer?.Name ?? "";
        Token = tokens.Reveal(site);

        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var agents = await db.Agents.AsNoTracking().Where(a => a.SiteId == site.Id).ToListAsync(ct);
        Devices = agents
            .Select(a => new DeviceRow(a.Id, a.Hostname, a.OsDescription, a.LastSeenUtc,
                tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff))
            .OrderByDescending(d => d.Online).ThenBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToList();
        CustomerOptions = await db.Customers.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new CustomerOption(c.Id, c.Name)).ToListAsync(ct);
    }
}
