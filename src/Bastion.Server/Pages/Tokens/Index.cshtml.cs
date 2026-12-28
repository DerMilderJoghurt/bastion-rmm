using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Tokens;

/// <summary>Befristete Installations-Tokens: Liste, Anlegen, Widerrufen, ungültige entfernen.</summary>
[RequirePermission(Permissions.TokensView)]
public sealed class IndexModel(UserAccess userAccess, BastionDbContext db, AuditLog audit, TimeProvider time,
    Bastion.Server.Customers.InstallTokens installTokens, IOptions<BastionOptions> options) : PageModel
{
    public sealed record Row(Guid Id, string Prefix, string Customer, string Site, string Os, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc,
        bool Unlimited, int Enrollments, int? MaxEnrollments, string Status, string CreatedBy, string Note, bool CanChange);

    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public int InvalidCount => Rows.Count(r => r.Status != "active" && r.CanChange);
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var access = await userAccess.GetAsync(ct);
        var allowed = access.CustomerIds(Permissions.TokensView);
        var now = time.GetUtcNow();
        var list = await db.InstallTokens.AsNoTracking().Include(t => t.Site).ThenInclude(s => s!.Customer)
            .OrderByDescending(t => t.ExpiresUtc).ToListAsync(ct);
        Rows = list.Where(t => allowed is null || allowed.Contains(t.Site!.CustomerId))
            .Select(t => new Row(t.Id, t.TokenPrefix.Length > 0 ? t.TokenPrefix + "…" : "bit_…", t.Site!.Customer?.Name ?? "", t.Site.Name,
                Bastion.Server.Customers.InstallTokens.OsName(t.Os), t.CreatedUtc, t.ExpiresUtc, Bastion.Server.Customers.InstallTokens.IsUnlimited(t.ExpiresUtc),
                t.Enrollments, t.MaxEnrollments, Bastion.Server.Customers.InstallTokens.Status(t, now), t.CreatedBy, t.Note,
                access.Has(Permissions.TokensRenewRevoke, t.Site.CustomerId)))
            .ToList();
    }

    /// <summary>Legt nur ein Token an (ab 0.70.1). Der Klartext steht einmal in der Antwort und danach nirgends mehr.</summary>
    public async Task<IActionResult> OnPostCreateAsync(string? os, Guid site, int? days, int? uses, string? note, CancellationToken ct)
    {
        if (os is null || os != Bastion.Server.Customers.InstallTokens.AnyOs && !Bastion.Server.Customers.InstallTokens.OsKeys.Contains(os)
            || days is null or < 0 or > Bastion.Server.Customers.InstallTokens.MaxDays || uses is < 0 or > Bastion.Server.Customers.InstallTokens.MaxUses
            || note?.Length > Bastion.Server.Customers.InstallTokens.MaxNote || !ModelState.IsValid) return BadRequest();
        var entity = await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == site, ct);
        if (entity is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.TokensViewCreate, entity.CustomerId)) return Forbid();

        var (token, record) = await installTokens.CreateAsync(site, os, days.Value, User.Identity?.Name ?? "unbekannt", ct, uses, note);
        await audit.WriteAsync("install.token", $"{entity.Customer?.Name} · {entity.Name}", Bastion.Server.Customers.InstallTokens.Describe(os, days.Value, uses ?? 0), ct);
        var serverUrl = PublicServerUrl.Resolve(options, Request).Url;
        var any = os == Bastion.Server.Customers.InstallTokens.AnyOs;
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new
        {
            token,
            server = serverUrl,
            expires = Bastion.Server.Customers.InstallTokens.IsUnlimited(record.ExpiresUtc) ? (DateTimeOffset?)null : record.ExpiresUtc,
            // In Home Assistant trägt man Adresse und Token in der App ein, einen Befehl gibt es nicht.
            commands = (any ? Bastion.Server.Customers.InstallTokens.OsKeys : [os]).Where(o => o != Bastion.Server.Customers.InstallTokens.HomeAssistant).Select(o => new
            {
                name = Bastion.Server.Customers.InstallTokens.OsName(o),
                command = InstallScripts.For(o, InstallScriptEndpoint.ScriptUrl(serverUrl, token, o, any)).Plain,
            }),
        });
    }

    public async Task<IActionResult> OnPostRevokeAsync(Guid id, CancellationToken ct)
    {
        var (token, label) = await FindAsync(id, ct);
        if (token is null) return NotFound();
        if (token.RevokedUtc is null)
        {
            token.RevokedUtc = time.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("install.token.revoke", label, $"{token.TokenPrefix}…", ct);
        }
        Message = "Token widerrufen. Skripte mit diesem Token funktionieren nicht mehr.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        var (token, label) = await FindAsync(id, ct);
        if (token is null) return NotFound();
        if (Bastion.Server.Customers.InstallTokens.Status(token, time.GetUtcNow()) == "active") return BadRequest();
        db.InstallTokens.Remove(token);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("install.token.delete", label, $"{token.TokenPrefix}…", ct);
        Message = "Token entfernt.";
        return RedirectToPage();
    }

    /// <summary>Mehrere Tokens auf einmal widerrufen (nur aktive) oder entfernen (nur ungültige; ab 0.38.0).</summary>
    public async Task<IActionResult> OnPostBulkAsync(string? op, Guid[] ids, CancellationToken ct)
    {
        if (op is not ("revoke" or "delete") || ids.Length == 0) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var now = time.GetUtcNow();
        var tokens = await db.InstallTokens.Include(t => t.Site).ThenInclude(s => s!.Customer)
            .Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        var allowed = tokens.Where(t => access.Has(Permissions.TokensRenewRevoke, t.Site!.CustomerId)).ToList();
        var done = 0;
        foreach (var t in allowed)
        {
            var active = Bastion.Server.Customers.InstallTokens.Status(t, now) == "active";
            if (op == "revoke" && active) { t.RevokedUtc = now; done++; }
            else if (op == "delete" && !active) { db.InstallTokens.Remove(t); done++; }
        }
        await db.SaveChangesAsync(ct);
        if (done > 0)
        {
            var prefixes = string.Join(", ", allowed.Take(20).Select(t => t.TokenPrefix + "…"));
            await audit.WriteAsync(op == "revoke" ? "install.token.revoke" : "install.token.delete", "", $"{done} Tokens: {prefixes}", ct);
        }
        var skipped = ids.Length - done;
        Message = (op == "revoke"
            ? done == 1 ? "1 Token widerrufen." : $"{done} Tokens widerrufen."
            : done == 1 ? "1 Token entfernt." : $"{done} Tokens entfernt.")
            + (skipped > 0 ? $" {skipped} übersprungen ({(op == "revoke" ? "nicht mehr aktiv" : "noch aktiv")} oder ohne Recht)." : "");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostPurgeAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var now = time.GetUtcNow();
        var all = await db.InstallTokens.Include(t => t.Site).ToListAsync(ct);
        var invalid = all.Where(t => Bastion.Server.Customers.InstallTokens.Status(t, now) != "active" && access.Has(Permissions.TokensRenewRevoke, t.Site!.CustomerId)).ToList();
        db.InstallTokens.RemoveRange(invalid);
        await db.SaveChangesAsync(ct);
        if (invalid.Count > 0) await audit.WriteAsync("install.token.purge", "", $"{invalid.Count} ungültige Tokens entfernt", ct);
        Message = invalid.Count == 1 ? "1 ungültiges Token entfernt." : $"{invalid.Count} ungültige Tokens entfernt.";
        return RedirectToPage();
    }

    private async Task<(InstallTokenEntity? Token, string Label)> FindAsync(Guid id, CancellationToken ct)
    {
        var token = await db.InstallTokens.Include(t => t.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (token is null) return (null, "");
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.TokensRenewRevoke, token.Site!.CustomerId)) return (null, "");
        return (token, $"{token.Site.Customer?.Name} · {token.Site.Name}");
    }
}
