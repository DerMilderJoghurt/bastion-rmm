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
    private async Task<(string? Label, bool Allowed)> TargetAsync(string? scope, Guid targetId, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        switch (scope)
        {
            case "device":
                var agent = await db.Agents.AsNoTracking().Where(a => a.Id == targetId)
                    .Select(a => new { a.Hostname, Customer = a.Site != null ? (Guid?)a.Site.CustomerId : null }).FirstOrDefaultAsync(ct);
                return (agent?.Hostname, agent is not null && access.Has(Permissions.DevicesEdit, agent.Customer));
            case "site":
                var site = await db.Sites.AsNoTracking().Where(s => s.Id == targetId).Select(s => new { s.Name, s.CustomerId }).FirstOrDefaultAsync(ct);
                return (site?.Name, site is not null && access.Has(Permissions.CustomersEdit, site.CustomerId));
            case "customer":
                var name = await db.Customers.Where(c => c.Id == targetId).Select(c => c.Name).FirstOrDefaultAsync(ct);
                return (name, name is not null && access.Has(Permissions.CustomersEdit, targetId));
            default:
                return (null, false);
        }
    }

    public async Task<IActionResult> OnPostAsync(string? scope, Guid targetId, Guid fieldId, string? value, CancellationToken ct)
    {
        if (scope is not ("device" or "site" or "customer")) return BadRequest();
        var (label, allowed) = await TargetAsync(scope, targetId, ct);
        if (label is null) return NotFound();
        if (!allowed) return new JsonResult(new { ok = false, message = "Dafür fehlt dir das Recht." });
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fieldId, ct);
        if (field is null) return new JsonResult(new { ok = false, message = "Das Feld gibt es nicht mehr." });
        if (!CustomFieldRules.SettableAt(field, scope))
            return new JsonResult(new { ok = false, message = $"„{field.Name}“ lässt sich hier nicht festlegen." });
        try
        {
            var (saved, updated) = await fields.SetAsync(field, scope, targetId, value, ct);
            var removed = updated is null;
            // Passwörter nie ins Protokoll.
            var detail = removed ? "entfernt" : field.Type == "password" ? "Passwort geändert" : CustomFieldRules.Display(field, saved);
            await audit.WriteAsync("customfield.value", label, $"{field.Name}: {detail}", ct);
            return new JsonResult(new
            {
                ok = true, message = removed ? $"„{field.Name}“ entfernt." : $"„{field.Name}“ gespeichert.", value = saved,
                display = removed ? "" : field.Type == "password" ? CustomFieldRules.Display(field, "") : CustomFieldRules.Display(field, saved),
                updated,
            });
        }
        catch (ArgumentException e)
        {
            return new JsonResult(new { ok = false, message = e.Message });
        }
    }

    /// <summary>Blendet ein Passwort ein. Nur mit Recht zum Bearbeiten des Ziels; steht im Activity Feed (ohne das Passwort).</summary>
    public async Task<IActionResult> OnPostRevealAsync(string? scope, Guid targetId, Guid fieldId, CancellationToken ct)
    {
        var (label, allowed) = await TargetAsync(scope, targetId, ct);
        if (label is null) return NotFound();
        if (!allowed) return new JsonResult(new { ok = false, message = "Dafür fehlt dir das Recht." });
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fieldId && f.Type == "password", ct);
        if (field is null) return new JsonResult(new { ok = false, message = "Das Feld gibt es nicht mehr." });
        var plain = await fields.RevealAsync(field, targetId, ct);
        if (plain is null) return new JsonResult(new { ok = false, message = "Kein Passwort gespeichert oder nicht lesbar." });
        await audit.WriteAsync("customfield.reveal", label, field.Name, ct);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new { ok = true, value = plain });
    }
}
