using Bastion.Server.AdminPasswords;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Infrastructure;

/// <summary>
/// Admin-Kennwörter entfernter Geräte (ab 0.70.0): Wer so ein Gerät aus einer Sicherung zurückholt, braucht sie. Es gelten dieselben Rechte wie
/// für aktive, gemessen am Kunden, dem das Gerät zuletzt gehörte.
/// </summary>
public sealed class PasswordArchiveModel(BastionDbContext db, UserAccess userAccess, AuditLog audit) : PageModel
{
    public sealed record Row(Guid Id, string Hostname, string? Serial, string? Customer, string? Site, string Account, string Validity, DateTimeOffset? From, DateTimeOffset? To, DateTimeOffset RemovedUtc, bool CanDelete);

    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesViewInventory) || !access.HasAny(Permissions.AdminPasswordsViewArchive)) return Forbid();
        var all = await db.AdminPasswords.AsNoTracking().Where(p => p.RemovedUtc != null).OrderByDescending(p => p.RemovedUtc).ThenBy(p => p.Hostname).ThenByDescending(p => p.CreatedUtc).ToListAsync(ct);
        var customers = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        Rows = all.Select(p => (Entry: p, Customer: p.CustomerId is { } id && customers.ContainsKey(id) ? id : (Guid?)null)).Where(x => Allowed(access, x.Customer))
            .Select(x => new Row(x.Entry.Id, x.Entry.Hostname ?? "", x.Entry.SerialNumber, x.Customer is { } id ? customers[id] : x.Entry.CustomerName, x.Entry.SiteName, x.Entry.Account,
                x.Entry.State switch { PasswordStates.Current => "Galt zuletzt", PasswordStates.Pending => "Wechsel war offen", _ => "Früheres" },
                x.Entry.FromUtc, x.Entry.ToUtc, x.Entry.RemovedUtc!.Value, access.Has(Permissions.AdminPasswordsRotateDelete, x.Customer))).ToList();
        return Page();
    }

    private static bool Allowed(EffectiveAccess access, Guid? customer) => access.Has(Permissions.DevicesViewInventory, customer) && access.Has(Permissions.AdminPasswordsViewArchive, customer);

    public async Task<IActionResult> OnPostKeyAsync(Guid id, bool copy, string? reason, [FromServices] PasswordVault vault, [FromServices] PasswordRules rules, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var (row, customer) = await FindAsync(id, ct);
        if (row is null || !Allowed(await userAccess.GetAsync(ct), customer)) return Missing();
        if (vault.Reveal(row.AgentId, row.Secret) is not { } plain) return new JsonResult(new { ok = false, message = "Das Kennwort lässt sich nicht lesen. Der Schlüssel im Datenverzeichnis ist nicht mehr derselbe." });
        reason = AdminPasswordViews.CleanReason(reason);
        if (reason.Length == 0 && rules.Global.AskReason) return new JsonResult(new { ok = false, message = AdminPasswordViews.ReasonMissing });
        // Erst protokollieren, dann herausgeben.
        await audit.WriteAsync(copy ? "adminpassword.copy" : "adminpassword.view", Target(row, customer), $"Archiv, {row.Account}{(reason.Length > 0 ? $", Grund: {reason}" : "")}", ct);
        return new JsonResult(new { ok = true, key = plain });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var (row, customer) = await FindAsync(id, ct);
        var access = await userAccess.GetAsync(ct);
        if (row is null || !Allowed(access, customer)) return Missing();
        if (!access.Has(Permissions.AdminPasswordsRotateDelete, customer)) return Forbid();
        db.AdminPasswords.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("adminpassword.delete", Target(row, customer), $"Archiv, {row.Account}", ct);
        return new JsonResult(new { ok = true, message = "Kennwort gelöscht." });
    }

    /// <summary>Der Kunde zählt nur, solange es ihn gibt.</summary>
    private async Task<(AdminPasswordEntity? Row, Guid? Customer)> FindAsync(Guid id, CancellationToken ct)
    {
        var row = await db.AdminPasswords.FirstOrDefaultAsync(p => p.Id == id && p.RemovedUtc != null, ct);
        return (row, row?.CustomerId is { } c && await db.Customers.AnyAsync(x => x.Id == c, ct) ? c : null);
    }

    private static AuditTarget Target(AdminPasswordEntity row, Guid? customer) => new("device", row.Hostname ?? "") { CustomerId = customer };
    private static JsonResult Missing() => new(new { ok = false, message = "Das Kennwort gibt es nicht mehr." });
}
