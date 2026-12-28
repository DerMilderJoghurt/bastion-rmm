using Bastion.Server.Data;
using Bastion.Server.Infrastructure;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>Zwei Geräte nebeneinander (ab 0.78.0): Software, Dienste und Einstellungen aus dem gespeicherten Inventar.</summary>
public sealed class CompareModel(BastionDbContext db, UserAccess userAccess) : PageModel
{
    public sealed record Device(Guid Id, string Name, string Platform, string? Customer, string? Site);
    /// <param name="Missing">Warum es zu dieser Liste nichts zu vergleichen gibt, sonst null.</param>
    public sealed record Part(string Key, string Title, IReadOnlyList<DeviceCompare.Row> Rows, string? Missing);
    public sealed record Side(Guid Id, [property: AsIs] string Name, DateTimeOffset? Inventory);
    public sealed record View(Side? A, Side? B, IReadOnlyList<Part> Parts);

    public IReadOnlyList<Device> Devices { get; private set; } = [];
    public Guid? A { get; private set; }
    public Guid? B { get; private set; }
    public View Data { get; private set; } = new(null, null, []);

    public async Task<IActionResult> OnGetAsync(Guid? a, Guid? b, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesViewCompare)) return Forbid();
        var visible = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesViewCompare).Where(d => d.RemovalRequestedUtc == null);
        Devices = [.. (await visible.Select(d => new { d.Id, d.Hostname, d.OsPlatform, Customer = d.Site == null ? null : d.Site.Customer!.Name, Site = d.Site == null ? null : d.Site.Name }).ToListAsync(ct))
            .OrderBy(d => d.Hostname, StringComparer.CurrentCultureIgnoreCase).Select(d => new Device(d.Id, d.Hostname, d.OsPlatform, d.Customer, d.Site))];
        (A, B) = (Devices.FirstOrDefault(d => d.Id == a)?.Id, Devices.FirstOrDefault(d => d.Id == b)?.Id);
        if (A is { } first && B is { } second && first != second) Data = await LoadAsync(visible, access, first, second, ct);
        return Page();
    }

    private async Task<View> LoadAsync(IQueryable<AgentEntity> visible, EffectiveAccess access, Guid first, Guid second, CancellationToken ct)
    {
        var found = await visible.Include(d => d.Site).Where(d => d.Id == first || d.Id == second).ToListAsync(ct);
        if (found.Count != 2) return Data;
        var (a, b) = (found.First(d => d.Id == first), found.First(d => d.Id == second));
        bool Both(string permission) => access.Has(permission, a.Site?.CustomerId) && access.Has(permission, b.Site?.CustomerId);
        const string NoRight = "Dafür fehlt dir bei mindestens einem der beiden Geräte das Recht.";
        string? Gap(string? x, string? y) => (x, y) switch
        {
            (null, null) => "Von beiden Geräten liegt dazu noch kein Inventar vor.",
            (null, _) or (_, null) => $"Von „{(x is null ? a : b).Hostname}“ liegt dazu noch kein Inventar vor.",
            _ => null,
        };
        Part Make(string key, string title, string permission, string? x, string? y, Func<IReadOnlyList<DeviceCompare.Row>> rows)
            => !Both(permission) ? new(key, title, [], NoRight) : Gap(x, y) is { } gap ? new(key, title, [], gap) : new(key, title, rows(), null);

        var settings = DeviceCompare.Facts(a, b).ToList();
        // Bereiche, die der Benutzer an beiden Geräten sehen darf.
        var areas = DeviceCompare.Areas.Where(x => Both(AreaRights.For(x.Kind))).ToList();
        if (areas.Count > 0)
        {
            var kinds = areas.Select(x => x.Kind).ToArray();
            var stored = await db.AgentSnapshots.AsNoTracking().Where(s => (s.AgentId == first || s.AgentId == second) && kinds.Contains(s.Kind)).Select(s => new { s.AgentId, s.Kind, s.DataJson }).ToListAsync(ct);
            string? Of(Guid id, string kind) => stored.FirstOrDefault(s => s.AgentId == id && s.Kind == kind)?.DataJson;
            foreach (var area in areas) settings.AddRange(DeviceCompare.Area(area, Of(first, area.Kind), Of(second, area.Kind)));
        }
        return new(new(a.Id, a.Hostname, a.LastInventoryUtc), new(b.Id, b.Hostname, b.LastInventoryUtc),
        [
            Make("software", "Software", Permissions.SoftwareView, a.SoftwareJson, b.SoftwareJson, () => DeviceCompare.Software(a.SoftwareJson, b.SoftwareJson)),
            Make("services", "Dienste", Permissions.ServicesView, a.ServicesJson, b.ServicesJson, () => DeviceCompare.Services(a.ServicesJson, b.ServicesJson)),
            new("settings", "Einstellungen", settings, null),
        ]);
    }
}
