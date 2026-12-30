using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Assignments;

/// <summary>Ausnahmen, die für alle Zuweisungen (ab 0.70.2) und Check-Pakete (ab 0.76.1) gelten, je nach Schalter (ab 0.77.0).</summary>
[RequirePermission(Permissions.AssignmentsEditExceptions, global: true)]
public sealed class ExceptionsModel(BastionDbContext db, UserAccess userAccess, AssignmentStore store, AssignmentReview review) : PageModel
{
    public string DataJson { get; private set; } = "{}";

    public async Task OnGetAsync(CancellationToken ct)
    {
        DataJson = JsonSerializer.Serialize(new { list = await GlobalExceptions.LoadAsync(db, ct), items = await ItemsAsync(db, await userAccess.GetAsync(ct), false, ct) }, AssignmentState.Options);
    }

    /// <summary>Alles, was sich als Ausnahme oder unter „Nur bei“ eines eigenen Felds wählen lässt.</summary>
    /// <param name="customerTags">Auch Tags, die nur Kunden haben.</param>
    internal static async Task<object> ItemsAsync(BastionDbContext db, EffectiveAccess access, bool customerTags, CancellationToken ct)
    {
        var agents = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var network = NetworkDeviceService.Filter(db.NetworkDevices, access).AsNoTracking();
        var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView);
        var devices = (await agents.Select(a => new { id = a.Id, name = a.Hostname, sub = a.Site == null ? null : a.Site.Customer!.Name }).ToListAsync(ct))
            .Concat(await network.Select(d => new { id = d.Id, name = d.Name, sub = d.Customer == null ? null : d.Customer.Name }).ToListAsync(ct)).OrderBy(d => d.name, StringComparer.CurrentCultureIgnoreCase);
        IEnumerable<string> tags = await Bastion.Server.Customers.TagInheritance.NamesAsync(db, agents, network, ct);
        if (customerTags) tags = tags.Concat((await customers.Select(c => c.Tags).ToListAsync(ct)).SelectMany(t => t)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);
        tags = await Bastion.Server.Customers.TagEndpoints.WithOfferedAsync(db, access, tags, ct);
        return new
        {
            device = devices,
            customer = await customers.OrderBy(c => c.Name).Select(c => new { id = c.Id, name = c.Name }).ToListAsync(ct),
            site = await db.Sites.AsNoTracking().Where(s => customers.Any(c => c.Id == s.CustomerId)).OrderBy(s => s.Name).Select(s => new { id = s.Id, name = s.Name, sub = s.Customer!.Name }).ToListAsync(ct),
            tag = tags.Select(t => new { id = t, name = t }),
            rule = await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).OrderBy(r => r.Name).Select(r => new { id = r.Id, name = r.Name, active = r.Active }).ToListAsync(ct),
        };
    }

    public async Task<IActionResult> OnPostPreviewAsync([FromBody] List<AssignmentException> list, CancellationToken ct)
    {
        var (devices, rules) = await review.PreviewGlobalsAsync(await store.CleanAsync(list, "", ct, global: true), ct);
        return new JsonResult(new { ok = true, devices, rules });
    }

    /// <summary>Löscht eine globale Ausnahme aus einer Zuweisung oder einem Check-Paket heraus (ab 0.78.0). Ohne Confirm sagt die Antwort nur, was sich dadurch ändert.</summary>
    public sealed record RemoveInput(string? Kind, Guid Id, string? Tag, bool Confirm);
    public async Task<IActionResult> OnPostRemoveAsync([FromBody] RemoveInput input, CancellationToken ct)
    {
        var (list, key) = (await GlobalExceptions.LoadAsync(db, ct), new AssignmentException(input.Id, Kind: input.Kind ?? "", Tag: input.Tag).Key);
        List<AssignmentException> left = [.. list.Where(e => e.Key != key)];
        if (left.Count == list.Count) return new JsonResult(new { ok = false, message = "Das gibt es nicht mehr. Bitte die Seite neu laden." });
        if (!input.Confirm)
        {
            var (devices, rules) = await review.PreviewGlobalsAsync(left, ct);
            return new JsonResult(new { ok = true, devices, rules });
        }
        await store.SaveGlobalsAsync(left, ct);
        return new JsonResult(new { ok = true, message = "Globale Ausnahme gelöscht." });
    }

    public async Task<IActionResult> OnPostSaveAsync([FromBody] List<AssignmentException> list, CancellationToken ct)
    {
        await store.SaveGlobalsAsync(await store.CleanAsync(list, User.Identity?.Name ?? "", ct, global: true), ct);
        return new JsonResult(new { ok = true, message = "Globale Ausnahmen gespeichert." });
    }
}
