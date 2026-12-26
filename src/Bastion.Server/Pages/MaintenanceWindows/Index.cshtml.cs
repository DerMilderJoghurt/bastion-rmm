using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Plans = Bastion.Server.Customers.MaintenanceWindows;

namespace Bastion.Server.Pages.MaintenanceWindows;

/// <summary>Regelmäßige Wartungsfenster eines Geräts, Standorts oder Kunden (ab 0.83.0). Das Fenster dazu zeichnet maintenance-windows.js.</summary>
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, ScheduleZones zones, AuditLog audit, TimeProvider time) : PageModel
{
    private sealed record Place(string Kind, Guid Id, string Name, Guid? Site, string? SiteName, Guid? Customer, string? CustomerName, TimeZoneInfo Zone, AuditTarget Audit);

    private async Task<Place?> PlaceAsync(string? kind, Guid id, CancellationToken ct)
    {
        var place = kind switch
        {
            "device" => await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct) is { } a ? new Place(kind, id, a.Hostname, a.SiteId, a.Site?.Name, a.Site?.CustomerId, a.Site?.Customer?.Name, zones.For(a).Zone, a) : null,
            "network" => await db.NetworkDevices.AsNoTracking().Include(d => d.Site).Include(d => d.Customer).FirstOrDefaultAsync(d => d.Id == id, ct) is { } d ? new(kind, id, d.Name, d.SiteId, d.Site?.Name, d.CustomerId, d.Customer?.Name, zones.ForScope(d.SiteId, null, d.CustomerId, null).Zone, d) : null,
            "site" => await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct) is { } s ? new(kind, id, s.Name, null, null, s.CustomerId, s.Customer?.Name, zones.ForScope(id, null, s.CustomerId, null).Zone, s) : null,
            "customer" => await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c ? new(kind, id, c.Name, null, null, null, null, zones.ForScope(null, null, id, null).Zone, c) : null,
            _ => null,
        };
        return place is not null && (await userAccess.GetAsync(ct)).Has(Permissions.DevicesMaintenance, place.Kind == "customer" ? id : place.Customer) ? place : null;
    }

    private IQueryable<MaintenanceWindowEntity> Of(Place p) => p.Kind switch
    {
        "device" => db.MaintenanceWindows.Where(w => w.AgentId == p.Id), "network" => db.MaintenanceWindows.Where(w => w.NetworkDeviceId == p.Id),
        "site" => db.MaintenanceWindows.Where(w => w.SiteId == p.Id), _ => db.MaintenanceWindows.Where(w => w.CustomerId == p.Id),
    };

    private JsonResult Failed(string why) => new(new { ok = false, message = Texts.Say(why) });

    private async Task<JsonResult> ListAsync(Place p, string? said, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        object Row(MaintenanceWindowEntity w, string? from) => new
        {
            w.Id, w.Name, w.Days, start = Plans.TimeText(w.StartMinute), w.Minutes, w.Enabled, from, text = Texts.Say(Plans.Text(w)),
            next = Plans.Next(w, p.Zone, now) is { } at ? TimeZoneInfo.ConvertTime(at, p.Zone).ToString("dd.MM.yyyy, HH:mm") : null, running = w.Enabled && Plans.Running(w, p.Zone, now) is not null,
        };
        var rows = (await Of(p).AsNoTracking().OrderBy(w => w.Name).ToListAsync(ct)).ConvertAll(w => Row(w, null));
        if (p.Site is { } site) rows.AddRange((await db.MaintenanceWindows.AsNoTracking().Where(w => w.SiteId == site).OrderBy(w => w.Name).ToListAsync(ct)).Select(w => Row(w, $"{Texts.Say("Standort")} {p.SiteName}")));
        if (p.Customer is { } customer) rows.AddRange((await db.MaintenanceWindows.AsNoTracking().Where(w => w.CustomerId == customer).OrderBy(w => w.Name).ToListAsync(ct)).Select(w => Row(w, $"{Texts.Say("Kunde")} {p.CustomerName}")));
        return new(new { ok = true, message = said is null ? null : Texts.Say(said), name = p.Name, zone = ScheduleZone.Name(p.Zone), rows });
    }

    public async Task<IActionResult> OnGetAsync(string? kind, Guid id, CancellationToken ct) => await PlaceAsync(kind, id, ct) is { } p ? await ListAsync(p, null, ct) : NotFound();

    /// <param name="window">null = neu.</param>
    public async Task<IActionResult> OnPostSaveAsync(string? kind, Guid id, Guid? window, string? name, int days, string? start, int minutes, CancellationToken ct)
    {
        if (await PlaceAsync(kind, id, ct) is not { } p) return NotFound();
        var at = FixedTime.Parse(start) ?? -1;
        if (Plans.Problem(name, days, at, minutes) is { } why) return Failed(why);
        var row = window is null ? null : await Of(p).FirstOrDefaultAsync(w => w.Id == window, ct);
        if (row is null)
        {
            if (window is not null) return Failed("Das Wartungsfenster gibt es nicht mehr.");
            if (await Of(p).CountAsync(ct) >= Plans.MaxPerTarget) return Failed($"Mehr als {Plans.MaxPerTarget} Wartungsfenster gehen nicht.");
            db.MaintenanceWindows.Add(row = new() { Id = Guid.NewGuid(), AgentId = p.Kind == "device" ? id : null, NetworkDeviceId = p.Kind == "network" ? id : null, SiteId = p.Kind == "site" ? id : null, CustomerId = p.Kind == "customer" ? id : null });
        }
        name = name!.Trim();
        (row.Name, row.Days, row.StartMinute, row.Minutes, row.UpdatedUtc, row.UpdatedBy) = (name[..Math.Min(name.Length, 100)], days, at, minutes, time.GetUtcNow(), User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "");
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("maintenance.window", p.Audit, $"{(window is null ? "angelegt" : "geändert")}: {row.Name}, {Plans.Text(row)}", ct);
        return await ListAsync(p, "Gespeichert.", ct);
    }

    public async Task<IActionResult> OnPostToggleAsync(string? kind, Guid id, Guid window, bool on, CancellationToken ct)
    {
        if (await PlaceAsync(kind, id, ct) is not { } p) return NotFound();
        if (await Of(p).FirstOrDefaultAsync(w => w.Id == window, ct) is not { } row) return Failed("Das Wartungsfenster gibt es nicht mehr.");
        row.Enabled = on;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("maintenance.window", p.Audit, $"{(on ? "eingeschaltet" : "ausgeschaltet")}: {row.Name}", ct);
        return await ListAsync(p, on ? "Eingeschaltet." : "Ausgeschaltet.", ct);
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? kind, Guid id, Guid window, CancellationToken ct)
    {
        if (await PlaceAsync(kind, id, ct) is not { } p) return NotFound();
        if (await Of(p).FirstOrDefaultAsync(w => w.Id == window, ct) is not { } row) return Failed("Das Wartungsfenster gibt es nicht mehr.");
        db.MaintenanceWindows.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("maintenance.window", p.Audit, $"gelöscht: {row.Name}", ct);
        return await ListAsync(p, $"„{row.Name}“ gelöscht.", ct);
    }
}
