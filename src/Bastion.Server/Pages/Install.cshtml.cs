using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

[RequirePermission(Permissions.TokensViewCreate)]
public sealed class InstallModel(
    UserAccess userAccess,
    IOptions<BastionOptions> options,
    BastionDbContext db,
    Bastion.Server.Updates.AgentReleases releases,
    CertificateProvider certificates,
    InstallTokens installTokens,
    AuditLog audit) : PageModel
{

    /// <summary>
    /// Die frühere Seite „Agent-Pakete“ gibt es seit 0.29.0 nicht mehr: Den Agent holt man nur noch über den Dialog
    /// „Agent installieren“ unten links. Alte Links landen auf der Geräteliste und öffnen dort den Dialog.
    /// </summary>
    public IActionResult OnGet(Guid? site) => Redirect(site is { } s ? $"/devices?install={s}" : "/devices?install=1");

    /// <summary>Kunden und Standorte für den Dialog „Agent installieren“ (nur die, für die der Benutzer das Recht hat).</summary>
    public async Task<IActionResult> OnGetOptionsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var allowed = access.CustomerIds(Permissions.TokensViewCreate);
        var sites = (await SiteOption.LoadAsync(db, ct)).Where(s => allowed is null || allowed.Contains(s.CustomerId)).ToList();
        var customers = sites.GroupBy(s => (s.CustomerId, s.CustomerName)).Select(g => new
        {
            id = g.Key.CustomerId, name = g.Key.CustomerName,
            sites = g.Select(s => new { id = s.SiteId, name = s.SiteName, main = s.Main }).ToList(),
        });
        var packages = AgentPackageCatalog.Platforms.Where(p => releases.InstallPackage(p) is not null)
            .Select(p => new { rid = p.Rid, os = OsKey(p.Os), arch = p.Architecture, system = p.IsSmall ? p.Name : null }).ToList();
        packages.AddRange(packages.Where(p => HomeAssistantApp.Rids.Contains(p.rid)).Select(p => p with { os = InstallTokens.HomeAssistant }).ToList());
        var serverUrl = PublicServerUrl.Resolve(options, Request).Url;
        var uninstall = UninstallScripts.Systems.ToDictionary(o => o, o =>
        {
            var url = UninstallScripts.Url(serverUrl, o);
            return new { url, command = UninstallScripts.OneLiner(o, url, quiet: false), quiet = UninstallScripts.OneLiner(o, url, quiet: true), fileName = UninstallScripts.FileName(o) };
        });
        return new JsonResult(new { customers, packages, maxDays = InstallTokens.MaxDays, uninstall, mine = access.HasAny(Permissions.Any.VpnDevice) });
    }

    /// <summary>Legt ein befristetes Token für einen Standort an und liefert Einzeiler, Skript-Adresse und Skript.</summary>
    /// <param name="mine">„Das ist mein Computer“ (ab 0.108.0): gilt eine Stunde und für ein Gerät, danach steht es bei den Computern des Benutzers.</param>
    public async Task<IActionResult> OnPostCreateAsync(string? os, Guid site, int days, int uses, bool mine, CancellationToken ct)
    {
        if (os is null || !InstallTokens.OsKeys.Contains(os) || days is < 0 or > InstallTokens.MaxDays || uses is < 0 or > InstallTokens.MaxUses) return BadRequest();
        var entity = await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == site, ct);
        if (entity is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.TokensViewCreate, entity.CustomerId)) return Forbid();

        if (mine && (!InstallTokens.CanBeOwn(os) || userAccess.UserId is null)) return BadRequest();
        if (mine && !access.HasAny(Permissions.Any.VpnDevice)) return Forbid();

        var user = User.Identity?.Name ?? "unbekannt";
        var (token, record) = await installTokens.CreateAsync(site, os, days, user, ct, uses, owner: mine ? userAccess.UserId : null);
        var label = $"{entity.Customer?.Name} · {entity.Name}";
        await audit.WriteAsync("install.token", label, mine ? $"{InstallTokens.OsName(os)}, eigener Computer, gültig 1 Stunde, höchstens 1 Gerät" : InstallTokens.Describe(os, days, uses), ct);

        var serverUrl = PublicServerUrl.Resolve(options, Request).Url;
        var insecure = !serverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var expires = InstallTokens.IsUnlimited(record.ExpiresUtc) ? (DateTimeOffset?)null : record.ExpiresUtc;
        Response.Headers.CacheControl = "no-store";
        if (os == InstallTokens.HomeAssistant) return new JsonResult(new { token, server = serverUrl, expires, insecure, app = HomeAssistantApp.Setup(certificates) });
        var scriptUrl = InstallScriptEndpoint.ScriptUrl(serverUrl, token, os);
        return new JsonResult(new
        {
            token,
            own = mine ? record.Id : (Guid?)null,
            server = serverUrl,
            expires,
            scriptUrl,
            downloadUrl = scriptUrl + "?download=true",
            commands = InstallScripts.For(os, scriptUrl),
            fileName = InstallScripts.FileName(os),
            script = InstallScriptEndpoint.Build(record, os, token, label, serverUrl, certificates),
            insecure,
        });
    }

    private static string OsKey(AgentOs os) => os switch { AgentOs.Windows => "windows", AgentOs.MacOs => "macos", AgentOs.Small => InstallTokens.Small, _ => "linux" };
}
