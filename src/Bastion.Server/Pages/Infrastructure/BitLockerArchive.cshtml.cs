using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Infrastructure;

/// <summary>
/// Wiederherstellungsschlüssel entfernter Geräte (ab 0.68.8). Es gelten dieselben Rechte wie für aktive Schlüssel, gemessen am Kunden, dem das
/// Gerät zuletzt gehörte. Löschen darf, wer BitLocker auch steuern darf.
/// </summary>
public sealed class BitLockerArchiveModel(BastionDbContext db, UserAccess userAccess, AuditLog audit) : PageModel
{
    public sealed record Row(Guid Id, string Hostname, string? Serial, string? Customer, string? Site, string Drive, string? Label, string KeyId, bool Current, DateTimeOffset LastSeenUtc, DateTimeOffset RemovedUtc, bool CanDelete);

    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesViewInventory) || !access.HasAny(Permissions.BitLockerViewList)) return Forbid();
        var all = await db.BitLockerArchive.AsNoTracking().OrderByDescending(a => a.RemovedUtc).ThenBy(a => a.Hostname).ThenBy(a => a.Drive).ToListAsync(ct);
        var customers = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        Rows = all.Select(a => (Entry: a, Customer: a.CustomerId is { } id && customers.ContainsKey(id) ? id : (Guid?)null))
            .Where(x => Allowed(access, x.Customer))
            .Select(x => new Row(x.Entry.Id, x.Entry.Hostname, x.Entry.SerialNumber, x.Customer is { } id ? customers[id] : x.Entry.CustomerName, x.Entry.SiteName, x.Entry.Drive, x.Entry.Label, x.Entry.KeyId,
                x.Entry.Current, x.Entry.LastSeenUtc, x.Entry.RemovedUtc, access.Has(Permissions.BitLockerManageForget, x.Customer))).ToList();
        return Page();
    }

    private static bool Allowed(EffectiveAccess access, Guid? customer) => access.Has(Permissions.DevicesViewInventory, customer) && access.Has(Permissions.BitLockerViewList, customer);

    public async Task<IActionResult> OnPostKeyAsync(Guid id, bool copy, [FromServices] BitLockerKeys keys, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var (row, customer) = await FindAsync(id, ct);
        var access = await userAccess.GetAsync(ct);
        if (row is null || !Allowed(access, customer)) return Missing();
        if (!access.Has(Permissions.BitLockerViewKeys, customer)) return Forbid();
        if (keys.Reveal(row) is not { } plain) return new JsonResult(new { ok = false, message = "Der Schlüssel lässt sich nicht lesen." });
        // Erst protokollieren, dann herausgeben.
        await audit.WriteAsync(copy ? "device.bitlocker.copy" : "device.bitlocker.reveal", Target(row, customer), $"Archiv, Laufwerk {row.Drive}, Schlüssel-ID {row.KeyId}", ct);
        return new JsonResult(new { ok = true, key = plain });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var (row, customer) = await FindAsync(id, ct);
        var access = await userAccess.GetAsync(ct);
        if (row is null || !Allowed(access, customer)) return Missing();
        if (!access.Has(Permissions.BitLockerManageForget, customer)) return Forbid();
        db.BitLockerArchive.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("device.bitlocker.delete", Target(row, customer), $"Archiv, Laufwerk {row.Drive}, Schlüssel-ID {row.KeyId}", ct);
        return new JsonResult(new { ok = true, message = "Schlüssel gelöscht." });
    }

    /// <summary>Der Kunde zählt nur, solange es ihn gibt.</summary>
    private async Task<(BitLockerArchiveEntity? Row, Guid? Customer)> FindAsync(Guid id, CancellationToken ct)
    {
        var row = await db.BitLockerArchive.FirstOrDefaultAsync(a => a.Id == id, ct);
        return (row, row?.CustomerId is { } c && await db.Customers.AnyAsync(x => x.Id == c, ct) ? c : null);
    }

    private static AuditTarget Target(BitLockerArchiveEntity row, Guid? customer) => new("device", row.Hostname) { CustomerId = customer };
    private static JsonResult Missing() => new(new { ok = false, message = "Den Schlüssel gibt es nicht mehr." });
}
