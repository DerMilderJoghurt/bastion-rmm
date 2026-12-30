using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.Microsoft365;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Raw = Bastion.Server.Pages.Patching.IndexModel.Raw;

namespace Bastion.Server.Pages.Devices;

/// <summary>Das Gerät und Microsoft 365 seines Kunden (ab 0.116.0): wem es gehört, wer daran arbeitet, und BitLocker-Schlüssel, die nur in Entra liegen.</summary>
public sealed partial class DetailsModel
{
    /// <summary>Der Kunde hat ein Microsoft 365, und der Benutzer darf es sehen.</summary>
    public bool HasM365 { get; private set; }

    private async Task<bool> HasM365Async(Guid? customer, EffectiveAccess access, CancellationToken ct) => customer is { } c && access.Has(Permissions.M365View, c) && await db.M365Tenants.AnyAsync(t => t.CustomerId == c, ct);

    /// <summary>Die Konten in Microsoft 365, die zu diesem Gerät gehören.</summary>
    public async Task<IActionResult> OnGetM365Async(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.M365View, track: false, ct);
        if (agent is null) return denied!;
        return new JsonResult(new
        {
            ok = true,
            accounts = (await M365Links.AccountsAsync(db, agent, tracker.IsConnected(id), ct)).Select(a => new { tenant = a.Tenant, tenantName = new Raw(a.TenantName), id = a.User.Id, name = new Raw(a.User.Name), upn = new Raw(a.User.Upn), enabled = a.User.Enabled, now = a.Now, owner = a.Owner }),
        }, Texts.Web);
    }

    /// <summary>Welche Schlüssel Entra zu diesem Gerät hat, ohne die Schlüssel selbst.</summary>
    public async Task<IActionResult> OnGetBitLockerEntraAsync(Guid id, [FromServices] M365Changes cloud, [FromServices] DemoMode demo, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.BitLockerViewKeys, track: false, ct);
        if (agent is null) return denied!;
        Response.Headers.CacheControl = "no-store";
        if (demo.Enabled) return new JsonResult(new { ok = false, message = DemoMode.Refused }, Texts.Web);
        List<object> keys = [];
        try
        {
            foreach (var (tenant, device) in await M365Links.VaultsAsync(db, agent, ct))
                keys.AddRange((await cloud.RecoveryKeysAsync(tenant, device, ct)).Select(k => new { id = k.Id, tenant = tenant.Id, tenantName = new Raw(tenant.Name), at = k.At, volume = k.Volume }));
        }
        catch (M365Exception e) { return new JsonResult(new { ok = false, message = M365Changes.Explain(e) }, Texts.Web); }
        return new JsonResult(new { ok = true, keys }, Texts.Web);
    }

    /// <summary>Holt einen Schlüssel aus Entra. Bastion speichert ihn nicht.</summary>
    public async Task<IActionResult> OnPostBitLockerEntraKeyAsync(Guid id, Guid tenant, Guid key, bool copy, [FromServices] M365Changes cloud, [FromServices] DemoMode demo, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.BitLockerViewKeys, track: false, ct);
        if (agent is null) return denied!;
        Response.Headers.CacheControl = "no-store";
        if (demo.Enabled) return new JsonResult(new { ok = false, message = DemoMode.Refused }, Texts.Web);
        try
        {
            // Nur Schlüssel dieses Geräts, sonst käme man mit einer fremden Kennung an die eines anderen.
            var vaults = (await M365Links.VaultsAsync(db, agent, ct)).Where(v => v.Tenant.Id == tenant).ToList();
            foreach (var (t, device) in vaults)
            {
                if (!(await cloud.RecoveryKeysAsync(t, device, ct)).Exists(k => k.Id.Equals(key.ToString(), StringComparison.OrdinalIgnoreCase))) continue;
                // Erst protokollieren, dann herausgeben.
                await audit.WriteAsync("device.bitlocker.entra", agent, $"{(copy ? "Kopiert" : "Angezeigt")}, Schlüssel-ID {key}, aus Microsoft 365 „{t.Name}“", ct);
                return await cloud.RecoveryKeyAsync(t, key, ct) is { } plain ? new JsonResult(new { ok = true, key = plain }) : new JsonResult(new { ok = false, message = "Microsoft gibt diesen Schlüssel nicht heraus." }, Texts.Web);
            }
        }
        catch (M365Exception e) { return new JsonResult(new { ok = false, message = M365Changes.Explain(e) }, Texts.Web); }
        return new JsonResult(new { ok = false, message = "Den Schlüssel gibt es nicht mehr." }, Texts.Web);
    }
}
