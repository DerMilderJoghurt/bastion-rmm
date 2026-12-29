using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Scripts;

/// <summary>Eine SNMP-Vorlage. Laden und Speichern läuft über die Seite „Bibliothek“, siehe Index.Snmp.cs.</summary>
[RequirePermission(Permissions.LibraryView)]
public sealed class SnmpModel(BastionDbContext db) : PageModel
{
    public SnmpTemplateEntity Template { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await db.SnmpTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) is not { } t) return NotFound();
        Template = t;
        return Page();
    }
}
