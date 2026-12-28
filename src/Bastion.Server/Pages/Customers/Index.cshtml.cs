using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Customers;

/// <summary>Kundenliste (ab 0.40.0 mit Stammdaten, Tags und Geräteklassen; Suche, Filter und Sortierung im Browser).</summary>
[RequirePermission(Permissions.CustomersView)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AuditLog audit) : PageModel
{
    public bool CanCreate { get; private set; }

    public sealed record Row(Guid Id, string Name, string Number, string Matchcode, string Email, string Phone, string City,
        string[] Tags, int Sites, int Servers, int Workstations, int Network, int Boxes, DateTimeOffset CreatedUtc, bool InSetup, bool Deleting);

    public IReadOnlyList<Row> Customers { get; private set; } = [];
    public IReadOnlyList<string> AllTags { get; private set; } = [];
    public int UnassignedDevices { get; private set; }

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string Number { get; set; } = "";
    [BindProperty] public string Matchcode { get; set; } = "";
    /// <summary>Neu angelegte Kunden sind scharfgeschaltet, wenn nichts anderes gewählt ist (ab 0.80.0).</summary>
    [BindProperty] public bool InSetup { get; set; }
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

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
        var now = DateTimeOffset.UtcNow;
        var customer = new CustomerEntity
        {
            Id = Guid.CreateVersion7(),
            Name = name,
            Number = Validation.Clean(Number, 32),
            Matchcode = Validation.Clean(Matchcode, 64),
            CreatedUtc = now,
            UpdatedUtc = now,
            InSetup = InSetup,
        };
        db.Customers.Add(customer);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.create", customer, ct: ct);
        return RedirectToPage("/Customers/Details", new { id = customer.Id, tab = "overview" });
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        CanCreate = access.HasGlobal(Permissions.CustomersCreate);
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView)
            .OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, c.Number, c.Matchcode, c.Email, c.Phone, c.City, c.Tags, Sites = c.Sites.Count, c.CreatedUtc, c.InSetup, Deleting = c.DeletionRequestedUtc != null })
            .ToListAsync(ct);
        var ids = customers.Select(c => c.Id).ToList();
        // Geräteklassen wie in der Geräteliste (Linux zählt als Server, eine OPNsense oder ein NAS als Netzwerkgerät mit Agent).
        var agents = await db.Agents.AsNoTracking().Where(a => a.Site != null && ids.Contains(a.Site.CustomerId))
            .Select(a => new { CustomerId = a.Site!.CustomerId, a.DeviceTypeOverride, a.OsPlatform, a.DeviceType })
            .ToListAsync(ct);
        var counts = agents.GroupBy(a => a.CustomerId).ToDictionary(g => g.Key, g =>
        {
            var types = g.Select(a => AgentEntity.TypeOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride)).ToList();
            int servers = types.Count(t => t == "Server"), devices = types.Count(t => t == NetworkDevices.NetworkDeviceKinds.AgentClass);
            return (Servers: servers, Workstations: types.Count - servers - devices, Network: devices);
        });
        var network = await db.NetworkDevices.Where(d => ids.Contains(d.CustomerId)).GroupBy(d => d.CustomerId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        Customers = customers.Select(c =>
        {
            var n = counts.GetValueOrDefault(c.Id);
            return new Row(c.Id, c.Name, c.Number, c.Matchcode, c.Email, c.Phone, c.City, c.Tags, c.Sites, n.Servers, n.Workstations, network.GetValueOrDefault(c.Id), n.Network, c.CreatedUtc, c.InSetup, c.Deleting);
        }).ToList();
        AllTags = Customers.SelectMany(c => c.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        UnassignedDevices = access.HasGlobal(Permissions.DevicesView) ? await db.Agents.CountAsync(a => a.SiteId == null, ct) : 0;
    }
}
