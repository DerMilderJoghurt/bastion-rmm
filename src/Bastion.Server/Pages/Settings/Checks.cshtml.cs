using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>
/// Alle Checks mit ihrer Verwendung und der Papierkorb aller Geräte (ab 0.79.0), zweiter Reiter von „Sensoren &amp; Checks“. Diese Seite zeigt nur. Geändert wird immer über die Seite
/// des Geräts oder des Pakets, damit gelten dort auch die Rechte.
/// </summary>
[RequirePermission(Permissions.ChecksView, global: true)]
public sealed class ChecksModel(BastionDbContext db, CheckService checks, AlarmBoard board, UserAccess users) : PageModel
{
    public bool CanEdit { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => CanEdit = (await users.GetAsync(ct)).HasGlobal(Permissions.Any.ChecksEdit);

    /// <param name="Kind">Woher er kommt, siehe <see cref="CheckTrash.Own"/> bis <see cref="CheckTrash.Package"/>.</param>
    /// <param name="From">Name des Pakets, bei einem abgekoppelten der von damals.</param>
    /// <param name="Href">Seite des Pakets oder des Geräts.</param>
    /// <param name="Owner">Paket oder Gerät.</param>
    /// <param name="Status">So viele Geräte je Kürzel aus <see cref="CheckViews.Shown"/>, bei einem bestätigten oder zurückgestellten Alarm „ack“ und „snoozed“.</param>
    /// <param name="LeftOut">Geräte, an denen er gelöscht oder abgekoppelt ist.</param>
    public sealed record Row(Guid Id, [property: AsIs] string Name, string SensorTitle, [property: AsIs] string? Address, [property: AsIs] string Kind, [property: AsIs] string? From, [property: AsIs] string Href, [property: AsIs] string Owner, [property: AsIs] string? Customer,
        bool Net, Guid? Device, string Every, bool Enabled, int Devices, int LeftOut, IReadOnlyDictionary<string, int> Status, string? Note);

    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var all = await checks.ForAsync(db, db.Agents, ct);
        var runs = (await board.RowsAsync(db, db.Agents, db.NetworkDevices, _ => false, ct)).Where(r => !r.Contact).ToLookup(r => r.Id);
        var left = all.SelectMany(d => d.Value).Where(c => c.Removed).CountBy(c => c.Check.Id).ToDictionary();
        var packages = await db.CheckPackages.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var rows = new List<Row>();
        foreach (var c in await db.Checks.AsNoTracking().ToListAsync(ct))
        {
            var (places, sensor) = (runs[c.Id].ToList(), checks.Sensors.Find(c.Sensor));
            var package = c.PackageId is { } p ? packages.GetValueOrDefault(p) : null;
            // Ein eigener ohne Zeile gehört zu einem Gerät, das gerade entfernt wird.
            if (package is null && places.Count == 0) continue;
            var at = package is null ? places[0] : null;
            rows.Add(new(c.Id, c.Name, sensor?.Name ?? c.Sensor, CheckViews.Subject(sensor, c), package is not null ? CheckTrash.Package : c.Auto ? CheckTrash.Auto : c.DetachedFrom is not null ? CheckTrash.Detached : CheckTrash.Own, package?.Name ?? c.DetachedFrom,
                package is not null ? $"/check-packages/{package.Id}#check-{c.Id}" : at!.Net ? $"/network-devices/{at.Agent}?check={c.Id}" : $"/devices/{at.Agent}?tab=checks&check={c.Id}", package?.Name ?? at!.Device, at?.Customer, at?.Net == true, at?.Agent,
                CheckService.Every(c), c.Enabled && c.Rollout && package?.Enabled != false, places.Count, left.GetValueOrDefault(c.Id), places.CountBy(r => r.State?.Kind ?? r.Status).ToDictionary(),
                package is null ? null : !package.Enabled ? "Das Paket ist ausgeschaltet." : !c.Rollout ? "Im Paket angelegt, aber noch nicht auf Geräte verteilt." : !c.Enabled ? "Der Check ist im Paket nicht freigegeben." : null));
        }
        return new JsonResult(new { ok = true, sensors = CheckViews.Sensors(checks, null), rows = rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Owner, StringComparer.CurrentCultureIgnoreCase), trash = (await CheckTrash.ReadAllAsync(db, checks, all, ct)).Count });
    }

    /// <param name="State">Kürzel aus <see cref="CheckViews.Shown"/>, dazu „out“ für ausgelassen und „loose“ für abgekoppelt.</param>
    public sealed record Use([property: AsIs] string Device, [property: AsIs] string? Customer, [property: AsIs] string? Site, bool Net, [property: AsIs] string Href, [property: AsIs] string State, string? Reason, string? Message, DateTimeOffset? At);

    /// <summary>Wo ein Check läuft und wo er ausgelassen ist.</summary>
    public async Task<IActionResult> OnGetUsageAsync(Guid id, CancellationToken ct)
    {
        var uses = (await board.RowsAsync(db, db.Agents, db.NetworkDevices, _ => false, ct)).Where(r => r.Id == id)
            .Select(r => new Use(r.Device, r.Customer, r.Site, r.Net, r.Net ? $"/network-devices/{r.Agent}?check={id}" : $"/devices/{r.Agent}?tab=checks&check={id}", r.State?.Kind ?? r.Status, r.State?.Note ?? r.Reason, r.Message, r.At)).ToList();
        var given = (await checks.ForAsync(db, db.Agents, ct)).Where(d => d.Value.Any(c => c.Removed && c.Check.Id == id)).ToDictionary(d => d.Key, d => (Row: d.Value.First(c => c.Check.Id == id).Override!, Loose: d.Value.Any(c => c.Check.DetachedCheckId == id)));
        foreach (var a in await db.Agents.AsNoTracking().Where(a => given.Keys.Contains(a.Id)).Select(a => new { a.Id, a.Hostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, Site = a.Site == null ? null : a.Site.Name }).ToListAsync(ct))
            uses.Add(new(a.Hostname, a.Customer, a.Site, false, $"/devices/{a.Id}?tab=checks", given[a.Id].Loose ? "loose" : "out", null, null, given[a.Id].Row.AtUtc));
        return new JsonResult(new { ok = true, rows = uses.OrderBy(u => u.State is "out" or "loose").ThenBy(u => u.Device, StringComparer.CurrentCultureIgnoreCase) });
    }

    public async Task<IActionResult> OnGetTrashAsync(CancellationToken ct) => CheckViews.Trash(await CheckTrash.ReadAllAsync(db, checks, await checks.ForAsync(db, db.Agents, ct), ct));
}
