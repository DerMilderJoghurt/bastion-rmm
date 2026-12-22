using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Setzt den Wert eines eigenen Felds an Kunde, Standort oder Gerät (ab 0.29.0).</summary>
public sealed class FieldValueModel(BastionDbContext db, UserAccess userAccess, CustomFieldService fields, AuditLog audit) : PageModel
{
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostAsync(string? scope, Guid targetId, Guid fieldId, string? value, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        string? label;
        bool allowed;
        switch (scope)
        {
            case "device":
                var agent = await db.Agents.AsNoTracking().Where(a => a.Id == targetId)
                    .Select(a => new { a.Hostname, Customer = a.Site != null ? (Guid?)a.Site.CustomerId : null }).FirstOrDefaultAsync(ct);
                label = agent?.Hostname;
                allowed = agent is not null && access.Has(Permissions.DevicesEdit, agent.Customer);
                break;
            case "site":
                var site = await db.Sites.AsNoTracking().Where(s => s.Id == targetId).Select(s => new { s.Name, s.CustomerId }).FirstOrDefaultAsync(ct);
                label = site?.Name;
                allowed = site is not null && access.Has(Permissions.CustomersEdit, site.CustomerId);
                break;
            case "customer":
                label = await db.Customers.Where(c => c.Id == targetId).Select(c => c.Name).FirstOrDefaultAsync(ct);
                allowed = label is not null && access.Has(Permissions.CustomersEdit, targetId);
                break;
            default:
                return BadRequest();
        }
        if (label is null) return NotFound();
        if (!allowed) return new JsonResult(new { ok = false, message = "Dafür fehlt dir das Recht." });
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fieldId, ct);
        if (field is null) return new JsonResult(new { ok = false, message = "Das Feld gibt es nicht mehr." });
        if (!CustomFieldRules.SettableAt(field, scope))
            return new JsonResult(new { ok = false, message = $"„{field.Name}“ lässt sich hier nicht festlegen." });
        try
        {
            var saved = await fields.SetAsync(field, scope, targetId, value, ct);
            await audit.WriteAsync("customfield.value", label, $"{field.Name}: {(saved.Length == 0 ? "entfernt" : CustomFieldRules.Display(field, saved))}", ct);
            return new JsonResult(new { ok = true, message = $"„{field.Name}“ gespeichert.", value = saved, display = saved.Length == 0 ? "" : CustomFieldRules.Display(field, saved) });
        }
        catch (ArgumentException e)
        {
            return new JsonResult(new { ok = false, message = e.Message });
        }
    }
}
