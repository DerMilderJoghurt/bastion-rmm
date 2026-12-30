using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Alle Tags mit Farbe und Verwendung (ab 0.71.0), zweiter Reiter von „Felder &amp; Tags“.</summary>
[RequirePermission(Permissions.TagsManageView, global: true, Change = Permissions.TagsManageEdit)]
[HandlerPermission(Permissions.TagsManageDelete, "Delete")]
public sealed class TagsModel(BastionDbContext db, TagStore store, AssignmentActions actions, UserAccess users, AuditLog audit) : PageModel
{
    public void OnGet() { }

    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var uses = (await store.UsesAsync(ct)).ToLookup(u => TagEntity.KeyOf(u.Tag));
        var locks = (await store.LocksAsync(ct)).ToLookup(l => TagEntity.KeyOf(l.Tag));
        var seen = await TagEndpoints.VisibleAsync(db, await users.GetAsync(ct), ct);
        var known = await db.Tags.AsNoTracking().ToListAsync(ct);
        // Fragt eine Bedingung nach einem Tag, das noch niemand hat, gehört es trotzdem in die Liste.
        var names = known.Select(t => (t.Key, t.Name, t.Color)).Concat(uses.Select(u => (u.Key, Name: u.First().Tag, Color: (string?)null))).Concat(locks.Select(l => (l.Key, Name: l.First().Tag, Color: (string?)null))).DistinctBy(t => t.Key);
        return new JsonResult(new
        {
            tags = names.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => new
            {
                t.Name, t.Color,
                uses = uses[t.Key].Where(seen).Select(u => new { u.Kind, u.Id, u.Name, u.Sub, u.Mode, u.From, u.Href }),
                hidden = uses[t.Key].Count(u => !seen(u)),
                locks = locks[t.Key].Select(l => new { l.Name, l.Note, l.Href }),
            }),
        });
    }

    public async Task<IActionResult> OnGetPlacesAsync(CancellationToken ct) => new JsonResult(await Assignments.ExceptionsModel.ItemsAsync(db, await users.GetAsync(ct), customerTags: true, ct), AssignmentState.Options);

    /// <param name="Kind">customer, site, device oder rule.</param>
    public sealed record Target(string? Kind, Guid Id);
    /// <param name="Old">Vorhandenes Tag beim Umbenennen, leer beim Anlegen.</param>
    /// <param name="Mode">Stufe bei Kunden, Standorten und Zuweisungen: here, both oder pass.</param>
    public sealed record SaveRequest(string? Old, string? Name, string? Color, string? Mode, List<Target>? Targets);

    public async Task<IActionResult> OnPostSaveAsync([FromBody] SaveRequest req, CancellationToken ct)
    {
        var (old, name) = (req.Old?.Trim() ?? "", req.Name?.Trim() ?? "");
        if (TagStore.NameError(name) is { } bad) return No(bad);
        if (TagStore.CleanColor(req.Color) is not { } color || req.Mode is not (null or "" or "here" or "both" or "pass")) return BadRequest();
        var renamed = old.Length > 0 && old != name;
        if ((old.Length == 0 || TagEntity.KeyOf(old) != TagEntity.KeyOf(name)) && await ExistsAsync(name, ct)) return No($"Ein Tag „{name}“ gibt es schon.");
        if (old.Length > 0 && !await ExistsAsync(old, ct)) return No("Dieses Tag gibt es nicht mehr.");
        if (renamed)
        {
            await store.RenameAsync(old, name, ct);
            await audit.WriteAsync("tag.rename", $"Tag „{name}“", $"{old} → {name}", ct);
        }
        var painted = await store.ColorAsync(name, color, ct);
        if (old.Length == 0) await db.Tags.Where(t => t.Key == TagEntity.KeyOf(name)).ExecuteUpdateAsync(s => s.SetProperty(t => t.Shared, true), ct);
        if (old.Length == 0) await audit.WriteAsync("tag.create", $"Tag „{name}“", color.Length == 0 ? "" : TagEndpoints.ColorName(color), ct);
        else if (painted) await audit.WriteAsync("tag.color", $"Tag „{name}“", color.Length == 0 ? "ohne Farbe" : TagEndpoints.ColorName(color), ct);
        var (done, denied) = await AssignAsync(name, string.IsNullOrEmpty(req.Mode) ? "here" : req.Mode, req.Targets ?? [], ct);
        var message = $"Tag „{name}“ {(old.Length == 0 ? "angelegt" : "gespeichert")}{(done > 0 ? $" und {(done == 1 ? "einmal" : $"{Numbers.De(done)}-mal")} vergeben" : "")}.";
        return new JsonResult(new { ok = true, warn = denied > 0, message = denied == 0 ? message : $"{message} Bei {(denied == 1 ? "einer Stelle" : $"{Numbers.De(denied)} Stellen")} ging das nicht: Entweder fehlt dir das Recht oder dort stehen schon zu viele Tags." });
    }

    private async Task<bool> ExistsAsync(string name, CancellationToken ct)
    {
        var key = TagEntity.KeyOf(name);
        return await db.Tags.AnyAsync(t => t.Key == key, ct) || (await store.UsesAsync(ct)).Any(u => TagEntity.KeyOf(u.Tag) == key) || (await store.LocksAsync(ct)).Any(l => TagEntity.KeyOf(l.Tag) == key);
    }

    /// <summary>Vergibt das Tag gleich. Jede Stelle prüft ihr eigenes Recht, wie beim Eintragen dort.</summary>
    private async Task<(int Done, int Denied)> AssignAsync(string name, string mode, IReadOnlyList<Target> targets, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        var (done, denied, rules) = (0, 0, false);
        foreach (var (kind, id) in targets.Take(AssignmentException.Max).DistinctBy(t => (t.Kind, t.Id)))
        {
            AuditTarget? where = null;
            var full = false;
            switch (kind)
            {
                case "customer" when await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct) is { } c && access.Has(Permissions.CustomersEditNotes, c.Id):
                    var (own, passing) = TagStore.With(c.Tags, c.InheritedTags, name, mode);
                    if (full = own.Count > 30 || passing.Count > 30) break;
                    (c.Tags, c.InheritedTags, where) = ([.. own], [.. passing], c);
                    break;
                case "site" when await db.Sites.FirstOrDefaultAsync(s => s.Id == id, ct) is { } s && access.Has(Permissions.CustomersEditSites, s.CustomerId):
                    (own, passing) = TagStore.With(s.Tags, s.InheritedTags, name, mode);
                    if (full = own.Count > 30 || passing.Count > 30) break;
                    (s.Tags, s.InheritedTags, where) = ([.. own], [.. passing], s);
                    break;
                case "rule" when access.HasGlobal(Permissions.AssignmentsEditChange) && await db.AssignmentRules.FirstOrDefaultAsync(r => r.Id == id && r.PilotOf == null, ct) is { } r:
                    (own, passing) = TagStore.With(r.Tags, r.InheritedTags, name, mode);
                    if (full = own.Count > 30 || passing.Count > 30) break;
                    (r.Tags, r.InheritedTags, where, rules) = (own, passing, r, true);
                    break;
                case "device" when await UserAccess.FilterDevices(db.Agents, access, Permissions.DevicesEditTags).FirstOrDefaultAsync(a => a.Id == id, ct) is { } a:
                    if (full = a.Tags.Count >= Devices.DetailsModel.MaxTags) break;
                    (a.Tags, where) = (Pages.IndexModel.MergeTags(a.Tags, [name], []), a);
                    break;
                case "device" when await NetworkDeviceService.Filter(db.NetworkDevices, access).FirstOrDefaultAsync(d => d.Id == id, ct) is { } d && access.Has(Permissions.DevicesEditNetdetails, d.CustomerId):
                    if (full = d.Tags.Count >= Devices.DetailsModel.MaxTags) break;
                    (d.Tags, where) = (Pages.IndexModel.MergeTags(d.Tags, [name], []), d);
                    break;
            }
            if (where is null) { denied++; continue; }
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(kind switch { "customer" => "customer.update", "site" => "site.update", "rule" => "assignment.update", _ => "device.tags" }, where, "+" + name + (kind == "device" || mode == "here" ? "" : mode == "both" ? " (vererbt)" : " (nur vererbt)"), ct);
            done++;
        }
        if (rules) await actions.RefreshAsync(db, ct);
        return (done, denied);
    }

    public sealed record DeleteRequest(string? Name);

    public async Task<IActionResult> OnPostDeleteAsync([FromBody] DeleteRequest req, CancellationToken ct)
    {
        var name = req.Name?.Trim() ?? "";
        if (name.Length == 0) return BadRequest();
        var key = TagEntity.KeyOf(name);
        if ((await store.LocksAsync(ct)).Where(l => TagEntity.KeyOf(l.Tag) == key).ToList() is { Count: > 0 } locks)
            return No($"„{name}“ wird noch gebraucht: {string.Join(", ", locks.Take(5).Select(l => $"{l.Name} {l.Note}"))}. Nimm es dort zuerst heraus.");
        var uses = (await store.UsesAsync(ct)).Count(u => TagEntity.KeyOf(u.Tag) == key && u.Mode != "inherited");
        await store.DeleteAsync(name, ct);
        await audit.WriteAsync("tag.delete", $"Tag „{name}“", uses == 0 ? "nicht verwendet" : $"an {Numbers.De(uses)} Stellen entfernt", ct);
        return new JsonResult(new { ok = true, message = $"Tag „{name}“ gelöscht." });
    }

    private static JsonResult No(string message) => new(new { ok = false, message });
}
