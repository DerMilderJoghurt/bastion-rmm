using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Setzt den Wert eines eigenen Felds an Kunde, Standort oder Gerät (ab 0.29.0) und blendet Passwörter ein (ab 0.30.0).</summary>
public sealed class FieldValueModel(BastionDbContext db, UserAccess userAccess, CustomFieldService fields, AuditLog audit) : PageModel
{
    public IActionResult OnGet() => NotFound();

    /// <summary>Name des Ziels und ob der Benutzer dort Werte setzen bzw. Passwörter sehen darf.</summary>
    private async Task<(AuditTarget? Target, bool Allowed)> TargetAsync(string? scope, Guid targetId, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        switch (scope)
        {
            case "device":
                var agent = await db.Agents.AsNoTracking().Where(a => a.Id == targetId)
                    .Select(a => new { a.Hostname, a.SiteId, Customer = a.Site != null ? (Guid?)a.Site.CustomerId : null }).FirstOrDefaultAsync(ct);
                if (agent is null && await db.NetworkDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == targetId, ct) is { } net) return (net, access.Has(Permissions.DevicesEdit, net.CustomerId));
                return (agent is null ? null : AuditTarget.Device(targetId, agent.Hostname, agent.SiteId), agent is not null && access.Has(Permissions.DevicesEdit, agent.Customer));
            case "site":
                var site = await db.Sites.AsNoTracking().Where(s => s.Id == targetId).Select(s => new { s.Name, s.CustomerId }).FirstOrDefaultAsync(ct);
                return (site is null ? null : new AuditTarget("site", site.Name) { SiteId = targetId, CustomerId = site.CustomerId }, site is not null && access.Has(Permissions.CustomersEdit, site.CustomerId));
            case "customer":
                var name = await db.Customers.Where(c => c.Id == targetId).Select(c => c.Name).FirstOrDefaultAsync(ct);
                return (name is null ? null : new AuditTarget("customer", name) { CustomerId = targetId }, name is not null && access.Has(Permissions.CustomersEdit, targetId));
            default:
                return (null, false);
        }
    }

    /// <summary>Im Protokoll ist das Feld das Ziel; Gerät, Standort oder Kunde, wo der Wert steht, gehört als Bezug dazu.</summary>
    private static AuditTarget FieldAt(CustomFieldEntity field, AuditTarget at) => at with { Type = "customfield", Name = field.Name, Id = field.Id };
    private static string Where(AuditTarget at) => $"{AuditActions.TypeLabel(at.Type)} {at.Name}";

    public async Task<IActionResult> OnPostAsync(string? scope, Guid targetId, Guid fieldId, string? value, CancellationToken ct)
    {
        if (scope is not ("device" or "site" or "customer")) return BadRequest();
        var (target, allowed) = await TargetAsync(scope, targetId, ct);
        if (target is null) return NotFound();
        if (!allowed)
        {
            await audit.WriteAsync("access.denied", target, "Eigene Felder", ct, "Recht fehlt");
            return new JsonResult(new { ok = false, message = "Dafür fehlt dir das Recht." });
        }
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fieldId, ct);
        if (field is null) return new JsonResult(new { ok = false, message = "Das Feld gibt es nicht mehr." });
        if (!CustomFieldRules.SettableAt(field, scope))
            return new JsonResult(new { ok = false, message = $"„{field.Name}“ lässt sich hier nicht festlegen." });
        try
        {
            var (saved, updated) = await fields.SetAsync(field, scope, targetId, value, ct);
            var removed = updated is null;
            // Passwörter nie ins Protokoll.
            var detail = removed ? "" : field.Type == "password" ? "Passwort geändert" : CustomFieldRules.Display(field, saved);
            await audit.WriteAsync(removed ? "customfield.clear" : "customfield.value", FieldAt(field, target), $"{Where(target)}{(removed ? "" : ": " + detail)}", ct);
            return new JsonResult(new
            {
                ok = true, message = removed ? $"„{field.Name}“ entfernt." : $"„{field.Name}“ gespeichert.", value = saved,
                display = removed ? "" : field.Type == "password" ? CustomFieldRules.Display(field, "") : CustomFieldRules.Display(field, saved),
                updated,
            });
        }
        catch (ArgumentException e)
        {
            await audit.WriteAsync("customfield.value", FieldAt(field, target), Where(target), ct, e.Message);
            return new JsonResult(new { ok = false, message = e.Message });
        }
    }

    /// <summary>Blendet ein Passwort ein. Nur mit Recht zum Bearbeiten des Ziels; steht im Activity Feed (ohne das Passwort).</summary>
    public async Task<IActionResult> OnPostRevealAsync(string? scope, Guid targetId, Guid fieldId, CancellationToken ct)
    {
        var (target, allowed) = await TargetAsync(scope, targetId, ct);
        if (target is null) return NotFound();
        if (!allowed)
        {
            await audit.WriteAsync("access.denied", target, "Eigene Felder", ct, "Recht fehlt");
            return new JsonResult(new { ok = false, message = "Dafür fehlt dir das Recht." });
        }
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fieldId && f.Type == "password", ct);
        if (field is null) return new JsonResult(new { ok = false, message = "Das Feld gibt es nicht mehr." });
        var plain = await fields.RevealAsync(field, targetId, ct);
        if (plain is null) return new JsonResult(new { ok = false, message = "Kein Passwort gespeichert oder nicht lesbar." });
        await audit.WriteAsync("customfield.reveal", FieldAt(field, target), Where(target), ct);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new { ok = true, value = plain });
    }
}
